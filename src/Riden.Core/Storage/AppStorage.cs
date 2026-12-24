using System.Globalization;
using System.Text;
using System.Text.Json;
using Riden.Core.Models;
using Riden.Core.Safety;

namespace Riden.Core.Storage;

public sealed class AppSettings
{
    public string LastPort { get; set; } = "";
    public int LastBaud { get; set; } = 115200;
    public int LastAddress { get; set; } = 1;
    public double VoltageScaleMax { get; set; } = 61.0;
    public double CurrentScaleMax { get; set; } = 12.1;
    public bool ShowVoltage { get; set; } = true;
    public bool ShowCurrent { get; set; } = true;
    public bool StartWithSimulator { get; set; }
    public SafetySettings Safety { get; set; } = new();
    public Guid? ActiveBatteryProfileId { get; set; }
}

public static class AppDataStore
{
    public static string DirectoryPath
    {
        get
        {
            // Optional portable/test override. When unset, data lives under LocalAppData.
            var overridden = Environment.GetEnvironmentVariable("DC_POWER_CONTROLLER_DATA_DIR");
            return !string.IsNullOrWhiteSpace(overridden)
                ? overridden
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DC-PowerController");
        }
    }

    public static string SettingsPath => Path.Combine(DirectoryPath, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static AppSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void SaveSettings(AppSettings settings)
    {
        System.IO.Directory.CreateDirectory(DirectoryPath);
        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions), new UTF8Encoding(false));
        File.Move(temp, SettingsPath, true);
    }
}

public static class CsvExporter
{
    public static void WriteSamples(TextWriter writer, IEnumerable<SampleRecord> samples)
    {
        writer.WriteLine("ReadNumber,Timestamp,SetVoltage_V,SetCurrent_A,OutputVoltage_V,OutputCurrent_A,OutputPower_W,InputVoltage_V,SystemTemperature_C,Regulation,Protection,OutputEnabled,BatteryAh,BatteryWh,BatteryConnected,BatteryVoltage_V,BatteryTemperature_C");
        foreach (var s in samples)
        {
            writer.Write(s.ReadNumber.ToString(CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(Escape(s.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)));
            writer.Write(',');
            writer.Write(s.SetVoltage.ToString("F4", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(s.SetCurrent.ToString("F4", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(s.OutputVoltage.ToString("F4", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(s.OutputCurrent.ToString("F4", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(s.OutputPower.ToString("F4", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(s.InputVoltage.ToString("F2", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(s.SystemTemperatureC.ToString("F0", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(s.Regulation);
            writer.Write(',');
            writer.Write(s.Protection);
            writer.Write(',');
            writer.Write(s.OutputEnabled ? "1" : "0");
            writer.Write(',');
            writer.Write(s.BatteryAh.ToString("F3", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(s.BatteryWh.ToString("F3", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(s.BatteryConnected ? "1" : "0");
            writer.Write(',');
            writer.Write(s.BatteryVoltage.ToString("F2", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.WriteLine(s.BatteryTemperatureC.HasValue
                ? s.BatteryTemperatureC.Value.ToString("F0", CultureInfo.InvariantCulture)
                : "");
        }
    }

    public static void WriteProgram(TextWriter writer, IEnumerable<ProgramStep> steps)
    {
        writer.WriteLine("Number,Voltage_V,Current_A,DelayMilliseconds");
        foreach (var step in steps)
        {
            writer.Write(step.Number.ToString(CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(step.Voltage.ToString("F4", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(step.Current.ToString("F4", CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.WriteLine(step.DelayMilliseconds.ToString(CultureInfo.InvariantCulture));
        }
    }

    public static List<ProgramStep> ReadProgram(TextReader reader)
    {
        var result = new List<ProgramStep>();
        var header = reader.ReadLine();
        if (header is null) return result;
        string? line;
        var number = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = SplitCsvLine(line);
            if (fields.Count < 4) continue;
            if (!double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var volts)) continue;
            if (!double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var amps)) continue;
            if (!int.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var delay)) continue;
            number++;
            result.Add(new ProgramStep(number, volts, amps, Math.Clamp(delay, 0, 3_600_000)));
        }
        return result;
    }

    private static string Escape(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static List<string> SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                    else inQuotes = false;
                }
                else current.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { fields.Add(current.ToString()); current.Clear(); }
            else current.Append(c);
        }
        fields.Add(current.ToString());
        return fields;
    }
}
