using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Threading;
using Riden.Core.Automation;
using Riden.Core.Models;
using Riden.Core.Protocol;
using Riden.Core.Simulation;
using Riden.Core.Storage;

namespace Riden.Desktop.ViewModels;

public sealed partial class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly AppSettings _settings;
    private RidenClient? _client;
    private RidenSimulator? _simulator;
    private DeviceInfo? _device;
    private DeviceStatus? _lastStatus;
    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private int _pollFailures;
    private int _readCounter;
    private readonly List<SampleRecord> _allSamples = [];
    private int _currentDecimals = 3;
    private int _currentRange = 1;
    private bool _syncingSetpointText;

    private string _selectedPort = "";
    private int _selectedBaud = 115200;
    private int _address = 1;
    private bool _isConnected;
    private bool _isSimulated;
    private bool _isBusy;
    private string _statusMessage = "就绪。连接实际设备，或点击“启动模拟器”体验完整控制流程。";
    private string _lastUpdatedText = "等待数据";
    private string _appliedSetpointText = "设备当前设定 —";

    private string _deviceName = "----";
    private string _deviceSerial = "--------";
    private string _deviceFirmware = "----";
    private string _deviceModelId = "----";
    private string _keyLockText = "未连接";
    private bool _isKeyLocked;

    private string _outputVoltageText = "00.000";
    private string _outputCurrentText = "0.000";
    private string _outputPowerText = "00.000";
    private string _inputVoltageText = "00.00";
    private string _systemTemperatureText = "-- °C";
    private string _protectionText = "未连接";
    private string _modeText = "—";
    private string _rangeLabel = "0–12 A";
    private bool _isNormal;
    private bool _isOverVoltage;
    private bool _isOverCurrent;
    private bool _isOverTemperature;
    private bool _isConstantVoltage;
    private bool _isConstantCurrent;
    private bool _isOutputOn;

    private string _batteryStateText = "未连接";
    private string _batteryVoltageText = "--";
    private string _batteryTemperatureText = "--";
    private string _batteryTemperatureFText = "--";
    private string _batteryAhText = "--";
    private string _batteryWhText = "--";
    private bool _isBatteryConnected;

    private double _voltageKnobMax = 61.0;
    private double _currentKnobMax = 12.1;
    private double _voltageKnobValue;
    private double _currentKnobValue;
    private string _voltageSetEditText = "00.000";
    private string _currentSetEditText = "0.000";
    private bool _isVoltageEditing;
    private bool _isCurrentEditing;
    private bool _isVoltageDirty;
    private bool _isCurrentDirty;
    private bool _applyingDeviceStatus;
    private double _brightnessValue = 2;
    private bool _showVoltageOnChart = true;
    private bool _showCurrentOnChart = true;

    private string _sampleSummaryText = "尚无采样";
    private int _programCycles = 1;
    private string _programStatusText = "编辑步骤后点击“开始运行”。程序结束时会自动关闭输出。";
    private double _programProgress;
    private bool _isProgramRunning;
    private bool _isProgramPaused;
    private CancellationTokenSource? _programCts;
    private Task? _programTask;
    private PauseGate _programGate = new();
    private int _programTotalSteps;

    public MainViewModel(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _settings = AppDataStore.LoadSettings();
        BaudRates = [9600, 19200, 38400, 57600, 115200];
        _selectedBaud = BaudRates.Contains(_settings.LastBaud) ? _settings.LastBaud : 115200;
        _address = Math.Clamp(_settings.LastAddress, 1, 255);
        _currentKnobMax = _settings.CurrentScaleMax > 0 ? _settings.CurrentScaleMax : 12.1;
        _voltageKnobMax = _settings.VoltageScaleMax > 0 ? _settings.VoltageScaleMax : 61.0;
        _showVoltageOnChart = _settings.ShowVoltage;
        _showCurrentOnChart = _settings.ShowCurrent;
        _brightnessValue = 2;
        RefreshPorts(_settings.LastPort);
        LoadDemoProgram();
        InitializeFeatureServices();
    }

    public ObservableCollection<string> AvailablePorts { get; } = [];
    public IReadOnlyList<int> BaudRates { get; }
    public ObservableCollection<WireLogItem> WireLogs { get; } = [];
    public ObservableCollection<SampleRow> SampleRows { get; } = [];
    public ObservableCollection<ProgramStepViewModel> ProgramSteps { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<DeviceStatus>? StatusSampled;

    public string SelectedPort
    {
        get => _selectedPort;
        set => SetField(ref _selectedPort, value);
    }

    public int SelectedBaud
    {
        get => _selectedBaud;
        set => SetField(ref _selectedBaud, value);
    }

    public string AddressText
    {
        get => _address.ToString("000", CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var address))
                _address = Math.Clamp(address, 1, 255);
            OnPropertyChanged();
        }
    }

    public int Address => _address;
    public bool IsConnected => _isConnected;
    public bool IsSimulated => _isSimulated;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsSerialConfigEnabled));
                OnPropertyChanged(nameof(CanControl));
                OnPropertyChanged(nameof(ConnectButtonEnabled));
                OnPropertyChanged(nameof(SimulatorButtonEnabled));
                OnPropertyChanged(nameof(WifiConnectButtonEnabled));
            }
        }
    }
    public bool IsSerialConfigEnabled => !_isConnected && !_isBusy && _wifiSession is null;
    public bool ConnectButtonEnabled => !_isBusy && _wifiSession is null;
    public bool SimulatorButtonEnabled => !_isConnected && !_isBusy && _wifiSession is null;
    public string ConnectButtonText => _isConnected ? "断开连接" : "连接设备";
    public string HeaderDisconnectButtonText => _isConnected ? "断开连接" : "取消等待";
    public string ConnectionBadgeText => _isConnected
        ? (_isSimulated ? "模拟设备在线" : _isWifi ? "WiFi 设备在线" : "设备在线")
        : _wifiSession is { } wifi
            ? (wifi.Reconnecting ? "WiFi 重连中" : "等待 WiFi 模块")
            : "未连接";
    public string ModeBadgeText => _isSimulated
        ? "SIM · RD6012P"
        : _isWifi
            ? "WiFi · RD6012P"
            : _wifiSession is not null ? "WiFi · 等待设备" : (_device?.Product.Name ?? "RD 系列");
    public bool CanControl => _isConnected && !_isProgramRunning && !_isBusy;

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetField(ref _statusMessage, value);
    }

    public string DeviceName { get => _deviceName; private set => SetField(ref _deviceName, value); }
    public string DeviceSerial { get => _deviceSerial; private set => SetField(ref _deviceSerial, value); }
    public string DeviceFirmware { get => _deviceFirmware; private set => SetField(ref _deviceFirmware, value); }
    public string DeviceModelId { get => _deviceModelId; private set => SetField(ref _deviceModelId, value); }
    public string LastUpdatedText { get => _lastUpdatedText; private set => SetField(ref _lastUpdatedText, value); }
    public string AppliedSetpointText { get => _appliedSetpointText; private set => SetField(ref _appliedSetpointText, value); }
    public ProductSpec? CurrentProduct => _device?.Product;
    public string KeyLockText { get => _keyLockText; private set => SetField(ref _keyLockText, value); }
    public bool IsKeyLocked { get => _isKeyLocked; private set => SetField(ref _isKeyLocked, value); }

    public string OutputVoltageText { get => _outputVoltageText; private set => SetField(ref _outputVoltageText, value); }
    public string OutputCurrentText { get => _outputCurrentText; private set => SetField(ref _outputCurrentText, value); }
    public string OutputPowerText { get => _outputPowerText; private set => SetField(ref _outputPowerText, value); }
    public string InputVoltageText { get => _inputVoltageText; private set => SetField(ref _inputVoltageText, value); }
    public string SystemTemperatureText { get => _systemTemperatureText; private set => SetField(ref _systemTemperatureText, value); }
    public string ProtectionText { get => _protectionText; private set => SetField(ref _protectionText, value); }
    public string ModeText { get => _modeText; private set => SetField(ref _modeText, value); }
    public string RangeLabel { get => _rangeLabel; private set => SetField(ref _rangeLabel, value); }
    public bool IsNormal { get => _isNormal; private set => SetField(ref _isNormal, value); }
    public bool IsOverVoltage { get => _isOverVoltage; private set => SetField(ref _isOverVoltage, value); }
    public bool IsOverCurrent { get => _isOverCurrent; private set => SetField(ref _isOverCurrent, value); }
    public bool IsOverTemperature { get => _isOverTemperature; private set => SetField(ref _isOverTemperature, value); }
    public bool IsConstantVoltage { get => _isConstantVoltage; private set => SetField(ref _isConstantVoltage, value); }
    public bool IsConstantCurrent { get => _isConstantCurrent; private set => SetField(ref _isConstantCurrent, value); }

    public bool IsOutputOn
    {
        get => _isOutputOn;
        private set
        {
            if (SetField(ref _isOutputOn, value))
                OnPropertyChanged(nameof(OutputButtonText));
        }
    }

    public string OutputButtonText => IsOutputOn ? "关闭输出" : "开启输出";

    public string BatteryStateText { get => _batteryStateText; private set => SetField(ref _batteryStateText, value); }
    public string BatteryVoltageText { get => _batteryVoltageText; private set => SetField(ref _batteryVoltageText, value); }
    public string BatteryTemperatureText { get => _batteryTemperatureText; private set => SetField(ref _batteryTemperatureText, value); }
    public string BatteryTemperatureFText { get => _batteryTemperatureFText; private set => SetField(ref _batteryTemperatureFText, value); }
    public string BatteryAhText { get => _batteryAhText; private set => SetField(ref _batteryAhText, value); }
    public string BatteryWhText { get => _batteryWhText; private set => SetField(ref _batteryWhText, value); }
    public bool IsBatteryConnected { get => _isBatteryConnected; private set => SetField(ref _isBatteryConnected, value); }

    public double VoltageKnobMax { get => _voltageKnobMax; private set => SetField(ref _voltageKnobMax, value); }
    public double CurrentKnobMax { get => _currentKnobMax; private set => SetField(ref _currentKnobMax, value); }

    public double VoltageKnobValue
    {
        get => _voltageKnobValue;
        set
        {
            var rounded = Math.Round(Math.Clamp(value, 0, VoltageKnobMax), 3);
            if (SetField(ref _voltageKnobValue, rounded) && !_syncingSetpointText)
            {
                if (!_applyingDeviceStatus) IsVoltageDirty = true;
                _syncingSetpointText = true;
                VoltageSetEditText = FormatVoltage(rounded);
                _syncingSetpointText = false;
            }
        }
    }

    public double CurrentKnobValue
    {
        get => _currentKnobValue;
        set
        {
            var decimals = CurrentDecimals;
            var rounded = Math.Round(Math.Clamp(value, 0, CurrentKnobMax), decimals);
            if (SetField(ref _currentKnobValue, rounded) && !_syncingSetpointText)
            {
                if (!_applyingDeviceStatus) IsCurrentDirty = true;
                _syncingSetpointText = true;
                CurrentSetEditText = FormatCurrent(rounded);
                _syncingSetpointText = false;
            }
        }
    }

    public string VoltageSetEditText
    {
        get => _voltageSetEditText;
        set
        {
            if (!SetField(ref _voltageSetEditText, value) || _syncingSetpointText) return;
            IsVoltageEditing = true;
            IsVoltageDirty = true;
            if (TryParseNumber(value, out var parsed))
            {
                _syncingSetpointText = true;
                VoltageKnobValue = parsed;
                _syncingSetpointText = false;
            }
        }
    }

    public string CurrentSetEditText
    {
        get => _currentSetEditText;
        set
        {
            if (!SetField(ref _currentSetEditText, value) || _syncingSetpointText) return;
            IsCurrentEditing = true;
            IsCurrentDirty = true;
            if (TryParseNumber(value, out var parsed))
            {
                _syncingSetpointText = true;
                CurrentKnobValue = parsed;
                _syncingSetpointText = false;
            }
        }
    }

    public bool IsVoltageEditing { get => _isVoltageEditing; set => _isVoltageEditing = value; }
    public bool IsCurrentEditing { get => _isCurrentEditing; set => _isCurrentEditing = value; }
    public bool IsVoltageDirty { get => _isVoltageDirty; private set => _isVoltageDirty = value; }
    public bool IsCurrentDirty { get => _isCurrentDirty; private set => _isCurrentDirty = value; }

    public double BrightnessValue
    {
        get => _brightnessValue;
        set
        {
            if (SetField(ref _brightnessValue, Math.Clamp(value, 0, 5)))
                OnPropertyChanged(nameof(BrightnessLabel));
        }
    }

    public string BrightnessLabel => ((int)Math.Round(BrightnessValue)).ToString(CultureInfo.InvariantCulture);

    public bool ShowVoltageOnChart
    {
        get => _showVoltageOnChart;
        set
        {
            if (SetField(ref _showVoltageOnChart, value)) SaveSettings();
        }
    }

    public bool ShowCurrentOnChart
    {
        get => _showCurrentOnChart;
        set
        {
            if (SetField(ref _showCurrentOnChart, value)) SaveSettings();
        }
    }

    public string SampleSummaryText { get => _sampleSummaryText; private set => SetField(ref _sampleSummaryText, value); }

    public int ProgramCycles
    {
        get => _programCycles;
        set
        {
            if (SetField(ref _programCycles, Math.Clamp(value, 1, 9999)))
                OnPropertyChanged(nameof(ProgramCyclesText));
        }
    }

    public string ProgramCyclesText
    {
        get => ProgramCycles.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cycles))
                ProgramCycles = cycles;
            OnPropertyChanged();
        }
    }

    public string ProgramStatusText { get => _programStatusText; private set => SetField(ref _programStatusText, value); }
    public double ProgramProgress { get => _programProgress; private set => SetField(ref _programProgress, value); }
    public bool IsProgramRunning { get => _isProgramRunning; private set => SetField(ref _isProgramRunning, value); }
    public bool IsProgramPaused { get => _isProgramPaused; private set => SetField(ref _isProgramPaused, value); }
    public bool StartProgramEnabled => _isConnected && !_isProgramRunning && ProgramSteps.Count > 0;
    public bool PauseProgramEnabled => _isProgramRunning && !_isProgramPaused;
    public bool ResumeProgramEnabled => _isProgramRunning && _isProgramPaused;
    public bool StopProgramEnabled => _isProgramRunning;
    public bool ProgramEditingEnabled => !_isProgramRunning;
    public bool HasSamples => _allSamples.Count > 0;
    public bool HasWireLogs => WireLogs.Count > 0;
    public int CurrentDecimals => _device?.Product.CurrentDecimalsFor(_currentRange) ?? 3;
    public double CurrentSmallChange => 1.0 / Math.Pow(10, CurrentDecimals);

    public void RefreshPorts(string? preferred = null)
    {
        var keep = preferred ?? SelectedPort ?? "";
        var ports = SerialPortCatalog.GetPortNames();
        var existing = AvailablePorts.Where(p => p != "未发现串口").ToArray();
        var hasPlaceholder = AvailablePorts.Count == 1 && AvailablePorts[0] == "未发现串口";
        if (!existing.SequenceEqual(ports, StringComparer.OrdinalIgnoreCase) || (ports.Length == 0) != hasPlaceholder)
        {
            AvailablePorts.Clear();
            foreach (var port in ports) AvailablePorts.Add(port);
            if (ports.Length == 0) AvailablePorts.Add("未发现串口");
        }
        var selection = ports.Length == 0
            ? "未发现串口"
            : ports.FirstOrDefault(p => string.Equals(p, keep, StringComparison.OrdinalIgnoreCase)) ?? ports[0];
        if (!string.Equals(SelectedPort, selection, StringComparison.Ordinal))
            SelectedPort = selection;
    }

    public async Task ConnectRealAsync()
    {
        if (_isBusy) return;
        if (IsConnected) return;
        // Pick up USB devices that appeared after the window was opened (or after a previous empty scan).
        RefreshPorts();
        if (string.IsNullOrWhiteSpace(SelectedPort) || SelectedPort == "未发现串口")
            throw new InvalidOperationException("没有发现可用串口。请确认 USB 线已插好、CH340 驱动已安装，然后点击“刷新”。如果原厂工具正在连接设备，请先在原厂工具中点击 Disconnect 或关闭它。");
        var port = SelectedPort;
        var transport = new SerialPortTransport();
        try
        {
            await ConnectCoreAsync(transport, port, SelectedBaud, (byte)Math.Clamp(_address, 1, 255), false);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException($"无法打开 {port}：端口正被其他程序占用。请先在原厂工具中点击 Disconnect 或关闭它，等待 2 秒后回到这里再点“连接设备”。", ex);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException($"无法打开 {port}：{ex.Message} 若 USB 刚被拔出，请重新连接设备并点击“刷新”。", ex);
        }
    }

    public async Task ConnectSimulatorAsync()
    {
        if (_isBusy || IsConnected) return;
        var simulator = new RidenSimulator();
        await ConnectCoreAsync(new SimulatedTransport(simulator), "SIM-RD6012P", 115200, 1, true, simulator);
    }

    private async Task<DeviceInfo> ConnectCoreAsync(
        ISerialTransport transport, string portName, int baud, byte address, bool simulated,
        RidenSimulator? simulator = null, bool wifi = false)
    {
        IsBusy = true;
        StatusMessage = simulated
            ? "正在启动内置 RD6012P 模拟器…"
            : wifi
                ? _wifiSession?.Reconnecting == true
                    ? "WiFi 连接中断，正在自动重新监听 TCP 8080，等待模块重新连入（无需再次点击）…"
                    : $"正在监听 TCP 8080，等待 WiFi 模块连接（持续等待，可用“取消等待”停止）· 地址 {address:000}…"
                : $"正在连接 {portName} · {baud} bps · 地址 {address:000}…";
        var client = new RidenClient(transport, ownsTransport: !wifi);
        client.WireLogged += OnWireLogged;
        try
        {
            var info = await Task.Run(() => client.Connect(portName, baud, address, simulated));
            _client = client;
            _simulator = simulator;
            _device = info;
            _currentRange = info.Product.HasSelectableCurrentRange ? 1 : 1;
            _currentKnobMax = info.Product.MaxCurrentFor(_currentRange);
            VoltageKnobMax = info.Product.MaxVoltage;
            CurrentKnobMax = _currentKnobMax;
            _readCounter = 0;
            _pollFailures = 0;
            _allSamples.Clear();
            SampleRows.Clear();
            SampleSummaryText = "尚无采样";
            DeviceName = info.Product.Name;
            DeviceSerial = info.SerialNumber;
            DeviceFirmware = info.FirmwareText;
            DeviceModelId = info.ProductId.ToString(CultureInfo.InvariantCulture);
            BrightnessValue = info.Brightness;
            _isSimulated = simulated;
            _isWifi = wifi;
            _isConnected = true;
            _device = info;
            VoltageSetEditText = FormatVoltage(0);
            CurrentSetEditText = FormatCurrent(0);
            VoltageKnobValue = 0;
            CurrentKnobValue = 0;
            IsVoltageEditing = false;
            IsCurrentEditing = false;
            IsVoltageDirty = false;
            IsCurrentDirty = false;
            SetIdleStatusText();
            SaveSettings();
            var wifiRemote = (transport as WifiServerTransport)?.RemoteAddress;
            AddInfoLog(simulated
                ? $"模拟器已启动：{info.Product.Name}，序列号 {info.SerialNumber}，固件 {info.FirmwareText}。"
                : wifi
                    ? $"WiFi 模块已连接：{info.Product.Name}，序列号 {info.SerialNumber}，固件 {info.FirmwareText}，模块地址 {wifiRemote}。"
                    : $"已连接：{info.Product.Name}，序列号 {info.SerialNumber}，固件 {info.FirmwareText}。");
            OnPropertyChanged(nameof(ModeBadgeText));
            StartActiveSession(info);
            StartPolling(client);
            StatusMessage = simulated
                ? $"模拟器在线 · {info.Product.Name} · 每秒采样"
                : wifi
                    ? $"WiFi 设备在线 · {info.Product.Name} · 模块 {wifiRemote} · 地址 {address:000} · 每秒采样"
                    : $"设备在线 · {portName} · {baud} bps · 地址 {address:000}";
            return info;
        }
        catch
        {
            client.WireLogged -= OnWireLogged;
            client.Dispose();
            _client = null;
            _device = null;
            _simulator = null;
            _isConnected = false;
            _isSimulated = false;
            _isWifi = false;
            SetIdleStatusText();
            throw;
        }
        finally
        {
            IsBusy = false;
            NotifyConnectionState();
        }
    }

    public async Task DisconnectAsync()
    {
        if ((!IsConnected && _client is null) || (!IsConnected && IsWifiWaiting))
        {
            if (IsWifiWaiting) await CancelWifiWaitAsync();
            return;
        }
        // Detach first: a polling failure racing with this user-initiated disconnect must not be
        // mistaken for a link loss and start an automatic reconnect. The transport is disposed only
        // after the watchdog has had a chance to send "output off" over the still-open link.
        var wifiSession = DetachWifiSessionForStop();
        if (wifiSession?.WaitTask is { IsCompleted: false } reconnectTask)
        {
            // A reconnect may have just succeeded and still be applying post-reconnect watchdog
            // output handling. Let it finish before tearing down the client it is using.
            try { await reconnectTask; } catch { }
        }
        if (IsProgramRunning) await StopProgramAsync();
        var watchdogOk = await TryWatchdogOffBeforeDisconnectAsync();
        FinalizeActiveSession("用户断开连接");
        var client = _client;
        _client = null;
        var cts = _pollCts;
        var task = _pollTask;
        _pollCts = null;
        _pollTask = null;
        try { cts?.Cancel(); } catch { }
        if (task is not null)
        {
            try { await task; } catch { }
        }
        cts?.Dispose();
        if (client is not null)
        {
            client.WireLogged -= OnWireLogged;
            try { client.Disconnect(); } catch { }
            try { client.Dispose(); } catch { }
        }
        _device = null;
        _simulator = null;
        _isConnected = false;
        _isSimulated = false;
        _isWifi = false;
        try { wifiSession?.Transport.Dispose(); } catch { }
        _lastStatus = null;
        ResetDeviceDisplay();
        AddInfoLog("已断开连接。");
        StatusMessage = watchdogOk
            ? "已断开。可重新连接设备或启动模拟器。"
            : "连接已断开，但无法确认设备输出已关闭，请立即手动检查电源输出！";
        NotifyConnectionState();
        SaveSettings();
    }

    private void StartPolling(RidenClient client)
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = new CancellationTokenSource();
        var token = _pollCts.Token;
        _pollTask = Task.Run(() => PollLoopAsync(client, token));
    }

    private async Task PollLoopAsync(RidenClient client, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var status = await Task.Run(() => client.ReadStatus(), cancellationToken).ConfigureAwait(false);
                _pollFailures = 0;
                await _dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(_client, client)) return;
                    ApplyStatus(status);
                });
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _pollFailures++;
                await _dispatcher.InvokeAsync(() => AddInfoLog($"轮询失败（{_pollFailures}/3）：{ex.Message}"));
                if (_pollFailures >= 3)
                {
                    await _dispatcher.InvokeAsync(() => HandlePollingFailure(client, ex.Message));
                    break;
                }
            }
            try { await Task.Delay(1000, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void HandlePollingFailure(RidenClient client, string message)
    {
        if (!ReferenceEquals(_client, client)) return;
        var wasWifi = _isWifi;
        var wifiSession = wasWifi ? _wifiSession : null;
        var outputWasOnAtLoss = IsOutputOn;
        HandlePollingFailureFeatures(client);
        _client = null;
        try { _pollCts?.Cancel(); } catch { }
        _pollCts = null;
        _pollTask = null;
        _device = null;
        _simulator = null;
        _isConnected = false;
        _isSimulated = false;
        _isWifi = false;
        _lastStatus = null;
        ResetDeviceDisplay();
        StatusMessage = $"连接丢失：{message}";
        AddInfoLog($"连续 3 次轮询失败，已自动断开：{message}");
        NotifyConnectionState();
        if (wasWifi)
        {
            // Close the dead socket before re-arming the shared WiFi listener. RidenClient.Close
            // closes the transport's *current* socket, so letting this cleanup run concurrently
            // with a successful reconnect could accidentally close the new module connection.
            client.WireLogged -= OnWireLogged;
            try { client.Disconnect(); } catch { }
            try { client.Dispose(); } catch { }
        }
        if (wifiSession is not null && ReferenceEquals(_wifiSession, wifiSession))
            BeginWifiAutoReconnect(wifiSession, outputWasOnAtLoss);
        if (!wasWifi)
        {
            _ = Task.Run(() =>
            {
                client.WireLogged -= OnWireLogged;
                try { client.Disconnect(); } catch { }
                try { client.Dispose(); } catch { }
            });
        }
    }

    private void ApplyStatus(DeviceStatus status)
    {
        var wasOutputOn = _previousOutputOn;
        var previousProtection = _previousProtection;
        _lastStatus = status;
        var product = status.Device.Product;
        _currentRange = status.CurrentRange;
        _currentDecimals = status.CurrentDecimals;

        var voltageFormat = "F" + product.VoltageDecimals;
        var currentFormat = "F" + status.CurrentDecimals;
        var powerFormat = "F" + product.PowerDecimals;
        OutputVoltageText = status.OutputVoltage.ToString(voltageFormat, CultureInfo.InvariantCulture);
        OutputCurrentText = status.OutputCurrent.ToString(currentFormat, CultureInfo.InvariantCulture);
        OutputPowerText = status.OutputPower.ToString(powerFormat, CultureInfo.InvariantCulture);
        InputVoltageText = status.InputVoltage.ToString("F2", CultureInfo.InvariantCulture);
        LastUpdatedText = $"更新于 {status.Timestamp.LocalDateTime:HH:mm:ss}";
        AppliedSetpointText = $"设备当前设定  {status.SetVoltage.ToString(voltageFormat, CultureInfo.InvariantCulture)} V · {status.SetCurrent.ToString(currentFormat, CultureInfo.InvariantCulture)} A";
        SystemTemperatureText = $"{status.SystemTemperatureC:0} °C";
        IsNormal = status.Protection == ProtectionState.Normal;
        IsOverVoltage = status.Protection == ProtectionState.OverVoltage;
        IsOverCurrent = status.Protection == ProtectionState.OverCurrent;
        IsOverTemperature = status.Protection == ProtectionState.OverTemperature;
        ProtectionText = status.Protection switch
        {
            ProtectionState.Normal => "正常",
            ProtectionState.OverVoltage => "过压 OVP",
            ProtectionState.OverCurrent => "过流 OCP",
            _ => "过温 OTP",
        };
        IsConstantVoltage = status.Regulation == RegulationMode.ConstantVoltage;
        IsConstantCurrent = status.Regulation == RegulationMode.ConstantCurrent;
        ModeText = status.Regulation == RegulationMode.ConstantCurrent ? "CC · 恒流" : status.Regulation == RegulationMode.ConstantVoltage ? "CV · 恒压" : "—";
        IsOutputOn = status.OutputEnabled;
        IsKeyLocked = status.KeyLocked;
        KeyLockText = status.KeyLocked ? "键盘已锁定" : "键盘已解锁";
        RangeLabel = product.HasSelectableCurrentRange
            ? (status.CurrentRange == 0 ? "0–6 A" : "0–12 A")
            : $"0–{product.MaxCurrent:0.#} A";
        CurrentKnobMax = product.MaxCurrentFor(status.CurrentRange);
        VoltageKnobMax = product.MaxVoltage;
        OnPropertyChanged(nameof(CurrentDecimals));
        OnPropertyChanged(nameof(CurrentSmallChange));

        _applyingDeviceStatus = true;
        try
        {
            if (!IsVoltageEditing && !IsVoltageDirty) VoltageKnobValue = status.SetVoltage;
            if (!IsCurrentEditing && !IsCurrentDirty) CurrentKnobValue = status.SetCurrent;
        }
        finally
        {
            _applyingDeviceStatus = false;
        }
        // Range changes can alter the number of decimals without changing the numeric value,
        // so refresh the formatted edit text explicitly as well.
        if (!IsVoltageEditing)
        {
            _syncingSetpointText = true;
            VoltageSetEditText = FormatVoltage(VoltageKnobValue);
            _syncingSetpointText = false;
        }
        if (!IsCurrentEditing)
        {
            _syncingSetpointText = true;
            CurrentSetEditText = FormatCurrent(CurrentKnobValue);
            _syncingSetpointText = false;
        }

        IsBatteryConnected = status.BatteryConnected;
        BatteryStateText = status.BatteryConnected ? "已接入" : "未连接";
        BatteryVoltageText = status.BatteryConnected ? $"{status.BatteryVoltage:0.00} V" : "--";
        BatteryTemperatureText = status.BatteryTemperatureC.HasValue ? $"{status.BatteryTemperatureC.Value} °C" : "--";
        BatteryTemperatureFText = $"{status.BatteryTemperatureF} °F";
        BatteryAhText = $"{status.BatteryAh:0.000} Ah";
        BatteryWhText = $"{status.BatteryWh:0.000} Wh";

        _readCounter++;
        var record = new SampleRecord(
            _readCounter,
            status.Timestamp,
            status.OutputVoltage,
            status.OutputCurrent,
            status.OutputPower,
            status.InputVoltage,
            status.SetVoltage,
            status.SetCurrent,
            status.SystemTemperatureC,
            status.Regulation,
            status.Protection,
            status.OutputEnabled,
            status.BatteryAh,
            status.BatteryWh,
            status.BatteryVoltage,
            status.BatteryTemperatureC,
            status.BatteryConnected);
        _allSamples.Add(record);
        if (_allSamples.Count > 50000) _allSamples.RemoveRange(0, _allSamples.Count - 50000);
        var row = SampleRow.From(record);
        SampleRows.Insert(0, row);
        while (SampleRows.Count > 1200) SampleRows.RemoveAt(SampleRows.Count - 1);
        SampleSummaryText = $"已采集 {_allSamples.Count} 条 · 最新 #{record.ReadNumber} · {record.Timestamp.LocalDateTime:HH:mm:ss}";
        OnPropertyChanged(nameof(HasSamples));
        ApplyStatusFeatureHooks(status, record, row, wasOutputOn, previousProtection);
        StatusSampled?.Invoke(status);
    }

    public async Task RefreshStatusOnceAsync()
    {
        var client = RequireClient();
        var status = await Task.Run(() => client.ReadStatus());
        ApplyStatus(status);
    }

    public async Task ApplyVoltageAsync()
    {
        var client = RequireClient();
        var value = Math.Clamp(VoltageKnobValue, 0, _device!.Product.MaxVoltage);
        await Task.Run(() => client.SetVoltage(value));
        IsVoltageDirty = false;
        IsVoltageEditing = false;
        CommitVoltageEdit();
        AddInfoLog($"设置电压：{FormatVoltage(value)} V");
        StatusMessage = $"已写入电压设定 {FormatVoltage(value)} V";
    }

    /// <summary>Apply voltage and current in one FC16 transaction, matching the modern dashboard's single action.</summary>
    public async Task ApplySetpointsAsync()
    {
        var client = RequireClient();
        var voltage = Math.Clamp(VoltageKnobValue, 0, _device!.Product.MaxVoltage);
        var current = Math.Clamp(CurrentKnobValue, 0, CurrentKnobMax);
        await Task.Run(() => client.SetVoltageCurrent(voltage, current));
        IsVoltageDirty = false;
        IsCurrentDirty = false;
        IsVoltageEditing = false;
        IsCurrentEditing = false;
        CommitVoltageEdit();
        CommitCurrentEdit();
        AddInfoLog($"应用设定：{FormatVoltage(voltage)} V / {FormatCurrent(current)} A");
        StatusMessage = $"已应用设定 {FormatVoltage(voltage)} V / {FormatCurrent(current)} A";
        await RefreshStatusOnceAsync();
    }

    public async Task ApplyCurrentAsync()
    {
        var client = RequireClient();
        var value = Math.Clamp(CurrentKnobValue, 0, CurrentKnobMax);
        await Task.Run(() => client.SetCurrent(value));
        IsCurrentDirty = false;
        IsCurrentEditing = false;
        CommitCurrentEdit();
        AddInfoLog($"设置电流：{FormatCurrent(value)} A");
        StatusMessage = $"已写入电流设定 {FormatCurrent(value)} A";
    }

    public async Task ToggleOutputAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var client = RequireClient();
            // Read fresh settings before making a safety decision; the displayed values may be up to one second old.
            var current = await Task.Run(() => client.ReadStatus());
            ApplyStatus(current);
            if (!current.OutputEnabled)
            {
                var violations = Riden.Core.Safety.SafetyGuard.Evaluate(Safety, current.SetVoltage, current.SetCurrent, current.InputVoltage);
                if (violations.Count > 0)
                    throw new InvalidOperationException(BuildSafetyBlockMessage(violations));

                if (Safety.SoftStartEnabled && current.SetVoltage > 0)
                {
                    var targetVoltage = current.SetVoltage;
                    var targetCurrent = current.SetCurrent;
                    var duration = Math.Clamp(Safety.SoftStartDurationMs, 100, 3000);
                    var steps = Math.Clamp(duration / 50, 4, 40);
                    try
                    {
                        await Task.Run(() => client.SetVoltageCurrent(0, targetCurrent));
                        await Task.Run(() => client.SetOutputEnabled(true));
                        for (var i = 1; i <= steps; i++)
                        {
                            await Task.Delay(Math.Max(1, duration / steps));
                            var intermediate = targetVoltage * i / steps;
                            await Task.Run(() => client.SetVoltageCurrent(intermediate, targetCurrent));
                        }
                        await Task.Run(() => client.SetVoltageCurrent(targetVoltage, targetCurrent));
                    }
                    catch
                    {
                        try { await Task.Run(() => client.SetOutputEnabled(false)); } catch { }
                        throw;
                    }
                    AddInfoLog($"软启动：从 0 V 用 {duration} ms 升至 {FormatVoltage(targetVoltage)} V。");
                }
                else
                {
                    await Task.Run(() => client.SetOutputEnabled(true));
                }
                IsVoltageDirty = IsCurrentDirty = false;
                IsVoltageEditing = IsCurrentEditing = false;
                CommitVoltageEdit();
                CommitCurrentEdit();
                await RefreshStatusOnceAsync();
                StatusMessage = "输出已开启。";
            }
            else
            {
                await Task.Run(() => client.SetOutputEnabled(false));
                await RefreshStatusOnceAsync();
                StatusMessage = "输出已关闭。";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ToggleCurrentRangeAsync()
    {
        var client = RequireClient();
        if (_device is null || !_device.Product.HasSelectableCurrentRange) return;
        var next = _currentRange == 0 ? 1 : 0;
        await Task.Run(() => client.SetCurrentRange(next));
        AddInfoLog(next == 0 ? "电流量程切换为 0–6 A（4 位小数）。" : "电流量程切换为 0–12 A（3 位小数）。");
        await RefreshStatusOnceAsync();
        StatusMessage = next == 0 ? "已切换到 0–6 A 高分辨率量程。" : "已切换到 0–12 A 量程。";
    }

    public async Task SyncClockAsync()
    {
        var client = RequireClient();
        var now = DateTime.Now;
        await Task.Run(() => client.SynchronizeClock(now));
        AddInfoLog($"已同步设备时间：{now:yyyy-MM-dd HH:mm:ss}");
        StatusMessage = "设备时间已同步为当前本机时间。";
    }

    public async Task ApplyBrightnessAsync()
    {
        var client = RequireClient();
        var value = (int)Math.Round(Math.Clamp(BrightnessValue, 0, 5));
        await Task.Run(() => client.SetBrightness(value));
        BrightnessValue = value;
        AddInfoLog($"背光亮度设置为 {value}。");
        StatusMessage = $"背光亮度已设置为 {value}。";
    }

    public async Task<Preset> ReadPresetAsync(int index)
    {
        var client = RequireClient();
        return await Task.Run(() => client.ReadPreset(index));
    }

    public async Task ApplyPresetAsync(Preset preset, bool saveToDevice, bool applyToOutput)
    {
        var client = RequireClient();
        await Task.Run(() =>
        {
            if (saveToDevice) client.WritePreset(preset);
            if (applyToOutput) client.ApplyPreset(preset);
        });
        AddInfoLog($"快捷预设 Data{preset.Index + 1}：" +
                   (saveToDevice ? "已保存" : "") + (saveToDevice && applyToOutput ? " + " : "") +
                   (applyToOutput ? "已应用到当前输出" : ""));
        if (applyToOutput) IsVoltageEditing = IsCurrentEditing = false;
        if (applyToOutput)
        {
            IsVoltageDirty = false;
            IsCurrentDirty = false;
        }
        await RefreshStatusOnceAsync();
        StatusMessage = applyToOutput ? "快捷预设已应用。" : "快捷预设已写入设备。";
    }

    public void ClearSamples()
    {
        _allSamples.Clear();
        SampleRows.Clear();
        _readCounter = 0;
        SampleSummaryText = "尚无采样";
        OnPropertyChanged(nameof(HasSamples));
        AddInfoLog("已清空采样记录。");
    }

    public void ExportSamples(string path)
    {
        if (_allSamples.Count == 0) throw new InvalidOperationException("目前没有可导出的采样。");
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        CsvExporter.WriteSamples(writer, _allSamples);
        AddInfoLog($"已导出 {_allSamples.Count} 条采样：{path}");
        StatusMessage = $"已导出 {_allSamples.Count} 条采样。";
    }

    public void ExportProgram(string path)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        CsvExporter.WriteProgram(writer, ProgramSteps.Select(v => v.ToModel()));
        AddInfoLog($"已导出输出程序：{path}");
        StatusMessage = "输出程序已导出。";
    }

    public void ImportProgram(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, true);
        var steps = CsvExporter.ReadProgram(reader);
        if (steps.Count == 0) throw new InvalidOperationException("CSV 中没有有效的程序步骤。");
        SetProgramSteps(steps);
        AddInfoLog($"已导入 {steps.Count} 个程序步骤：{path}");
        StatusMessage = $"已导入 {steps.Count} 个步骤。";
    }

    public void LoadDemoProgram()
    {
        SetProgramSteps(
        [
            new ProgramStep(1, 5.0, 0.5, 1500),
            new ProgramStep(2, 9.0, 0.8, 1500),
            new ProgramStep(3, 12.0, 1.0, 2000),
            new ProgramStep(4, 5.0, 0.2, 1000),
            new ProgramStep(5, 15.0, 1.5, 2000),
            new ProgramStep(6, 24.0, 2.0, 3000),
        ]);
        ProgramStatusText = "已载入示例程序。连接设备或模拟器后点击“开始运行”。";
    }

    public void AddProgramStep()
    {
        var next = ProgramSteps.Count + 1;
        ProgramSteps.Add(new ProgramStepViewModel(next, 5.0, 0.5, 1000));
        ProgramStatusText = $"已添加步骤 {next:000}。";
        OnPropertyChanged(nameof(StartProgramEnabled));
    }

    public void RemoveProgramStep(int index)
    {
        if (index < 0 || index >= ProgramSteps.Count || ProgramSteps.Count <= 1) return;
        ProgramSteps.RemoveAt(index);
        RenumberSteps();
        OnPropertyChanged(nameof(StartProgramEnabled));
    }

    private void SetProgramSteps(IReadOnlyList<ProgramStep> steps)
    {
        ProgramSteps.Clear();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            ProgramSteps.Add(new ProgramStepViewModel(i + 1, step.Voltage, step.Current, step.DelayMilliseconds));
        }
        OnPropertyChanged(nameof(StartProgramEnabled));
    }

    private void RenumberSteps()
    {
        for (var i = 0; i < ProgramSteps.Count; i++) ProgramSteps[i].Number = i + 1;
    }

    public async Task StartProgramAsync()
    {
        var client = RequireClient();
        if (IsProgramRunning) return;
        var steps = ProgramSteps.Select(v => v.ToModel()).ToArray();
        if (steps.Length == 0) throw new InvalidOperationException("请至少添加一个输出步骤。");
        if (steps.Any(s => s.Voltage < 0 || s.Voltage > 61 || s.Current < 0 || s.Current > 30.1 || s.DelayMilliseconds < 0))
            throw new InvalidOperationException("步骤参数超出范围。电压应在 0–61 V，电流应在 0–30.1 A，延时不能为负。");
        var freshStatus = await Task.Run(() => client.ReadStatus());
        ApplyStatus(freshStatus);
        var violations = new List<string>();
        for (var i = 0; i < steps.Length; i++)
        {
            foreach (var violation in Riden.Core.Safety.SafetyGuard.Evaluate(Safety, steps[i].Voltage, steps[i].Current, freshStatus.InputVoltage))
            {
                var line = $"步骤 {i + 1}：{violation.Message}";
                if (!violations.Contains(line)) violations.Add(line);
            }
        }
        if (violations.Count > 0)
            throw new InvalidOperationException("安全护栏拦截了输出程序：\n" + string.Join("\n", violations.Take(10).Select(v => "• " + v)));
        var plannedSeconds = ProgramCycles * steps.Sum(s => s.DelayMilliseconds) / 1000.0;
        if (Safety.MaxContinuousOnMinutes > 0 && plannedSeconds > Safety.MaxContinuousOnMinutes * 60)
            throw new InvalidOperationException(
                $"程序预计运行 {plannedSeconds:0} 秒，超过安全护栏的最大连续输出时长 {Safety.MaxContinuousOnMinutes:0.##} 分钟。请增加循环间的人工确认、缩短程序或调整安全设置。");
        _programGate = new PauseGate();
        _programCts = new CancellationTokenSource();
        _programTotalSteps = steps.Length;
        foreach (var step in ProgramSteps) step.SetState(ProgramStepState.Pending);
        IsProgramRunning = true;
        IsProgramPaused = false;
        IsVoltageDirty = false;
        IsCurrentDirty = false;
        ProgramProgress = 0;
        ProgramStatusText = $"准备启动：{steps.Length} 个步骤 × {ProgramCycles} 轮…";
        NotifyProgramState();
        var cts = _programCts;
        var token = cts.Token;
        _programTask = RunProgramCoreAsync(client, steps, ProgramCycles, _programGate, token);
        await Task.CompletedTask;
    }

    private async Task RunProgramCoreAsync(
        RidenClient client, ProgramStep[] steps, int cycles, PauseGate gate, CancellationToken token)
    {
        try
        {
            var runner = new ProgramRunner(client);
            AddInfoLog($"输出程序开始运行：{steps.Length} 个步骤 × {cycles} 轮。");
            await runner.RunAsync(steps, cycles, gate, HandleProgramProgressAsync, token);
            ProgramProgress = 100;
            ProgramStatusText = "程序完成，输出已关闭。";
            AddInfoLog("输出程序运行完成。");
        }
        catch (OperationCanceledException)
        {
            ProgramStatusText = "程序已停止，输出已关闭。";
            AddInfoLog("输出程序已停止。");
        }
        catch (Exception ex)
        {
            ProgramStatusText = $"程序错误：{ex.Message}";
            AddInfoLog($"输出程序错误：{ex.Message}");
        }
        finally
        {
            IsProgramRunning = false;
            IsProgramPaused = false;
            _programCts?.Dispose();
            _programCts = null;
            _programTask = null;
            NotifyProgramState();
            if (IsConnected)
            {
                try { await RefreshStatusOnceAsync(); } catch { }
            }
        }
    }

    private Task HandleProgramProgressAsync(ProgramProgress progress)
    {
        return _dispatcher.InvokeAsync(() =>
        {
            if (progress.StepIndex >= 0 && progress.StepIndex < ProgramSteps.Count)
                ProgramSteps[progress.StepIndex].SetState(progress.State);
            var completedSteps = (progress.Cycle - 1) * _programTotalSteps + progress.StepIndex +
                                 (progress.State == ProgramStepState.Completed ? 1 : 0);
            ProgramProgress = Math.Clamp(completedSteps * 100.0 / Math.Max(1, _programTotalSteps * Math.Max(1, ProgramCycles)), 0, 100);
            ProgramStatusText = progress.State switch
            {
                ProgramStepState.Running => $"第 {progress.Cycle} 轮 · 步骤 {progress.StepIndex + 1}/{_programTotalSteps}：{progress.Step.Voltage:0.000} V / {progress.Step.Current:0.0000} A",
                ProgramStepState.Completed => $"步骤 {progress.StepIndex + 1} 完成，等待下一步…",
                ProgramStepState.Stopped => "步骤已停止。",
                _ => ProgramStatusText,
            };
        }).Task;
    }

    public void PauseProgram()
    {
        if (!IsProgramRunning || IsProgramPaused) return;
        _programGate.Pause();
        IsProgramPaused = true;
        ProgramStatusText = "已暂停。点击“继续”恢复等待计时。";
        NotifyProgramState();
    }

    public void ResumeProgram()
    {
        if (!IsProgramRunning || !IsProgramPaused) return;
        _programGate.Resume();
        IsProgramPaused = false;
        ProgramStatusText = "继续运行…";
        NotifyProgramState();
    }

    public async Task StopProgramAsync()
    {
        if (!IsProgramRunning && _programTask is null) return;
        try { _programGate.Resume(); } catch { }
        _programCts?.Cancel();
        var task = _programTask;
        if (task is not null)
        {
            try { await task; } catch (OperationCanceledException) { }
        }
        if (IsProgramRunning)
        {
            IsProgramRunning = false;
            IsProgramPaused = false;
            ProgramStatusText = "程序已停止。";
            NotifyProgramState();
        }
    }

    public void CommitVoltageEdit()
    {
        _syncingSetpointText = true;
        VoltageSetEditText = FormatVoltage(VoltageKnobValue);
        _syncingSetpointText = false;
    }

    public void CommitCurrentEdit()
    {
        _syncingSetpointText = true;
        CurrentSetEditText = FormatCurrent(CurrentKnobValue);
        _syncingSetpointText = false;
    }

    public void SetAddressByDelta(int delta)
    {
        _address = Math.Clamp(_address + delta, 1, 255);
        OnPropertyChanged(nameof(AddressText));
        SaveSettings();
    }

    public void ClearWireLogs()
    {
        WireLogs.Clear();
        OnPropertyChanged(nameof(HasWireLogs));
    }

    public void ReportError(string context, Exception exception)
    {
        var message = exception.GetBaseException().Message;
        StatusMessage = $"{context}：{message}";
        AddInfoLog($"{context}：{message}");
    }

    public void ReportInfo(string message)
    {
        StatusMessage = message;
    }

    public void SaveSettings()
    {
        _settings.LastPort = SelectedPort;
        _settings.LastBaud = SelectedBaud;
        _settings.LastAddress = _address;
        _settings.ShowVoltage = ShowVoltageOnChart;
        _settings.ShowCurrent = ShowCurrentOnChart;
        try { AppDataStore.SaveSettings(_settings); } catch { /* settings are noncritical */ }
    }

    private void NotifyConnectionState()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsSimulated));
        OnPropertyChanged(nameof(IsWifi));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsSerialConfigEnabled));
        OnPropertyChanged(nameof(ConnectButtonEnabled));
        OnPropertyChanged(nameof(SimulatorButtonEnabled));
        OnPropertyChanged(nameof(WifiConnectButtonEnabled));
        OnPropertyChanged(nameof(WifiCancelButtonVisible));
        OnPropertyChanged(nameof(WifiConnectButtonText));
        OnPropertyChanged(nameof(WifiHintText));
        OnPropertyChanged(nameof(HasWifiDiagnostic));
        OnPropertyChanged(nameof(WifiDiagnosticText));
        OnPropertyChanged(nameof(IsWifiWaiting));
        OnPropertyChanged(nameof(HeaderDisconnectButtonText));
        OnPropertyChanged(nameof(ConnectButtonText));
        OnPropertyChanged(nameof(ConnectionBadgeText));
        OnPropertyChanged(nameof(ModeBadgeText));
        OnPropertyChanged(nameof(CanControl));
        OnPropertyChanged(nameof(StartProgramEnabled));
        NotifyProgramState();
    }

    private void NotifyProgramState()
    {
        OnPropertyChanged(nameof(IsProgramRunning));
        OnPropertyChanged(nameof(IsProgramPaused));
        OnPropertyChanged(nameof(StartProgramEnabled));
        OnPropertyChanged(nameof(PauseProgramEnabled));
        OnPropertyChanged(nameof(ResumeProgramEnabled));
        OnPropertyChanged(nameof(StopProgramEnabled));
        OnPropertyChanged(nameof(ProgramEditingEnabled));
        OnPropertyChanged(nameof(CanControl));
        OnPropertyChanged(nameof(OutputButtonText));
    }

    private void ResetDeviceDisplay()
    {
        DeviceName = "----";
        DeviceSerial = "--------";
        DeviceFirmware = "----";
        DeviceModelId = "----";
        KeyLockText = "未连接";
        IsKeyLocked = false;
        OutputVoltageText = "0.000";
        OutputCurrentText = "0.000";
        OutputPowerText = "0.000";
        InputVoltageText = "0.00";
        SystemTemperatureText = "-- °C";
        LastUpdatedText = "等待数据";
        AppliedSetpointText = "设备当前设定 —";
        ProtectionText = "未连接";
        ModeText = "—";
        RangeLabel = "0–12 A";
        IsNormal = IsOverVoltage = IsOverCurrent = IsOverTemperature = false;
        IsConstantVoltage = IsConstantCurrent = IsOutputOn = false;
        IsBatteryConnected = false;
        BatteryStateText = "未连接";
        BatteryVoltageText = "--";
        BatteryTemperatureText = "--";
        BatteryTemperatureFText = "--";
        BatteryAhText = "--";
        BatteryWhText = "--";
        _currentRange = 1;
        _currentKnobMax = 12.1;
        CurrentKnobMax = 12.1;
        VoltageKnobMax = 61.0;
        VoltageKnobValue = 0;
        CurrentKnobValue = 0;
        VoltageSetEditText = "0.000";
        CurrentSetEditText = "0.000";
        IsVoltageEditing = false;
        IsCurrentEditing = false;
        IsVoltageDirty = false;
        IsCurrentDirty = false;
        _readCounter = 0;
        _allSamples.Clear();
        SampleRows.Clear();
        SampleSummaryText = "当前无实时采样";
        OnPropertyChanged(nameof(HasSamples));
        OnPropertyChanged(nameof(CurrentDecimals));
        OnPropertyChanged(nameof(CurrentSmallChange));
        ResetFeatureTracking();
    }

    private void SetIdleStatusText()
    {
        if (_device is { } info)
        {
            KeyLockText = "键盘已解锁";
            IsKeyLocked = false;
            ProtectionText = "正常";
            IsNormal = true;
            ModeText = "CV · 恒压";
            IsConstantVoltage = true;
            RangeLabel = info.Product.HasSelectableCurrentRange ? "0–12 A" : $"0–{info.Product.MaxCurrent:0.#} A";
        }
    }

    private void OnWireLogged(WireLogEntry entry)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () => AddWireLog(entry));
    }

    private void AddWireLog(WireLogEntry entry)
    {
        var hex = BitConverter.ToString(entry.Data).Replace("-", " ");
        var direction = entry.IsTransmit ? "TX" : "RX";
        var summary = DescribeFrame(entry.Data, entry.IsTransmit);
        AddLogItem(new WireLogItem(entry.Timestamp.LocalDateTime.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), direction, $"{hex}   | {summary}"));
    }

    private void AddInfoLog(string message)
    {
        AddSessionEvent("info", message);
        AddLogItem(new WireLogItem(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), "INFO", message));
    }

    private void AddLogItem(WireLogItem item)
    {
        WireLogs.Add(item);
        while (WireLogs.Count > 600) WireLogs.RemoveAt(0);
        OnPropertyChanged(nameof(HasWireLogs));
    }

    private static string DescribeFrame(byte[] data, bool transmit)
    {
        if (data.Length > 0 && data.Count(b => b >= 0x20 && b <= 0x7E || b is 0x0D or 0x0A) >= data.Length * 0.8)
        {
            var text = Encoding.ASCII.GetString(data).Replace("\r", "\\r").Replace("\n", "\\n");
            return "文本 " + text;
        }
        if (data.Length < 4) return "短帧";
        var address = data[0];
        var function = data[1];
        if ((function & 0x80) != 0) return $"地址 {address} 异常响应：功能 0x{function & 0x7F:X2}，代码 0x{data[2]:X2}";
        switch (function)
        {
            case RidenPacket.ReadHoldingRegisters when transmit && data.Length >= 8:
            {
                var start = (data[2] << 8) | data[3];
                var count = (data[4] << 8) | data[5];
                return $"读保持寄存器 地址 {start}（0x{start:X4}），数量 {count}";
            }
            case RidenPacket.ReadHoldingRegisters when !transmit && data.Length >= 5:
            {
                var bytes = data[2];
                var count = bytes / 2;
                return count switch
                {
                    4 => "设备握手响应：型号 + 序列号 + 固件（4 个寄存器）",
                    38 => "状态快照（38 个寄存器）",
                    1 => $"单寄存器响应 = {(data[3] << 8) | data[4]}",
                    _ => $"读取响应：{count} 个寄存器",
                };
            }
            case RidenPacket.WriteSingleRegister when data.Length >= 8:
            {
                var register = (data[2] << 8) | data[3];
                var value = (data[4] << 8) | data[5];
                return transmit ? $"写单个寄存器 地址 {register} = {value}" : $"写单项确认 地址 {register} = {value}";
            }
            case RidenPacket.WriteMultipleRegisters when transmit && data.Length >= 7:
            {
                var start = (data[2] << 8) | data[3];
                var count = (data[4] << 8) | data[5];
                return $"写多个寄存器 起始地址 {start}，数量 {count}，{data[6]} 字节数据";
            }
            case RidenPacket.WriteMultipleRegisters:
            {
                var start = (data[2] << 8) | data[3];
                var count = (data[4] << 8) | data[5];
                return $"写多项确认 起始地址 {start}，数量 {count}";
            }
            default:
                return $"功能 0x{function:X2}，{data.Length} 字节";
        }
    }

    private string FormatVoltage(double value)
        => value.ToString("F" + (_device?.Product.VoltageDecimals ?? 3), CultureInfo.InvariantCulture);

    private string FormatCurrent(double value)
    {
        return value.ToString("F" + CurrentDecimals, CultureInfo.InvariantCulture);
    }

    private static bool TryParseNumber(string text, out double value)
        => double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private RidenClient RequireClient()
    {
        return _client is { IsOpen: true } client && IsConnected
            ? client
            : throw new InvalidOperationException("请先连接真实设备或启动模拟器。");
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        _isDisposed = true;
        var wifiSession = _wifiSession;
        _wifiSession = null;
        FinalizeActiveSession("程序退出");
        try { _pollCts?.Cancel(); } catch { }
        try { _programCts?.Cancel(); } catch { }
        try { wifiSession?.Cts.Cancel(); } catch { }
        try { wifiSession?.Transport.Dispose(); } catch { }
        try { _client?.Dispose(); } catch { }
        _pollCts?.Dispose();
        _programCts?.Dispose();
    }
}
