using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riden.Core.Storage;

namespace Riden.Core.Battery;

public sealed record BatteryChemistryDefinition(
    string Key,
    string Name,
    double NominalCellVoltage,
    double DefaultChargeCellVoltage,
    string ChargeNote);

public static class BatteryChemistryCatalog
{
    public static readonly IReadOnlyList<BatteryChemistryDefinition> All =
    [
        new("nmc", "三元锂 / NMC", 3.7, 4.2,
            "标称约 3.6–3.7 V/串，通常 4.2 V/串充满。CC 升压曲线通常较明显，适合同档案基线比较。"),
        new("lifepo4", "磷酸铁锂 / LiFePO4", 3.2, 3.65,
            "标称 3.2 V/串，充电平台很平坦。升压速度对容量变化不敏感，应更重视容量与充电后压降趋势。"),
        new("lead-acid", "铅酸电池", 2.0, 2.4,
            "标称 2 V/串，末期电压受温度、浮充和表面电荷影响较大。静置压降要等极化稳定后再比较。"),
        new("nimh", "镍氢 / NiMH", 1.2, 1.45,
            "标称 1.2 V/串，充满判断常依赖 −ΔV 或温升；充电电压斜率更容易受温度和充电倍率影响。"),
        new("other", "其他 / 自定义", 0, 0,
            "使用自定义参数。没有通用阈值，快升压与掉电快必须与这块电池自己的历史基线比较。"),
    ];

    public static BatteryChemistryDefinition Find(string? key)
        => All.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)) ?? All[^1];

    public static string NameOf(string? key) => Find(key).Name;
}

/// <summary>
/// User-supplied battery pack description. It is never used to bypass the charger's hardware limits;
/// it only gives the screening rules context (chemistry, pack topology and nominal capacity).
/// </summary>
public sealed class BatteryProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Chemistry { get; set; } = "nmc";
    public int SeriesCells { get; set; } = 3;
    public int ParallelCells { get; set; } = 1;
    public double NominalCapacityAh { get; set; } = 2.5;
    public double ChargeVoltageVolts { get; set; } = 12.6;
    public double ChargeCurrentAmps { get; set; } = 1.0;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public string ChemistryName => BatteryChemistryCatalog.NameOf(Chemistry);
    [JsonIgnore]
    public string PackText => $"{SeriesCells}S{ParallelCells}P";
    [JsonIgnore]
    public string Subtitle => $"{ChemistryName} · {PackText} · {NominalCapacityAh.ToString("0.###", CultureInfo.InvariantCulture)} Ah";
    [JsonIgnore]
    public string ChargeText => $"充电上限 {ChargeVoltageVolts.ToString("0.###", CultureInfo.InvariantCulture)} V / {ChargeCurrentAmps.ToString("0.###", CultureInfo.InvariantCulture)} A";
    [JsonIgnore]
    public string ChemistryNote => BatteryChemistryCatalog.Find(Chemistry).ChargeNote;

    public BatteryProfile Clone(bool newIdentity = false) => new()
    {
        Id = newIdentity ? Guid.NewGuid() : Id,
        Name = Name,
        Chemistry = Chemistry,
        SeriesCells = SeriesCells,
        ParallelCells = ParallelCells,
        NominalCapacityAh = NominalCapacityAh,
        ChargeVoltageVolts = ChargeVoltageVolts,
        ChargeCurrentAmps = ChargeCurrentAmps,
        CreatedAt = newIdentity ? DateTimeOffset.Now : CreatedAt,
        UpdatedAt = DateTimeOffset.Now,
    };
}

public sealed class BatteryProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public string LibraryPath { get; }

    public BatteryProfileService(string? libraryPath = null)
    {
        LibraryPath = libraryPath ?? Path.Combine(AppDataStore.DirectoryPath, "battery-profiles.json");
    }

    public List<BatteryProfile> Load()
    {
        try
        {
            if (!File.Exists(LibraryPath)) return [];
            var list = JsonSerializer.Deserialize<List<BatteryProfile>>(File.ReadAllText(LibraryPath), JsonOptions) ?? [];
            foreach (var profile in list)
            {
                if (profile.Id == Guid.Empty) profile.Id = Guid.NewGuid();
                profile.Chemistry = BatteryChemistryCatalog.Find(profile.Chemistry).Key;
                profile.SeriesCells = Math.Clamp(profile.SeriesCells, 1, 64);
                profile.ParallelCells = Math.Clamp(profile.ParallelCells, 1, 64);
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    public void Save(IEnumerable<BatteryProfile> profiles)
    {
        var directory = Path.GetDirectoryName(LibraryPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = LibraryPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(profiles.ToList(), JsonOptions));
        File.Move(temp, LibraryPath, true);
    }
}
