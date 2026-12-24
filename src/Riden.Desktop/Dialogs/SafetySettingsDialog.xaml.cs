using System.Globalization;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using Riden.Core.Models;
using Riden.Core.Safety;

namespace Riden.Desktop.Dialogs;

public partial class SafetySettingsDialog : Window, INotifyPropertyChanged
{
    private readonly ProductSpec _product;

    public SafetySettingsDialog(SafetySettings current, ProductSpec product)
    {
        _product = product;
        _maxVoltageText = current.MaxVoltageVolts.ToString("0.###", CultureInfo.InvariantCulture);
        _maxCurrentText = current.MaxCurrentAmps.ToString("0.####", CultureInfo.InvariantCulture);
        _maxPowerText = current.MaxPowerWatts.ToString("0.###", CultureInfo.InvariantCulture);
        _maxOnMinutesText = current.MaxContinuousOnMinutes.ToString("0.###", CultureInfo.InvariantCulture);
        _softStartEnabled = current.SoftStartEnabled;
        _softStartDurationValue = Math.Clamp(current.SoftStartDurationMs, 100, 3000);
        _autoOutputOffOnDisconnect = current.AutoOutputOffOnDisconnect;
        _checkInputHeadroom = current.CheckInputHeadroom;
        InitializeComponent();
        DataContext = this;
    }

    public SafetySettings? ResultSettings { get; private set; }
    public string SummaryPreview => $"{_product.Name} 软件护栏 · 设备硬上限 {_product.MaxVoltage:0.#} V / {_product.MaxCurrent:0.#} A";

    private string _maxVoltageText;
    public string MaxVoltageText { get => _maxVoltageText; set => _maxVoltageText = value; }
    private string _maxCurrentText;
    public string MaxCurrentText { get => _maxCurrentText; set => _maxCurrentText = value; }
    private string _maxPowerText;
    public string MaxPowerText { get => _maxPowerText; set => _maxPowerText = value; }
    private string _maxOnMinutesText;
    public string MaxOnMinutesText { get => _maxOnMinutesText; set => _maxOnMinutesText = value; }
    private bool _softStartEnabled;
    public bool SoftStartEnabled { get => _softStartEnabled; set => _softStartEnabled = value; }
    private double _softStartDurationValue;
    public double SoftStartDurationValue
    {
        get => _softStartDurationValue;
        set
        {
            _softStartDurationValue = Math.Clamp(value, 100, 3000);
            _softStartDurationText = ((int)Math.Round(_softStartDurationValue)).ToString(CultureInfo.InvariantCulture);
            OnPropertyChanged(nameof(SoftStartDurationValue));
            OnPropertyChanged(nameof(SoftStartDurationText));
        }
    }
    private string _softStartDurationText = "500";
    public string SoftStartDurationText
    {
        get => _softStartDurationText;
        set
        {
            _softStartDurationText = value;
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration))
            {
                _softStartDurationValue = Math.Clamp(duration, 100, 3000);
                OnPropertyChanged(nameof(SoftStartDurationValue));
            }
        }
    }
    private bool _autoOutputOffOnDisconnect;
    public bool AutoOutputOffOnDisconnect { get => _autoOutputOffOnDisconnect; set => _autoOutputOffOnDisconnect = value; }
    private bool _checkInputHeadroom;
    public bool CheckInputHeadroom { get => _checkInputHeadroom; set => _checkInputHeadroom = value; }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryParse(MaxVoltageText, out var maxVoltage) || maxVoltage <= 0 || maxVoltage > _product.MaxVoltage + 0.00001)
                throw new InvalidOperationException($"最大允许电压应在 0–{_product.MaxVoltage:0.###} V 之间。");
            if (!TryParse(MaxCurrentText, out var maxCurrent) || maxCurrent <= 0 || maxCurrent > _product.MaxCurrent + 0.00001)
                throw new InvalidOperationException($"最大允许电流应在 0–{_product.MaxCurrent:0.####} A 之间。");
            if (!TryParse(MaxPowerText, out var maxPower) || maxPower < 0)
                throw new InvalidOperationException("最大允许功率不能为负数；0 表示不限。");
            if (!TryParse(MaxOnMinutesText, out var maxMinutes) || maxMinutes < 0)
                throw new InvalidOperationException("最大连续输出时长不能为负数；0 表示不限。");
            var softStartMs = (int)Math.Round(SoftStartDurationValue);
            if (SoftStartEnabled && (softStartMs < 100 || softStartMs > 3000))
                throw new InvalidOperationException("软启动时长应在 100–3000 ms 之间。");

            ResultSettings = new SafetySettings
            {
                MaxVoltageVolts = Math.Round(maxVoltage, 3),
                MaxCurrentAmps = Math.Round(maxCurrent, 4),
                MaxPowerWatts = Math.Round(maxPower, 3),
                MaxContinuousOnMinutes = Math.Round(maxMinutes, 4),
                SoftStartEnabled = SoftStartEnabled,
                SoftStartDurationMs = softStartMs,
                AutoOutputOffOnDisconnect = AutoOutputOffOnDisconnect,
                CheckInputHeadroom = CheckInputHeadroom,
            };
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "输入有误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private static bool TryParse(string text, out double value)
        => double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
           && !double.IsNaN(value) && !double.IsInfinity(value);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
