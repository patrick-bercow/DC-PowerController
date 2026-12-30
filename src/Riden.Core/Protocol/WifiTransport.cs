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
///
/// One instance represents one WiFi listening session. The listening socket stays bound across
/// handshake retries and across module disconnects; only <see cref="Dispose"/> stops it.
/// <see cref="Close"/> closes the current module connection while the listener keeps waiting for the
/// next one. That is what lets the app reconnect automatically instead of asking the user to press
/// the WiFi connect button again.
/// </summary>
public sealed class WifiServerTransport : ISerialTransport
{
    private readonly int _listenPort;
    private readonly int _acceptTimeoutSeconds;
    private readonly CancellationToken _sessionToken;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly object _gate = new();
    private Socket? _listener;
    private Socket? _client;
    private bool _disposed;

    /// <summary>
    /// Raised on the accepting thread whenever a module connection is accepted, with the remote
    /// IPv4 address. The app uses it for diagnostics: did the module reach this PC at all, and did
    /// the subsequent Modbus handshake fail?
    /// </summary>
    public event Action<string>? ClientAccepted;

    /// <param name="listenPort">TCP port to listen on. The stock module always dials 8080.</param>
    /// <param name="acceptTimeoutSeconds">
    /// Wait limit for one <see cref="Open"/> call. Zero waits until a module connects or the session
    /// is cancelled/disposed.
    /// </param>
    /// <param name="cancellationToken">
    /// Session token. Cancelling it unblocks a pending <see cref="Open"/> without destroying the
    /// listener, so the owning session can shut down deterministically.
    /// </param>
    public WifiServerTransport(int listenPort = 8080, int acceptTimeoutSeconds = 30, CancellationToken cancellationToken = default)
    {
        if (listenPort is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(listenPort));
        if (acceptTimeoutSeconds < 0) throw new ArgumentOutOfRangeException(nameof(acceptTimeoutSeconds));
        _listenPort = listenPort;
        _acceptTimeoutSeconds = acceptTimeoutSeconds;
        _sessionToken = cancellationToken;
    }

    public int ListenPort => _listenPort;
    public int ActualListenPort { get; private set; }
    public string? RemoteAddress { get; private set; }
    public bool IsOpen => !_disposed && _client?.Connected == true;

    /// <summary>True while the listening socket is bound and ready for a module connection.</summary>
    public bool IsListening
    {
        get
        {
            lock (_gate) return !_disposed && _listener is not null;
        }
    }

    /// <summary>
    /// Binds and starts listening if this transport is not listening yet. Calling it repeatedly is
    /// safe. A port conflict is reported immediately as <see cref="WifiTransportException"/> so the
    /// UI can ask the user to close the program that owns port 8080.
    /// </summary>
    public void EnsureListening()
    {
        lock (_gate)
        {
            if (_disposed) throw new OperationCanceledException("WiFi 等待已取消。");
            if (_listener is not null) return;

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
                    $"无法监听 TCP {_listenPort}：{ex.Message}。请关闭原厂工具或其它占用 {_listenPort} 端口的程序，并确认 Windows 防火墙允许本程序接收入站连接。", ex);
            }

            _listener = candidate;
            ActualListenPort = ((IPEndPoint)candidate.LocalEndPoint!).Port;
        }
    }

    public void Open(string portName, int baudRate)
    {
        if (_sessionToken.IsCancellationRequested)
            throw new OperationCanceledException("WiFi 等待已取消。");
        EnsureListening();

        Socket listener;
        Socket? previous;
        lock (_gate)
        {
            if (_disposed) throw new OperationCanceledException("WiFi 等待已取消。");
            listener = _listener ?? throw new WifiTransportException("WiFi 监听尚未启动。");
            previous = _client;
            _client = null;
            RemoteAddress = null;
        }
        CloseSocket(previous);

        using var timeoutCts = _acceptTimeoutSeconds > 0
            ? new CancellationTokenSource(TimeSpan.FromSeconds(_acceptTimeoutSeconds))
            : null;
        using var linkedCts = timeoutCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, _sessionToken)
            : CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, _sessionToken, timeoutCts.Token);

        Socket client;
        try
        {
            client = listener.AcceptAsync(linkedCts.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            if (_sessionToken.IsCancellationRequested)
                throw new OperationCanceledException("WiFi 等待已取消。", ex);
            if (_lifetimeCts.IsCancellationRequested || _disposed)
                throw new OperationCanceledException("WiFi 监听已停止。", ex);
            if (ex is OperationCanceledException)
                throw new WifiTransportException(TimeoutMessage(), ex);
            throw new WifiTransportException($"等待 WiFi 模块连接失败：{ex.Message}", ex);
        }

        client.NoDelay = true;
        Socket? displaced;
        lock (_gate)
        {
            if (_disposed || _lifetimeCts.IsCancellationRequested || _sessionToken.IsCancellationRequested)
            {
                LockedDispose(client);
                throw new OperationCanceledException("WiFi 等待已取消。");
            }
            displaced = _client;
            _client = client;
            RemoteAddress = (client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
        }
        CloseSocket(displaced);

        var accepted = ClientAccepted;
        if (accepted is not null)
        {
            try { accepted(RemoteAddress ?? ""); }
            catch { /* Diagnostics must never break an accepted connection. */ }
        }
    }

    /// <summary>
    /// Closes the current module connection but deliberately leaves the listening socket open.
    /// <see cref="RidenClient"/> calls this before connecting and after a failed handshake; the next
    /// <see cref="Open"/> then waits for the module to reconnect.
    /// </summary>
    public void Close()
    {
        Socket? client;
        lock (_gate)
        {
            client = _client;
            _client = null;
            RemoteAddress = null;
        }
        CloseSocket(client);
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
        catch (ObjectDisposedException ex)
        {
            throw new IOException("WiFi 模块连接已关闭。", ex);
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
        catch (ObjectDisposedException ex)
        {
            throw new IOException("WiFi 模块连接已关闭。", ex);
        }
        finally
        {
            try { client.ReceiveTimeout = Math.Max(1, previousTimeout); } catch { }
        }
    }

    /// <summary>Stops listening and closes the current module connection. Safe to call repeatedly.</summary>
    public void Dispose()
    {
        Socket? listener;
        Socket? client;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            listener = _listener;
            client = _client;
            _listener = null;
            _client = null;
            RemoteAddress = null;
        }

        try { _lifetimeCts.Cancel(); } catch { }
        CloseSocket(client);
        try { listener?.Close(); } catch { }
        // _lifetimeCts is intentionally not disposed here: a pending Open may still be unwinding
        // its linked token registration on another thread. The object is small and short-lived.
    }

    private string TimeoutMessage()
    {
        var addresses = string.Join(" / ", GetLocalIPv4Addresses());
        return $"在 {_acceptTimeoutSeconds} 秒内没有收到 WiFi 模块连接。请确认：①设备为 W 版或已安装 WiFi 模块；②设备菜单 Communication Interface 设为 WiFi，退出保存并重启；③模块与电脑在同一 2.4GHz 局域网；④模块的 Server IP 指向本机（{addresses}）；⑤允许 Windows 防火墙放行本程序 TCP {_listenPort} 入站，且端口未被原厂工具占用。";
    }

    private static void CloseSocket(Socket? socket)
    {
        if (socket is null) return;
        try { socket.Shutdown(SocketShutdown.Both); } catch { }
        try { socket.Close(); } catch { }
    }

    private static void LockedDispose(Socket socket)
    {
        try { socket.Close(); } catch { }
    }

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
