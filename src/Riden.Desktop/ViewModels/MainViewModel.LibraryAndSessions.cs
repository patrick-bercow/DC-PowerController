using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using Riden.Core.Analysis;
using Riden.Core.Models;
using Riden.Core.Profiles;
using Riden.Core.Protocol;
using Riden.Core.Safety;
using Riden.Core.Sessions;
using Riden.Core.Storage;

namespace Riden.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private readonly RecipeLibraryService _recipeLibraryService = new();
    private readonly List<Recipe> _allRecipes = [];
    private readonly SessionStore _sessionStore = new();
    private bool _sessionStoreAvailable;
    private SessionRecord? _activeSession;
    private SessionListItem? _activeSessionItem;
    private SessionListItem? _selectedSessionItem;
    private SessionRecord? _selectedSessionRecord;
    private bool _selectedSessionIsLive;
    private bool _suppressSessionSelection;
    private bool _previousOutputOn;
    private ProtectionState _previousProtection = ProtectionState.Normal;
    private DateTimeOffset? _outputOnSince;
    private bool _watchdogTriggered;

    private string _recipeSearchText = "";
    private bool _showFavoriteRecipesOnly;
    private string _recipeSummaryText = "还没有本地配置";
    private string _selectedSessionTitle = "尚未选择会话";
    private string _selectedSessionMeta = "连接设备后，会自动记录每次会话";
    private string _selectedSessionPeriodText = "—";
    private string _selectedSessionDurationText = "—";
    private string _selectedSessionSamplesText = "—";
    private string _selectedSessionPeakPowerText = "—";
    private string _selectedSessionEnergyText = "—";
    private string _selectedSessionAlarmText = "—";
    private string _selectedSessionInfoText = "";
    private string _selectedSessionStateText = "";

    public ObservableCollection<Recipe> FilteredRecipes { get; } = [];
    public ObservableCollection<SessionListItem> SessionItems { get; } = [];
    public ObservableCollection<SampleRow> SelectedSessionSamples { get; } = [];

    public SafetySettings Safety => _settings.Safety;
    public string SafetySummaryText => SafetyGuard.Summarize(Safety);
    public string RecipeSummaryText { get => _recipeSummaryText; private set => SetField(ref _recipeSummaryText, value); }
    public string RecipeSearchText
    {
        get => _recipeSearchText;
        set
        {
            if (SetField(ref _recipeSearchText, value)) RefreshFilteredRecipes();
        }
    }
    public bool ShowFavoriteRecipesOnly
    {
        get => _showFavoriteRecipesOnly;
        set
        {
            if (SetField(ref _showFavoriteRecipesOnly, value)) RefreshFilteredRecipes();
        }
    }
    public bool HasRecipes => _allRecipes.Count > 0;
    public bool HasFilteredRecipes => FilteredRecipes.Count > 0;

    public SessionListItem? SelectedSessionItem
    {
        get => _selectedSessionItem;
        set
        {
            if (_suppressSessionSelection)
            {
                _selectedSessionItem = value;
                return;
            }
            if (!SetField(ref _selectedSessionItem, value)) return;
            LoadSelectedSession(value);
        }
    }

    public bool SelectedSessionIsLive => _selectedSessionIsLive;
    public bool CanEditSelectedSession => !SelectedSessionIsLive && _selectedSessionRecord is not null;
    public bool CanDeleteSelectedSession => !SelectedSessionIsLive && _selectedSessionRecord is not null && _sessionStoreAvailable;
    public bool CanExportSelectedSession
    {
        get
        {
            var record = _selectedSessionIsLive ? _activeSession : _selectedSessionRecord;
            return record is not null && record.Samples.Count > 0;
        }
    }
    public bool HasSelectedSession => _selectedSessionItem is not null;
    public string SelectedSessionTitle { get => _selectedSessionTitle; private set => SetField(ref _selectedSessionTitle, value); }
    public string SelectedSessionMeta { get => _selectedSessionMeta; private set => SetField(ref _selectedSessionMeta, value); }
    public string SelectedSessionPeriodText { get => _selectedSessionPeriodText; private set => SetField(ref _selectedSessionPeriodText, value); }
    public string SelectedSessionDurationText { get => _selectedSessionDurationText; private set => SetField(ref _selectedSessionDurationText, value); }
    public string SelectedSessionSamplesText { get => _selectedSessionSamplesText; private set => SetField(ref _selectedSessionSamplesText, value); }
    public string SelectedSessionPeakPowerText { get => _selectedSessionPeakPowerText; private set => SetField(ref _selectedSessionPeakPowerText, value); }
    public string SelectedSessionEnergyText { get => _selectedSessionEnergyText; private set => SetField(ref _selectedSessionEnergyText, value); }
    public string SelectedSessionAlarmText { get => _selectedSessionAlarmText; private set => SetField(ref _selectedSessionAlarmText, value); }
    public string SelectedSessionInfoText { get => _selectedSessionInfoText; private set => SetField(ref _selectedSessionInfoText, value); }
    public string SelectedSessionStateText { get => _selectedSessionStateText; private set => SetField(ref _selectedSessionStateText, value); }

    private void InitializeFeatureServices()
    {
        _settings.Safety ??= new SafetySettings();
        _allRecipes.Clear();
        _allRecipes.AddRange(_recipeLibraryService.Load());
        RefreshFilteredRecipes();
        RefreshAnalysisSpecChoices();
        InitializeBatteryProfiles();
        try
        {
            _sessionStore.Initialize();
            _sessionStoreAvailable = true;
        }
        catch (Exception ex)
        {
            _sessionStoreAvailable = false;
            AddInfoLog("会话数据库初始化失败：" + ex.Message);
        }
        ReloadSessionItems();
    }

    // ---------- Recipe library ----------

    private void SaveRecipeLibrary()
    {
        _recipeLibraryService.Save(_allRecipes);
        RefreshFilteredRecipes();
        RefreshAnalysisSpecChoices();
    }

    private void RefreshFilteredRecipes()
    {
        var filtered = RecipeLibraryService.FilterAndSort(_allRecipes, RecipeSearchText, ShowFavoriteRecipesOnly);
        FilteredRecipes.Clear();
        foreach (var recipe in filtered) FilteredRecipes.Add(recipe);
        RecipeSummaryText = $"{_allRecipes.Count} 个本地配置 · {_allRecipes.Count(r => r.IsFavorite)} 个收藏";
        OnPropertyChanged(nameof(HasRecipes));
        OnPropertyChanged(nameof(HasFilteredRecipes));
    }

    public Recipe CreateRecipeFromCurrent()
    {
        if (_lastStatus is null) throw new InvalidOperationException("请先连接设备并等待一次遥测。");
        return new Recipe
        {
            ModelId = _device?.Product.ModelId ?? "60125",
            Name = "",
            Voltage = _lastStatus.SetVoltage,
            Current = _lastStatus.SetCurrent,
            OverVoltageProtection = Math.Min((_device?.Product.MaxVoltage ?? 61) + 1, _lastStatus.SetVoltage + 1.0),
            OverCurrentProtection = Math.Min(_device?.Product.MaxCurrentFor(_lastStatus.CurrentRange) + 0.1 ?? 12.2, _lastStatus.SetCurrent + 0.1),
            CurrentRange = _lastStatus.CurrentRange,
            Description = "从当前设备设定创建",
            Tags = "current",
            IsFavorite = false,
        };
    }

    public Recipe SaveRecipe(Recipe recipe)
    {
        var existing = _allRecipes.FirstOrDefault(r => r.Id == recipe.Id);
        recipe.Name = MakeUniqueRecipeName(recipe.Name.Trim(), recipe.Id);
        recipe.UpdatedAt = DateTimeOffset.Now;
        if (existing is null)
        {
            recipe.CreatedAt = DateTimeOffset.Now;
            _allRecipes.Add(recipe);
        }
        else
        {
            var index = _allRecipes.IndexOf(existing);
            _allRecipes[index] = recipe;
        }
        SaveRecipeLibrary();
        AddInfoLog($"本地配置已保存：「{recipe.Name}」。");
        StatusMessage = $"配置「{recipe.Name}」已保存到本机配置库。";
        return recipe;
    }

    public Recipe DuplicateRecipe(Guid id)
    {
        var source = _allRecipes.FirstOrDefault(r => r.Id == id) ?? throw new InvalidOperationException("找不到该配置。");
        var copy = source.Clone(newIdentity: true);
        copy.Name = MakeUniqueRecipeName(source.Name + " 副本", copy.Id);
        copy.IsFavorite = false;
        copy.Description = source.Description;
        copy.Tags = source.Tags;
        _allRecipes.Add(copy);
        SaveRecipeLibrary();
        AddInfoLog($"已复制配置：「{source.Name}」→「{copy.Name}」。");
        return copy;
    }

    public void SaveRecipeTestSpec(Guid recipeId, SessionTestSpec spec)
    {
        var index = _allRecipes.FindIndex(r => r.Id == recipeId);
        if (index < 0) throw new InvalidOperationException("找不到该配置。");
        var updated = _allRecipes[index].Clone();
        updated.TestSpec = spec.Clone();
        updated.UpdatedAt = DateTimeOffset.Now;
        _allRecipes[index] = updated;
        SaveRecipeLibrary();
        AddInfoLog($"测试判定规格已更新：「{updated.Name}」· {spec.Summary}。");
        StatusMessage = $"配置「{updated.Name}」的测试规格已保存。";
    }

    public void DeleteRecipe(Guid id)
    {
        var recipe = _allRecipes.FirstOrDefault(r => r.Id == id);
        if (recipe is null) return;
        _allRecipes.Remove(recipe);
        SaveRecipeLibrary();
        AddInfoLog($"已删除本地配置：「{recipe.Name}」。");
        StatusMessage = $"已删除配置「{recipe.Name}」。";
    }

    public void ToggleRecipeFavorite(Guid id)
    {
        var recipe = _allRecipes.FirstOrDefault(r => r.Id == id);
        if (recipe is null) return;
        recipe.IsFavorite = !recipe.IsFavorite;
        recipe.UpdatedAt = DateTimeOffset.Now;
        SaveRecipeLibrary();
    }

    private string MakeUniqueRecipeName(string desired, Guid ownerId)
    {
        var basis = string.IsNullOrWhiteSpace(desired) ? "未命名配置" : desired;
        var candidate = basis;
        var suffix = 2;
        while (_allRecipes.Any(r => r.Id != ownerId && string.Equals(r.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{basis} ({suffix++})";
        }
        return candidate;
    }

    public void ExportRecipes(string path)
    {
        new RecipeLibraryService(path).Save(_allRecipes);
        AddInfoLog($"已导出 {_allRecipes.Count} 个本地配置：{path}");
        StatusMessage = $"已导出 {_allRecipes.Count} 个本地配置。";
    }

    public int ImportRecipes(string path)
    {
        var imported = _recipeLibraryService.Import(path);
        var added = 0;
        foreach (var recipe in imported)
        {
            if (string.IsNullOrWhiteSpace(recipe.Name)) recipe.Name = "导入配置";
            recipe.Name = MakeUniqueRecipeName(recipe.Name, recipe.Id);
            _allRecipes.Add(recipe);
            added++;
        }
        SaveRecipeLibrary();
        AddInfoLog($"已导入 {added} 个本地配置。");
        StatusMessage = $"已导入 {added} 个本地配置。";
        return added;
    }

    public async Task ApplyRecipeAsync(Recipe recipe)
    {
        var client = RequireClient();
        if (_device is null || recipe.ModelId != _device.Product.ModelId)
            throw new InvalidOperationException("该配置属于其他设备型号，当前连接不支持应用。");
        await Task.Run(() => client.ApplyPreset(recipe.ToPreset()));
        IsVoltageEditing = IsCurrentEditing = false;
        IsVoltageDirty = IsCurrentDirty = false;
        recipe.LastUsedAt = DateTimeOffset.Now;
        recipe.UpdatedAt = DateTimeOffset.Now;
        SaveRecipeLibrary();
        AddInfoLog($"已应用本地配置「{recipe.Name}」：{FormatVoltage(recipe.Voltage)} V / {FormatCurrent(recipe.Current)} A。");
        StatusMessage = $"已应用本地配置「{recipe.Name}」。";
        await RefreshStatusOnceAsync();
    }

    // ---------- Safety guardrails / watchdog ----------

    public void UpdateSafetySettings(SafetySettings settings)
    {
        _settings.Safety = settings;
        SaveSettings();
        OnPropertyChanged(nameof(SafetySummaryText));
        AddInfoLog("安全护栏已更新：" + SafetyGuard.Summarize(settings));
        StatusMessage = "安全护栏设置已保存。";
    }

    private string BuildSafetyBlockMessage(IReadOnlyList<SafetyViolation> violations)
        => "安全护栏拦截了开启输出：\n" + string.Join("\n", violations.Select(v => "• " + v.Message));

    private async Task<bool> TryWatchdogOffBeforeDisconnectAsync()
    {
        var client = _client;
        if (client is null || !IsConnected || !IsOutputOn || !Safety.AutoOutputOffOnDisconnect) return true;
        try
        {
            await Task.Run(() => client.SetOutputEnabled(false));
            IsOutputOn = false;
            AddInfoLog("看门狗：断开前已关闭输出。");
            return true;
        }
        catch (Exception ex)
        {
            AddInfoLog("看门狗：无法确认输出关闭，请立即手动关闭设备输出。" + ex.Message);
            return false;
        }
    }

    private async Task DisableOutputForSafetyAsync(string reason)
    {
        var client = _client;
        if (client is null || !IsConnected) return;
        try
        {
            await Task.Run(() => client.SetOutputEnabled(false));
            AddInfoLog($"看门狗：{reason}，已关闭输出。");
            StatusMessage = $"看门狗：{reason}，输出已自动关闭。";
            if (ReferenceEquals(_client, client)) await RefreshStatusOnceAsync();
        }
        catch (Exception ex)
        {
            AddInfoLog($"看门狗自动关闭输出失败：{ex.Message}");
            StatusMessage = "看门狗自动关闭输出失败，请立即手动关闭电源输出！";
        }
    }

    private void HandlePollingFailureFeatures(RidenClient client)
    {
        if (Safety.AutoOutputOffOnDisconnect && IsOutputOn)
        {
            try
            {
                var offTask = Task.Run(() => client.SetOutputEnabled(false));
                if (offTask.Wait(1200) && offTask.IsCompletedSuccessfully)
                {
                    AddInfoLog("看门狗：连接中断，已尝试关闭输出。");
                }
                else
                {
                    AddInfoLog("看门狗：连接中断，关闭输出超时，请立即手动关闭设备输出！");
                }
            }
            catch (Exception ex)
            {
                AddInfoLog("看门狗：连接中断且无法关闭输出，请立即手动关闭设备输出！" + ex.Message);
            }
        }
        FinalizeActiveSession("连接丢失");
    }

    private void ResetFeatureTracking()
    {
        _previousOutputOn = false;
        _previousProtection = ProtectionState.Normal;
        _outputOnSince = null;
        _watchdogTriggered = false;
    }

    // ---------- Session recorder ----------

    private void StartActiveSession(DeviceInfo info)
    {
        var now = DateTimeOffset.Now;
        _activeSession = new SessionRecord
        {
            Name = $"{info.Product.Name} · {now:yyyy-MM-dd HH:mm:ss}",
            StartedAt = now,
            DeviceName = info.Product.Name,
            SerialNumber = info.SerialNumber,
            Firmware = info.FirmwareText,
            ModelId = info.Product.ModelId,
            BatteryProfileId = _selectedBatteryProfile?.Id,
            BatteryProfileName = _selectedBatteryProfile?.Name ?? "",
        };
        _activeSession.Events.Add(new SessionEvent(now, "session", "会话自动记录已开始"));
        _activeSessionItem = SessionListItem.FromLive(_activeSession);
        ResetFeatureTracking();
        ReloadSessionItems(selectLive: true);
        AddInfoLog("会话已开始自动记录，断开时自动保存。");
    }

    private void AddSessionEvent(string kind, string message)
    {
        _activeSession?.Events.Add(new SessionEvent(DateTimeOffset.Now, kind, message));
    }

    private void ApplyStatusFeatureHooks(
        DeviceStatus status, SampleRecord record, SampleRow row, bool wasOutputOn, ProtectionState previousProtection)
    {
        if (status.OutputEnabled && !wasOutputOn)
        {
            _outputOnSince = DateTimeOffset.Now;
            _watchdogTriggered = false;
            AddInfoLog("输出已开启。");
        }
        else if (!status.OutputEnabled && wasOutputOn)
        {
            _outputOnSince = null;
            _watchdogTriggered = false;
            AddInfoLog("输出已关闭。");
        }
        if (status.Protection != previousProtection)
        {
            if (status.Protection != ProtectionState.Normal)
                AddInfoLog($"保护触发：{ProtectionText}。");
            else if (previousProtection != ProtectionState.Normal)
                AddInfoLog("保护状态已恢复正常。");
        }
        _previousOutputOn = status.OutputEnabled;
        _previousProtection = status.Protection;

        if (Safety.MaxContinuousOnMinutes > 0 && status.OutputEnabled && _outputOnSince.HasValue &&
            !_watchdogTriggered && DateTimeOffset.Now - _outputOnSince.Value >= TimeSpan.FromMinutes(Safety.MaxContinuousOnMinutes))
        {
            _watchdogTriggered = true;
            _ = DisableOutputForSafetyAsync("已达到最大连续输出时长");
        }

        if (_activeSession is null) return;
        _activeSession.Samples.Add(record);
        _activeSessionItem?.UpdateFromLive(_activeSession);
        if (_selectedSessionIsLive)
        {
            SelectedSessionSamples.Insert(0, row);
            while (SelectedSessionSamples.Count > 1200) SelectedSessionSamples.RemoveAt(SelectedSessionSamples.Count - 1);
            RefreshSelectedSessionView();
        }
        if (_analysisTargetChoice is { IsLive: true } && _activeSession.Samples.Count % 3 == 0)
            RecomputeAnalysis();
        if (_batteryTargetChoice is { IsLive: true } && _activeSession.Samples.Count % 3 == 0)
            RecomputeBatteryHealth();
        if (_activeSession.Samples.Count % 20 == 0 && _sessionStoreAvailable)
        {
            var snapshot = _activeSession.CloneSnapshot();
            snapshot.EndedAt = null;
            try { _sessionStore.SaveSession(snapshot); } catch { /* final save handles errors */ }
        }
    }

    private void FinalizeActiveSession(string reason)
    {
        var session = _activeSession;
        if (session is null) return;
        session.EndedAt = DateTimeOffset.Now;
        session.Events.Add(new SessionEvent(session.EndedAt.Value, "session", reason));
        _activeSession = null;
        _activeSessionItem = null;
        if (_sessionStoreAvailable)
        {
            try { _sessionStore.SaveSession(session); }
            catch (Exception ex) { AddInfoLog("会话保存失败：" + ex.Message); }
        }
        else
        {
            AddInfoLog("会话未能保存：本地数据库不可用。");
        }
        ReloadSessionItems(session.Id, selectLive: false);
    }

    private void ReloadSessionItems(Guid? selectId = null, bool selectLive = false)
    {
        if (_selectedSessionItem is null && !selectLive && !selectId.HasValue && _activeSession is null)
            selectId = null;
        _suppressSessionSelection = true;
        try
        {
            SessionItems.Clear();
            if (_activeSession is not null)
            {
                _activeSessionItem ??= SessionListItem.FromLive(_activeSession);
                _activeSessionItem.UpdateFromLive(_activeSession);
                SessionItems.Add(_activeSessionItem);
            }
            if (_sessionStoreAvailable)
            {
                try
                {
                    foreach (var summary in _sessionStore.GetSummaries())
                    {
                        if (_activeSession is not null && summary.Id == _activeSession.Id) continue;
                        SessionItems.Add(SessionListItem.FromSummary(summary));
                    }
                }
                catch (Exception ex)
                {
                    _sessionStoreAvailable = false;
                    AddInfoLog("读取会话历史失败：" + ex.Message);
                }
            }
        }
        finally
        {
            _suppressSessionSelection = false;
        }

        SessionListItem? target;
        if (selectLive) target = _activeSessionItem;
        else if (selectId.HasValue) target = SessionItems.FirstOrDefault(i => i.Id == selectId.Value);
        else target = SessionItems.FirstOrDefault(i => i.Id == _selectedSessionItem?.Id) ?? SessionItems.FirstOrDefault();
        target ??= _activeSessionItem ?? SessionItems.FirstOrDefault();
        SelectedSessionItem = target;
        RefreshAnalysisChoices();
        RefreshBatteryTargetChoices();
    }

    private void LoadSelectedSession(SessionListItem? item)
    {
        SelectedSessionSamples.Clear();
        if (item is null)
        {
            _selectedSessionIsLive = false;
            _selectedSessionRecord = null;
            RefreshSelectedSessionView();
            return;
        }
        if (item.IsLive)
        {
            _selectedSessionIsLive = true;
            _selectedSessionRecord = null;
            for (var i = _allSamples.Count - 1; i >= 0; i--) SelectedSessionSamples.Add(SampleRow.From(_allSamples[i]));
            while (SelectedSessionSamples.Count > 1200) SelectedSessionSamples.RemoveAt(SelectedSessionSamples.Count - 1);
        }
        else
        {
            _selectedSessionIsLive = false;
            _selectedSessionRecord = _sessionStoreAvailable && item.Id.HasValue ? _sessionStore.LoadSession(item.Id.Value) : null;
            if (_selectedSessionRecord is not null)
            {
                for (var i = _selectedSessionRecord.Samples.Count - 1; i >= 0; i--)
                    SelectedSessionSamples.Add(SampleRow.From(_selectedSessionRecord.Samples[i]));
            }
        }
        RefreshSelectedSessionView();
    }

    private void RefreshSelectedSessionView()
    {
        var source = _selectedSessionIsLive ? _activeSession : _selectedSessionRecord;
        if (source is null)
        {
            SelectedSessionTitle = "尚未选择会话";
            SelectedSessionMeta = "连接设备后，会自动记录每次会话";
            SelectedSessionPeriodText = "—";
            SelectedSessionDurationText = "—";
            SelectedSessionSamplesText = "—";
            SelectedSessionPeakPowerText = "—";
            SelectedSessionEnergyText = "—";
            SelectedSessionAlarmText = "—";
            SelectedSessionInfoText = "";
            SelectedSessionStateText = "";
        }
        else
        {
            var stats = SessionStatisticsCalculator.Calculate(source);
            SelectedSessionTitle = source.Name;
            SelectedSessionMeta = $"{source.DeviceName} · SN {source.SerialNumber} · {source.Firmware}";
            var end = source.EndedAt?.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "正在记录";
            SelectedSessionPeriodText = $"{source.StartedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss} → {end}";
            SelectedSessionDurationText = SessionReportExporter.FormatDuration(stats.DurationSeconds);
            SelectedSessionSamplesText = stats.SampleCount.ToString("N0", CultureInfo.InvariantCulture);
            SelectedSessionPeakPowerText = stats.PeakPowerWatts.ToString("F3", CultureInfo.InvariantCulture) + " W";
            SelectedSessionEnergyText = stats.EnergyWh.ToString("F3", CultureInfo.InvariantCulture) + " Wh";
            SelectedSessionAlarmText = stats.AlarmSamples.ToString("N0", CultureInfo.InvariantCulture);
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(source.Operator)) parts.Add($"操作员 {source.Operator}");
            if (!string.IsNullOrWhiteSpace(source.Tags)) parts.Add($"标签 {source.Tags}");
            if (!string.IsNullOrWhiteSpace(source.Notes)) parts.Add(source.Notes);
            SelectedSessionInfoText = parts.Count > 0 ? string.Join("  ·  ", parts) : "未填写操作员、标签或备注";
            SelectedSessionStateText = _selectedSessionIsLive ? "当前会话 · 正在记录" : "已保存会话";
        }
        OnPropertyChanged(string.Empty);
    }

    public void UpdateSelectedSessionInfo(string name, string operatorName, string tags, string notes)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("会话名称不能为空。");
        if (_selectedSessionIsLive && _activeSession is not null)
        {
            _activeSession.Name = name.Trim();
            _activeSession.Operator = operatorName.Trim();
            _activeSession.Tags = tags.Trim();
            _activeSession.Notes = notes.Trim();
            _activeSessionItem?.UpdateFromLive(_activeSession);
            if (_sessionStoreAvailable)
            {
                var snapshot = _activeSession.CloneSnapshot();
                snapshot.EndedAt = null;
                try { _sessionStore.SaveSession(snapshot); } catch { }
            }
            RefreshSelectedSessionView();
        }
        else if (_selectedSessionRecord is not null && _selectedSessionRecord.Id != Guid.Empty)
        {
            _selectedSessionRecord.Name = name.Trim();
            _selectedSessionRecord.Operator = operatorName.Trim();
            _selectedSessionRecord.Tags = tags.Trim();
            _selectedSessionRecord.Notes = notes.Trim();
            if (_sessionStoreAvailable)
                _sessionStore.UpdateSessionInfo(_selectedSessionRecord.Id, name.Trim(), operatorName.Trim(), tags.Trim(), notes.Trim());
            AddInfoLog($"会话信息已更新：「{name.Trim()}」。");
            ReloadSessionItems(_selectedSessionRecord.Id);
        }
        StatusMessage = "会话信息已更新。";
    }

    public void DeleteSelectedSession()
    {
        if (_selectedSessionIsLive || _selectedSessionRecord is null || !_sessionStoreAvailable)
            throw new InvalidOperationException("只能删除已保存的会话。");
        var name = _selectedSessionRecord.Name;
        _sessionStore.DeleteSession(_selectedSessionRecord.Id);
        _selectedSessionRecord = null;
        ReloadSessionItems();
        AddInfoLog($"已删除会话：「{name}」。");
        StatusMessage = $"已删除会话「{name}」。";
    }

    public SessionRecord? GetSelectedSessionSnapshot()
    {
        var source = _selectedSessionIsLive ? _activeSession : _selectedSessionRecord;
        return source?.CloneSnapshot();
    }

    public void ExportSelectedSessionReport(string path)
    {
        var session = GetSelectedSessionSnapshot() ?? throw new InvalidOperationException("当前没有可导出的会话。");
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        SessionReportExporter.WriteHtml(writer, session);
        AddInfoLog($"已导出会话报告：{path}");
        StatusMessage = $"已导出会话报告：{session.Name}";
    }

    public void ExportSelectedSessionCsv(string path)
    {
        var session = GetSelectedSessionSnapshot() ?? throw new InvalidOperationException("当前没有可导出的会话。");
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        CsvExporter.WriteSamples(writer, session.Samples);
        AddInfoLog($"已导出会话 CSV：{path}");
        StatusMessage = $"已导出 {session.Samples.Count} 条采样。";
    }
}
