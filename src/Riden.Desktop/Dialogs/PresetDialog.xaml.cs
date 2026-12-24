using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Riden.Core.Models;

namespace Riden.Desktop.Dialogs;

public partial class PresetDialog : Window
{
    private readonly int _index;
    private readonly ProductSpec _product;
    private readonly Preset _original;

    public PresetDialog(int index, Preset preset, ProductSpec product)
    {
        _index = index;
        _product = product;
        _original = preset;
        RangeOptions = product.HasSelectableCurrentRange
            ? [
                new RangeOption(1, "0–12 A · 0.001 A 分辨率"),
                new RangeOption(0, "0–6 A · 0.0001 A 分辨率（RD6012P）"),
              ]
            : [new RangeOption(1, $"固定量程 0–{product.MaxCurrent:0.#} A · {product.CurrentDecimals} 位小数")];
        _selectedRange = product.HasSelectableCurrentRange ? preset.CurrentRange : 1;
        _voltageText = preset.Voltage.ToString("F" + product.VoltageDecimals, CultureInfo.InvariantCulture);
        _currentText = preset.Current.ToString("F" + product.CurrentDecimalsFor(_selectedRange), CultureInfo.InvariantCulture);
        _ovpText = preset.OverVoltageProtection.ToString("F" + product.VoltageDecimals, CultureInfo.InvariantCulture);
        _ocpText = preset.OverCurrentProtection.ToString("F" + product.CurrentDecimalsFor(_selectedRange), CultureInfo.InvariantCulture);
        InitializeComponent();
        DataContext = this;
    }

    public string IndexTitle => $"Data{_index + 1}";
    public string HintText => _product.HasSelectableCurrentRange
        ? "RD6012P：电压 3 位小数；电流 3/4 位小数；OCP 上限 = 量程最大电流 + 0.1 A"
        : $"{_product.Name}：电压 {_product.VoltageDecimals} 位小数，电流 {_product.CurrentDecimals} 位小数。";

    public IReadOnlyList<RangeOption> RangeOptions { get; }
    public Preset? ResultPreset { get; private set; }
    public bool SaveToDevice { get; set; } = true;
    public bool ApplyToOutput { get; set; } = true;

    private string _voltageText;
    public string VoltageText { get => _voltageText; set { _voltageText = value; } }
    private string _currentText;
    public string CurrentText { get => _currentText; set { _currentText = value; } }
    private string _ovpText;
    public string OvpText { get => _ovpText; set { _ovpText = value; } }
    private string _ocpText;
    public string OcpText { get => _ocpText; set { _ocpText = value; } }
    private int _selectedRange;
    public int SelectedRange { get => _selectedRange; set { _selectedRange = value == 0 ? 0 : 1; } }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!SaveToDevice && !ApplyToOutput)
                throw new InvalidOperationException("请至少勾选“保存到设备预设区”或“应用到当前输出”。");
            if (!TryParse(VoltageText, out var voltage) || voltage < 0 || voltage > _product.MaxVoltage + 0.00001)
                throw new InvalidOperationException($"电压应在 0–{_product.MaxVoltage:0.###} V 之间。");
            var range = _product.HasSelectableCurrentRange ? (SelectedRange == 0 ? 0 : 1) : 1;
            var maxCurrent = _product.MaxCurrentFor(range);
            if (!TryParse(CurrentText, out var current) || current < 0 || current > maxCurrent + 0.00001)
                throw new InvalidOperationException($"电流应在 0–{maxCurrent:0.####} A 之间。");
            if (!TryParse(OvpText, out var ovp) || ovp < 0 || ovp > _product.MaxVoltage + 1.00001)
                throw new InvalidOperationException($"OVP 应在 0–{_product.MaxVoltage + 1:0.###} V 之间。");
            if (!TryParse(OcpText, out var ocp) || ocp < 0 || ocp > maxCurrent + 0.10001)
                throw new InvalidOperationException($"OCP 应在 0–{maxCurrent + 0.1:0.####} A 之间。");

            ResultPreset = new Preset(
                _index,
                Math.Round(voltage, _product.VoltageDecimals),
                Math.Round(current, _product.CurrentDecimalsFor(range)),
                Math.Round(ovp, _product.VoltageDecimals),
                Math.Round(ocp, _product.CurrentDecimalsFor(range)),
                range);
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
}

public sealed record RangeOption(int Value, string Label);
