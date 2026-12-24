using System.Globalization;
using Riden.Core.Analysis;
using Riden.Core.Models;
using Riden.Core.Sessions;

namespace Riden.Core.Battery;

public enum BatteryHealthStatus
{
    Insufficient,
    BaselineBuilding,
    Normal,
    Attention,
    Abnormal,
}

public sealed record BatteryChargeMetrics(
    bool Present,
    int Samples,
    double DurationSeconds,
    double StartVoltageVolts,
    double EndVoltageVolts,
    double ChargedAh,
    double ChargedWh,
    double MeanChargeCurrentAmps,
    double? CcSlopeVoltsPerMinute,
    double? CcSlopeVoltsPerMinutePerAmp,
    int CcSamples,
    double CcDurationSeconds,
    double CvDurationSeconds,
    double? TimeToCvSeconds,
    double? MaxBatteryTemperatureC)
{
    public static BatteryChargeMetrics Empty { get; } = new(false, 0, 0, 0, 0, 0, 0, 0, null, null, 0, 0, 0, null, null);
    public double DeltaVoltage => EndVoltageVolts - StartVoltageVolts;
}

public sealed record BatteryRestMetrics(
    bool Present,
    double RawDurationSeconds,
    double StableDurationSeconds,
    double StartVoltageVolts,
    double EndVoltageVolts,
    double DropVolts,
    double DropVoltsPerHour,
    int Samples)
{
    public static BatteryRestMetrics Empty { get; } = new(false, 0, 0, 0, 0, 0, 0, 0);
}

public sealed class BatteryEvaluation
{
    public Guid SessionId { get; init; }
    public string SessionName { get; init; } = "";
    public Guid ProfileId { get; init; }
    public string ProfileName { get; init; } = "";
    public BatteryChargeMetrics Charge { get; init; } = BatteryChargeMetrics.Empty;
    public BatteryRestMetrics Rest { get; init; } = BatteryRestMetrics.Empty;
    public IReadOnlyList<AnalysisFinding> Findings { get; init; } = [];
    public int BaselineCount { get; init; }
    public int BaselineRequired { get; init; } = BatteryHealthAnalyzer.BaselineRequired;
    public string BaselineText { get; init; } = "";
    public BatteryHealthStatus Status { get; init; } = BatteryHealthStatus.Insufficient;
    public string StatusLabel { get; init; } = "数据不足";
    public string StatusDetail { get; init; } = "";
}

/// <summary>
/// Behavioral battery screening from charge voltage / current / temperature and post-charge rest voltage.
/// It compares the pack with its own earliest reference charges for the same profile. This is a screening
/// aid, not a SoH or internal-resistance instrument; it never commands the power supply.
/// </summary>
public static class BatteryHealthAnalyzer
{
    public const int BaselineRequired = 2;
    public const int MaxBaselineSessions = 3;
    public const double ChargeCurrentFloor = 0.02;
    public const double NoProgressWindowSeconds = 600;
    public const double NoProgressWindowLifepo4Seconds = 1800;
    public const double NoProgressMinimumRiseVolts = 0.05;
    public const double ChargeVoltageDropThreshold = 0.05;
    public const double FastRiseThreshold = 1.25;
    public const double FastRestDropThreshold = 1.5;
    public const double FastRestDropMinimumDelta = 0.02;
    public const double LowChargeAmountRatio = 0.80;
    public const double LowChargeStartVoltageWindow = 0.25;
    public const double RestRelaxationSeconds = 120;
    public const double RestMinimumStableSeconds = 60;

    public static BatteryEvaluation Analyze(SessionRecord session, BatteryProfile profile, IEnumerable<SessionRecord>? history)
    {
        var samples = session.Samples.OrderBy(s => s.Timestamp).ToList();
        var (charge, rest) = Compute(samples);
        var findings = new List<AnalysisFinding>();
        if (!charge.Present)
        {
            return new BatteryEvaluation
            {
                SessionId = session.Id,
                SessionName = session.Name,
                ProfileId = profile.Id,
                ProfileName = profile.Name,
                Charge = charge,
                Rest = rest,
                Findings = [new("no-charge-data", "没有充电观察数据",
                    "本会话没有检测到持续的电池充电电流。请确认电池已接在充电端子上、输出已开启且已进入充电。",
                    AnalysisSeverity.Info)],
                Status = BatteryHealthStatus.Insufficient,
                StatusLabel = "缺少充电数据",
                StatusDetail = "连接电池并开始充电后，至少收集一段有效充电会话再评估。",
                BaselineText = "尚无可用历史基线",
            };
        }

        if (IsNoProgress(charge, profile))
        {
            findings.Add(new("charge-no-progress", "充电无进展",
                $"已持续充电 {charge.DurationSeconds / 60.0:F0} 分钟，平均充电电流 {charge.MeanChargeCurrentAmps:F3} A；电池电压仅从 {charge.StartVoltageVolts:F2} V 到 {charge.EndVoltageVolts:F2} V（+{charge.DeltaVoltage:F2} V），仍明显低于档案充电上限 {profile.ChargeVoltageVolts:F2} V。请先检查连接/电流，若确认有电流则可能电池自放电或内部异常。",
                AnalysisSeverity.High));
        }
        if (IsChargeVoltageFalling(charge))
        {
            findings.Add(new("charge-voltage-fall", "充电期间电池电压下降",
                $"充电 {charge.DurationSeconds:F0} 秒内电池电压从 {charge.StartVoltageVolts:F2} V 下降到 {charge.EndVoltageVolts:F2} V（−{charge.StartVoltageVolts - charge.EndVoltageVolts:F2} V）。可能是误接、带载或电池异常，请先核对。",
                AnalysisSeverity.High));
        }

        // Baseline sessions are the earliest valid charging sessions for this same profile.
        var baselinePool = (history ?? [])
            .Where(h => h.Id != session.Id && h.BatteryProfileId == profile.Id)
            .OrderBy(h => h.StartedAt)
            .Select(h => new { Session = h, Metrics = Compute(h.Samples.OrderBy(s => s.Timestamp).ToList()) })
            .Where(x => x.Metrics.ChargeMetrics.Present && x.Metrics.ChargeMetrics.DurationSeconds >= 30 &&
                        !IsNoProgress(x.Metrics.ChargeMetrics, profile) && !IsChargeVoltageFalling(x.Metrics.ChargeMetrics))
            .Take(MaxBaselineSessions)
            .ToList();
        var baselineCount = baselinePool.Count;
        var baselineText = baselineCount == 0
            ? "尚无历史基线（需要 2 次同档案有效充电）"
            : $"参考基线：{baselineCount} 次同档案充电（{baselinePool[0].Session.StartedAt.LocalDateTime:MM-dd HH:mm} → {baselinePool[^1].Session.StartedAt.LocalDateTime:MM-dd HH:mm}）";

        var slopeBaselines = baselinePool
            .Where(x => x.Metrics.ChargeMetrics.CcSlopeVoltsPerMinutePerAmp.HasValue)
            .Select(x => x.Metrics.ChargeMetrics.CcSlopeVoltsPerMinutePerAmp!.Value).ToList();
        var restBaselines = baselinePool
            .Where(x => x.Metrics.RestMetrics.Present)
            .Select(x => x.Metrics.RestMetrics.DropVoltsPerHour).ToList();
        var baselineBuilding = baselineCount < BaselineRequired;

        if (charge.CcSlopeVoltsPerMinutePerAmp.HasValue && slopeBaselines.Count >= BaselineRequired)
        {
            var median = Median(slopeBaselines);
            var slope = charge.CcSlopeVoltsPerMinutePerAmp.Value;
            if (median > 0 && slope > median * FastRiseThreshold)
            {
                findings.Add(new("charge-fast-rise", "充电升压速度偏快",
                    $"CC 段升压速度 {slope * 1000:F1} mV/(min·A)，基线中位数 {median * 1000:F1}，约高 {(slope - median) / median * 100:F0}%。请确认起始电压、温度与充电电流相近；若相近，可能是有效容量下降或内阻升高的表现。",
                    AnalysisSeverity.Warning));
            }
        }
        else if (charge.CcSlopeVoltsPerMinutePerAmp.HasValue && slopeBaselines.Count < BaselineRequired)
        {
            baselineBuilding = true;
            findings.Add(new("baseline-slope-insufficient", "升压速度基线不足",
                $"含 CC 升压数据的同档案基线仅 {slopeBaselines.Count}/{BaselineRequired} 次。先积累正常充电基线，再比较快升压。",
                AnalysisSeverity.Info));
        }

        if (baselineCount >= BaselineRequired)
        {
            var medianAh = Median(baselinePool.Select(x => x.Metrics.ChargeMetrics.ChargedAh).ToList());
            var medianStart = Median(baselinePool.Select(x => x.Metrics.ChargeMetrics.StartVoltageVolts).ToList());
            if (medianAh > 0.001 && charge.ChargedAh < medianAh * LowChargeAmountRatio &&
                charge.StartVoltageVolts >= medianStart - LowChargeStartVoltageWindow)
            {
                findings.Add(new("charge-amount-low", "充入容量偏少",
                    $"本次充电积分 {charge.ChargedAh:F4} Ah，基线中位数 {medianAh:F4} Ah（−{(medianAh - charge.ChargedAh) / medianAh * 100:F0}%）；起始电压 {charge.StartVoltageVolts:F2} V，基线起始中位数 {medianStart:F2} V。相近起始条件下出现这种差异时，可能是可用容量下降或充电提前结束。",
                    AnalysisSeverity.Warning));
            }
        }

        if (rest.Present && restBaselines.Count >= BaselineRequired)
        {
            var medianDrop = Median(restBaselines);
            var threshold = medianDrop + Math.Max(FastRestDropMinimumDelta, Math.Abs(medianDrop) * 0.5);
            if (rest.DropVoltsPerHour > threshold)
            {
                findings.Add(new("rest-drop-fast", "充电后电压下降偏快",
                    $"充电后静置稳定期 {rest.StableDurationSeconds:F0} 秒，电压 {rest.StartVoltageVolts:F2} → {rest.EndVoltageVolts:F2} V（按 {rest.DropVoltsPerHour:F2} V/h）；同档案基线中位数 {medianDrop:F2} V/h。若起始电压、温度和静置时长相近，可能表示容量衰减或自放电偏高。",
                    AnalysisSeverity.Warning));
            }
        }
        else if (rest.Present && restBaselines.Count < BaselineRequired)
        {
            baselineBuilding = true;
            findings.Add(new("baseline-rest-insufficient", "静置压降基线不足",
                $"含充电后静置数据的同档案基线仅 {restBaselines.Count}/{BaselineRequired} 次。先积累包含“充电结束 → 保持连接至少 3 分钟”的基线。",
                AnalysisSeverity.Info));
        }
        else if (!rest.Present)
        {
            findings.Add(new("rest-data-insufficient", "缺少充电后静置数据",
                $"需要在充电结束、输出关闭后保持电池与设备连接并继续记录至少 {RestRelaxationSeconds + RestMinimumStableSeconds:0} 秒（前 {RestRelaxationSeconds:0} 秒为极化缓冲，不计入比较），才能评估“充完掉电快”。",
                AnalysisSeverity.Info));
        }

        if (baselineCount < BaselineRequired)
        {
            baselineBuilding = true;
            findings.Add(new("baseline-insufficient", "电池档案历史基线不足",
                $"当前只有 {baselineCount}/{BaselineRequired} 次同档案有效充电。前 {BaselineRequired} 次正常充电作为参考基线；基线不足时只报告“充电无进展/电压下降”这类绝对异常，不判断快升压或掉电快。",
                AnalysisSeverity.Info));
        }

        var hasHigh = findings.Any(f => f.Severity == AnalysisSeverity.High);
        var warnings = findings.Where(f => f.Severity == AnalysisSeverity.Warning).ToList();
        var status = hasHigh
            ? BatteryHealthStatus.Abnormal
            : warnings.Count > 0
                ? BatteryHealthStatus.Attention
                : baselineBuilding
                    ? BatteryHealthStatus.BaselineBuilding
                    : BatteryHealthStatus.Normal;
        if (status == BatteryHealthStatus.Normal)
        {
            findings.Add(new("no-battery-concern", "未见明显充电异常",
                rest.Present
                    ? "本次 CC 升压速度、充入容量与充电后静置压降均未明显偏离同档案历史基线。"
                    : "本次 CC 升压速度与充入容量未明显偏离同档案历史基线；因缺少充电后静置数据，未评估“充完掉电快”。",
                AnalysisSeverity.Good));
        }

        var label = status switch
        {
            BatteryHealthStatus.Abnormal => "异常",
            BatteryHealthStatus.Attention => "需关注",
            BatteryHealthStatus.BaselineBuilding => "建立基线中",
            BatteryHealthStatus.Normal => "未见明显异常",
            _ => "数据不足",
        };
        var detail = status switch
        {
            BatteryHealthStatus.Abnormal => string.Join("；", findings.Where(f => f.Severity == AnalysisSeverity.High).Select(f => f.Title)) + "。先核对连接/设定，再考虑电池异常。",
            BatteryHealthStatus.Attention => string.Join("；", warnings.Select(f => f.Title)) + "。对比需满足相近起始电压、温度和充电电流；如有疑虑，做受控容量测试。",
            BatteryHealthStatus.BaselineBuilding => baselineCount < BaselineRequired
                ? $"已完成 {baselineCount}/{BaselineRequired} 次同档案有效基线充电；继续积累基线后才会判断快升压与掉电快。"
                : "已有同档案有效基线，但某些指标仍缺少可比数据（CC 升压或充电后静置）；继续积累完整充电会话。",
            BatteryHealthStatus.Normal => "本次充电行为与同档案历史基线相近；这是行为趋势筛查，不是容量检测或 SoH 诊断。",
            _ => "数据不足，无法评估。",
        };

        return new BatteryEvaluation
        {
            SessionId = session.Id,
            SessionName = session.Name,
            ProfileId = profile.Id,
            ProfileName = profile.Name,
            Charge = charge,
            Rest = rest,
            Findings = findings,
            BaselineCount = baselineCount,
            BaselineText = baselineText,
            Status = status,
            StatusLabel = label,
            StatusDetail = detail,
        };
    }

    public static (BatteryChargeMetrics ChargeMetrics, BatteryRestMetrics RestMetrics) Compute(IReadOnlyList<SampleRecord> orderedSamples)
    {
        static bool IsCharging(SampleRecord s) =>
            s.BatteryConnected && s.OutputEnabled && s.OutputCurrent > ChargeCurrentFloor && s.BatteryVoltage > 0;
        var charging = orderedSamples.Where(IsCharging).ToList();
        if (charging.Count == 0) return (BatteryChargeMetrics.Empty, BatteryRestMetrics.Empty);

        double ah = 0, wh = 0, duration = 0;
        for (var i = 1; i < charging.Count; i++)
        {
            var seconds = (charging[i].Timestamp - charging[i - 1].Timestamp).TotalSeconds;
            if (seconds <= 0 || seconds > 5) continue;
            ah += (charging[i - 1].OutputCurrent + charging[i].OutputCurrent) / 2.0 * seconds / 3600.0;
            wh += (charging[i - 1].OutputPower + charging[i].OutputPower) / 2.0 * seconds / 3600.0;
            duration += seconds;
        }
        var meanCurrent = charging.Average(s => s.OutputCurrent);
        var cc = charging.Where(s => s.Regulation == RegulationMode.ConstantCurrent).ToList();
        var cv = charging.Where(s => s.Regulation == RegulationMode.ConstantVoltage).ToList();
        double? slope = null, slopePerAmp = null, timeToCv = null;
        if (cc.Count >= 3 && (cc[^1].Timestamp - cc[0].Timestamp).TotalSeconds >= 2)
        {
            var t0 = cc[0].Timestamp;
            var xs = cc.Select(s => (s.Timestamp - t0).TotalSeconds / 60.0).ToList();
            var ys = cc.Select(s => s.BatteryVoltage).ToList();
            slope = LinearSlope(xs, ys);
            if (slope.HasValue)
            {
                var ccMeanCurrent = cc.Average(s => s.OutputCurrent);
                if (ccMeanCurrent > 0.02) slopePerAmp = slope.Value / ccMeanCurrent;
            }
        }
        if (cv.Count > 0) timeToCv = Math.Max(0, (cv[0].Timestamp - charging[0].Timestamp).TotalSeconds);
        var temperatures = orderedSamples.Where(s => s.BatteryConnected && s.BatteryTemperatureC.HasValue)
            .Select(s => (double)s.BatteryTemperatureC!.Value).ToList();
        double? maxTemp = temperatures.Count > 0 ? temperatures.Max() : null;

        var charge = new BatteryChargeMetrics(
            true, charging.Count, duration, charging[0].BatteryVoltage, charging[^1].BatteryVoltage,
            ah, wh, meanCurrent, slope, slopePerAmp, cc.Count,
            cc.Count >= 2 ? (cc[^1].Timestamp - cc[0].Timestamp).TotalSeconds : 0,
            cv.Count >= 2 ? (cv[^1].Timestamp - cv[0].Timestamp).TotalSeconds : 0,
            timeToCv, maxTemp);

        // Rest is observed after the last charging sample, while battery voltage sensing stays connected.
        var lastChargeIndex = -1;
        for (var i = orderedSamples.Count - 1; i >= 0; i--)
        {
            if (IsCharging(orderedSamples[i])) { lastChargeIndex = i; break; }
        }
        var rest = BatteryRestMetrics.Empty;
        if (lastChargeIndex >= 0 && lastChargeIndex < orderedSamples.Count - 1)
        {
            var raw = orderedSamples.Skip(lastChargeIndex + 1)
                .Where(s => s.BatteryConnected && !s.OutputEnabled).ToList();
            if (raw.Count >= 2)
            {
                var rawDuration = Math.Max(0, (raw[^1].Timestamp - raw[0].Timestamp).TotalSeconds);
                var stableStart = raw[0].Timestamp.AddSeconds(RestRelaxationSeconds);
                var stable = raw.Where(s => s.Timestamp >= stableStart).ToList();
                if (stable.Count >= 3)
                {
                    var stableDuration = (stable[^1].Timestamp - stable[0].Timestamp).TotalSeconds;
                    if (stableDuration >= RestMinimumStableSeconds)
                    {
                        var drop = stable[0].BatteryVoltage - stable[^1].BatteryVoltage;
                        rest = new BatteryRestMetrics(true, rawDuration, stableDuration,
                            stable[0].BatteryVoltage, stable[^1].BatteryVoltage, drop,
                            drop / (stableDuration / 3600.0), stable.Count);
                    }
                }
            }
        }
        return (charge, rest);
    }

    private static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    private static bool IsNoProgress(BatteryChargeMetrics charge, BatteryProfile profile)
    {
        var progressWindow = string.Equals(profile.Chemistry, "lifepo4", StringComparison.OrdinalIgnoreCase)
            ? NoProgressWindowLifepo4Seconds
            : NoProgressWindowSeconds;
        return charge.Present && charge.DurationSeconds >= progressWindow &&
               charge.MeanChargeCurrentAmps >= 0.05 &&
               charge.DeltaVoltage < NoProgressMinimumRiseVolts &&
               charge.EndVoltageVolts < profile.ChargeVoltageVolts - 0.15;
    }

    private static bool IsChargeVoltageFalling(BatteryChargeMetrics charge)
        => charge.Present && charge.DurationSeconds >= 30 &&
           charge.EndVoltageVolts < charge.StartVoltageVolts - ChargeVoltageDropThreshold;

    private static double? LinearSlope(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        var n = xs.Count;
        if (n < 2) return null;
        var meanX = xs.Average();
        var meanY = ys.Average();
        var sumXX = 0.0;
        var sumXY = 0.0;
        for (var i = 0; i < n; i++)
        {
            var dx = xs[i] - meanX;
            sumXX += dx * dx;
            sumXY += dx * (ys[i] - meanY);
        }
        return sumXX < 1e-12 ? null : sumXY / sumXX;
    }
}
