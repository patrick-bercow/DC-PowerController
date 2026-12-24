using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riden.Core.Analysis;
using Riden.Core.Models;
using Riden.Core.Storage;

namespace Riden.Core.Profiles;

/// <summary>A named, locally stored output configuration, richer than a device quick-preset slot.</summary>
public sealed class Recipe
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Tags { get; set; } = "";
    public string ModelId { get; set; } = "60125";
    public double Voltage { get; set; } = 5.0;
    public double Current { get; set; } = 0.5;
    public double OverVoltageProtection { get; set; } = 6.0;
    public double OverCurrentProtection { get; set; } = 0.6;
    public int CurrentRange { get; set; } = 1;
    public bool IsFavorite { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastUsedAt { get; set; }
    public SessionTestSpec? TestSpec { get; set; }

    public Preset ToPreset(int deviceIndex = 0)
        => new(deviceIndex, Voltage, Current, OverVoltageProtection, OverCurrentProtection, CurrentRange);

    public Recipe Clone(bool newIdentity = false) => new()
    {
        Id = newIdentity ? Guid.NewGuid() : Id,
        Name = Name,
        Description = Description,
        Tags = Tags,
        ModelId = ModelId,
        Voltage = Voltage,
        Current = Current,
        OverVoltageProtection = OverVoltageProtection,
        OverCurrentProtection = OverCurrentProtection,
        CurrentRange = CurrentRange,
        IsFavorite = IsFavorite,
        CreatedAt = newIdentity ? DateTimeOffset.Now : CreatedAt,
        UpdatedAt = DateTimeOffset.Now,
        LastUsedAt = newIdentity ? null : LastUsedAt,
        TestSpec = TestSpec?.Clone(),
    };

    public string Subtitle
    {
        get
        {
            var product = ProductCatalog.FindByModelId(ModelId) ?? ProductCatalog.FindByModelId("60125")!;
            var currentDecimals = product.CurrentDecimalsFor(CurrentRange);
            return $"{Voltage.ToString("F" + product.VoltageDecimals, CultureInfo.InvariantCulture)} V  ·  " +
                   $"{Current.ToString("F" + currentDecimals, CultureInfo.InvariantCulture)} A  ·  {product.Name}";
        }
    }

    [JsonIgnore]
    public string TestSummary => TestSpec is { Enabled: true } spec ? "判定 · " + spec.Summary : "";
}

public sealed class RecipeLibraryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public string LibraryPath { get; }

    public RecipeLibraryService(string? libraryPath = null)
    {
        LibraryPath = libraryPath ?? Path.Combine(AppDataStore.DirectoryPath, "recipes.json");
    }

    public List<Recipe> Load()
    {
        try
        {
            if (!File.Exists(LibraryPath)) return [];
            var list = JsonSerializer.Deserialize<List<Recipe>>(File.ReadAllText(LibraryPath), JsonOptions) ?? [];
            foreach (var recipe in list)
            {
                if (recipe.Id == Guid.Empty) recipe.Id = Guid.NewGuid();
                if (string.IsNullOrWhiteSpace(recipe.ModelId)) recipe.ModelId = "60125";
                if (recipe.CurrentRange is not 0 and not 1) recipe.CurrentRange = 1;
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    public void Save(IEnumerable<Recipe> recipes)
    {
        var directory = Path.GetDirectoryName(LibraryPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = LibraryPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(recipes.ToList(), JsonOptions));
        File.Move(temp, LibraryPath, true);
    }

    public List<Recipe> Import(string path)
    {
        var list = JsonSerializer.Deserialize<List<Recipe>>(File.ReadAllText(path), JsonOptions) ?? [];
        foreach (var recipe in list)
        {
            recipe.Id = Guid.NewGuid();
            recipe.CreatedAt = DateTimeOffset.Now;
            recipe.UpdatedAt = DateTimeOffset.Now;
            if (string.IsNullOrWhiteSpace(recipe.ModelId)) recipe.ModelId = "60125";
        }
        return list;
    }

    public static IReadOnlyList<Recipe> FilterAndSort(IEnumerable<Recipe> recipes, string? query, bool favoritesOnly)
    {
        var q = (query ?? "").Trim();
        return recipes
            .Where(r => !favoritesOnly || r.IsFavorite)
            .Where(r => q.Length == 0 ||
                        r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        r.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        r.Tags.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.IsFavorite)
            .ThenByDescending(r => r.LastUsedAt ?? r.UpdatedAt)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
