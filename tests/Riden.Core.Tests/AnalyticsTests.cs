using Microsoft.Data.Sqlite;
using Riden.Core.Analysis;
using Riden.Core.Models;
using Riden.Core.Profiles;
using Riden.Core.Sessions;

namespace Riden.Core.Tests;

public class AnalyticsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static SampleRecord Sample(
        int index, double vout, double iout, double setV = 5, double setI = 0.5,
        RegulationMode mode = RegulationMode.ConstantVoltage, ProtectionState protection = ProtectionState.Normal,
        bool on = true, double batteryVoltage = 0, int? batteryTemperature = null, bool batteryConnected = false)
        => new(index + 1, Start.AddSeconds(index), vout, iout, vout * iout, 48, setV, setI, 30,
            mode, protection, on, 0, 0, batteryVoltage, batteryTemperature, batteryConnected);

    private static SessionRecord Session(IEnumerable<SampleRecord> samples, string name = "分析测试会话")
    {
        var list = samples.ToList();
        return new SessionRecord
        {
            Name = name,
            StartedAt = Start,
            EndedAt = Start.AddSeconds(Math.Max(0, list.Count - 1)),
            DeviceName = "RD6012P",
            SerialNumber = "60120001",
            Firmware = "V1.19",
            ModelId = "60125",
            Samples = list,
        };
    }

    private static List<SampleRecord> SteadyVoltageRun(double mean = 5.0, double ripple = 0.004)
    {
        var samples = new List<SampleRecord>();
        samples.Add(Sample(0, 0, 0, on: false));
        samples.Add(Sample(1, 0, 0, on: false));
        for (var i = 0; i < 10; i++)
        {
            var v = mean + (i % 2 == 0 ? ripple : -ripple);
            samples.Add(Sample(i + 2, v, 0.5, 5.0, 0.5, RegulationMode.ConstantVoltage));
        }
        return samples;
    }

    [Fact]
    public void TestSpec_RoundTripsInsideRecipeAndClonesIndependently()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DC-PowerController-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var service = new RecipeLibraryService(Path.Combine(dir, "recipes.json"));
            var recipe = new Recipe
            {
                Name = "5 V 逻辑板判定", Voltage = 5, Current = 0.5,
                TestSpec = new SessionTestSpec
                {
                    Enabled = true, VoltageMinVolts = 4.8, VoltageMaxVolts = 5.2,
                    CurrentMinAmps = 0.45, CurrentMaxAmps = 0.55, AllowedProtectionSamples = 0,
                },
            };
            service.Save([recipe]);
            var loaded = service.Load().Single();
            var spec = loaded.TestSpec!;
            Assert.True(spec.Enabled);
            Assert.Equal(4.8, spec.VoltageMinVolts!.Value, 6);
            Assert.Equal(0.55, spec.CurrentMaxAmps!.Value, 6);
            Assert.Contains("V 4.8–5.2 V", loaded.TestSummary);
            Assert.Contains("保护采样 ≤ 0", loaded.TestSummary);

            var copy = loaded.Clone(newIdentity: true);
            spec.VoltageMaxVolts = 5.3;
            Assert.Equal(5.2, copy.TestSpec!.VoltageMaxVolts);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Analyzer_PassesAStableVoltageRunAndComputesCpk()
    {
        var session = Session(SteadyVoltageRun());
        var spec = new SessionTestSpec
        {
            Enabled = true, VoltageMinVolts = 4.8, VoltageMaxVolts = 5.2,
            CurrentMinAmps = 0.45, CurrentMaxAmps = 0.55, AllowedProtectionSamples = 0,
        };
        var result = SessionAnalyzer.Analyze(session, spec);

        Assert.Equal(AnalysisGrade.Normal, result.Grade);
        Assert.Equal(TestVerdict.Passed, result.Test.Verdict);
        Assert.Equal(3, result.Test.Checks.Count);
        Assert.All(result.Test.Checks, check => Assert.True(check.Passed));
        Assert.NotNull(result.Test.VoltageCpk);
        Assert.True(result.Test.VoltageCpk > 10);
        Assert.Equal(8, result.Metrics.SteadySamples);
        Assert.Equal(12, result.Metrics.TotalSamples);
        Assert.InRange(result.Metrics.MeanVoltage, 4.999, 5.001);
        Assert.True(result.Metrics.StdVoltage > 0);
        Assert.Equal(AnalysisSeverity.Good, result.Findings.Single().Severity);
    }

    [Fact]
    public void Analyzer_FailsSpecAndMarksHighSeverityWhenProtectionFires()
    {
        var samples = SteadyVoltageRun();
        samples[7] = samples[7] with { Protection = ProtectionState.OverCurrent, OutputVoltage = 0, OutputCurrent = 0 };
        var spec = new SessionTestSpec
        {
            Enabled = true, VoltageMinVolts = 4.8, VoltageMaxVolts = 5.2,
            CurrentMinAmps = 0.45, CurrentMaxAmps = 0.55, AllowedProtectionSamples = 0,
        };
        var result = SessionAnalyzer.Analyze(Session(samples), spec);

        Assert.Equal(TestVerdict.Failed, result.Test.Verdict);
        Assert.Contains(result.Test.Checks, c => !c.Passed);
        Assert.Contains(result.Findings, f => f.Code == "protection-triggered" && f.Severity == AnalysisSeverity.High);
        Assert.Equal(AnalysisGrade.Abnormal, result.Grade);
        Assert.Equal(1, result.Metrics.ProtectionSamples);
    }

    [Fact]
    public void Analyzer_FlagsSustainedCvVoltageDeviation()
    {
        var samples = new List<SampleRecord> { Sample(0, 0, 0, on: false), Sample(1, 0, 0, on: false) };
        for (var i = 0; i < 10; i++)
        {
            var v = i is >= 2 and <= 5 ? 4.3 : 5.0;
            samples.Add(Sample(i + 2, v, 0.5, 5.0, 0.5, RegulationMode.ConstantVoltage));
        }
        var result = SessionAnalyzer.Analyze(Session(samples));
        var finding = Assert.Single(result.Findings, f => f.Code == "cv-voltage-deviation");
        Assert.Equal(AnalysisSeverity.Warning, finding.Severity);
        Assert.Contains("连续 4 点", finding.Evidence);
        Assert.Equal(AnalysisGrade.Attention, result.Grade);
    }

    [Fact]
    public void Analyzer_ComputesChargeObservationWithoutClaimingSoH()
    {
        var samples = new List<SampleRecord>();
        for (var i = 0; i < 12; i++)
        {
            samples.Add(Sample(i, 12.0 + 0.03 * i, 1.0, 12.6, 1.0, RegulationMode.ConstantCurrent,
                 batteryVoltage: 12.0 + 0.03 * i, batteryTemperature: 28 + i, batteryConnected: true));
        }
        var result = SessionAnalyzer.Analyze(Session(samples));
        var battery = result.Battery;

        Assert.True(battery.HasBatteryData);
        Assert.True(battery.IsChargingObserved);
        Assert.Equal(12, battery.ChargingSamples);
        Assert.Equal(11.0, battery.ChargingDurationSeconds, 4);
        Assert.Equal(11.0 / 3600.0, battery.ChargedAh, 6);
        Assert.Equal(12.0, battery.StartVoltage!.Value, 5);
        Assert.Equal(12.33, battery.EndVoltage!.Value, 5);
        Assert.False(battery.TemperatureElevated);
        Assert.Contains("健康度", battery.Message);
        Assert.Equal("Info", battery.StatusKey);
        Assert.Equal(AnalysisGrade.Normal, result.Grade);

        samples[8] = samples[8] with { BatteryTemperatureC = 50 };
        var warm = SessionAnalyzer.Analyze(Session(samples));
        Assert.True(warm.Battery.TemperatureElevated);
        Assert.Contains(warm.Findings, f => f.Code == "battery-temperature" && f.Severity == AnalysisSeverity.Warning);
        Assert.Equal(AnalysisGrade.Attention, warm.Grade);
    }

    [Fact]
    public void Analyzer_ComparesKeyMetricsWithABaseline()
    {
        var current = SessionAnalyzer.Analyze(Session(SteadyVoltageRun(5.0)));
        var baseline = SessionAnalyzer.Analyze(Session(SteadyVoltageRun(4.5)));
        var comparisons = SessionAnalyzer.Compare(current, baseline);
        var voltage = comparisons.Single(c => c.Key == "mean-voltage");

        Assert.Equal("平均电压", voltage.Label);
        Assert.InRange(voltage.PercentDelta!.Value, 11.0, 11.2);
        Assert.True(voltage.IsNoteworthy);
        Assert.Contains("高于基线", voltage.Assessment);
        Assert.Equal("相同", comparisons.Single(c => c.Key == "protection-samples").Assessment);
    }

    [Fact]
    public void SessionStore_MigratesOldSamplesTableAndRoundTripsBatteryFields()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DC-PowerController-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = Path.Combine(dir, "sessions.db");
            using (var connection = new SqliteConnection($"Data Source={db}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE Sessions (
                        Id TEXT PRIMARY KEY, Name TEXT NOT NULL, StartedAt TEXT NOT NULL, EndedAt TEXT NULL,
                        DeviceName TEXT NOT NULL, SerialNumber TEXT NOT NULL, Firmware TEXT NOT NULL,
                        ModelId TEXT NOT NULL, Operator TEXT NOT NULL, Tags TEXT NOT NULL, Notes TEXT NOT NULL,
                        SampleCount INTEGER NOT NULL, DurationSeconds REAL NOT NULL, PeakPowerWatts REAL NOT NULL,
                        EnergyWh REAL NOT NULL, AlarmCount INTEGER NOT NULL
                    );
                    CREATE TABLE Samples (
                        SessionId TEXT NOT NULL, ReadNumber INTEGER NOT NULL, Timestamp TEXT NOT NULL,
                        SetVoltage REAL NOT NULL, SetCurrent REAL NOT NULL, OutputVoltage REAL NOT NULL,
                        OutputCurrent REAL NOT NULL, OutputPower REAL NOT NULL, InputVoltage REAL NOT NULL,
                        SystemTemperatureC REAL NOT NULL, Regulation INTEGER NOT NULL, Protection INTEGER NOT NULL,
                        OutputEnabled INTEGER NOT NULL, BatteryAh REAL NOT NULL, BatteryWh REAL NOT NULL,
                        PRIMARY KEY (SessionId, ReadNumber)
                    );
                    """;
                command.ExecuteNonQuery();
            }
            var session = Session(
            [
                Sample(0, 12.0, 1.0, 12.6, 1.0, RegulationMode.ConstantCurrent, batteryVoltage: 12.1,
                    batteryTemperature: 31, batteryConnected: true),
            ]);
            var profileId = Guid.NewGuid();
            session.BatteryProfileId = profileId;
            session.BatteryProfileName = "迁移测试电池档案";
            var store = new SessionStore(db);
            store.Initialize();
            store.SaveSession(session);
            store.Initialize();
            var loaded = store.LoadSession(session.Id)!;
            var sample = Assert.Single(loaded.Samples);
            Assert.True(sample.BatteryConnected);
            Assert.Equal(12.1, sample.BatteryVoltage, 6);
            Assert.Equal(31, sample.BatteryTemperatureC);
            Assert.Equal(profileId, loaded.BatteryProfileId);
            Assert.Equal("迁移测试电池档案", loaded.BatteryProfileName);
            Assert.Single(store.LoadSessionsForBatteryProfile(profileId));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
