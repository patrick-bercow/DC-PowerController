using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Riden.Core.Analysis;
using Riden.Core.Models;
using Riden.Core.Profiles;

namespace Riden.Desktop.Dialogs;

public partial class RecipeDialog : Window
{
    private readonly ProductSpec _product;
    private readonly Recipe? _existing;
    private readonly SessionTestSpec? _testSpec;

    public RecipeDialog(ProductSpec product, Recipe? existing = null, Recipe? template = null)
    {
        _product = product;
        _existing = existing;
        _testSpec = existing?.TestSpec ?? template?.TestSpec;
        var seed = existing ?? template ?? new Recipe { ModelId = product.ModelId };
        _selectedRange = product.HasSelectableCurrentRange ? (seed.CurrentRange == 0 ? 0 : 1) : 1;
        _nameText = existing?.Name ?? template?.Name ?? "";
        _descriptionText = existing?.Description ?? template?.Description ?? "";
        _tagsText = existing?.Tags ?? template?.Tags ?? "";
        _voltageText = seed.Voltage.ToString("F" + product.VoltageDecimals, CultureInfo.InvariantCulture);
        _currentText = seed.Current.ToString("F" + product.CurrentDecimalsFor(_selectedRange), CultureInfo.InvariantCulture);
        _ovpText = seed.OverVoltageProtection.ToString("F" + product.VoltageDecimals, CultureInfo.InvariantCulture);
        _ocpText = seed.OverCurrentProtection.ToString("F" + product.CurrentDecimalsFor(_selectedRange), CultureInfo.InvariantCulture);
        _isFavorite = existing?.IsFavorite ?? template?.IsFavorite ?? false;
        RangeOptions = product.HasSelectableCurrentRange
            ? [
                new RangeOption(1, "0–12 A · 0.001 A 分辨率"),
                new RangeOption(0, "0–6 A · 0.0001 A 分辨率（RD6012P）"),
              ]
            : [new RangeOption(1, $"固定量程 0–{product.MaxCurrent:0.#} A · {product.CurrentDecimals} 位小数")];
        InitializeComponent();
        DataContext = this;
    }

    public string DialogHeading => _existing is null ? "新建配置" : "编辑配置";
    public string DialogSubtitle => "保存到本机配置库，不占用设备快捷槽位";
    public string HintText => $"{_product.Name}：电压 {_product.VoltageDecimals} 位小数；电流 {(_product.HasSelectableCurrentRange ? "3 / 4" : _product.CurrentDecimals.ToString())} 位小数；目标值会在应用前按产品规格校验。";
    public IReadOnlyList<RangeOption> RangeOptions { get; }
    public Recipe? ResultRecipe { get; private set; }

    private string _nameText;
    public string NameText { get => _nameText; set => _nameText = value; }
    private string _descriptionText;
    public string DescriptionText { get => _descriptionText; set => _descriptionText = value; }
    private string _tagsText;
    public string TagsText { get => _tagsText; set => _tagsText = value; }
    private string _voltageText;
    public string VoltageText { get => _voltageText; set => _voltageText = value; }
    private string _currentText;
    public string CurrentText { get => _currentText; set => _currentText = value; }
    private string _ovpText;
    public string OvpText { get => _ovpText; set => _ovpText = value; }
    private string _ocpText;
    public string OcpText { get => _ocpText; set => _ocpText = value; }
    private int _selectedRange;
    public int SelectedRange { get => _selectedRange; set => _selectedRange = value == 0 ? 0 : 1; }
    private bool _isFavorite;
    public bool IsFavorite { get => _isFavorite; set => _isFavorite = value; }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = NameText.Trim();
            if (name.Length == 0) throw new InvalidOperationException("请填写配置名称。");
            if (name.Length > 80) throw new InvalidOperationException("配置名称请控制在 80 个字符以内。");
            if (!TryParse(VoltageText, out var voltage) || voltage < 0 || voltage > _product.MaxVoltage + 0.00001)
                throw new InvalidOperationException($"目标电压应在 0–{_product.MaxVoltage:0.###} V 之间。");
            var range = _product.HasSelectableCurrentRange ? (SelectedRange == 0 ? 0 : 1) : 1;
            var maxCurrent = _product.MaxCurrentFor(range);
            if (!TryParse(CurrentText, out var current) || current < 0 || current > maxCurrent + 0.00001)
                throw new InvalidOperationException($"目标电流应在 0–{maxCurrent:0.####} A 之间。");
            if (!TryParse(OvpText, out var ovp) || ovp < 0 || ovp > _product.MaxVoltage + 1.00001)
                throw new InvalidOperationException($"OVP 应在 0–{_product.MaxVoltage + 1:0.###} V 之间。");
            if (!TryParse(OcpText, out var ocp) || ocp < 0 || ocp > maxCurrent + 0.10001)
                throw new InvalidOperationException($"OCP 应在 0–{maxCurrent + 0.1:0.####} A 之间。");

            ResultRecipe = new Recipe
            {
                Id = _existing?.Id ?? Guid.NewGuid(),
                CreatedAt = _existing?.CreatedAt ?? DateTimeOffset.Now,
                LastUsedAt = _existing?.LastUsedAt,
                UpdatedAt = DateTimeOffset.Now,
                Name = name,
                Description = DescriptionText.Trim(),
                Tags = TagsText.Trim(),
                ModelId = _product.ModelId,
                Voltage = Math.Round(voltage, _product.VoltageDecimals),
                Current = Math.Round(current, _product.CurrentDecimalsFor(range)),
                OverVoltageProtection = Math.Round(ovp, _product.VoltageDecimals),
                OverCurrentProtection = Math.Round(ocp, _product.CurrentDecimalsFor(range)),
                CurrentRange = range,
                IsFavorite = IsFavorite,
                TestSpec = _testSpec?.Clone(),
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
}
