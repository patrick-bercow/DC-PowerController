using System.Collections.ObjectModel;
using System.Globalization;
using Riden.Core.Analysis;
using Riden.Core.Battery;
using Riden.Core.Sessions;

namespace Riden.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private readonly BatteryProfileService _batteryProfileService = new();
    private BatteryProfile? _selectedBatteryProfile;
    private AnalysisChoice? _batteryTargetChoice;

    public ObservableCollection<BatteryProfile> BatteryProfiles { get; } = [];
    public ObservableCollection<AnalysisChoice> BatteryTargetChoices { get; } = [];
    public ObservableCollection<AnalysisFindingRow> BatteryFindings { get; } = [];

    public BatteryProfile? SelectedBatteryProfile
    {
        get => _selectedBatteryProfile;
        set
        {
            if (!SetField(ref _selectedBatteryProfile, value)) return;
            _settings.ActiveBatteryProfileId = value?.Id;
            if (_activeSession is not null)
            {
                _activeSession.BatteryProfileId = value?.Id;
                _activeSession.BatteryProfileName = value?.Name ?? "";
            }
            SaveSettings();
            OnPropertyChanged(nameof(BatteryHasProfile));
            OnPropertyChanged(nameof(BatteryProfileSummaryText));
            OnPropertyChanged(nameof(BatteryProfileNoteText));
            RecomputeBatteryHealth();
        }
    }

    public AnalysisChoice? BatteryTargetChoice
    {
        get => _batteryTargetChoice;
        set
        {
            if (SetField(ref _batteryTargetChoice, value)) RecomputeBatteryHealth();
        }
    }

    public bool BatteryHasProfile => _selectedBatteryProfile is not null;
    public string BatteryProfileSummaryText => _selectedBatteryProfile is { } p
        ? $"{p.Name} · {p.Subtitle} · {p.ChargeText}"
        : "尚未选择电池档案 · 先新建档案并填写电池类型与标称参数";
    public string BatteryProfileNoteText => _selectedBatteryProfile is { } p
        ? p.ChemistryNote
        : "电池档案用于解释充电行为并区分化学体系；没有档案时不会生成健康判断。";
    public string BatteryStatusKey { get; private set; } = "NoProfile";
    public string BatteryStatusText { get; private set; } = "还没有电池档案";
    public string BatteryStatusDetail { get; private set; } = "点击“新建档案”，填写化学体系、串并数、标称容量和充电参数。";
    public string BatteryBaselineText { get; private set; } = "尚无可用历史基线";
    public string BatterySlopeText { get; private set; } = "—";
    public string BatteryChargeAmountText { get; private set; } = "—";
    public string BatteryChargeTimeText { get; private set; } = "—";
    public string BatteryRestDropText { get; private set; } = "—";
    public string BatteryPeakTemperatureText { get; private set; } = "—";
    public string BatterySessionLine { get; private set; } = "尚未选择评估会话";

    private void InitializeBatteryProfiles()
    {
        BatteryProfiles.Clear();
        foreach (var profile in _batteryProfileService.Load()) BatteryProfiles.Add(profile);
        var activeId = _settings.ActiveBatteryProfileId;
        _selectedBatteryProfile = BatteryProfiles.FirstOrDefault(p => p.Id == activeId) ?? BatteryProfiles.FirstOrDefault();
        if (_selectedBatteryProfile is not null) _settings.ActiveBatteryProfileId = _selectedBatteryProfile.Id;
        OnPropertyChanged(nameof(SelectedBatteryProfile));
        OnPropertyChanged(nameof(BatteryHasProfile));
        OnPropertyChanged(nameof(BatteryProfileSummaryText));
        OnPropertyChanged(nameof(BatteryProfileNoteText));
    }

    public void SaveBatteryProfile(BatteryProfile profile)
    {
        profile.Name = MakeUniqueBatteryProfileName(profile.Name.Trim(), profile.Id);
        profile.UpdatedAt = DateTimeOffset.Now;
        var existing = BatteryProfiles.FirstOrDefault(p => p.Id == profile.Id);
        if (existing is null) BatteryProfiles.Add(profile);
        else
        {
            var index = BatteryProfiles.IndexOf(existing);
            BatteryProfiles[index] = profile;
        }
        _batteryProfileService.Save(BatteryProfiles);
        _selectedBatteryProfile = profile;
        _settings.ActiveBatteryProfileId = profile.Id;
        if (_activeSession is not null)
        {
            _activeSession.BatteryProfileId = profile.Id;
            _activeSession.BatteryProfileName = profile.Name;
        }
        SaveSettings();
        OnPropertyChanged(nameof(SelectedBatteryProfile));
        OnPropertyChanged(nameof(BatteryHasProfile));
        OnPropertyChanged(nameof(BatteryProfileSummaryText));
        OnPropertyChanged(nameof(BatteryProfileNoteText));
        RefreshBatteryPage();
        AddInfoLog($"电池档案已保存：「{profile.Name}」（{profile.Subtitle}，{profile.ChargeText}）。");
        StatusMessage = $"电池档案「{profile.Name}」已保存；之后的充电会话会关联该档案。";
    }

    public void DeleteBatteryProfile(Guid id)
    {
        var profile = BatteryProfiles.FirstOrDefault(p => p.Id == id);
        if (profile is null) return;
        BatteryProfiles.Remove(profile);
        if (_selectedBatteryProfile?.Id == id)
        {
            _selectedBatteryProfile = BatteryProfiles.FirstOrDefault();
            _settings.ActiveBatteryProfileId = _selectedBatteryProfile?.Id;
            if (_activeSession?.BatteryProfileId == id)
            {
                _activeSession.BatteryProfileId = _selectedBatteryProfile?.Id;
                _activeSession.BatteryProfileName = _selectedBatteryProfile?.Name ?? "";
            }
            SaveSettings();
            OnPropertyChanged(nameof(SelectedBatteryProfile));
            OnPropertyChanged(nameof(BatteryHasProfile));
            OnPropertyChanged(nameof(BatteryProfileSummaryText));
            OnPropertyChanged(nameof(BatteryProfileNoteText));
        }
        _batteryProfileService.Save(BatteryProfiles);
        RefreshBatteryPage();
        AddInfoLog($"已删除电池档案：「{profile.Name}」。历史会话仍保留，但不再参与该档案的基线。");
        StatusMessage = $"已删除电池档案「{profile.Name}」。";
    }

    private string MakeUniqueBatteryProfileName(string desired, Guid ownerId)
    {
        var basis = string.IsNullOrWhiteSpace(desired) ? "未命名电池" : desired;
        var candidate = basis;
        var suffix = 2;
        while (BatteryProfiles.Any(p => p.Id != ownerId && string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = $"{basis} ({suffix++})";
        return candidate;
    }

    public void RefreshBatteryPage()
    {
        RefreshBatteryTargetChoices();
        RecomputeBatteryHealth();
    }

    private void RefreshBatteryTargetChoices()
    {
        var previousKey = _batteryTargetChoice?.Key;
        var choices = SessionItems.Select(item => new AnalysisChoice
        {
            SessionId = item.Id,
            IsLive = item.IsLive,
            Label = (item.IsLive ? "● 当前会话 · " : "") + item.Name,
        }).ToList();
        BatteryTargetChoices.Clear();
        foreach (var choice in choices) BatteryTargetChoices.Add(choice);
        var selected = choices.FirstOrDefault(c => c.Key == previousKey)
                       ?? choices.FirstOrDefault(c => c.IsLive)
                       ?? choices.FirstOrDefault(c => !c.IsLive && c.SessionId == _selectedSessionItem?.Id)
                       ?? choices.FirstOrDefault();
        _batteryTargetChoice = selected;
        OnPropertyChanged(nameof(BatteryTargetChoice));
        RecomputeBatteryHealth();
    }

    private void RecomputeBatteryHealth()
    {
        if (_selectedBatteryProfile is null)
        {
            ApplyBatteryEmptyState("NoProfile", "还没有电池档案",
                "点击“新建档案”，填写化学体系、串并数、标称容量和充电参数。");
            return;
        }
        if (BatteryTargetChoices.Count == 0)
        {
            ApplyBatteryEmptyState("Insufficient", "暂无可评估会话", "连接设备并开始充电，或到“会话记录”选择已保存会话。");
            return;
        }
        var target = LoadAnalysisSnapshot(_batteryTargetChoice);
        if (target is null)
        {
            ApplyBatteryEmptyState("Insufficient", "无法读取所选会话", "会话可能已被删除；请刷新后重选。");
            return;
        }
        var profile = _selectedBatteryProfile;
        IReadOnlyList<SessionRecord> history = _sessionStoreAvailable
            ? _sessionStore.LoadSessionsForBatteryProfile(profile.Id)
            : [];
        var result = BatteryHealthAnalyzer.Analyze(target, profile, history);
        BatteryStatusKey = result.Status.ToString();
        BatteryStatusText = result.StatusLabel;
        BatteryStatusDetail = result.StatusDetail;
        BatteryBaselineText = result.BaselineText;
        BatterySessionLine = $"评估会话：{result.SessionName} · 档案：{profile.Name}";
        var charge = result.Charge;
        BatterySlopeText = charge.CcSlopeVoltsPerMinutePerAmp.HasValue
            ? $"{charge.CcSlopeVoltsPerMinutePerAmp.Value * 1000:F1} mV/(min·A)"
            : "—";
        BatteryChargeAmountText = charge.Present
            ? $"{charge.ChargedAh:F4} Ah · {charge.ChargedWh:F4} Wh"
            : "—";
        BatteryChargeTimeText = charge.Present
            ? charge.TimeToCvSeconds.HasValue
                ? $"{charge.TimeToCvSeconds:F0} 秒进入 CV · 共 {charge.DurationSeconds:F0} 秒"
                : $"CC {charge.CcDurationSeconds:F0} 秒 · 未进入 CV"
            : "—";
        BatteryRestDropText = result.Rest.Present
            ? $"{result.Rest.DropVoltsPerHour:+0.00;-0.00;0.00} V/h · 稳定期 {result.Rest.StableDurationSeconds:F0} 秒"
            : "数据不足（需充后保持连接 ≥3 分钟）";
        BatteryPeakTemperatureText = charge.MaxBatteryTemperatureC.HasValue
            ? $"{charge.MaxBatteryTemperatureC:F1} °C"
            : "—";

        BatteryFindings.Clear();
        foreach (var finding in result.Findings)
        {
            BatteryFindings.Add(new AnalysisFindingRow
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
        OnPropertyChanged(string.Empty);
    }

    private void ApplyBatteryEmptyState(string statusKey, string statusText, string detail)
    {
        BatteryStatusKey = statusKey;
        BatteryStatusText = statusText;
        BatteryStatusDetail = detail;
        BatteryBaselineText = "尚无可用历史基线";
        BatterySlopeText = BatteryChargeAmountText = BatteryChargeTimeText = BatteryRestDropText = BatteryPeakTemperatureText = "—";
        BatterySessionLine = "尚未选择评估会话";
        BatteryFindings.Clear();
        OnPropertyChanged(string.Empty);
    }
}
