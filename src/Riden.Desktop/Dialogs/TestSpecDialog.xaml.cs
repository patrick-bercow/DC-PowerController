using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Riden.Core.Analysis;
using Riden.Core.Models;

namespace Riden.Desktop.Dialogs;

public partial class TestSpecDialog : Window
{
    private readonly ProductSpec _product;

    public TestSpecDialog(ProductSpec product, SessionTestSpec? existing = null)
    {
        _product = product;
        var spec = existing ?? new SessionTestSpec();
        _specEnabled = spec.Enabled;
        _voltageMinText = Format(spec.VoltageMinVolts);
        _voltageMaxText = Format(spec.VoltageMaxVolts);
        _currentMinText = Format(spec.CurrentMinAmps);
        _currentMaxText = Format(spec.CurrentMaxAmps);
        _allowedProtectionText = spec.AllowedProtectionSamples.ToString(CultureInfo.InvariantCulture);
        InitializeComponent();
        ProductHint.Text = $"{_product.Name}：电压 ≤ {_product.MaxVoltage:0.###} V · 电流 ≤ {_product.MaxCurrent:0.###} A";
        DataContext = this;
    }

    public SessionTestSpec? ResultSpec { get; private set; }

    private bool _specEnabled;
    public bool SpecEnabled { get => _specEnabled; set => _specEnabled = value; }
    private string _voltageMinText;
    public string VoltageMinText { get => _voltageMinText; set => _voltageMinText = value; }
    private string _voltageMaxText;
    public string VoltageMaxText { get => _voltageMaxText; set => _voltageMaxText = value; }
    private string _currentMinText;
    public string CurrentMinText { get => _currentMinText; set => _currentMinText = value; }
    private string _currentMaxText;
    public string CurrentMaxText { get => _currentMaxText; set => _currentMaxText = value; }
    private string _allowedProtectionText;
    public string AllowedProtectionText { get => _allowedProtectionText; set => _allowedProtectionText = value; }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var minV = ParseOptional(VoltageMinText, "电压下限");
            var maxV = ParseOptional(VoltageMaxText, "电压上限");
            var minI = ParseOptional(CurrentMinText, "电流下限");
            var maxI = ParseOptional(CurrentMaxText, "电流上限");
            foreach (var value in new[] { minV, maxV })
                if (value is < 0 || value > _product.MaxVoltage + 0.00001)
                    throw new InvalidOperationException($"电压判定边界应在 0–{_product.MaxVoltage:0.###} V 之间。");
            foreach (var value in new[] { minI, maxI })
                if (value is < 0 || value > _product.MaxCurrent + 0.00001)
                    throw new InvalidOperationException($"电流判定边界应在 0–{_product.MaxCurrent:0.###} A 之间。");
            if (minV.HasValue && maxV.HasValue && minV > maxV) throw new InvalidOperationException("电压下限不能大于上限。");
            if (minI.HasValue && maxI.HasValue && minI > maxI) throw new InvalidOperationException("电流下限不能大于上限。");
            if (!int.TryParse(AllowedProtectionText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var allowed) ||
                allowed < 0 || allowed > 1_000_000)
                throw new InvalidOperationException("允许保护采样数应为 0–1000000 的整数。");

            ResultSpec = new SessionTestSpec
            {
                Enabled = SpecEnabled,
                VoltageMinVolts = minV.HasValue ? Math.Round(minV.Value, _product.VoltageDecimals) : null,
                VoltageMaxVolts = maxV.HasValue ? Math.Round(maxV.Value, _product.VoltageDecimals) : null,
                CurrentMinAmps = minI,
                CurrentMaxAmps = maxI,
                AllowedProtectionSamples = allowed,
            };
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "输入有误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private static string Format(double? value)
        => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";

    private static double? ParseOptional(string text, string name)
    {
        var trimmed = text.Trim().Replace(',', '.');
        if (trimmed.Length == 0) return null;
        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value) || double.IsInfinity(value))
            throw new InvalidOperationException($"{name}不是有效数字。");
        return value;
    }
}
