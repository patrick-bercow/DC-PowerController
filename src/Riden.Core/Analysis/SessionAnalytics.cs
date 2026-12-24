using System.Globalization;
using Riden.Core.Models;
using Riden.Core.Sessions;

namespace Riden.Core.Analysis;

/// <summary>Optional acceptance criteria attached to a recipe and applied to steady output samples.</summary>
public sealed class SessionTestSpec
{
    public bool Enabled { get; set; }
    public double? VoltageMinVolts { get; set; }
    public double? VoltageMaxVolts { get; set; }
    public double? CurrentMinAmps { get; set; }
    public double? CurrentMaxAmps { get; set; }
    public int AllowedProtectionSamples { get; set; }

    public SessionTestSpec Clone() => (SessionTestSpec)MemberwiseClone();

    public string Summary
    {
        get
        {
            if (!Enabled) return "未启用测试判定";
            var parts = new List<string>();
            if (VoltageMinVolts.HasValue || VoltageMaxVolts.HasValue)
            {
                parts.Add(VoltageMinVolts.HasValue && VoltageMaxVolts.HasValue
                    ? $"V {Format(VoltageMinVolts.Value)}–{Format(VoltageMaxVolts.Value)} V"
                    : VoltageMinVolts.HasValue
                        ? $"V ≥ {Format(VoltageMinVolts.Value)} V"
                        : $"V ≤ {Format(VoltageMaxVolts!.Value)} V");
            }
            if (CurrentMinAmps.HasValue || CurrentMaxAmps.HasValue)
            {
                parts.Add(CurrentMinAmps.HasValue && CurrentMaxAmps.HasValue
                    ? $"I {Format(CurrentMinAmps.Value)}–{Format(CurrentMaxAmps.Value)} A"
                    : CurrentMinAmps.HasValue
                        ? $"I ≥ {Format(CurrentMinAmps.Value)} A"
                        : $"I ≤ {Format(CurrentMaxAmps!.Value)} A");
            }
            parts.Add($"保护采样 ≤ {AllowedProtectionSamples} 个");
            return string.Join(" · ", parts);
        }
    }

    private static string Format(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}

public enum AnalysisSeverity
{
    Good,
    Info,
    Warning,
    High,
}

public enum AnalysisGrade
{
    Normal,
    Attention,
    Abnormal,
    Insufficient,
}

public enum TestVerdict
{
    NotConfigured,
    Passed,
    Failed,
    Inconclusive,
}

public sealed record AnalysisFinding(string Code, string Title, string Evidence, AnalysisSeverity Severity);

public sealed record AnalysisCheck(string Name, bool Passed, string ActualText, string CriteriaText, string? CapabilityText);

public sealed record TestEvaluation(
    bool HasSpec,
    TestVerdict Verdict,
    string Detail,
    IReadOnlyList<AnalysisCheck> Checks,
    double? VoltageCpk,
    double? CurrentCpk);

public sealed record SessionMetrics(
    int TotalSamples,
    int OutputEnabledSamples,
    int SteadySamples,
    double DurationSeconds,
    double EnergyWh,
    double MeanVoltage,
    double MinVoltage,
    double MaxVoltage,
    double StdVoltage,
    double MeanCurrent,
    double MinCurrent,
    double MaxCurrent,
    double StdCurrent,
    double MeanPower,
    double PeakPower,
    double MinTemperatureC,
    double MeanTemperatureC,
    double MaxTemperatureC,
    int ProtectionSamples,
    int DistinctSetpoints);

public sealed record BatteryObservation(
    bool HasBatteryData,
    bool IsChargingObserved,
    int ChargingSamples,
    double ChargingDurationSeconds,
    double ChargedAh,
    double ChargedWh,
    double? StartVoltage,
    double? EndVoltage,
    double? MaxTemperatureC,
    string StatusKey,
    string StatusText,
    string Message,
    bool TemperatureElevated,
    bool VoltageFell);

public sealed class SessionAnalysisResult
{
    public Guid SessionId { get; init; }
    public string SessionName { get; init; } = "";
    public SessionMetrics Metrics { get; init; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    public IReadOnlyList<AnalysisFinding> Findings { get; init; } = [];
    public TestEvaluation Test { get; init; } = new(false, TestVerdict.NotConfigured, "", [], null, null);
    public BatteryObservation Battery { get; init; } = new(false, false, 0, 0, 0, 0, null, null, null, "Unavailable", "不可用", "", false, false);
    public AnalysisGrade Grade { get; init; } = AnalysisGrade.Insufficient;
    public string GradeLabel { get; init; } = "数据不足";
    public string GradeDetail { get; init; } = "";
    public string ScopeText { get; init; } = "";
}

public sealed record MetricComparison(
    string Key,
    string Label,
    double CurrentValue,
    double BaselineValue,
    string Unit,
    double? PercentDelta,
    string Assessment,
    bool IsNoteworthy);

/// <summary>
/// Deterministic, explainable analysis over 1 Hz session samples. Rules are intentionally conservative:
/// they surface evidence and never command the power supply. Safety actions remain in the safety layer.
/// </summary>
public static class SessionAnalyzer
{
    public const int StartupSamplesToSkip = 2;
    public const int MinimumSteadySamples = 5;
    public const int SustainedDeviationSamples = 3;
    public const double VoltageToleranceFraction = 0.02;
    public const double VoltageToleranceMinimum = 0.15;
    public const double CurrentToleranceFraction = 0.02;
    public const double CurrentToleranceMinimum = 0.05;
    public const double SystemTemperatureWarningC = 80;
    public const double SignificantTemperatureRiseC = 20;
    public const double BatteryTemperatureWarningC = 45;
    public const double BatteryVoltageDropThreshold = 0.05;
    public const double BatteryChargeCurrentFloor = 0.02;

    public static SessionAnalysisResult Analyze(SessionRecord session, SessionTestSpec? spec = null)
    {
        var all = session.Samples.OrderBy(s => s.Timestamp).ToList();
        var enabled = all.Where(s => s.OutputEnabled).ToList();
        var steady = enabled.Count > StartupSamplesToSkip ? enabled.Skip(StartupSamplesToSkip).ToList() : enabled;
        var summary = SessionStatisticsCalculator.Calculate(session);
        var metrics = ComputeMetrics(all, enabled, steady, summary);
        var findings = new List<AnalysisFinding>();
        var insufficient = all.Count == 0 || steady.Count < MinimumSteadySamples;

        if (all.Count == 0)
        {
            findings.Add(new("no-samples", "没有采样数据", "该会话没有可分析的采样点。", AnalysisSeverity.Warning));
        }
        else if (enabled.Count == 0)
        {
            findings.Add(new("no-output-samples", "没有输出开启的采样", "会话中输出始终关闭，无法分析带载状态。", AnalysisSeverity.Warning));
        }
        else if (steady.Count < MinimumSteadySamples)
        {
            findings.Add(new("insufficient-steady-samples", "稳态样本不足",
                $"仅有 {steady.Count} 个稳态采样（至少需要 {MinimumSteadySamples} 个）；均值、波动和测试判定仅供参考。",
                AnalysisSeverity.Info));
        }

        if (metrics.ProtectionSamples > 0)
        {
            var names = string.Join(" / ", all.Where(s => s.Protection != ProtectionState.Normal)
                .Select(s => ProtectionName(s.Protection)).Distinct());
            var first = all.First(s => s.Protection != ProtectionState.Normal);
            findings.Add(new("protection-triggered", "保护触发",
                $"{names}：{metrics.ProtectionSamples} 个采样，首次 {first.Timestamp.LocalDateTime:HH:mm:ss}。",
                AnalysisSeverity.High));
        }

        if (metrics.DistinctSetpoints > 1)
        {
            findings.Add(new("varying-setpoints", "会话包含多组设定",
                $"稳态窗口内有 {metrics.DistinctSetpoints} 组 V/I 设定；聚合统计只供浏览，步进或扫描会话建议按步骤拆分分析。",
                AnalysisSeverity.Info));
        }

        AddRegulationFindings(steady, findings);
        if (steady.Count >= MinimumSteadySamples && metrics.DistinctSetpoints == 1)
            AddStabilityFinding(steady, findings);
        AddTemperatureFindings(metrics, findings);

        var battery = AnalyzeBattery(all);
        if (battery.TemperatureElevated)
        {
            findings.Add(new("battery-temperature", "电池探头温度偏高",
                $"电池外置探头最高 {battery.MaxTemperatureC:F1}°C（规则提醒阈值 {BatteryTemperatureWarningC:0}°C）。注意散热并核对设备充电截止温度。",
                AnalysisSeverity.Warning));
        }
        if (battery.VoltageFell)
        {
            findings.Add(new("battery-voltage-drop", "充电期间电池电压下降",
                $"充电开始 {battery.StartVoltage:F2} V → 最后 {battery.EndVoltage:F2} V；请核对电池连接、化学体系与设定，确认不是带载压降或误接。",
                AnalysisSeverity.Warning));
        }
        if (findings.Count == 0)
        {
            findings.Add(new("no-rule-hit", "未发现异常规则命中",
                "已检查保护状态、CV/CC 调节偏差、稳态波动、系统温度与电池充电观察。",
                AnalysisSeverity.Good));
        }

        var test = EvaluateTest(steady, metrics, spec);
        var hasHigh = findings.Any(f => f.Severity == AnalysisSeverity.High);
        var hasWarning = findings.Any(f => f.Severity == AnalysisSeverity.Warning);
        var grade = hasHigh
            ? AnalysisGrade.Abnormal
            : hasWarning || test.Verdict == TestVerdict.Failed
                ? AnalysisGrade.Attention
                : insufficient
                    ? AnalysisGrade.Insufficient
                    : AnalysisGrade.Normal;

        var gradeDetail = BuildGradeDetail(grade, findings, test, metrics);
        return new SessionAnalysisResult
        {
            SessionId = session.Id,
            SessionName = session.Name,
            Metrics = metrics,
            Findings = findings,
            Test = test,
            Battery = battery,
            Grade = grade,
            GradeLabel = GradeLabel(grade),
            GradeDetail = gradeDetail,
            ScopeText = $"稳态样本 {steady.Count} / 总采样 {all.Count} · 输出开启后跳过前 {Math.Min(StartupSamplesToSkip, enabled.Count)} 个启动点",
        };
    }

    private static SessionMetrics ComputeMetrics(
        IReadOnlyList<SampleRecord> all, IReadOnlyList<SampleRecord> enabled, IReadOnlyList<SampleRecord> steady,
        SessionStatistics summary)
    {
        var basis = steady.Count > 0 ? steady : all;
        var voltages = basis.Select(s => s.OutputVoltage).ToList();
        var currents = basis.Select(s => s.OutputCurrent).ToList();
        var powers = basis.Select(s => s.OutputPower).ToList();
        var temps = basis.Select(s => s.SystemTemperatureC).ToList();
        var setpoints = steady.Select(s => (Math.Round(s.SetVoltage, 3), Math.Round(s.SetCurrent, 4))).Distinct().Count();
        return new SessionMetrics(
            all.Count,
            enabled.Count,
            steady.Count,
            summary.DurationSeconds,
            summary.EnergyWh,
            voltages.Count > 0 ? voltages.Average() : 0,
            voltages.Count > 0 ? voltages.Min() : 0,
            voltages.Count > 0 ? voltages.Max() : 0,
            StdDev(voltages),
            currents.Count > 0 ? currents.Average() : 0,
            currents.Count > 0 ? currents.Min() : 0,
            currents.Count > 0 ? currents.Max() : 0,
            StdDev(currents),
            powers.Count > 0 ? powers.Average() : 0,
            powers.Count > 0 ? powers.Max() : 0,
            temps.Count > 0 ? temps.Min() : 0,
            temps.Count > 0 ? temps.Average() : 0,
            temps.Count > 0 ? temps.Max() : 0,
            all.Count(s => s.Protection != ProtectionState.Normal),
            setpoints);
    }

    private static void AddRegulationFindings(IReadOnlyList<SampleRecord> steady, List<AnalysisFinding> findings)
    {
        var cvRun = LongestSustainedRun(steady, s =>
            s.Regulation == RegulationMode.ConstantVoltage && s.SetVoltage >= 0.5 &&
            Math.Abs(s.OutputVoltage - s.SetVoltage) > Math.Max(VoltageToleranceMinimum, s.SetVoltage * VoltageToleranceFraction));
        if (cvRun.Length >= SustainedDeviationSamples)
        {
            var first = cvRun.First!;
            var last = cvRun.Last!;
            var total = steady.Count(s =>
                s.Regulation == RegulationMode.ConstantVoltage && s.SetVoltage >= 0.5 &&
                Math.Abs(s.OutputVoltage - s.SetVoltage) > Math.Max(VoltageToleranceMinimum, s.SetVoltage * VoltageToleranceFraction));
            findings.Add(new("cv-voltage-deviation", "CV 稳压偏离设定",
                $"最长连续 {cvRun.Length} 点（共 {total} 点）：{first.Timestamp.LocalDateTime:HH:mm:ss}–{last.Timestamp.LocalDateTime:HH:mm:ss}，输出 {first.OutputVoltage:F3}–{last.OutputVoltage:F3} V，设定 {first.SetVoltage:F3} V（容差 {Math.Max(VoltageToleranceMinimum, first.SetVoltage * VoltageToleranceFraction):F3} V）。",
                AnalysisSeverity.Warning));
        }

        var ccRun = LongestSustainedRun(steady, s =>
            s.Regulation == RegulationMode.ConstantCurrent && s.SetCurrent >= 0.05 &&
            Math.Abs(s.OutputCurrent - s.SetCurrent) > Math.Max(CurrentToleranceMinimum, s.SetCurrent * CurrentToleranceFraction));
        if (ccRun.Length >= SustainedDeviationSamples)
        {
            var first = ccRun.First!;
            var last = ccRun.Last!;
            var total = steady.Count(s =>
                s.Regulation == RegulationMode.ConstantCurrent && s.SetCurrent >= 0.05 &&
                Math.Abs(s.OutputCurrent - s.SetCurrent) > Math.Max(CurrentToleranceMinimum, s.SetCurrent * CurrentToleranceFraction));
            findings.Add(new("cc-current-deviation", "CC 稳流偏离设定",
                $"最长连续 {ccRun.Length} 点（共 {total} 点）：{first.Timestamp.LocalDateTime:HH:mm:ss}–{last.Timestamp.LocalDateTime:HH:mm:ss}，输出 {first.OutputCurrent:F4}–{last.OutputCurrent:F4} A，设定 {first.SetCurrent:F4} A（容差 {Math.Max(CurrentToleranceMinimum, first.SetCurrent * CurrentToleranceFraction):F4} A）。",
                AnalysisSeverity.Warning));
        }
    }

    private static void AddStabilityFinding(IReadOnlyList<SampleRecord> steady, List<AnalysisFinding> findings)
    {
        var cvCount = steady.Count(s => s.Regulation == RegulationMode.ConstantVoltage);
        var ccCount = steady.Count(s => s.Regulation == RegulationMode.ConstantCurrent);
        var majorityCount = Math.Max(cvCount, ccCount);
        if (steady.Count == 0 || majorityCount < steady.Count * 0.9 || majorityCount == 0) return;
        if (cvCount >= ccCount)
        {
            var values = steady.Where(s => s.Regulation == RegulationMode.ConstantVoltage).Select(s => s.OutputVoltage).ToList();
            var mean = values.Average();
            var sd = StdDev(values);
            if (sd > Math.Max(0.02, 0.01 * mean))
            {
                findings.Add(new("cv-voltage-instability", "CV 的输出电压波动偏大",
                    $"稳态电压标准差 {sd:F3} V（均值 {mean:F3} V，相对 {sd / Math.Max(mean, 1e-9):P1}）；若负载稳定，请检查接线与调节状态。",
                    AnalysisSeverity.Warning));
            }
        }
        else
        {
            var values = steady.Where(s => s.Regulation == RegulationMode.ConstantCurrent).Select(s => s.OutputCurrent).ToList();
            var mean = values.Average();
            var sd = StdDev(values);
            if (sd > Math.Max(0.005, 0.02 * mean))
            {
                findings.Add(new("cc-current-instability", "CC 的输出电流波动偏大",
                    $"稳态电流标准差 {sd:F4} A（均值 {mean:F4} A，相对 {sd / Math.Max(mean, 1e-9):P1}）；若负载稳定，请检查接线与调节状态。",
                    AnalysisSeverity.Warning));
            }
        }
    }

    private static void AddTemperatureFindings(SessionMetrics metrics, List<AnalysisFinding> findings)
    {
        if (metrics.MaxTemperatureC >= SystemTemperatureWarningC)
        {
            findings.Add(new("system-temperature-high", "系统温度偏高",
                $"稳态/有效采样峰值 {metrics.MaxTemperatureC:F1}°C（规则提醒阈值 {SystemTemperatureWarningC:0}°C）；请确认散热和负载。",
                AnalysisSeverity.Warning));
        }
        if (metrics.MaxTemperatureC - metrics.MinTemperatureC >= SignificantTemperatureRiseC)
        {
            findings.Add(new("system-temperature-rise", "会话温升明显",
                $"{metrics.MinTemperatureC:F1}°C → {metrics.MaxTemperatureC:F1}°C（+{metrics.MaxTemperatureC - metrics.MinTemperatureC:F1}°C）。",
                AnalysisSeverity.Info));
        }
    }

    private static BatteryObservation AnalyzeBattery(IReadOnlyList<SampleRecord> samples)
    {
        var hasBatteryData = samples.Any(s => s.BatteryConnected);
        static bool IsCharging(SampleRecord s) =>
            s.BatteryConnected && s.OutputEnabled && s.OutputCurrent > BatteryChargeCurrentFloor && s.BatteryVoltage > 0;
        var charging = samples.Where(IsCharging).ToList();
        var chargedAh = 0.0;
        var chargedWh = 0.0;
        var duration = 0.0;
        for (var i = 1; i < samples.Count; i++)
        {
            if (!IsCharging(samples[i - 1]) || !IsCharging(samples[i])) continue;
            var seconds = (samples[i].Timestamp - samples[i - 1].Timestamp).TotalSeconds;
            if (seconds <= 0 || seconds > 5) continue;
            chargedAh += (samples[i - 1].OutputCurrent + samples[i].OutputCurrent) / 2.0 * seconds / 3600.0;
            chargedWh += (samples[i - 1].OutputPower + samples[i].OutputPower) / 2.0 * seconds / 3600.0;
            duration += seconds;
        }
        var startVoltage = charging.Count > 0 ? charging[0].BatteryVoltage : (double?)null;
        var endVoltage = charging.Count > 0 ? charging[^1].BatteryVoltage : (double?)null;
        var temperature = samples.Where(s => s.BatteryConnected && s.BatteryTemperatureC.HasValue)
            .Select(s => s.BatteryTemperatureC!.Value).ToList();
        double? maxTemperature = temperature.Count > 0 ? temperature.Max() : null;
        var temperatureElevated = maxTemperature.HasValue && maxTemperature.Value >= BatteryTemperatureWarningC;
        var voltageFell = startVoltage.HasValue && endVoltage.HasValue && charging.Count >= 3 &&
                          endVoltage.Value < startVoltage.Value - BatteryVoltageDropThreshold;
        var healthCaveat = "单次充电曲线不能判定电池健康度（SoH）；需要已知容量的基准、受控充放电与内阻/温度趋势。";

        if (!hasBatteryData)
        {
            return new BatteryObservation(false, false, charging.Count, duration, chargedAh, chargedWh, null, null, null,
                "Unavailable", "未检测到电池遥测", "本会话没有电池端子遥测（可能是 1.2 旧记录，或未使用电池充电端子）。" + healthCaveat,
                false, false);
        }
        if (charging.Count == 0 || duration < 1)
        {
            return new BatteryObservation(true, false, charging.Count, duration, 0, 0, null, null, maxTemperature,
                "Info", "未检测到持续充电电流", "电池端子已连接，但本会话没有持续充电电流。请确认输出已开启、设定电流大于 0 且电池线连接正确。" + healthCaveat,
                temperatureElevated, false);
        }

        var statusKey = temperatureElevated || voltageFell ? "Warning" : duration >= 30 ? "Good" : "Info";
        var statusText = statusKey switch
        {
            "Warning" => "充电观察：需关注",
            "Good" => "充电观察：趋势可供参考",
            _ => "充电观察：样本较短",
        };
        var detail = $"本次充电观察 {duration:F0} 秒，充入 {chargedAh:F4} Ah / {chargedWh:F4} Wh；电池电压 {startVoltage:F2} → {endVoltage:F2} V";
        if (maxTemperature.HasValue) detail += $"，外置探头最高 {maxTemperature.Value:F1}°C";
        detail += "。";
        return new BatteryObservation(true, true, charging.Count, duration, chargedAh, chargedWh,
            startVoltage, endVoltage, maxTemperature, statusKey, statusText, detail + healthCaveat,
            temperatureElevated, voltageFell);
    }

    private static TestEvaluation EvaluateTest(IReadOnlyList<SampleRecord> steady, SessionMetrics metrics, SessionTestSpec? spec)
    {
        if (spec is null || !spec.Enabled)
            return new(false, TestVerdict.NotConfigured, "未选择带测试规格的配方；本页只进行统计与异常观察，不做 Pass/Fail 判定。", [], null, null);
        if (steady.Count < MinimumSteadySamples)
            return new(true, TestVerdict.Inconclusive,
                $"稳态采样仅有 {steady.Count} 个（至少需要 {MinimumSteadySamples} 个），无法可靠判定。", [], null, null);

        var checks = new List<AnalysisCheck>();
        double? cpkV = null;
        double? cpkI = null;
        if (spec.VoltageMinVolts.HasValue || spec.VoltageMaxVolts.HasValue)
        {
            var values = steady.Select(s => s.OutputVoltage).ToList();
            var min = spec.VoltageMinVolts ?? double.NegativeInfinity;
            var max = spec.VoltageMaxVolts ?? double.PositiveInfinity;
            var outCount = values.Count(v => v < min - 1e-9 || v > max + 1e-9);
            cpkV = spec.VoltageMinVolts.HasValue && spec.VoltageMaxVolts.HasValue
                ? Cpk(values, spec.VoltageMinVolts.Value, spec.VoltageMaxVolts.Value)
                : null;
            checks.Add(new("voltage", outCount == 0,
                $"{values.Min():F3}–{values.Max():F3} V（均值 {values.Average():F3} V）",
                FormatRange(spec.VoltageMinVolts, spec.VoltageMaxVolts, "V", "F3"),
                cpkV.HasValue ? $"Cpk {cpkV.Value:F2}" : null));
        }
        if (spec.CurrentMinAmps.HasValue || spec.CurrentMaxAmps.HasValue)
        {
            var values = steady.Select(s => s.OutputCurrent).ToList();
            var min = spec.CurrentMinAmps ?? double.NegativeInfinity;
            var max = spec.CurrentMaxAmps ?? double.PositiveInfinity;
            var outCount = values.Count(v => v < min - 1e-9 || v > max + 1e-9);
            cpkI = spec.CurrentMinAmps.HasValue && spec.CurrentMaxAmps.HasValue
                ? Cpk(values, spec.CurrentMinAmps.Value, spec.CurrentMaxAmps.Value)
                : null;
            checks.Add(new("current", outCount == 0,
                $"{values.Min():F4}–{values.Max():F4} A（均值 {values.Average():F4} A）",
                FormatRange(spec.CurrentMinAmps, spec.CurrentMaxAmps, "A", "F4"),
                cpkI.HasValue ? $"Cpk {cpkI.Value:F2}" : null));
        }
        checks.Add(new("protection", metrics.ProtectionSamples <= spec.AllowedProtectionSamples,
            $"{metrics.ProtectionSamples} 个", $"≤ {spec.AllowedProtectionSamples} 个", null));

        var failed = checks.Count(c => !c.Passed);
        return new(true, failed == 0 ? TestVerdict.Passed : TestVerdict.Failed,
            failed == 0 ? $"全部 {checks.Count} 项通过 · 稳态样本 {steady.Count} 个" : $"未通过 {failed} / {checks.Count} 项 · 稳态样本 {steady.Count} 个",
            checks, cpkV, cpkI);
    }

    private static double? Cpk(IReadOnlyList<double> values, double lower, double upper)
    {
        var sd = StdDev(values);
        if (values.Count == 0 || sd < 1e-12) return null;
        var mean = values.Average();
        return Math.Min((upper - mean) / (3 * sd), (mean - lower) / (3 * sd));
    }

    private static string FormatRange(double? min, double? max, string unit, string format)
    {
        if (min.HasValue && max.HasValue)
            return $"{min.Value.ToString(format, CultureInfo.InvariantCulture)}–{max.Value.ToString(format, CultureInfo.InvariantCulture)} {unit}";
        if (min.HasValue) return $"≥ {min.Value.ToString(format, CultureInfo.InvariantCulture)} {unit}";
        return $"≤ {max!.Value.ToString(format, CultureInfo.InvariantCulture)} {unit}";
    }

    public static IReadOnlyList<MetricComparison> Compare(SessionAnalysisResult current, SessionAnalysisResult baseline)
    {
        var a = current.Metrics;
        var b = baseline.Metrics;
        return
        [
            CompareValue("mean-voltage", "平均电压", a.MeanVoltage, b.MeanVoltage, "V", "F3"),
            CompareValue("mean-current", "平均电流", a.MeanCurrent, b.MeanCurrent, "A", "F4"),
            CompareValue("peak-power", "峰值功率", a.PeakPower, b.PeakPower, "W", "F3"),
            CompareValue("energy", "累计能量", a.EnergyWh, b.EnergyWh, "Wh", "F3"),
            CompareValue("max-temperature", "系统温度峰值", a.MaxTemperatureC, b.MaxTemperatureC, "°C", "F1"),
            CompareCount("protection-samples", "保护采样", a.ProtectionSamples, b.ProtectionSamples),
        ];
    }

    private static MetricComparison CompareValue(
        string key, string label, double current, double baseline, string unit, string format)
    {
        double? percent = Math.Abs(baseline) > 1e-12 ? (current - baseline) / Math.Abs(baseline) * 100.0 : null;
        var noteworthy = percent.HasValue ? Math.Abs(percent.Value) >= 5 : Math.Abs(current) > 1e-9;
        string assessment;
        if (!percent.HasValue)
            assessment = noteworthy ? "基线为 0，当前有值" : "接近基线";
        else
            assessment = noteworthy ? $"{(percent > 0 ? "高于" : "低于")}基线 {Math.Abs(percent.Value):0.0}%" : "接近基线";
        return new(key, label, current, baseline, unit, percent, assessment, noteworthy);
    }

    private static MetricComparison CompareCount(string key, string label, int current, int baseline)
    {
        var delta = current - baseline;
        var assessment = delta == 0 ? "相同" : delta > 0 ? $"比基线多 {delta} 个" : $"比基线少 {-delta} 个";
        return new(key, label, current, baseline, "个", null, assessment, delta != 0);
    }

    private static string BuildGradeDetail(
        AnalysisGrade grade, IReadOnlyList<AnalysisFinding> findings, TestEvaluation test, SessionMetrics metrics)
    {
        var attention = findings.Count(f => f.Severity is AnalysisSeverity.Warning or AnalysisSeverity.High);
        return grade switch
        {
            AnalysisGrade.Normal => (test.Verdict == TestVerdict.Passed ? "测试判定通过 · " : "") +
                                    (findings.Any(f => f.Severity == AnalysisSeverity.Info)
                                        ? $"提示 {findings.Count(f => f.Severity == AnalysisSeverity.Info)} 项 · 无警告或高风险"
                                        : "未发现异常规则命中"),
            AnalysisGrade.Attention => $"{attention} 项需关注" + (test.Verdict == TestVerdict.Failed ? " · 测试判定未通过" : "") + $" · 保护采样 {metrics.ProtectionSamples} 个",
            AnalysisGrade.Abnormal => $"高风险发现 {findings.Count(f => f.Severity == AnalysisSeverity.High)} 项 · 请核对下方证据",
            _ => $"稳态样本 {metrics.SteadySamples} 个，不足以形成可靠结论",
        };
    }

    private static string GradeLabel(AnalysisGrade grade) => grade switch
    {
        AnalysisGrade.Normal => "正常",
        AnalysisGrade.Attention => "需关注",
        AnalysisGrade.Abnormal => "异常",
        _ => "数据不足",
    };

    private static (int Length, SampleRecord? First, SampleRecord? Last) LongestSustainedRun(
        IReadOnlyList<SampleRecord> samples, Func<SampleRecord, bool> predicate)
    {
        var best = 0;
        var bestFirst = -1;
        var bestLast = -1;
        var runStart = -1;
        for (var i = 0; i < samples.Count; i++)
        {
            if (predicate(samples[i]))
            {
                if (runStart < 0) runStart = i;
                var length = i - runStart + 1;
                if (length > best)
                {
                    best = length;
                    bestFirst = runStart;
                    bestLast = i;
                }
            }
            else
            {
                runStart = -1;
            }
        }
        return best == 0 ? (0, null, null) : (best, samples[bestFirst], samples[bestLast]);
    }

    private static double StdDev(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var mean = values.Average();
        return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Count);
    }

    private static string ProtectionName(ProtectionState state) => state switch
    {
        ProtectionState.OverVoltage => "OVP 过压",
        ProtectionState.OverCurrent => "OCP 过流",
        ProtectionState.OverTemperature => "OTP 过温",
        _ => "保护",
    };
}
