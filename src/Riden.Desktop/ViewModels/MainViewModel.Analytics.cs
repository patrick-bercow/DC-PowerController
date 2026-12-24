using System.Collections.ObjectModel;
using System.Globalization;
using Riden.Core.Analysis;
using Riden.Core.Profiles;
using Riden.Core.Sessions;

namespace Riden.Desktop.ViewModels;

public sealed class AnalysisChoice
{
    public string Label { get; init; } = "";
    public Guid? SessionId { get; init; }
    public bool IsLive { get; init; }
    public bool IsNone { get; init; }
    public string Key => IsNone ? "none" : IsLive ? "live" : SessionId?.ToString("N") ?? "none";
    public override string ToString() => Label;
}

public sealed class AnalysisSpecChoice
{
    public Recipe? Recipe { get; init; }
    public string Label { get; init; } = "";
    public override string ToString() => Label;
}

public sealed class AnalysisCheckRow
{
    public string Name { get; init; } = "";
    public string StatusGlyph { get; init; } = "✓";
    public string DetailText { get; init; } = "";
    public bool Passed { get; init; }
}

public sealed class AnalysisFindingRow
{
    public string SeverityKey { get; init; } = "Info";
    public string SeverityText { get; init; } = "提示";
    public string Title { get; init; } = "";
    public string Evidence { get; init; } = "";
}

public sealed class AnalysisComparisonRow
{
    public string Metric { get; init; } = "";
    public string CurrentText { get; init; } = "";
    public string BaselineText { get; init; } = "";
    public string Assessment { get; init; } = "";
}

public sealed partial class MainViewModel
{
    private AnalysisChoice? _analysisTargetChoice;
    private AnalysisChoice? _analysisBaselineChoice;
    private AnalysisSpecChoice? _analysisSpecChoice;

    public ObservableCollection<AnalysisChoice> AnalysisTargetChoices { get; } = [];
    public ObservableCollection<AnalysisChoice> AnalysisBaselineChoices { get; } = [];
    public ObservableCollection<AnalysisSpecChoice> AnalysisSpecChoices { get; } = [];
    public ObservableCollection<AnalysisCheckRow> AnalysisChecks { get; } = [];
    public ObservableCollection<AnalysisFindingRow> AnalysisFindings { get; } = [];
    public ObservableCollection<AnalysisComparisonRow> AnalysisComparisons { get; } = [];

    public AnalysisChoice? AnalysisTargetChoice
    {
        get => _analysisTargetChoice;
        set
        {
            if (SetField(ref _analysisTargetChoice, value)) RecomputeAnalysis();
        }
    }

    public AnalysisChoice? AnalysisBaselineChoice
    {
        get => _analysisBaselineChoice;
        set
        {
            if (SetField(ref _analysisBaselineChoice, value)) RecomputeAnalysis();
        }
    }

    public AnalysisSpecChoice? AnalysisSpecChoice
    {
        get => _analysisSpecChoice;
        set
        {
            if (SetField(ref _analysisSpecChoice, value)) RecomputeAnalysis();
        }
    }

    public string AnalysisGradeKey { get; private set; } = "NoData";
    public string AnalysisGradeText { get; private set; } = "暂无可分析会话";
    public string AnalysisGradeDetail { get; private set; } = "连接设备并完成一次会话，或在“会话记录”选择已保存会话。";
    public string AnalysisScopeText { get; private set; } = "";
    public string AnalysisMeanVoltageText { get; private set; } = "—";
    public string AnalysisVoltageStdText { get; private set; } = "—";
    public string AnalysisMeanCurrentText { get; private set; } = "—";
    public string AnalysisCurrentStdText { get; private set; } = "—";
    public string AnalysisPeakPowerText { get; private set; } = "—";
    public string AnalysisMaxTemperatureText { get; private set; } = "—";
    public string AnalysisTestVerdictKey { get; private set; } = "NotConfigured";
    public string AnalysisTestVerdictText { get; private set; } = "未设置测试判定";
    public string AnalysisTestVerdictDetail { get; private set; } = "在配置库为配方设置测试规格后，在本页选择该配方即可进行 Pass / Fail 判定。";
    public string AnalysisTestSpecCaption { get; private set; } = "未选择判定规格";
    public bool AnalysisHasChecks { get; private set; }
    public string AnalysisComparisonCaption { get; private set; } = "选择一个历史会话作为比较基线；Δ = 当前 − 基线";
    public string AnalysisBatteryStatusKey { get; private set; } = "Unavailable";
    public string AnalysisBatteryStatusText { get; private set; } = "未检测到电池遥测";
    public string AnalysisBatteryChargeText { get; private set; } = "—";
    public string AnalysisBatteryVoltageText { get; private set; } = "—";
    public string AnalysisBatteryTemperatureText { get; private set; } = "—";
    public string AnalysisBatteryDurationText { get; private set; } = "—";
    public string AnalysisBatteryNoteText { get; private set; } = "单次充电曲线只能用于充电观察，不能直接判定电池健康度（SoH）。";

    public void RefreshAnalysisPage()
    {
        RefreshAnalysisChoices();
        RefreshAnalysisSpecChoices();
        RecomputeAnalysis();
    }

    private void RefreshAnalysisChoices()
    {
        var previousTarget = _analysisTargetChoice?.Key;
        var previousBaseline = _analysisBaselineChoice?.Key;
        var targets = new List<AnalysisChoice>();
        var baselines = new List<AnalysisChoice> { new() { IsNone = true, Label = "（不比较基线）" } };
        foreach (var item in SessionItems)
        {
            var label = item.IsLive ? "● 当前会话 · " + item.Name : item.Name;
            var choice = new AnalysisChoice { SessionId = item.Id, IsLive = item.IsLive, Label = label };
            targets.Add(choice);
            baselines.Add(new AnalysisChoice { SessionId = item.Id, IsLive = item.IsLive, Label = label });
        }

        AnalysisTargetChoices.Clear();
        foreach (var target in targets) AnalysisTargetChoices.Add(target);
        AnalysisBaselineChoices.Clear();
        foreach (var baseline in baselines) AnalysisBaselineChoices.Add(baseline);

        var selectedTarget = targets.FirstOrDefault(c => c.Key == previousTarget)
                             ?? targets.FirstOrDefault(c => !c.IsLive && c.SessionId == _selectedSessionItem?.Id)
                             ?? targets.FirstOrDefault();
        var selectedBaseline = baselines.FirstOrDefault(c => c.Key == previousBaseline)
                               ?? baselines.FirstOrDefault(c => !c.IsNone && c.Key != selectedTarget?.Key && !c.IsLive)
                               ?? baselines[0];
        if (selectedBaseline.Key == selectedTarget?.Key) selectedBaseline = baselines[0];
        _analysisTargetChoice = selectedTarget;
        _analysisBaselineChoice = selectedBaseline;
        OnPropertyChanged(nameof(AnalysisTargetChoice));
        OnPropertyChanged(nameof(AnalysisBaselineChoice));
        RecomputeAnalysis();
    }

    private void RefreshAnalysisSpecChoices()
    {
        var previousId = _analysisSpecChoice?.Recipe?.Id;
        var choices = new List<AnalysisSpecChoice> { new() { Recipe = null, Label = "不使用测试判定" } };
        foreach (var recipe in _allRecipes.Where(r => r.TestSpec is { Enabled: true }))
            choices.Add(new AnalysisSpecChoice { Recipe = recipe, Label = recipe.Name });

        AnalysisSpecChoices.Clear();
        foreach (var choice in choices) AnalysisSpecChoices.Add(choice);
        var restored = choices.FirstOrDefault(c => c.Recipe is not null && c.Recipe.Id == previousId) ?? choices[0];
        _analysisSpecChoice = restored;
        OnPropertyChanged(nameof(AnalysisSpecChoice));
        RecomputeAnalysis();
    }

    private SessionRecord? LoadAnalysisSnapshot(AnalysisChoice? choice)
    {
        if (choice is null || choice.IsNone) return null;
        if (choice.IsLive) return _activeSession?.CloneSnapshot();
        return choice.SessionId.HasValue && _sessionStoreAvailable
            ? _sessionStore.LoadSession(choice.SessionId.Value)
            : null;
    }

    private void RecomputeAnalysis()
    {
        if (AnalysisTargetChoices.Count == 0)
        {
            ApplyEmptyAnalysis("暂无可分析会话", "连接设备并完成一次会话，或在“会话记录”选择已保存会话。");
            return;
        }

        var target = LoadAnalysisSnapshot(_analysisTargetChoice);
        if (target is null)
        {
            ApplyEmptyAnalysis("无法读取所选会话", "会话可能已被删除或本地数据库不可用，请刷新后重选。");
            return;
        }

        var spec = _analysisSpecChoice?.Recipe?.TestSpec;
        var result = SessionAnalyzer.Analyze(target, spec);
        var baseline = _analysisBaselineChoice is { IsNone: false } bc && bc.Key != _analysisTargetChoice?.Key
            ? LoadAnalysisSnapshot(bc)
            : null;
        var baselineResult = baseline is null ? null : SessionAnalyzer.Analyze(baseline);

        var m = result.Metrics;
        AnalysisMeanVoltageText = $"{m.MeanVoltage:F3} V";
        AnalysisVoltageStdText = $"{m.StdVoltage:F3} V";
        AnalysisMeanCurrentText = $"{m.MeanCurrent:F4} A";
        AnalysisCurrentStdText = $"{m.StdCurrent:F4} A";
        AnalysisPeakPowerText = $"{m.PeakPower:F3} W";
        AnalysisMaxTemperatureText = $"{m.MaxTemperatureC:F0} °C";
        AnalysisGradeKey = result.Grade.ToString();
        AnalysisGradeText = result.GradeLabel;
        AnalysisGradeDetail = result.GradeDetail;
        AnalysisScopeText = result.ScopeText;

        AnalysisTestVerdictKey = result.Test.Verdict.ToString();
        AnalysisTestVerdictText = result.Test.Verdict switch
        {
            TestVerdict.Passed => "通过",
            TestVerdict.Failed => "不通过",
            TestVerdict.Inconclusive => "无法判定",
            _ => "未设置测试判定",
        };
        AnalysisTestVerdictDetail = result.Test.Detail;
        AnalysisTestSpecCaption = _analysisSpecChoice?.Recipe is { } specRecipe
            ? $"配方「{specRecipe.Name}」· {specRecipe.TestSpec?.Summary}"
            : "未选择判定规格";
        AnalysisChecks.Clear();
        foreach (var check in result.Test.Checks)
        {
            var detail = $"实测 {check.ActualText} · 要求 {check.CriteriaText}";
            if (!string.IsNullOrWhiteSpace(check.CapabilityText)) detail += " · " + check.CapabilityText;
            AnalysisChecks.Add(new AnalysisCheckRow
            {
                Name = check.Name switch
                {
                    "voltage" => "输出电压",
                    "current" => "输出电流",
                    "protection" => "保护采样",
                    _ => check.Name,
                },
                StatusGlyph = check.Passed ? "✓" : "✗",
                DetailText = detail,
                Passed = check.Passed,
            });
        }
        AnalysisHasChecks = AnalysisChecks.Count > 0;

        AnalysisFindings.Clear();
        foreach (var finding in result.Findings)
        {
            AnalysisFindings.Add(new AnalysisFindingRow
            {
                SeverityKey = finding.Severity.ToString(),
                SeverityText = finding.Severity switch
                {
                    AnalysisSeverity.High => "高优先",
                    AnalysisSeverity.Warning => "注意",
                    AnalysisSeverity.Info => "提示",
                    _ => "正常",
                },
                Title = finding.Title,
                Evidence = finding.Evidence,
            });
        }

        AnalysisComparisons.Clear();
        if (baselineResult is not null && baseline is not null)
        {
            AnalysisComparisonCaption = $"当前会话 vs 基线 · {baseline.Name}（Δ = 当前 − 基线）";
            foreach (var comparison in SessionAnalyzer.Compare(result, baselineResult))
            {
                AnalysisComparisons.Add(new AnalysisComparisonRow
                {
                    Metric = comparison.Label,
                    CurrentText = FormatMetric(comparison.Key, comparison.CurrentValue, comparison.Unit),
                    BaselineText = FormatMetric(comparison.Key, comparison.BaselineValue, comparison.Unit),
                    Assessment = comparison.Assessment,
                });
            }
        }
        else
        {
            AnalysisComparisonCaption = "选择一个历史会话作为比较基线；Δ = 当前 − 基线";
        }

        var battery = result.Battery;
        AnalysisBatteryStatusKey = battery.StatusKey;
        AnalysisBatteryStatusText = battery.StatusText;
        AnalysisBatteryChargeText = battery.HasBatteryData && battery.IsChargingObserved
            ? $"{battery.ChargedAh:F4} Ah · {battery.ChargedWh:F4} Wh"
            : "—";
        AnalysisBatteryVoltageText = battery.StartVoltage.HasValue && battery.EndVoltage.HasValue
            ? $"{battery.StartVoltage:F2} → {battery.EndVoltage:F2} V（{battery.EndVoltage - battery.StartVoltage:+0.00;-0.00;0.00} V）"
            : "—";
        AnalysisBatteryTemperatureText = battery.MaxTemperatureC.HasValue ? $"{battery.MaxTemperatureC:F1} °C" : "—";
        AnalysisBatteryDurationText = battery.HasBatteryData && battery.IsChargingObserved
            ? $"{battery.ChargingDurationSeconds:F0} 秒"
            : "—";
        AnalysisBatteryNoteText = battery.Message;
        OnPropertyChanged(string.Empty);
    }

    private void ApplyEmptyAnalysis(string gradeText, string detail)
    {
        AnalysisGradeKey = "NoData";
        AnalysisGradeText = gradeText;
        AnalysisGradeDetail = detail;
        AnalysisScopeText = "";
        AnalysisMeanVoltageText = AnalysisVoltageStdText = AnalysisMeanCurrentText = AnalysisCurrentStdText = "—";
        AnalysisPeakPowerText = AnalysisMaxTemperatureText = "—";
        AnalysisTestVerdictKey = "NotConfigured";
        AnalysisTestVerdictText = "未设置测试判定";
        AnalysisTestVerdictDetail = "选择会话与带测试规格的配方后显示 Pass / Fail 结果。";
        AnalysisTestSpecCaption = "未选择判定规格";
        AnalysisChecks.Clear();
        AnalysisHasChecks = false;
        AnalysisFindings.Clear();
        AnalysisComparisons.Clear();
        AnalysisComparisonCaption = "选择一个历史会话作为比较基线；Δ = 当前 − 基线";
        AnalysisBatteryStatusKey = "Unavailable";
        AnalysisBatteryStatusText = "未检测到电池遥测";
        AnalysisBatteryChargeText = AnalysisBatteryVoltageText = AnalysisBatteryTemperatureText = AnalysisBatteryDurationText = "—";
        AnalysisBatteryNoteText = "单次充电曲线只能用于充电观察，不能直接判定电池健康度（SoH）。";
        OnPropertyChanged(string.Empty);
    }

    private static string FormatMetric(string key, double value, string unit) => key switch
    {
        "protection-samples" => $"{value:F0} {unit}",
        "mean-current" => $"{value:F4} {unit}",
        "max-temperature" => $"{value:F1} {unit}",
        _ => $"{value:F3} {unit}",
    };
}
