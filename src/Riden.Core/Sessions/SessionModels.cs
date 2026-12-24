using Riden.Core.Models;

namespace Riden.Core.Sessions;

public sealed class SessionRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? EndedAt { get; set; }
    public string DeviceName { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string Operator { get; set; } = "";
    public string Tags { get; set; } = "";
    public string Notes { get; set; } = "";
    public Guid? BatteryProfileId { get; set; }
    public string BatteryProfileName { get; set; } = "";
    public List<SampleRecord> Samples { get; set; } = [];
    public List<SessionEvent> Events { get; set; } = [];

    public SessionRecord CloneSnapshot()
    {
        return new SessionRecord
        {
            Id = Id,
            Name = Name,
            StartedAt = StartedAt,
            EndedAt = EndedAt,
            DeviceName = DeviceName,
            SerialNumber = SerialNumber,
            Firmware = Firmware,
            ModelId = ModelId,
            Operator = Operator,
            Tags = Tags,
            Notes = Notes,
            BatteryProfileId = BatteryProfileId,
            BatteryProfileName = BatteryProfileName,
            Samples = [.. Samples],
            Events = [.. Events],
        };
    }
}

public sealed record SessionEvent(DateTimeOffset Timestamp, string Kind, string Message);

public sealed record SessionSummary(
    Guid Id,
    string Name,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string DeviceName,
    string SerialNumber,
    string Firmware,
    string Operator,
    string Tags,
    string Notes,
    int SampleCount,
    double DurationSeconds,
    double PeakPowerWatts,
    double EnergyWh,
    int AlarmCount);

public sealed record SessionStatistics(
    int SampleCount,
    double DurationSeconds,
    double PeakPowerWatts,
    double EnergyWh,
    int AlarmSamples,
    double MinVoltage,
    double MaxVoltage,
    double AverageVoltage,
    double MinCurrent,
    double MaxCurrent,
    double AverageCurrent,
    double AveragePower);

public static class SessionStatisticsCalculator
{
    public static SessionStatistics Calculate(SessionRecord session)
    {
        var samples = session.Samples;
        if (samples.Count == 0)
            return new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        var end = session.EndedAt ?? samples[^1].Timestamp;
        var duration = Math.Max(0, (end - session.StartedAt).TotalSeconds);
        var peakPower = samples.Max(s => s.OutputPower);
        var energyWh = ComputeEnergyWh(samples);
        var alarmSamples = samples.Count(s => s.Protection != ProtectionState.Normal);
        return new SessionStatistics(
            samples.Count,
            duration,
            peakPower,
            energyWh,
            alarmSamples,
            samples.Min(s => s.OutputVoltage),
            samples.Max(s => s.OutputVoltage),
            samples.Average(s => s.OutputVoltage),
            samples.Min(s => s.OutputCurrent),
            samples.Max(s => s.OutputCurrent),
            samples.Average(s => s.OutputCurrent),
            samples.Average(s => s.OutputPower));
    }

    private static double ComputeEnergyWh(IReadOnlyList<SampleRecord> samples)
    {
        var deviceWh = samples.LastOrDefault(s => s.BatteryWh > 0)?.BatteryWh ?? 0;
        if (deviceWh > 0) return deviceWh;
        double integrated = 0;
        for (var i = 1; i < samples.Count; i++)
        {
            var seconds = Math.Max(0, (samples[i].Timestamp - samples[i - 1].Timestamp).TotalSeconds);
            integrated += samples[i].OutputPower * seconds / 3600.0;
        }
        return integrated;
    }
}
