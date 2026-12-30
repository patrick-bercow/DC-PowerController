using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Riden.Core.Protocol;

/// <summary>Raised when the local WiFi module listener cannot start or no module connects.</summary>
public sealed class WifiTransportException : Exception
{
    public WifiTransportException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The stock RD60xx WiFi module is a TCP client. It connects to this computer on TCP 8080 and then
/// transports the ordinary Modbus RTU byte stream. This transport accepts that connection and exposes
/// the socket with the same read/write contract as the serial transport.
/// </summary>
public sealed class WifiServerTransport : ISerialTransport
{
    private readonly int _listenPort;
    private readonly int _acceptTimeoutSeconds;
    private readonly object _gate = new();
    private Socket? _listener;
    private Socket? _client;

    public WifiServerTransport(int listenPort = 8080, int acceptTimeoutSeconds = 30)
    {
        if (listenPort is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(listenPort));
        _listenPort = listenPort;
        _acceptTimeoutSeconds = Math.Max(1, acceptTimeoutSeconds);
    }

    public int ListenPort => _listenPort;
    public int ActualListenPort { get; private set; }
    public string? RemoteAddress { get; private set; }
    public bool IsOpen => _client?.Connected == true;

    public void Open(string portName, int baudRate)
    {
        Close();
        Socket? candidate = null;
        try
        {
            candidate = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            candidate.Bind(new IPEndPoint(IPAddress.Any, _listenPort));
            candidate.Listen(8);
        }
        catch (SocketException ex)
        {
            try { candidate?.Close(); } catch { }
            throw new WifiTransportException(
                $"无法监听 TCP {_listenPort}：{ex.Message}。请关闭原厂工具或其它占用 8080 端口的程序，并确认 Windows 防火墙允许本程序接收入站连接。", ex);
        }
        var listener = candidate;

        lock (_gate) _listener = listener;
        ActualListenPort = ((IPEndPoint)listener.LocalEndPoint!).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_acceptTimeoutSeconds));
        Socket client;
        try
        {
            client = listener.AcceptAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException ex)
        {
            Close();
            var addresses = string.Join(" / ", GetLocalIPv4Addresses());
            throw new WifiTransportException(
                $"在 {_acceptTimeoutSeconds} 秒内没有收到 WiFi 模块连接。请确认：①设备为 W 版或已安装 WiFi 模块；②设备菜单 Communication Interface 设为 WiFi，退出保存并重启；③模块与电脑在同一 2.4GHz 局域网；④模块的 Server IP 指向本机（{addresses}）；⑤允许 Windows 防火墙放行本程序 TCP {_listenPort} 入站，且端口未被原厂工具占用。", ex);
        }
        catch (SocketException ex)
        {
            Close();
            throw new WifiTransportException($"等待 WiFi 模块连接失败：{ex.Message}", ex);
        }

        client.NoDelay = true;
        lock (_gate)
        {
            _client = client;
            RemoteAddress = (client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
        }
    }

    public void Close()
    {
        Socket? client;
        Socket? listener;
        lock (_gate)
        {
            client = _client;
            listener = _listener;
            _client = null;
            _listener = null;
        }
        if (client is not null)
        {
            try { client.Shutdown(SocketShutdown.Both); } catch { }
            try { client.Close(); } catch { }
        }
        try { listener?.Close(); } catch { }
    }

    public void DiscardBuffers()
    {
        var client = _client;
        if (client is null) return;
        try
        {
            var buffer = new byte[4096];
            while (client.Available > 0)
            {
                var count = Math.Min(buffer.Length, client.Available);
                if (client.Receive(buffer, 0, count, SocketFlags.None) <= 0) break;
            }
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        var client = _client ?? throw new IOException("WiFi 模块尚未连接。");
        try
        {
            var sentTotal = 0;
            while (sentTotal < count)
            {
                var sent = client.Send(buffer, offset + sentTotal, count - sentTotal, SocketFlags.None);
                if (sent <= 0) throw new IOException("WiFi 模块连接已关闭。");
                sentTotal += sent;
            }
        }
        catch (SocketException ex)
        {
            throw new IOException($"向 WiFi 模块发送失败：{ex.Message}", ex);
        }
    }

    public int Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        var client = _client ?? throw new IOException("WiFi 模块尚未连接。");
        var previousTimeout = client.ReceiveTimeout;
        try
        {
            client.ReceiveTimeout = Math.Max(1, timeoutMs);
            var read = client.Receive(buffer, offset, count, SocketFlags.None);
            if (read == 0) throw new IOException("WiFi 模块已关闭 TCP 连接。");
            return read;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock)
        {
            return 0;
        }
        catch (SocketException ex)
        {
            throw new IOException($"读取 WiFi 模块失败：{ex.Message}", ex);
        }
        finally
        {
            try { client.ReceiveTimeout = Math.Max(1, previousTimeout); } catch { }
        }
    }

    public void Dispose() => Close();

    public static IReadOnlyList<string> GetLocalIPv4Addresses()
    {
        try
        {
            var preferred = new List<string>();
            var fallback = new List<string>();
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                var description = adapter.Description ?? "";
                var isPhysicalLan = adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                                    (adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet &&
                                     !description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                                     !description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) &&
                                     !description.Contains("VMware", StringComparison.OrdinalIgnoreCase) &&
                                     !description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase));
                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var text = unicast.Address.ToString();
                    if (text.StartsWith("169.254.", StringComparison.Ordinal) || text.StartsWith("127.", StringComparison.Ordinal)) continue;
                    if (!fallback.Contains(text)) fallback.Add(text);
                    if (isPhysicalLan && !preferred.Contains(text)) preferred.Add(text);
                }
            }
            return preferred.Count > 0 ? preferred : fallback;
        }
        catch
        {
            return [];
        }
    }
}
