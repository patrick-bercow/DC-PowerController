using Riden.Core.Models;
using Riden.Core.Profiles;
using Riden.Core.Safety;
using Riden.Core.Sessions;

namespace Riden.Core.Tests;

public class SafetyAndSessionTests
{
    [Fact]
    public void SafetyGuard_BlocksViolationsAndAllowsSafeSetpoint()
    {
        var settings = new SafetySettings
        {
            MaxVoltageVolts = 30,
            MaxCurrentAmps = 3,
            MaxPowerWatts = 75,
            CheckInputHeadroom = true,
        };
        var safe = SafetyGuard.Evaluate(settings, 24, 2, 32);
        Assert.Empty(safe);

        var violations = SafetyGuard.Evaluate(settings, 40, 4, 32);
        Assert.Contains(violations, v => v.Code == "voltage-limit");
        Assert.Contains(violations, v => v.Code == "current-limit");
        Assert.Contains(violations, v => v.Code == "power-limit");
        Assert.Contains(violations, v => v.Code == "input-headroom");
        Assert.Contains("P≤75 W", SafetyGuard.Summarize(settings));
    }

    [Fact]
    public void SafetyGuard_ZeroLimitsDisablePowerAndTimeChecks()
    {
        var settings = new SafetySettings
        {
            MaxVoltageVolts = 61,
            MaxCurrentAmps = 12.1,
            MaxPowerWatts = 0,
            MaxContinuousOnMinutes = 0,
            CheckInputHeadroom = false,
        };
        Assert.Empty(SafetyGuard.Evaluate(settings, 61, 12.1, 24));
        Assert.Contains("不限", SafetyGuard.Summarize(settings));
    }

    [Fact]
    public void RecipeLibrary_RoundTripsAndSupportsFiltering()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DC-PowerController-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var libraryPath = Path.Combine(dir, "recipes.json");
            var service = new RecipeLibraryService(libraryPath);
            var recipes = new List<Recipe>
            {
                new() { Name = "5 V 逻辑供电", Tags = "logic, bench", Voltage = 5, Current = 1, IsFavorite = true },
                new() { Name = "电机 12 V", Tags = "motor", Voltage = 12, Current = 2 },
                new() { Name = "充电 8.4 V", Tags = "battery", Voltage = 8.4, Current = 1.5 },
            };
            service.Save(recipes);
            var loaded = service.Load();
            Assert.Equal(3, loaded.Count);
            Assert.Equal("5 V 逻辑供电", loaded[0].Name);
            Assert.Equal("logic, bench", loaded[0].Tags);
            Assert.Equal("RD6012P", ProductCatalog.FindByModelId(loaded[0].ModelId)!.Name);

            var filtered = RecipeLibraryService.FilterAndSort(loaded, "motor", favoritesOnly: false);
            Assert.Single(filtered);
            Assert.Equal("电机 12 V", filtered[0].Name);
            var favorites = RecipeLibraryService.FilterAndSort(loaded, "", favoritesOnly: true);
            Assert.Single(favorites);
            Assert.True(favorites[0].IsFavorite);
            Assert.Equal("5 V 逻辑供电", RecipeLibraryService.FilterAndSort(loaded, "", false)[0].Name);

            var exportPath = Path.Combine(dir, "export.json");
            File.Copy(libraryPath, exportPath);
            var imported = service.Import(exportPath);
            Assert.Equal(3, imported.Count);
            Assert.DoesNotContain(imported[0].Id, loaded.Select(r => r.Id));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static SessionRecord MakeSession()
    {
        var start = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var session = new SessionRecord
        {
            Id = Guid.NewGuid(),
            Name = "测试 <script>alert(1)</script> 会话",
            StartedAt = start,
            EndedAt = start.AddSeconds(3),
            DeviceName = "RD6012P",
            SerialNumber = "60120001",
            Firmware = "V1.19",
            ModelId = "60125",
            Operator = "tester",
            Tags = "bench, nightly",
            Notes = "safe report",
        };
        for (var i = 0; i < 3; i++)
        {
            session.Samples.Add(new SampleRecord(
                i + 1, start.AddSeconds(i), 2.0, 0.5, 1.0, 24.0, 2.0, 0.5, 30,
                RegulationMode.ConstantVoltage, ProtectionState.Normal, true, 0.001, 0.002));
        }
        session.Samples[1] = session.Samples[1] with { Protection = ProtectionState.OverCurrent };
        session.Events.Add(new SessionEvent(start, "info", "已连接"));
        session.Events.Add(new SessionEvent(start.AddSeconds(1), "alarm", "OCP 触发"));
        return session;
    }

    [Fact]
    public void SessionStatistics_ComputesDurationPeakEnergyAndAlarmSamples()
    {
        var session = MakeSession();
        var stats = SessionStatisticsCalculator.Calculate(session);
        Assert.Equal(3, stats.SampleCount);
        Assert.Equal(3, stats.DurationSeconds, 4);
        Assert.Equal(1.0, stats.PeakPowerWatts, 4);
        Assert.Equal(0.002, stats.EnergyWh, 4);
        Assert.Equal(1, stats.AlarmSamples);
        Assert.Equal(2, stats.MaxVoltage, 4);
        Assert.Equal(0.5, stats.AverageCurrent, 4);
    }

    [Fact]
    public void SessionStore_RoundTripsSamplesEventsAndUpdatesInfo()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DC-PowerController-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = Path.Combine(dir, "sessions.db");
            var store = new SessionStore(db);
            var session = MakeSession();
            store.SaveSession(session);
            var summaries = store.GetSummaries();
            Assert.Single(summaries);
            Assert.Equal(session.Name, summaries[0].Name);
            Assert.Equal(3, summaries[0].SampleCount);
            Assert.Equal(1, summaries[0].AlarmCount);

            var loaded = store.LoadSession(session.Id);
            Assert.NotNull(loaded);
            Assert.Equal(3, loaded!.Samples.Count);
            Assert.Equal(session.Samples[1], loaded.Samples[1]);
            Assert.Equal(2, loaded.Events.Count);
            Assert.Equal("bench, nightly", loaded.Tags);

            store.UpdateSessionInfo(session.Id, "已重命名", "tester-2", "retagged", "note-2");
            var updated = store.LoadSession(session.Id)!;
            Assert.Equal("已重命名", updated.Name);
            Assert.Equal("tester-2", updated.Operator);

            store.DeleteSession(session.Id);
            Assert.Empty(store.GetSummaries());
            Assert.Null(store.LoadSession(session.Id));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SessionReport_EscapesUserTextAndIncludesSummary()
    {
        var session = MakeSession();
        var html = SessionReportExporter.BuildHtml(session);
        Assert.Contains("<!doctype html>", html);
        Assert.Contains("测试 &lt;script&gt;alert(1)&lt;/script&gt; 会话", html);
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("RD6012P", html);
        Assert.Contains("60120001", html);
        Assert.Contains("采样明细", html);
        Assert.Contains("OCP 触发", html);
        Assert.Contains("输出曲线", html);
    }
}
