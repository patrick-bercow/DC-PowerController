using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Riden.Core.Models;
using Riden.Core.Protocol;
using Riden.Core.Simulation;

namespace Riden.Core.Tests;

public class WifiTransportTests
{
    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task WifiTransport_AcceptsModuleAndCarriesModbus()
    {
        var port = GetFreeTcpPort();
        using var transport = new WifiServerTransport(port, acceptTimeoutSeconds: 10);
        using var client = new RidenClient(transport);
        var connectTask = Task.Run(() => client.Connect("WIFI", 115200, 1, false));

        // Wait for Open() to reach AcceptAsync; then connect like the stock WiFi module does.
        var module = new SimulatedWifiModule();
        try
        {
            for (var attempt = 0; attempt < 80 && transport.ActualListenPort != port; attempt++)
                await Task.Delay(25);
            for (var attempt = 0; ; attempt++)
            {
                try { await module.ConnectAsync("127.0.0.1", port); break; }
                catch (SocketException) when (attempt < 40) { await Task.Delay(50); }
            }
            var info = await connectTask.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(60125, info.ProductId);
            Assert.Equal("1.19", info.FirmwareText.TrimStart('V'));
            Assert.Equal("127.0.0.1", transport.RemoteAddress);
            Assert.True(transport.IsOpen);

            client.SetVoltageCurrent(9.0, 0.5);
            var status = client.ReadStatus();
            Assert.True(status.OutputEnabled == false);
            Assert.Equal(9.0, status.SetVoltage, 3);
            Assert.Equal(0.5, status.SetCurrent, 4);
            Assert.Equal(48.0, status.InputVoltage, 2);
        }
        finally
        {
            try { client.Disconnect(); } catch { }
            module.Dispose();
        }
    }

    [Fact]
    public void WifiTransport_ReportsPortConflictClearly()
    {
        var blocker = new TcpListener(IPAddress.Any, 0);
        blocker.Start();
        try
        {
            var port = ((IPEndPoint)blocker.LocalEndpoint).Port;
            using var transport = new WifiServerTransport(port, acceptTimeoutSeconds: 1);
            var error = Assert.Throws<WifiTransportException>(() => transport.Open("WIFI", 115200));
            Assert.Contains("无法监听", error.Message);
            Assert.Contains(port.ToString(), error.Message);
        }
        finally
        {
            blocker.Stop();
        }
    }

    [Fact]
    public void WifiTransport_TimesOutWhenNoModuleConnects()
    {
        var port = GetFreeTcpPort();
        using var transport = new WifiServerTransport(port, acceptTimeoutSeconds: 1);
        var watch = Stopwatch.StartNew();
        var error = Assert.Throws<WifiTransportException>(() => transport.Open("WIFI", 115200));
        watch.Stop();
        Assert.Contains("没有收到 WiFi 模块连接", error.Message);
        Assert.Contains("Communication Interface", error.Message);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.5, 5);
    }

    [Fact]
    public async Task WifiTransport_KeepsListenerForReconnectAfterDisconnect()
    {
        var port = GetFreeTcpPort();
        using var transport = new WifiServerTransport(port, acceptTimeoutSeconds: 10);
        transport.EnsureListening();
        var acceptedAddresses = new List<string>();
        transport.ClientAccepted += remote =>
        {
            lock (acceptedAddresses) acceptedAddresses.Add(remote);
        };
        using var module1 = new SimulatedWifiModule();
        using var client1 = new RidenClient(transport, ownsTransport: false);
        var firstConnect = Task.Run(() => client1.Connect("WIFI", 115200, 1, false));
        await ConnectModuleAsync(module1, port);
        var firstInfo = await firstConnect.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(60125, firstInfo.ProductId);

        client1.Disconnect();
        module1.Dispose();
        Assert.True(transport.IsListening);

        using var module2 = new SimulatedWifiModule();
        using var client2 = new RidenClient(transport, ownsTransport: false);
        var secondConnect = Task.Run(() => client2.Connect("WIFI", 115200, 1, false));
        await ConnectModuleAsync(module2, port);
        var secondInfo = await secondConnect.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(60125, secondInfo.ProductId);
        Assert.Equal("127.0.0.1", transport.RemoteAddress);
        client2.SetVoltageCurrent(5.0, 0.2);
        var status = client2.ReadStatus();
        Assert.Equal(5.0, status.SetVoltage, 3);
        Assert.Equal(0.2, status.SetCurrent, 4);
        lock (acceptedAddresses)
        {
            Assert.Equal(2, acceptedAddresses.Count);
            Assert.All(acceptedAddresses, address => Assert.Equal("127.0.0.1", address));
        }
    }

    [Fact]
    public async Task WifiTransport_SessionCancellationUnblocksPendingWait()
    {
        var port = GetFreeTcpPort();
        using var cts = new CancellationTokenSource();
        using var transport = new WifiServerTransport(port, acceptTimeoutSeconds: 0, cancellationToken: cts.Token);
        transport.EnsureListening();
        using var client = new RidenClient(transport, ownsTransport: false);
        var connectTask = Task.Run(() => client.Connect("WIFI", 115200, 1, false));
        await Task.Delay(200);

        var watch = Stopwatch.StartNew();
        cts.Cancel();
        var error = await Assert.ThrowsAnyAsync<Exception>(async () => await connectTask.WaitAsync(TimeSpan.FromSeconds(5)));
        watch.Stop();

        Assert.True(error is OperationCanceledException || error.GetBaseException() is OperationCanceledException,
            $"Unexpected cancellation exception: {error}");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"Cancellation took {watch.Elapsed}.");
        Assert.True(transport.IsListening, "Cancelling the session token should not tear down the listener by itself.");
    }

    [Fact]
    public async Task WifiTransport_DisposeUnblocksPendingWait()
    {
        var port = GetFreeTcpPort();
        using var transport = new WifiServerTransport(port, acceptTimeoutSeconds: 0);
        transport.EnsureListening();
        using var client = new RidenClient(transport, ownsTransport: false);
        var connectTask = Task.Run(() => client.Connect("WIFI", 115200, 1, false));
        await Task.Delay(200);

        transport.Dispose();
        var error = await Assert.ThrowsAnyAsync<Exception>(async () => await connectTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(error is OperationCanceledException || error.GetBaseException() is OperationCanceledException,
            $"Unexpected disposal exception: {error}");
        Assert.False(transport.IsListening);
    }

    private static async Task ConnectModuleAsync(SimulatedWifiModule module, int port)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await module.ConnectAsync("127.0.0.1", port);
                return;
            }
            catch (SocketException) when (attempt < 80)
            {
                await Task.Delay(50);
            }
        }
    }
}
