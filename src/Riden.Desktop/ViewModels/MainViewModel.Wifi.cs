using System.Windows.Threading;
using Riden.Core.Protocol;

namespace Riden.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private const int WifiListenPort = 8080;
    private WifiSession? _wifiSession;
    private bool _isWifi;
    private bool _isDisposed;

    /// <summary>
    /// One user-initiated WiFi mode session. It owns the listening socket for its whole lifetime,
    /// including automatic reconnect after a link drop, so the user only clicks "connect" once.
    /// </summary>
    private sealed class WifiSession
    {
        public WifiSession(int listenPort)
        {
            Cts = new CancellationTokenSource();
            Transport = new WifiServerTransport(listenPort, acceptTimeoutSeconds: 0, cancellationToken: Cts.Token);
        }

        public WifiServerTransport Transport { get; }
        public CancellationTokenSource Cts { get; }
        public Task? WaitTask { get; set; }
        public bool Reconnecting { get; set; }
        public bool OutputWasOnAtLoss { get; set; }
        public int AcceptedConnections { get; set; }
        public string? LastRemoteAddress { get; set; }
        public string? LastHandshakeError { get; set; }
    }

    public bool IsWifi => _isWifi;

    /// <summary>True while a WiFi session is listening or reconnecting without a live device.</summary>
    public bool IsWifiWaiting => _wifiSession is not null && !IsConnected;

    public string WifiConnectButtonText => _wifiSession is null
        ? "连接 WiFi 模块"
        : _wifiSession.Reconnecting
            ? "正在重连 WiFi…"
            : "等待 WiFi 模块…";

    public bool WifiConnectButtonEnabled => !_isConnected && !_isBusy && _wifiSession is null;
    public bool WifiCancelButtonVisible => _wifiSession is not null && !IsConnected;

    /// <summary>
    /// True while reconnecting after a link drop that happened with output on. Cancelling or closing
    /// at this point must warn the user because the device may still be sourcing power.
    /// </summary>
    public bool IsWifiReconnectOutputAtRisk => _wifiSession is { Reconnecting: true, OutputWasOnAtLoss: true };

    public bool HasWifiDiagnostic => _wifiSession is not null && !IsConnected;

    /// <summary>
    /// Human-readable answer to the question "is the module even reaching this PC?". It distinguishes
    /// "no TCP connection yet" from "a connection arrived but the Modbus handshake failed".
    /// </summary>
    public string WifiDiagnosticText
    {
        get
        {
            if (_wifiSession is not { } session || IsConnected) return "";
            if (session.AcceptedConnections == 0)
            {
                var addresses = string.Join(" / ", WifiServerTransport.GetLocalIPv4Addresses());
                return $"尚未收到 WiFi 模块连接。请确认：设备为 W 版或已装原厂模块且已完成配网；Communication Interface=WiFi；Server IP 指向本机（{addresses}）；与电脑在同一 2.4GHz 局域网；Windows 防火墙允许入站。\n若设备已经开机，请重启一次设备即可（监听会一直保持，无需再点连接）。";
            }

            var remote = string.IsNullOrWhiteSpace(session.LastRemoteAddress) ? "" : $"（来源 {session.LastRemoteAddress}）";
            if (string.IsNullOrWhiteSpace(session.LastHandshakeError))
                return $"已检测到模块连接{remote}（累计 {session.AcceptedConnections} 次），正在识别设备并握手…";
            return $"已检测到模块连接{remote}（累计 {session.AcceptedConnections} 次），但握手尚未完成：{session.LastHandshakeError.TrimEnd('。')}。\n程序会自动重试，无需再次点击。";
        }
    }

    public string WifiHintText
    {
        get
        {
            if (_wifiSession is { } session)
            {
                return session.Reconnecting
                    ? $"WiFi 连接中断，正在自动重连并继续监听 TCP {WifiListenPort}。设备恢复后会自行连入，无需再次点击。"
                    : $"正在持续监听 TCP {WifiListenPort}。请给设备上电或重启，模块连入后会自动完成连接，不需要再次点击。";
            }

            var addresses = string.Join(" / ", WifiServerTransport.GetLocalIPv4Addresses());
            return $"点一次后持续监听 TCP {WifiListenPort}：设备开机自动连入、握手失败自动重试、断线自动重连。首次使用：先用原厂工具把模块 Server IP 设为 {addresses}，设备菜单选 WiFi 并重启，并允许 Windows 防火墙入站（同一 2.4GHz 局域网）。";
        }
    }

    /// <summary>
    /// Starts a WiFi session and waits until the first module connection is established. The method
    /// does not time out: the listener stays active until the module appears or the user cancels.
    /// After a successful connect, the same listener stays bound so <see cref="WaitForWifiAsync"/>
    /// can be re-entered automatically after a link drop.
    /// </summary>
    public async Task ConnectWifiAsync()
    {
        if (_isBusy || IsConnected || _wifiSession is not null || _isDisposed) return;

        var session = new WifiSession(WifiListenPort);
        session.Transport.ClientAccepted += remote => OnWifiModuleAccepted(session, remote);
        _wifiSession = session;
        NotifyWifiState();
        try
        {
            session.Transport.EnsureListening();
        }
        catch (WifiTransportException ex)
        {
            ClearWifiSession(session);
            throw new InvalidOperationException(ex.Message, ex);
        }

        AddInfoLog("WiFi：开始持续监听 TCP 8080；点一次即可，握手失败会自动重试，断线会自动重连。");
        session.WaitTask = WaitForWifiAsync(session);
        try
        {
            await session.WaitTask;
        }
        catch (WifiTransportException ex)
        {
            ClearWifiSession(session);
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    /// <summary>Stops waiting/reconnecting without ever having connected. Does nothing while online.</summary>
    public async Task CancelWifiWaitAsync()
    {
        var session = _wifiSession;
        if (session is null || IsConnected || _isDisposed) return;
        var outputAtRisk = session.Reconnecting && session.OutputWasOnAtLoss;
        var waitTask = session.WaitTask;
        _wifiSession = null;
        NotifyWifiState();
        try { session.Cts.Cancel(); } catch { }
        // Cancel must not wait for a silent handshake to time out. Closing only the current module
        // connection (the listener stays bound) makes RidenClient's pending read return at once.
        try { session.Transport.Close(); } catch { }
        if (waitTask is not null)
        {
            try { await waitTask; } catch { }
        }
        try { session.Transport.Dispose(); } catch { }
        if (outputAtRisk)
        {
            AddInfoLog("已取消等待 WiFi 模块。断线前输出处于开启状态，无法确认设备输出已关闭，请立即手动检查！");
            StatusMessage = "已取消等待 WiFi 模块。断线前输出处于开启状态，无法确认已关闭，请立即手动检查设备输出！";
            return;
        }
        AddInfoLog("已取消等待 WiFi 模块。");
        StatusMessage = "已取消等待 WiFi 模块。设备准备好后可再次点击“连接 WiFi 模块”。";
    }

    /// <summary>
    /// Waits for the next module connection on the persistent listener and completes the normal
    /// device handshake. A module that connects before the firmware is ready is closed and retried
    /// automatically; the user never has to press connect again.
    /// </summary>
    private async Task WaitForWifiAsync(WifiSession session)
    {
        var token = session.Cts.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                session.Transport.EnsureListening();
            }
            catch (WifiTransportException)
            {
                throw;
            }

            try
            {
                await ConnectCoreAsync(
                    session.Transport, "WiFi :8080", 115200, (byte)Math.Clamp(_address, 1, 255), false,
                    simulator: null, wifi: true);

                if (token.IsCancellationRequested)
                {
                    // Cancel won the race with a handshake that had just completed. Leave the device
                    // disconnected instead of surprising the user with an unwanted WiFi session.
                    await DisconnectAsync();
                    return;
                }

                var wasReconnecting = session.Reconnecting;
                session.Reconnecting = false;
                NotifyWifiState();
                if (wasReconnecting) await HandleWifiReconnectedAsync(session);
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                if (!session.Transport.IsListening)
                    throw new WifiTransportException($"WiFi 监听已中断：{ex.GetBaseException().Message}", ex);

                var error = ex.GetBaseException().Message;
                session.LastHandshakeError = DescribeWifiHandshakeFailure(error);
                NotifyWifiState();
                AddInfoLog($"WiFi：模块已连入但尚未就绪，自动继续等待（无需再次点击）：{error}");
                StatusMessage = session.Reconnecting
                    ? "WiFi 重连中：设备尚未就绪，会继续自动重连，无需再次点击。"
                    : "等待 WiFi 模块：设备尚未就绪，会继续自动监听，无需再次点击。";
                try
                {
                    await Task.Delay(300, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private void OnWifiModuleAccepted(WifiSession session, string remote)
    {
        if (!ReferenceEquals(_wifiSession, session)) return;
        session.AcceptedConnections++;
        session.LastRemoteAddress = remote;
        session.LastHandshakeError = null;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_isDisposed || !ReferenceEquals(_wifiSession, session) || IsConnected) return;
            NotifyWifiState();
        });
    }

    private static string DescribeWifiHandshakeFailure(string message)
    {
        if (message.Contains("Bootloader", StringComparison.OrdinalIgnoreCase))
            return "设备处于 Bootloader 模式，尚未进入正常固件";
        if (message.Contains("不在兼容列表", StringComparison.Ordinal))
            return message;
        if (message.Contains("设备未在地址", StringComparison.Ordinal) ||
            message.Contains("等待设备响应超时", StringComparison.Ordinal) ||
            message.Contains("没有应答", StringComparison.Ordinal))
            return "设备没有响应握手（可能仍在启动、通信接口未切到 WiFi，或设备地址/固件不匹配）";
        if (message.Contains("已关闭 TCP", StringComparison.Ordinal) ||
            message.Contains("读取 WiFi 模块失败", StringComparison.Ordinal) ||
            message.Contains("向 WiFi 模块发送失败", StringComparison.Ordinal))
            return "模块连接建立后很快被关闭（设备可能正在重启，或 WiFi 链路不稳定）";
        return message.Length > 220 ? message[..220] + "…" : message;
    }

    /// <summary>Called from the polling-loss path when the module's TCP link disappears.</summary>
    private void BeginWifiAutoReconnect(WifiSession session, bool outputWasOnAtLoss)
    {
        if (_isDisposed || !ReferenceEquals(_wifiSession, session) || session.Cts.IsCancellationRequested) return;
        session.Reconnecting = true;
        session.OutputWasOnAtLoss = outputWasOnAtLoss;
        session.AcceptedConnections = 0;
        session.LastRemoteAddress = null;
        session.LastHandshakeError = null;
        NotifyWifiState();
        AddInfoLog("WiFi：链路中断，自动重新监听并以原地址重新握手（无需再次点击）。");
        StatusMessage = "WiFi 连接中断，正在自动重连并持续监听… 无需再次点击，可在连接卡片中取消。";
        session.WaitTask = RunWifiReconnectAsync(session);
    }

    private async Task RunWifiReconnectAsync(WifiSession session)
    {
        try
        {
            await WaitForWifiAsync(session);
        }
        catch (WifiTransportException ex)
        {
            if (!ReferenceEquals(_wifiSession, session)) return;
            ClearWifiSession(session);
            AddInfoLog($"WiFi 自动重连已停止：{ex.Message}");
            StatusMessage = $"WiFi 自动重连已停止：{ex.Message}";
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_wifiSession, session)) return;
            ClearWifiSession(session);
            AddInfoLog($"WiFi 自动重连失败：{ex.GetBaseException().Message}");
            StatusMessage = $"WiFi 自动重连失败：{ex.GetBaseException().Message}";
        }
    }

    private async Task HandleWifiReconnectedAsync(WifiSession session)
    {
        var hadOutputOn = session.OutputWasOnAtLoss;
        session.OutputWasOnAtLoss = false;
        var client = _client;
        if (hadOutputOn && Safety.AutoOutputOffOnDisconnect && client is not null)
        {
            try
            {
                await Task.Run(() => client.SetOutputEnabled(false));
                AddInfoLog("看门狗：WiFi 已自动重连，断线前处于开启状态的输出已关闭。");
                await RefreshStatusOnceAsync();
                StatusMessage = $"WiFi 已自动重连 · {_device?.Product.Name ?? "RD 系列"} · 看门狗已关闭输出并恢复 1 Hz 采样";
                return;
            }
            catch (Exception ex)
            {
                AddInfoLog("看门狗：WiFi 已自动重连，但无法关闭断线前开启的输出，请立即手动检查！" + ex.GetBaseException().Message);
                StatusMessage = "WiFi 已重连，但无法确认输出已关闭，请立即手动检查设备输出！";
                return;
            }
        }

        if (hadOutputOn)
        {
            AddInfoLog("WiFi 已自动重连；断线前输出为开启状态。当前安全设置未启用自动关闭，请核对设备输出。");
            StatusMessage = "WiFi 已自动重连；请核对断线期间设备的输出状态。";
            return;
        }

        AddInfoLog("WiFi 已自动重连，继续 1 Hz 采样。");
        StatusMessage = $"WiFi 已自动重连 · {_device?.Product.Name ?? "RD 系列"} · 已恢复 1 Hz 采样";
    }

    /// <summary>
    /// Detaches the session at the start of a user-initiated disconnect. Cancelling the token stops
    /// a pending wait and also marks the session as intentional so polling loss cannot auto-reconnect.
    /// The transport itself is returned so it can be disposed after the watchdog has used the link.
    /// </summary>
    private WifiSession? DetachWifiSessionForStop()
    {
        var session = _wifiSession;
        if (session is null) return null;
        _wifiSession = null;
        try { session.Cts.Cancel(); } catch { }
        NotifyWifiState();
        return session;
    }

    private void ClearWifiSession(WifiSession session)
    {
        if (ReferenceEquals(_wifiSession, session)) _wifiSession = null;
        try { session.Cts.Cancel(); } catch { }
        try { session.Transport.Dispose(); } catch { }
        if (!_isDisposed) NotifyWifiState();
    }

    private void NotifyWifiState()
    {
        OnPropertyChanged(nameof(IsWifiWaiting));
        OnPropertyChanged(nameof(WifiConnectButtonText));
        OnPropertyChanged(nameof(WifiConnectButtonEnabled));
        OnPropertyChanged(nameof(WifiCancelButtonVisible));
        OnPropertyChanged(nameof(IsWifiReconnectOutputAtRisk));
        OnPropertyChanged(nameof(HasWifiDiagnostic));
        OnPropertyChanged(nameof(WifiDiagnosticText));
        OnPropertyChanged(nameof(WifiHintText));
        OnPropertyChanged(nameof(ConnectButtonEnabled));
        OnPropertyChanged(nameof(SimulatorButtonEnabled));
        OnPropertyChanged(nameof(IsSerialConfigEnabled));
        OnPropertyChanged(nameof(ConnectionBadgeText));
        OnPropertyChanged(nameof(ModeBadgeText));
        OnPropertyChanged(nameof(HeaderDisconnectButtonText));
    }
}
