using System.Net.Sockets;
using System.Text;
using Riden.Core.Protocol;

namespace Riden.Core.Simulation;

/// <summary>
/// Test/demo helper that behaves like the stock WiFi adapter: it initiates a TCP connection to the
/// computer and carries raw Modbus RTU bytes to a simulated power supply.
/// </summary>
public sealed class SimulatedWifiModule : IDisposable
{
    private readonly TcpClient _client = new();
    private readonly RidenSimulator _simulator;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private bool _disposed;

    public SimulatedWifiModule(RidenSimulator? simulator = null)
    {
        _simulator = simulator ?? new RidenSimulator();
    }

    public RidenSimulator Simulator => _simulator;

    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        await _client.ConnectAsync(host, port, cancellationToken);
        _client.NoDelay = true;
        _loop = Task.Run(ServiceLoopAsync);
    }

    private async Task ServiceLoopAsync()
    {
        var pending = new List<byte>(256);
        var buffer = new byte[2048];
        try
        {
            using var stream = _client.GetStream();
            while (!_cts.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), _cts.Token);
                if (read <= 0) break;
                for (var i = 0; i < read; i++) pending.Add(buffer[i]);
                while (pending.Count > 0)
                {
                    // RidenClient sends "queryd\r\n" first (normal firmware ignores it).
                    if (pending[0] == (byte)'q')
                    {
                        var newline = pending.IndexOf((byte)'\n');
                        if (newline < 0) break;
                        pending.RemoveRange(0, newline + 1);
                        continue;
                    }
                    if (pending.Count < 2) break;
                    var function = pending[1];
                    var needed = function switch
                    {
                        RidenPacket.WriteMultipleRegisters => pending.Count >= 7 ? 9 + pending[6] : int.MaxValue,
                        RidenPacket.ReadHoldingRegisters or RidenPacket.WriteSingleRegister => 8,
                        _ => 8,
                    };
                    if (pending.Count < needed) break;
                    var request = pending.GetRange(0, needed).ToArray();
                    pending.RemoveRange(0, needed);
                    var response = _simulator.HandleRequest(request);
                    if (response is { Length: > 0 })
                        await stream.WriteAsync(response, _cts.Token);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _client.Close(); } catch { }
        try { _loop?.Wait(1000); } catch { }
        _cts.Dispose();
        _client.Dispose();
    }
}
