using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Riden.Core.Battery;
using Riden.Core.Models;

namespace Riden.Desktop.Dialogs;

public partial class BatteryProfileDialog : Window
{
    private readonly ProductSpec _product;
    private readonly BatteryProfile? _existing;

    public BatteryProfileDialog(ProductSpec product, BatteryProfile? existing = null)
    {
        _product = product;
        _existing = existing;
        var seed = existing ?? new BatteryProfile();
        ChemistryOptions = BatteryChemistryCatalog.All;
        _selectedChemistry = ChemistryOptions.FirstOrDefault(c => c.Key == seed.Chemistry) ?? ChemistryOptions[0];
        _nameText = existing?.Name ?? "";
        _seriesText = seed.SeriesCells.ToString(CultureInfo.InvariantCulture);
        _parallelText = seed.ParallelCells.ToString(CultureInfo.InvariantCulture);
        _capacityText = seed.NominalCapacityAh.ToString("0.###", CultureInfo.InvariantCulture);
        _chargeVoltageText = seed.ChargeVoltageVolts.ToString("0.###", CultureInfo.InvariantCulture);
        _chargeCurrentText = seed.ChargeCurrentAmps.ToString("0.###", CultureInfo.InvariantCulture);
        InitializeComponent();
        ProductHint.Text = $"{_product.Name} 上限 {_product.MaxVoltage:0.###} V / {_product.MaxCurrent:0.###} A";
        DataContext = this;
        UpdateChemistryNote();
    }

    public string DialogHeading => _existing is null ? "新建电池档案" : "编辑电池档案";
    public IReadOnlyList<BatteryChemistryDefinition> ChemistryOptions { get; }
    public BatteryProfile? ResultProfile { get; private set; }

    private BatteryChemistryDefinition _selectedChemistry;
    public BatteryChemistryDefinition SelectedChemistry
    {
        get => _selectedChemistry;
        set { _selectedChemistry = value; }
    }
    private string _nameText;
    public string NameText { get => _nameText; set => _nameText = value; }
    private string _seriesText;
    public string SeriesText { get => _seriesText; set => _seriesText = value; }
    private string _parallelText;
    public string ParallelText { get => _parallelText; set => _parallelText = value; }
    private string _capacityText;
    public string CapacityText { get => _capacityText; set => _capacityText = value; }
    private string _chargeVoltageText;
    public string ChargeVoltageText { get => _chargeVoltageText; set => _chargeVoltageText = value; }
    private string _chargeCurrentText;
    public string ChargeCurrentText { get => _chargeCurrentText; set => _chargeCurrentText = value; }

    private void ChemistryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        if (ChemistryCombo.SelectedItem is BatteryChemistryDefinition chemistry)
        {
            _selectedChemistry = chemistry;
            UpdateChemistryNote();
        }
    }

    private void UpdateChemistryNote()
    {
        ChemistryNoteText.Text = _selectedChemistry.ChargeNote;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = NameText.Trim();
            if (name.Length == 0) throw new InvalidOperationException("请填写电池档案名称。");
            if (name.Length > 80) throw new InvalidOperationException("档案名称请控制在 80 个字符以内。");
            if (!int.TryParse(SeriesText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var series) || series < 1 || series > 64)
                throw new InvalidOperationException("串联数 S 应为 1–64 的整数。");
            if (!int.TryParse(ParallelText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parallel) || parallel < 1 || parallel > 64)
                throw new InvalidOperationException("并联数 P 应为 1–64 的整数。");
            var capacity = ParsePositive(CapacityText, "标称容量");
            if (capacity > 10000) throw new InvalidOperationException("标称容量看起来过大，请使用整包 Ah 值（≤10000）。");
            var chargeVoltage = ParsePositive(ChargeVoltageText, "充电截止电压");
            if (chargeVoltage > _product.MaxVoltage + 0.00001)
                throw new InvalidOperationException($"充电截止电压不能超过 {_product.Name} 的 {_product.MaxVoltage:0.###} V。");
            var chargeCurrent = ParsePositive(ChargeCurrentText, "推荐充电电流");
            if (chargeCurrent > _product.MaxCurrent + 0.00001)
                throw new InvalidOperationException($"推荐充电电流不能超过 {_product.Name} 的 {_product.MaxCurrent:0.###} A。");
            ResultProfile = new BatteryProfile
            {
                Id = _existing?.Id ?? Guid.NewGuid(),
                CreatedAt = _existing?.CreatedAt ?? DateTimeOffset.Now,
                UpdatedAt = DateTimeOffset.Now,
                Name = name,
                Chemistry = _selectedChemistry.Key,
                SeriesCells = series,
                ParallelCells = parallel,
                NominalCapacityAh = Math.Round(capacity, 4),
                ChargeVoltageVolts = Math.Round(chargeVoltage, 3),
                ChargeCurrentAmps = Math.Round(chargeCurrent, 4),
            };
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "输入有误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private static double ParsePositive(string text, string field)
    {
        if (!double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
            throw new InvalidOperationException($"{field}应为大于 0 的数字。");
        return value;
    }
}
