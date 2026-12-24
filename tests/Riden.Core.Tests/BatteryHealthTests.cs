using Riden.Core.Analysis;
using Riden.Core.Battery;
using Riden.Core.Models;
using Riden.Core.Sessions;

namespace Riden.Core.Tests;

public class BatteryHealthTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private static BatteryProfile NewProfile(Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Name = "3S 2.5Ah NMC 测试电池",
        Chemistry = "nmc",
        SeriesCells = 3,
        ParallelCells = 1,
        NominalCapacityAh = 2.5,
        ChargeVoltageVolts = 12.6,
        ChargeCurrentAmps = 1.0,
    };

    private static SampleRecord Sample(int i, DateTimeOffset t, double batteryVoltage, bool on, double current, int? temp = 30)
        => new(i + 1, t, on ? batteryVoltage : 0, current, on ? batteryVoltage * current : 0, 24,
            12.6, 1.0, 30, on ? RegulationMode.ConstantCurrent : RegulationMode.ConstantVoltage,
            ProtectionState.Normal, on, 0, 0, batteryVoltage, temp, true);

    private static SessionRecord ChargeSession(
        BatteryProfile profile, Guid id, DateTimeOffset start, double chargeSeconds,
        double startVoltage, double endVoltage, double restSeconds = 0, double restDrop = 0)
    {
        var samples = new List<SampleRecord>();
        var count = (int)Math.Round(chargeSeconds);
        for (var i = 0; i <= count; i++)
        {
            var v = count == 0 ? startVoltage : startVoltage + (endVoltage - startVoltage) * i / count;
            samples.Add(Sample(i, start.AddSeconds(i), v, true, 1.0));
        }
        var restCount = (int)Math.Round(restSeconds);
        var restBase = endVoltage - 0.02;
        for (var r = 1; r <= restCount; r++)
        {
            var v = r <= 120
                ? endVoltage - 0.02 * r / 120.0
                : restBase - restDrop * (r - 120) / Math.Max(1, restCount - 120);
            samples.Add(Sample(samples.Count, start.AddSeconds(count + r), v, false, 0));
        }
        return new SessionRecord
        {
            Id = id,
            Name = $"{profile.Name} · {start:MM-dd HH:mm}",
            StartedAt = start,
            EndedAt = start.AddSeconds(count + restCount),
            DeviceName = "RD6012P",
            SerialNumber = "60120001",
            Firmware = "V1.55",
            ModelId = "60125",
            BatteryProfileId = profile.Id,
            BatteryProfileName = profile.Name,
            Samples = samples,
        };
    }

    [Fact]
    public void BatteryProfileService_RoundTripsAndBuildsDisplaySummary()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DC-PowerController-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var service = new BatteryProfileService(Path.Combine(dir, "battery-profiles.json"));
            var profile = NewProfile();
            service.Save([profile]);
            var loaded = service.Load().Single();
            Assert.Equal(profile.Id, loaded.Id);
            Assert.Equal("nmc", loaded.Chemistry);
            Assert.Equal(3, loaded.SeriesCells);
            Assert.Equal(2.5, loaded.NominalCapacityAh, 6);
            Assert.Contains("NMC", loaded.Subtitle);
            Assert.Contains("3S1P", loaded.Subtitle);
            var copy = loaded.Clone(true);
            Assert.NotEqual(loaded.Id, copy.Id);
            Assert.Equal(loaded.ChargeVoltageVolts, copy.ChargeVoltageVolts, 6);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void BatteryHealth_DetectsNoProgressWithoutBaseline()
    {
        var profile = NewProfile();
        var session = ChargeSession(profile, Guid.NewGuid(), Start, 1200, 11.50, 11.52);
        var result = BatteryHealthAnalyzer.Analyze(session, profile, []);
        Assert.Contains(result.Findings, f => f.Code == "charge-no-progress" && f.Severity == AnalysisSeverity.High);
        Assert.Equal(BatteryHealthStatus.Abnormal, result.Status);
        Assert.Equal(0, result.BaselineCount);
        Assert.True(result.Charge.Present);
        Assert.Equal(1200, result.Charge.DurationSeconds, 3);
    }

    [Fact]
    public void BatteryHealth_BuildsBaselineBeforeComparing()
    {
        var profile = NewProfile();
        var session = ChargeSession(profile, Guid.NewGuid(), Start, 300, 11.0, 12.0);
        var result = BatteryHealthAnalyzer.Analyze(session, profile, []);
        Assert.Equal(BatteryHealthStatus.BaselineBuilding, result.Status);
        Assert.Contains(result.Findings, f => f.Code == "baseline-insufficient");
        Assert.Contains(result.Findings, f => f.Code == "rest-data-insufficient");
        Assert.NotNull(result.Charge.CcSlopeVoltsPerMinutePerAmp);
        Assert.False(result.Rest.Present);
    }

    [Fact]
    public void BatteryHealth_SameBehaviorAsBaselineIsNormal()
    {
        var profile = NewProfile();
        var baseline1 = ChargeSession(profile, Guid.NewGuid(), Start.AddDays(-2), 300, 11.0, 12.0);
        var baseline2 = ChargeSession(profile, Guid.NewGuid(), Start.AddDays(-1), 300, 11.0, 12.0);
        var current = ChargeSession(profile, Guid.NewGuid(), Start, 300, 11.0, 12.0);
        var result = BatteryHealthAnalyzer.Analyze(current, profile, [baseline1, baseline2]);
        Assert.Equal(BatteryHealthStatus.Normal, result.Status);
        Assert.Equal(2, result.BaselineCount);
        Assert.Contains(result.Findings, f => f.Code == "no-battery-concern" && f.Severity == AnalysisSeverity.Good);
        Assert.DoesNotContain(result.Findings, f => f.Severity == AnalysisSeverity.Warning);
    }

    [Fact]
    public void BatteryHealth_FlagsFastVoltageRiseAgainstBaseline()
    {
        var profile = NewProfile();
        var baseline1 = ChargeSession(profile, Guid.NewGuid(), Start.AddDays(-2), 600, 11.0, 12.0);
        var baseline2 = ChargeSession(profile, Guid.NewGuid(), Start.AddDays(-1), 600, 11.0, 12.0);
        var current = ChargeSession(profile, Guid.NewGuid(), Start, 300, 11.0, 12.0);
        var result = BatteryHealthAnalyzer.Analyze(current, profile, [baseline1, baseline2]);
        Assert.Equal(BatteryHealthStatus.Attention, result.Status);
        var fast = Assert.Single(result.Findings, f => f.Code == "charge-fast-rise");
        Assert.Equal(AnalysisSeverity.Warning, fast.Severity);
        Assert.Contains("mV/(min·A)", fast.Evidence);
        // Faster rise over half the time necessarily also fills less charge.
        Assert.Contains(result.Findings, f => f.Code == "charge-amount-low");
    }

    [Fact]
    public void BatteryHealth_FlagsFastVoltageDropAfterCharge()
    {
        var profile = NewProfile();
        var baseline1 = ChargeSession(profile, Guid.NewGuid(), Start.AddDays(-2), 300, 11.5, 12.0, 300, 0.01);
        var baseline2 = ChargeSession(profile, Guid.NewGuid(), Start.AddDays(-1), 300, 11.5, 12.0, 300, 0.01);
        var current = ChargeSession(profile, Guid.NewGuid(), Start, 300, 11.5, 12.0, 300, 0.05);
        var result = BatteryHealthAnalyzer.Analyze(current, profile, [baseline1, baseline2]);
        Assert.Equal(BatteryHealthStatus.Attention, result.Status);
        Assert.True(result.Rest.Present);
        Assert.InRange(result.Rest.DropVolts, 0.049, 0.051);
        Assert.InRange(result.Rest.StableDurationSeconds, 178.9, 180.1);
        var fast = Assert.Single(result.Findings, f => f.Code == "rest-drop-fast");
        Assert.Equal(AnalysisSeverity.Warning, fast.Severity);
        Assert.Contains("V/h", fast.Evidence);
    }

    [Fact]
    public void BatteryHealth_SkipsChargeAmountWhenStartConditionsDiffer()
    {
        var profile = NewProfile();
        var baseline1 = ChargeSession(profile, Guid.NewGuid(), Start.AddDays(-2), 600, 11.0, 12.0);
        var baseline2 = ChargeSession(profile, Guid.NewGuid(), Start.AddDays(-1), 600, 11.0, 12.0);
        // Started much lower (more empty): a lower Ah is expected, so do not call it a capacity warning.
        var current = ChargeSession(profile, Guid.NewGuid(), Start, 300, 10.30, 11.30);
        var result = BatteryHealthAnalyzer.Analyze(current, profile, [baseline1, baseline2]);
        Assert.DoesNotContain(result.Findings, f => f.Code == "charge-amount-low");
    }
}
