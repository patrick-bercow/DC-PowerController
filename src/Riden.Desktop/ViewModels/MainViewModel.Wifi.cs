using Riden.Core.Protocol;

namespace Riden.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private const int WifiListenPort = 8080;
    private bool _wifiWaiting;
    private bool _isWifi;

    public bool IsWifi => _isWifi;
    public string WifiConnectButtonText => _wifiWaiting ? "等待 WiFi 模块…" : "连接 WiFi 模块";
    public string WifiHintText
    {
        get
        {
            var addresses = string.Join(" / ", WifiServerTransport.GetLocalIPv4Addresses());
            return $"WiFi：设备菜单 Communication Interface 选 WiFi，退出保存并重启；模块会主动连接本机 TCP {WifiListenPort}。本机 IPv4：{addresses}。需允许 Windows 防火墙入站，并与设备在同一 2.4GHz 局域网。";
        }
    }

    public async Task ConnectWifiAsync()
    {
        if (_isBusy || IsConnected) return;
        _wifiWaiting = true;
        OnPropertyChanged(nameof(WifiConnectButtonText));
        try
        {
            var transport = new WifiServerTransport(WifiListenPort, acceptTimeoutSeconds: 30);
            await ConnectCoreAsync(transport, "WiFi :8080", 115200, (byte)Math.Clamp(_address, 1, 255), false,
                simulator: null, wifi: true);
        }
        catch (WifiTransportException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
        finally
        {
            _wifiWaiting = false;
            OnPropertyChanged(nameof(WifiConnectButtonText));
        }
    }
}
