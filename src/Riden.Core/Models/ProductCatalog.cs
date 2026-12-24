using System.Globalization;

namespace Riden.Core.Models;

/// <summary>
/// Static specifications for the RD-family power supplies supported by the reference client.
/// Values were recovered from the product table of RidenPowerSupply v1.0.0.19.
/// </summary>
public sealed record ProductSpec(
    string ModelId,
    string Name,
    int VoltageDecimals,
    int CurrentDecimals,
    int PowerDecimals,
    double MaxVoltage,
    double MaxCurrent,
    double MinVoltage,
    double MinCurrent,
    int SignificantDigits,
    bool HasSelectableCurrentRange = false)
{
    public bool IsRd6012P => ModelId == "60125";

    public int CurrentDecimalsFor(int currentRange)
        => HasSelectableCurrentRange && currentRange == 0 ? 4 : CurrentDecimals;

    public double MaxCurrentFor(int currentRange)
        => HasSelectableCurrentRange && currentRange == 0 ? 6.1 : MaxCurrent;

    public string FormatVoltage(double value)
        => FormatFixed(value, VoltageDecimals, SignificantDigits);

    public string FormatCurrent(double value, int currentRange)
        => FormatFixed(value, CurrentDecimalsFor(currentRange), SignificantDigits);

    public string FormatPower(double value)
        => FormatFixed(value, PowerDecimals, SignificantDigits);

    public string FormatFixed(double value, int decimals, int significantDigits)
    {
        var text = value.ToString("F" + decimals, CultureInfo.InvariantCulture);
        var width = decimals > 0 ? significantDigits + 1 : significantDigits;
        return text.PadLeft(width, '0');
    }
}

public static class ProductCatalog
{
    private static readonly IReadOnlyList<ProductSpec> Products =
    [
        new("60062", "RD6006", 2, 3, 2, 60.0, 6.1, 0, 0, 4),
        new("60061", "RD6006", 2, 3, 2, 60.0, 6.1, 0, 0, 4),
        new("60121", "RD6012", 2, 2, 2, 61.0, 12.1, 0, 0, 4),
        new("60181", "RD6018", 2, 2, 2, 61.0, 18.1, 0, 0, 4),
        new("60065", "RD6006P", 3, 4, 3, 61.0, 6.1, 0, 0, 5),
        new("60125", "RD6012P", 3, 3, 3, 61.0, 12.1, 0, 0, 5, true),
        new("60185", "RD6018P", 3, 3, 3, 61.0, 18.1, 0, 0, 5),
        new("60241", "RD6024", 2, 2, 2, 61.0, 24.1, 0, 0, 4),
        new("60126", "RD6012H", 2, 3, 2, 61.0, 12.1, 0, 0, 4),
        new("60301", "RD6030", 2, 2, 2, 61.0, 30.1, 0, 0, 4),
    ];

    public static IReadOnlyList<ProductSpec> All => Products;

    public static ProductSpec? FindByModelId(string modelId)
        => Products.FirstOrDefault(p => p.ModelId == modelId);

    public static ProductSpec? FindByProductId(int productId)
        => FindByModelId(productId.ToString(CultureInfo.InvariantCulture));
}
