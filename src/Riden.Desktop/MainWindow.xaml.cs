using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Riden.Core.Models;
using Riden.Core.Profiles;
using Riden.Core.Sessions;
using Riden.Desktop.Dialogs;
using Riden.Desktop.ViewModels;

namespace Riden.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _portRefreshTimer;
    private bool _allowClose;
    private bool _closingPrepared;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel(Dispatcher);
        DataContext = _vm;
        _vm.StatusSampled += OnStatusSampled;
        _vm.WireLogs.CollectionChanged += WireLogs_CollectionChanged;
        _portRefreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _portRefreshTimer.Tick += (_, _) =>
        {
            if (!_vm.IsConnected && !_vm.IsBusy) _vm.RefreshPorts();
        };
        Loaded += (_, _) =>
        {
            _vm.RefreshPorts();
            UpdatePageHeader(MainTabs.SelectedIndex);
            SyncNavigation(MainTabs.SelectedIndex);
            _portRefreshTimer.Start();
        };
        Closed += (_, _) => _portRefreshTimer.Stop();
    }

    private void OnStatusSampled(DeviceStatus status)
    {
        var number = _vm.SampleRows.Count > 0 ? _vm.SampleRows[0].Number : 0;
        OutputChart.AddSample(number, status.OutputVoltage, status.OutputCurrent);
    }

    private void WireLogs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is null)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_vm.WireLogs.Count == 0) return;
            try { DiagnosticsLogList?.ScrollIntoView(_vm.WireLogs[^1]); } catch { }
        }));
    }

    private async Task RunSafeAsync(Func<Task> action, string errorTitle = "操作未完成")
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            var actual = ex.GetBaseException();
            _vm.ReportError(errorTitle, actual);
            MessageBox.Show(this, actual.Message, errorTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RunSafe(Action action, string errorTitle = "操作未完成")
    {
        try { action(); }
        catch (Exception ex)
        {
            var actual = ex.GetBaseException();
            _vm.ReportError(errorTitle, actual);
            MessageBox.Show(this, actual.Message, errorTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- Navigation & window chrome ----------

    private void NavItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: var tag } && int.TryParse(tag?.ToString(), out var index))
            MainTabs.SelectedIndex = index;
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectionChanged bubbles from child ComboBoxes through the TabControl; only react to the tab strip itself.
        if (!ReferenceEquals(e.OriginalSource, MainTabs)) return;
        if (PageHeadline is null) return;
        UpdatePageHeader(MainTabs.SelectedIndex);
        SyncNavigation(MainTabs.SelectedIndex);
        if (_vm is not null && MainTabs.SelectedIndex == 4) _vm.RefreshAnalysisPage();
        if (_vm is not null && MainTabs.SelectedIndex == 5) _vm.RefreshBatteryPage();
    }

    private void UpdatePageHeader(int index)
    {
        var headers = new (string Title, string Subtitle)[]
        {
            ("运行总览", "实时掌握输出状态、设定值与设备健康"),
            ("输出程序", "把多段电压/电流步骤编排成可重复的自动化流程"),
            ("配置库", "保存、复用并快速应用命名输出配置"),
            ("会话记录", "自动保存每次连接，查看统计并导出报告"),
            ("分析工作台", "稳态统计、基线比较、可解释异常与测试判定"),
            ("电池体检", "按电池类型与自身历史基线筛查快升压、充电无进展与掉电快"),
            ("通信诊断", "查看原始 Modbus 报文与已确认的寄存器语义"),
            ("帮助与关于", "快速上手、兼容性范围与免责声明"),
        };
        if (index < 0 || index >= headers.Length) index = 0;
        PageHeadline.Text = headers[index].Title;
        PageSubheadline.Text = headers[index].Subtitle;
    }

    private void SyncNavigation(int index)
    {
        if (Nav0 is null) return;
        Nav0.IsChecked = index == 0;
        Nav1.IsChecked = index == 1;
        Nav2.IsChecked = index == 2;
        Nav3.IsChecked = index == 3;
        Nav4.IsChecked = index == 4;
        Nav5.IsChecked = index == 5;
        Nav6.IsChecked = index == 6;
        Nav7.IsChecked = index == 7;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;

        if (_vm.IsConnected || _vm.IsProgramRunning || _vm.IsWifiWaiting)
        {
            e.Cancel = true;
            if (_closingPrepared) return;
            _closingPrepared = true;
            if (_vm.IsConnected && _vm.IsOutputOn)
            {
                var message = _vm.Safety.AutoOutputOffOnDisconnect
                    ? "设备输出当前处于开启状态。程序将按安全护栏先关闭输出，然后断开并退出。\n\n继续退出吗？"
                    : "设备输出当前处于开启状态。当前安全设置不会自动关闭硬件输出，退出后电源可能继续带载。\n\n仍要退出吗？";
                var answer = MessageBox.Show(this, message, "退出确认", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes)
                {
                    _closingPrepared = false;
                    _vm.ReportInfo("已取消退出。");
                    return;
                }
            }
            if (!_vm.IsConnected && _vm.IsWifiWaiting && _vm.IsWifiReconnectOutputAtRisk)
            {
                var answer = MessageBox.Show(this,
                    "WiFi 链路已断开，断线前设备输出处于开启状态，程序无法确认输出已关闭。\n\n退出后将不再自动重连；请立即手动检查电源输出。\n\n仍要退出吗？",
                    "输出安全确认", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes)
                {
                    _closingPrepared = false;
                    _vm.ReportInfo("已取消退出，继续等待 WiFi 重连。");
                    return;
                }
            }
            if (_vm.IsWifiWaiting && !_vm.IsConnected)
            {
                try { await _vm.CancelWifiWaitAsync(); } catch { }
            }
            try { if (_vm.IsProgramRunning) await _vm.StopProgramAsync(); } catch { }
            try { await _vm.DisconnectAsync(); } catch (Exception ex) { _vm.ReportError("退出时断开连接失败", ex); }
            _allowClose = true;
            _vm.SaveSettings();
            _vm.Dispose();
            Close();
            return;
        }

        _allowClose = true;
        _vm.SaveSettings();
        _vm.Dispose();
    }

    // ---------- Connection ----------

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        OutputChart.Clear();
        await RunSafeAsync(() => _vm.ConnectRealAsync(), "连接失败");
    }

    private async void SimulatorButton_Click(object sender, RoutedEventArgs e)
    {
        OutputChart.Clear();
        await RunSafeAsync(() => _vm.ConnectSimulatorAsync(), "启动模拟器失败");
    }

    private async void WifiConnectButton_Click(object sender, RoutedEventArgs e)
    {
        OutputChart.Clear();
        await RunSafeAsync(() => _vm.ConnectWifiAsync(), "WiFi 连接失败");
    }

    private async void WifiCancelButton_Click(object sender, RoutedEventArgs e)
    {
        await CancelWifiWaitWithSafetyAsync();
    }

    private async void HeaderDisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsWifiWaiting && !_vm.IsConnected)
        {
            await CancelWifiWaitWithSafetyAsync();
            OutputChart.Clear();
            return;
        }
        await RunSafeAsync(async () =>
        {
            await _vm.DisconnectAsync();
            OutputChart.Clear();
        }, "断开连接失败");
    }

    private async Task CancelWifiWaitWithSafetyAsync()
    {
        if (_vm.IsWifiReconnectOutputAtRisk)
        {
            var answer = MessageBox.Show(this,
                "WiFi 链路已断开，断线前设备输出处于开启状态，程序无法确认输出已关闭。\n\n取消等待后将不再自动重连；请立即手动检查电源输出。\n\n仍要取消吗？",
                "输出安全确认", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                _vm.ReportInfo("已取消操作，继续等待 WiFi 重连。");
                return;
            }
        }
        await RunSafeAsync(() => _vm.CancelWifiWaitAsync(), "取消 WiFi 等待失败");
    }

    private void RefreshPortsButton_Click(object sender, RoutedEventArgs e)
    {
        _vm.RefreshPorts();
        _vm.SaveSettings();
    }

    private void AddressDownButton_Click(object sender, RoutedEventArgs e) => _vm.SetAddressByDelta(-1);
    private void AddressUpButton_Click(object sender, RoutedEventArgs e) => _vm.SetAddressByDelta(1);
    private void ClearWireLogsButton_Click(object sender, RoutedEventArgs e) => _vm.ClearWireLogs();

    // ---------- Setpoints ----------

    private async Task ApplySetpointsWithFocusCommitAsync()
    {
        _vm.IsVoltageEditing = false;
        _vm.IsCurrentEditing = false;
        await RunSafeAsync(_vm.ApplySetpointsAsync, "应用设定失败");
    }

    private async void ApplySetpointsButton_Click(object sender, RoutedEventArgs e)
        => await ApplySetpointsWithFocusCommitAsync();

    private void VoltageMinusButton_Click(object sender, RoutedEventArgs e)
    {
        _vm.VoltageKnobValue = Math.Max(0, _vm.VoltageKnobValue - 0.1);
        _vm.CommitVoltageEdit();
    }

    private void VoltagePlusButton_Click(object sender, RoutedEventArgs e)
    {
        _vm.VoltageKnobValue = Math.Min(_vm.VoltageKnobMax, _vm.VoltageKnobValue + 0.1);
        _vm.CommitVoltageEdit();
    }

    private void CurrentMinusButton_Click(object sender, RoutedEventArgs e)
    {
        _vm.CurrentKnobValue = Math.Max(0, _vm.CurrentKnobValue - 0.1);
        _vm.CommitCurrentEdit();
    }

    private void CurrentPlusButton_Click(object sender, RoutedEventArgs e)
    {
        _vm.CurrentKnobValue = Math.Min(_vm.CurrentKnobMax, _vm.CurrentKnobValue + 0.1);
        _vm.CommitCurrentEdit();
    }

    private void VoltageSetBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => _vm.IsVoltageEditing = true;
    private void CurrentSetBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => _vm.IsCurrentEditing = true;

    private void VoltageSetBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _vm.IsVoltageEditing = false;
        _vm.CommitVoltageEdit();
    }

    private void CurrentSetBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _vm.IsCurrentEditing = false;
        _vm.CommitCurrentEdit();
    }

    private async void VoltageSetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await ApplySetpointsWithFocusCommitAsync();
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CommitVoltageEdit();
            Focus();
        }
    }

    private async void CurrentSetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await ApplySetpointsWithFocusCommitAsync();
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CommitCurrentEdit();
            Focus();
        }
    }

    // ---------- Output / utilities ----------

    private async void ToggleOutputButton_Click(object sender, RoutedEventArgs e)
        => await RunSafeAsync(_vm.ToggleOutputAsync, "切换输出失败");

    private async void ToggleRangeButton_Click(object sender, RoutedEventArgs e)
        => await RunSafeAsync(_vm.ToggleCurrentRangeAsync, "切换量程失败");

    private async void SyncClockButton_Click(object sender, RoutedEventArgs e)
        => await RunSafeAsync(_vm.SyncClockAsync, "同步时间失败");

    private async void ApplyBrightnessButton_Click(object sender, RoutedEventArgs e)
        => await RunSafeAsync(_vm.ApplyBrightnessAsync, "设置背光失败");

    private void OpenSafetySettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var product = _vm.CurrentProduct ?? ProductCatalog.FindByModelId("60125")!;
        var dialog = new SafetySettingsDialog(_vm.Safety, product) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ResultSettings is not null)
            _vm.UpdateSafetySettings(dialog.ResultSettings);
    }

    private static string TimestampForFile() => DateTime.Now.ToString("yyyyMMdd_HHmmss");

    private async void PresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: var tag } || !int.TryParse(tag.ToString(), out var index)) return;
        var product = _vm.CurrentProduct;
        if (product is null) return;

        await RunSafeAsync(async () =>
        {
            var preset = await _vm.ReadPresetAsync(index);
            var dialog = new PresetDialog(index, preset, product) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.ResultPreset is not null)
                await _vm.ApplyPresetAsync(dialog.ResultPreset, dialog.SaveToDevice, dialog.ApplyToOutput);
        }, "快捷预设操作失败");
    }

    private void ClearChartButton_Click(object sender, RoutedEventArgs e)
    {
        OutputChart.Clear();
        _vm.ReportInfo("曲线已清除；历史采样仍保留，可在“会话记录”页面导出。");
    }

    // ---------- Local recipe library ----------

    private void RecipeNewButton_Click(object sender, RoutedEventArgs e)
    {
        var product = _vm.CurrentProduct ?? ProductCatalog.FindByModelId("60125")!;
        var dialog = new RecipeDialog(product) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ResultRecipe is not null)
            RunSafe(() => _vm.SaveRecipe(dialog.ResultRecipe), "保存配置失败");
    }

    private void RecipeFromCurrentButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsConnected) return;
        RunSafe(() =>
        {
            var product = _vm.CurrentProduct ?? ProductCatalog.FindByModelId("60125")!;
            var template = _vm.CreateRecipeFromCurrent();
            var dialog = new RecipeDialog(product, null, template) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.ResultRecipe is not null)
                _vm.SaveRecipe(dialog.ResultRecipe);
        }, "从当前设定创建配置失败");
    }

    private void RecipeEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Recipe recipe }) return;
        var product = ProductCatalog.FindByModelId(recipe.ModelId) ?? _vm.CurrentProduct ?? ProductCatalog.FindByModelId("60125")!;
        var dialog = new RecipeDialog(product, recipe) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ResultRecipe is not null)
            RunSafe(() => _vm.SaveRecipe(dialog.ResultRecipe), "保存配置失败");
    }

    private void RecipeDuplicateButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Recipe recipe }) RunSafe(() => _vm.DuplicateRecipe(recipe.Id), "复制配置失败");
    }

    private void RecipeDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Recipe recipe }) return;
        var answer = MessageBox.Show(this, $"删除本地配置「{recipe.Name}」？此操作不可撤销。", "删除配置",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) RunSafe(() => _vm.DeleteRecipe(recipe.Id), "删除配置失败");
    }

    private void RecipeFavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Recipe recipe }) RunSafe(() => _vm.ToggleRecipeFavorite(recipe.Id), "更新收藏失败");
    }

    private async void RecipeApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Recipe recipe })
            await RunSafeAsync(() => _vm.ApplyRecipeAsync(recipe), "应用配置失败");
    }

    private void RecipeTestSpecButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Recipe recipe }) return;
        var product = ProductCatalog.FindByModelId(recipe.ModelId) ?? _vm.CurrentProduct ?? ProductCatalog.FindByModelId("60125")!;
        var dialog = new TestSpecDialog(product, recipe.TestSpec) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ResultSpec is not null)
            RunSafe(() => _vm.SaveRecipeTestSpec(recipe.Id, dialog.ResultSpec), "保存测试规格失败");
    }

    private void RefreshAnalysisButton_Click(object sender, RoutedEventArgs e)
        => RunSafe(_vm.RefreshAnalysisPage, "刷新分析失败");

    // ---------- Battery health screening ----------

    private void NewBatteryProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var product = _vm.CurrentProduct ?? ProductCatalog.FindByModelId("60125")!;
        var dialog = new BatteryProfileDialog(product) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ResultProfile is not null)
            RunSafe(() => _vm.SaveBatteryProfile(dialog.ResultProfile), "保存电池档案失败");
    }

    private void EditBatteryProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var profile = _vm.SelectedBatteryProfile;
        if (profile is null) return;
        var product = _vm.CurrentProduct ?? ProductCatalog.FindByModelId("60125")!;
        var dialog = new BatteryProfileDialog(product, profile) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ResultProfile is not null)
            RunSafe(() => _vm.SaveBatteryProfile(dialog.ResultProfile), "保存电池档案失败");
    }

    private void DeleteBatteryProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var profile = _vm.SelectedBatteryProfile;
        if (profile is null) return;
        var answer = MessageBox.Show(this,
            $"删除电池档案「{profile.Name}」？\n历史会话仍保留，但不再参与这个档案的基线。", "删除电池档案",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) RunSafe(() => _vm.DeleteBatteryProfile(profile.Id), "删除电池档案失败");
    }

    private void RefreshBatteryPageButton_Click(object sender, RoutedEventArgs e)
        => RunSafe(_vm.RefreshBatteryPage, "刷新电池体检失败");

    private void ImportRecipesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入本地配置库",
            Filter = "配置库 JSON (*.json)|*.json|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
            RunSafe(() => _vm.ImportRecipes(dialog.FileName), "导入配置失败");
    }

    private void ExportRecipesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出本地配置库",
            Filter = "配置库 JSON (*.json)|*.json",
            FileName = $"rd6012p_recipes_{TimestampForFile()}.json",
            DefaultExt = ".json",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) == true) RunSafe(() => _vm.ExportRecipes(dialog.FileName), "导出配置失败");
    }

    // ---------- Session recorder ----------

    private void ExportSessionReportButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出会话报告",
            Filter = "HTML 报告 (*.html)|*.html",
            FileName = $"rd6012p_session_{TimestampForFile()}.html",
            DefaultExt = ".html",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) == true)
            RunSafe(() => _vm.ExportSelectedSessionReport(dialog.FileName), "导出会话报告失败");
    }

    private void ExportSessionCsvButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出会话 CSV",
            Filter = "CSV 文件 (*.csv)|*.csv",
            FileName = $"rd6012p_session_{TimestampForFile()}.csv",
            DefaultExt = ".csv",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) == true)
            RunSafe(() => _vm.ExportSelectedSessionCsv(dialog.FileName), "导出会话 CSV 失败");
    }

    private void EditSessionInfoButton_Click(object sender, RoutedEventArgs e)
    {
        var snapshot = _vm.GetSelectedSessionSnapshot();
        if (snapshot is null) return;
        var dialog = new SessionInfoDialog(snapshot.Name, snapshot.Operator, snapshot.Tags, snapshot.Notes) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            RunSafe(() => _vm.UpdateSelectedSessionInfo(dialog.ResultName, dialog.ResultOperator, dialog.ResultTags, dialog.ResultNotes),
                "更新会话信息失败");
        }
    }

    private void DeleteSessionButton_Click(object sender, RoutedEventArgs e)
    {
        var snapshot = _vm.GetSelectedSessionSnapshot();
        if (snapshot is null) return;
        var answer = MessageBox.Show(this, $"删除会话「{snapshot.Name}」？\n会话的采样与事件会一并删除，且不可撤销。", "删除会话",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) RunSafe(_vm.DeleteSelectedSession, "删除会话失败");
    }

    // ---------- Program output ----------

    private void CommitProgramGridEdits()
    {
        try
        {
            ProgramGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            ProgramGrid.CommitEdit(DataGridEditingUnit.Row, true);
        }
        catch
        {
            // Nothing to commit.
        }
    }

    private async void ProgramStartButton_Click(object sender, RoutedEventArgs e)
    {
        CommitProgramGridEdits();
        await RunSafeAsync(_vm.StartProgramAsync, "无法启动输出程序");
    }

    private void ProgramPauseButton_Click(object sender, RoutedEventArgs e) => _vm.PauseProgram();
    private void ProgramResumeButton_Click(object sender, RoutedEventArgs e) => _vm.ResumeProgram();
    private async void ProgramStopButton_Click(object sender, RoutedEventArgs e)
        => await RunSafeAsync(_vm.StopProgramAsync, "停止程序失败");

    private void AddProgramStepButton_Click(object sender, RoutedEventArgs e)
    {
        CommitProgramGridEdits();
        _vm.AddProgramStep();
        if (_vm.ProgramSteps.Count > 0)
        {
            var last = _vm.ProgramSteps[^1];
            ProgramGrid.SelectedItem = last;
            ProgramGrid.ScrollIntoView(last);
        }
    }

    private void RemoveProgramStepButton_Click(object sender, RoutedEventArgs e)
    {
        CommitProgramGridEdits();
        _vm.RemoveProgramStep(ProgramGrid.SelectedIndex);
    }

    private void LoadDemoProgramButton_Click(object sender, RoutedEventArgs e)
    {
        _vm.LoadDemoProgram();
        _vm.ReportInfo("已载入示例输出程序。");
    }

    private void ImportProgramButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入输出程序 CSV",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
            RunSafe(() => _vm.ImportProgram(dialog.FileName), "导入程序失败");
    }

    private void ExportProgramButton_Click(object sender, RoutedEventArgs e)
    {
        CommitProgramGridEdits();
        var dialog = new SaveFileDialog
        {
            Title = "导出输出程序 CSV",
            Filter = "CSV 文件 (*.csv)|*.csv",
            FileName = $"rd6012p_program_{TimestampForFile()}.csv",
            DefaultExt = ".csv",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) == true)
            RunSafe(() => _vm.ExportProgram(dialog.FileName), "导出程序失败");
    }

    // ---------- Samples ----------

    private void ExportSamplesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出采样 CSV",
            Filter = "CSV 文件 (*.csv)|*.csv",
            FileName = $"rd6012p_samples_{TimestampForFile()}.csv",
            DefaultExt = ".csv",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) == true)
            RunSafe(() => _vm.ExportSamples(dialog.FileName), "导出采样失败");
    }

    private void ClearSamplesButton_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, "清空当前的全部采样记录与曲线？此操作不可撤销。", "清空采样",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        _vm.ClearSamples();
        OutputChart.Clear();
        _vm.ReportInfo("采样记录与曲线已清空。");
    }
}
