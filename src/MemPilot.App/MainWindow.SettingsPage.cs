using System.IO;
using MemPilot.Models;
using MemPilot.Services;
using System.Threading.Tasks;

namespace MemPilot.App;

public partial class MainWindow : Window
{
    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (SetAutoStart == null) return;
        bool want = SetAutoStart.IsChecked == true;
        StartupService.SetAutoStart(want); // applies immediately, not on "save"
        // 不写 config：注册表 Run 键才是唯一真实来源（StartupService.IsAutoStart 读它）。
        // 旧字段 StartWithWindows 只写不读，会让 config.json 与真实开机项长期不一致（v0.54.0 删除）。
        _vm.Status = want ? UiStrings.Get("Settings_AutoStartOn") : UiStrings.Get("Settings_AutoStartOff");
    }

    private void StartMinimized_Changed(object sender, RoutedEventArgs e)
    {
        if (_config == null || SetStartMinimized == null) return;
        _config.Config.StartMinimizedToTray = SetStartMinimized.IsChecked == true;
        _config.Save();
    }

    private void ResumeOnChange_Changed(object sender, RoutedEventArgs e)
    {
        if (_config == null || SetResumeOnModeChange == null) return;
        _config.Config.ResumeSuspendedOnModeChange = SetResumeOnModeChange.IsChecked == true;
        _config.Save();
    }

    /// <summary>v0.78.0（#11）：设置页即时显示/隐藏三个高级页面。</summary>
    private void ShowHiddenPages_Changed(object sender, RoutedEventArgs e)
    {
        if (_config == null || SetShowHiddenPages == null) return;
        _config.Config.ShowHiddenPages = SetShowHiddenPages.IsChecked == true;
        _config.Save();
        ApplyHiddenPages(_config.Config.ShowHiddenPages);
    }

    /// <summary>v0.89.0：设置页自有项目登记列表——按条目移除（程序未运行时也可撤销）。</summary>
    private async void RemoveOwnProject_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MemPilot.Models.FeedbackEntry entry) return;
        _vm.RemoveOwnProjectEntry(entry);
        _vm.SetActionStatus(_vm.Status);
        await _vm.RefreshAsync();
    }
    private bool _languageInit;

    /// <summary>v0.19.0：语言切换。DynamicResource 自动刷新 XAML；code-behind 文案在
    /// 下一次刷新时重建（清空 Status + RefreshAsync）。v0.54.0：删除了从未被订阅的
    /// WpfStrings.Changed 事件——注释曾声称它负责重建，实际没有任何消费者。</summary>
    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_languageInit || _config == null || SetLanguage?.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString() ?? "auto";
        if (tag == _config.Config.Language) return;
        _config.Config.Language = tag;
        _config.Save();
        try
        {
            Localization.WpfStrings.Apply(tag);
            _vm.Status = "";   // 让下一次刷新重建状态栏文案
            _ = _vm.RefreshAsync();
        }
        catch (Exception ex) { MemPilot.Helpers.Diag.Record("i18n:switch", ex); }
    }

    /// <summary>
    /// 按 Tag 找到语言项在 ComboBox 里的位置；找不到回退到 auto（索引 0）。
    /// v0.35.0：不再用硬编码 index——加语言只改 XAML，代码不动。
    /// </summary>
    private int FindLanguageIndex(string tag)
    {
        for (int i = 0; i < SetLanguage.Items.Count; i++)
        {
            if (SetLanguage.Items[i] is ComboBoxItem it &&
                string.Equals(it.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return 0;
    }

    private bool _settingsLoading;
    private bool _settingsWatchersHooked;
    private string _settingsBaseline = "";
    internal bool _handlingSettingsLeave;

    /// <summary>v0.104.0（D23）：设置页所有输入事件冒泡到 SettingsRoot，用于实时更新脏状态。</summary>
    private void HookSettingsWatchers()
    {
        if (_settingsWatchersHooked || SettingsRoot == null) return;
        _settingsWatchersHooked = true;
        SettingsRoot.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new System.Windows.Controls.TextChangedEventHandler((_, _) => OnSettingsEdited()));
        SettingsRoot.AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent,
            new RoutedEventHandler((_, _) => OnSettingsEdited()));
        SettingsRoot.AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent,
            new RoutedEventHandler((_, _) => OnSettingsEdited()));
        SettingsRoot.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,
            new SelectionChangedEventHandler((_, _) => OnSettingsEdited()));
    }

    private void OnSettingsEdited()
    {
        if (_settingsLoading || !_settingsTabInit || _handlingSettingsLeave) return;
        UpdateSettingsDirtyHint();
    }

    internal bool SettingsDirty => _settingsTabInit && !_settingsLoading
        && CaptureSettingsFingerprint() != _settingsBaseline;

    private void UpdateSettingsDirtyHint()
    {
        if (SettingsDirtyHint == null) return;
        SettingsDirtyHint.Visibility = SettingsDirty ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>延迟保存字段的指纹（不含即时保存项：语言/开机自启/最小化/隐藏页/更新检查）。</summary>
    private string CaptureSettingsFingerprint()
    {
        var sb = new System.Text.StringBuilder(512);
        foreach (var tb in new[]
                 {
                     SetCpu, SetIdle, SetRefresh, SetMinAge, SetObservations, SetGraceful,
                     SetEndpoint, SetApiKey, TxtAutoOptimizeMinutes, TxtAutoOptimizePercent,
                     SetLeasePort, SetExternalProjectsPath, SetProjectQuietStart, SetProjectQuietEnd,
                     SetHotkey, ProtectedListEditor, WhitelistEditor, BlacklistEditor, SetAutoLeaseAiGb
                 })
            sb.Append(tb?.Text ?? "").Append('\u001f');
        foreach (var cb in new[]
                 {
                     SetOnlineEnabled, SetAutoCleanup, SetAutoClose, SetAutoJunkSweep, SetStartupJunkPolicy,
                     SetStartupJunkShadow, SetJunkAdvice, SetLongResidentAdvice, SetWslHint,
                     SetAutoJunkSweepOrphansOnly, SetAutoCommitRelief, SetCommitReliefL3, SetAutoOptimize,
                     SetAutoOptimizeInterval, SetAutoOptimizeOnLowMem, SetLeaseApi, SetProjectHistory,
                     SetProjectAlerts, SetProjectQuietEnabled, SetShowAlerts, SetGpuSampling, SetNetSampling,
                     SetEventLog, SetHotkeyEnabled, SetAutoLeaseAi
                 })
            sb.Append(cb?.IsChecked?.ToString() ?? "").Append('\u001f');
        sb.Append((SetGpuInterval?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "").Append('\u001f');
        sb.Append((SetNetInterval?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "");
        return sb.ToString();
    }

    private void InitSettingsTab()
    {
        if (_settingsTabInit || SetCpu == null) return;
        _settingsLoading = true;
        try
        {
        _settingsTabInit = true;
        _languageInit = true;
        // v0.35.0：按 Tag 匹配而不是硬编码 index——加语言只改 XAML，这里不用动。
        var lang = _config.Config.Language ?? "auto";
        SetLanguage.SelectedIndex = FindLanguageIndex(lang);
        _languageInit = false;
        SetCpu.Text = _config.Config.UnusedCpuThresholdPercent.ToString();
        SetIdle.Text = _config.Config.UnusedIdleMinutes.ToString();
        SetRefresh.Text = _config.Config.RefreshIntervalSeconds.ToString();
        SetMinAge.Text = _config.Config.MinProcessAgeSeconds.ToString();
        SetObservations.Text = _config.Config.RequiredIdleObservations.ToString();
        SetGraceful.Text = _config.Config.GracefulCloseTimeoutSeconds.ToString();
        SetEndpoint.Text = _config.Config.OnlineLookupEndpoint;
        SetApiKey.Text = _config.Config.OnlineLookupApiKey;
        SetOnlineEnabled.IsChecked = _config.Config.OnlineLookupEnabled;
        SetUpdateCheckEnabled.IsChecked = _config.Config.UpdateCheckEnabled;
        SetAutoCleanup.IsChecked = _config.Config.AutoCleanupEnabled;
        SetAutoClose.IsChecked = _config.Config.AutoCloseCleanMatches;
        SetAutoJunkSweep.IsChecked = _config.Config.AutoJunkSweepEnabled;
        SetStartupJunkPolicy.IsChecked = _config.Config.StartupJunkPolicyEnabled;
        SetStartupJunkShadow.IsChecked = _config.Config.StartupJunkShadowMode;
        SetJunkAdvice.IsChecked = _config.Config.JunkAdviceEnabled;
        SetLongResidentAdvice.IsChecked = _config.Config.LongResidentAdviceEnabled;
        SetWslHint.IsChecked = _config.Config.WslShutdownHintEnabled;
        SetAutoJunkSweepOrphansOnly.IsChecked = _config.Config.AutoJunkSweepOrphansOnly;
        SetAutoCommitRelief.IsChecked = _config.Config.AutoCommitReliefEnabled;
        SetCommitReliefL3.IsChecked = _config.Config.CommitReliefL3Enabled;
        SetAutoOptimize.IsChecked = _config.Config.AutoOptimizeEnabled;
        SetAutoOptimizeInterval.IsChecked = _config.Config.AutoOptimizeIntervalEnabled;
        TxtAutoOptimizeMinutes.Text = _config.Config.AutoOptimizeIntervalMinutes.ToString();
        TxtAutoOptimizePercent.Text = _config.Config.AutoOptimizeThresholdPercent.ToString();
        SetAutoOptimizeOnLowMem.IsChecked = _config.Config.AutoOptimizeOnLowMemory;
        SetLeaseApi.IsChecked = _config.Config.LeaseApiEnabled;
        SetLeasePort.Text = _config.Config.LeaseApiPort.ToString();
        SetExternalProjectsPath.Text = _config.Config.ExternalProjectsPath;
        // v0.97.0：多节点清单（旧单节点已在 ConfigStore 迁移为 default 节点）；表单用于添加/编辑节点。
        _editingNodeId = "";
        RefreshNodeSettingsList();
        ClearNodeForm();
        RefreshDataUsage();   // v0.86.0（R-21）
        SetProjectHistory.IsChecked = _config.Config.ProjectHistoryEnabled;
        SetProjectAlerts.IsChecked = _config.Config.ProjectAlertsEnabled;
        SetProjectQuietEnabled.IsChecked = _config.Config.ProjectAlertsQuietHoursEnabled;
        SetProjectQuietStart.Text = _config.Config.ProjectAlertsQuietStart;
        SetProjectQuietEnd.Text = _config.Config.ProjectAlertsQuietEnd;
        SetLeaseToken.Text = _vm.LeaseToken;
        SetAutoLeaseAi.IsChecked = _config.Config.AutoLeaseForAiEnabled;
        SetAutoLeaseAiGb.Text = _config.Config.AutoLeaseForAiGb.ToString("0.#");
        SetShowAlerts.IsChecked = _config.Config.ShowAlerts;
        SetGpuSampling.IsChecked = _config.Config.GpuSamplingEnabled;
        SelectGpuInterval(_config.Config.GpuSampleIntervalSeconds);
        SetNetSampling.IsChecked = _config.Config.NetworkSamplingEnabled;
        SelectNetInterval(_config.Config.NetworkSampleIntervalSeconds);
        SetAutoStart.IsChecked = StartupService.IsAutoStart();
        SetStartMinimized.IsChecked = _config.Config.StartMinimizedToTray;
        SetShowHiddenPages.IsChecked = _config.Config.ShowHiddenPages;
        SetHotkeyEnabled.IsChecked = _config.Config.GlobalHotkeyEnabled;
        SetHotkey.Text = _config.Config.GlobalHotkey;
        SetEventLog.IsChecked = _config.Config.WriteEventLogAudit;
        SetResumeOnModeChange.IsChecked = _config.Config.ResumeSuspendedOnModeChange;
        ProtectedListEditor.Text = string.Join("\n", _config.Config.ProtectedNames);
        WhitelistEditor.Text = string.Join("\n", _config.Config.Whitelist);
        BlacklistEditor.Text = string.Join("\n", _config.Config.Blacklist);
        _vm.RefreshShadowCalibration(); // 影子结算：进设置页即算一次（1000 条内存内，无 IO）
        _vm.RefreshDiagnostics();       // 落盘诊断：失败计数 + 最近一条
        }
        finally
        {
            HookSettingsWatchers();
            _settingsLoading = false;
            _settingsBaseline = CaptureSettingsFingerprint();
            UpdateSettingsDirtyHint();
        }
    }

    private void RefreshShadowCalibration_Click(object sender, RoutedEventArgs e) => _vm.RefreshShadowCalibration();

    private void RegenerateLeaseToken_Click(object sender, RoutedEventArgs e)
    {
        _vm.RegenerateLeaseToken();
        SetLeaseToken.Text = _vm.LeaseToken;
        _vm.Status = UiStrings.Get("Settings_TokenRegenerated");
    }

    // ---- 显存采样设置（v0.3.4）----

    private void SelectGpuInterval(int seconds)
    {
        foreach (var item in SetGpuInterval.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is string t && int.TryParse(t, out var s) && s == seconds)
            {
                SetGpuInterval.SelectedItem = item;
                return;
            }
        }
        SetGpuInterval.SelectedIndex = 1; // 30s
    }

    private int SelectedGpuInterval()
        => SetGpuInterval.SelectedItem is ComboBoxItem { Tag: string t } && int.TryParse(t, out var s)
            ? Math.Clamp(s, 15, 300)
            : 30;

    // ---- 网络采样设置（v0.44.0）----

    private void SelectNetInterval(int seconds)
    {
        foreach (var item in SetNetInterval.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is string t && int.TryParse(t, out var s) && s == seconds)
            {
                SetNetInterval.SelectedItem = item;
                return;
            }
        }
        SetNetInterval.SelectedIndex = 1; // 15s（默认）
    }

    private int SelectedNetInterval()
        => SetNetInterval.SelectedItem is ComboBoxItem { Tag: string t } && int.TryParse(t, out var s)
            ? Math.Clamp(s, 5, 300)
            : 15;

    // ---- 程序清单（v0.3.0）----

    private async void RebuildCatalog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.RebuildProgramCatalogAsync();
            await _vm.RefreshAsync();
        }
        catch (Exception ex) { _vm.Status = UiStrings.Get("Settings_CatalogFailed") + ex.Message; }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(SetCpu.Text, out var cpu)) _config.Config.UnusedCpuThresholdPercent = cpu;
        if (int.TryParse(SetIdle.Text, out var idle)) _config.Config.UnusedIdleMinutes = idle;
        if (int.TryParse(SetRefresh.Text, out var rf)) _config.Config.RefreshIntervalSeconds = Math.Max(3, rf);
        if (int.TryParse(SetMinAge.Text, out var age)) _config.Config.MinProcessAgeSeconds = age;
        if (int.TryParse(SetObservations.Text, out var obs)) _config.Config.RequiredIdleObservations = Math.Max(1, obs);
        if (int.TryParse(SetGraceful.Text, out var gr)) _config.Config.GracefulCloseTimeoutSeconds = Math.Max(2, gr);
        _config.Config.OnlineLookupEndpoint = SetEndpoint.Text;
        _config.Config.OnlineLookupApiKey = SetApiKey.Text;
        _config.Config.OnlineLookupEnabled = SetOnlineEnabled.IsChecked == true;
        // UpdateCheckEnabled 由复选框的即时处理器（UpdateCheck_Changed）保存，这里不重复写。
        _config.Config.AutoCleanupEnabled = SetAutoCleanup.IsChecked == true;
        _config.Config.AutoCloseCleanMatches = SetAutoClose.IsChecked == true;
        _config.Config.AutoJunkSweepEnabled = SetAutoJunkSweep.IsChecked == true;
        _config.Config.StartupJunkPolicyEnabled = SetStartupJunkPolicy.IsChecked == true;
        _config.Config.StartupJunkShadowMode = SetStartupJunkShadow.IsChecked == true;
        _config.Config.JunkAdviceEnabled = SetJunkAdvice.IsChecked == true;
        _config.Config.LongResidentAdviceEnabled = SetLongResidentAdvice.IsChecked == true;
        _config.Config.WslShutdownHintEnabled = SetWslHint.IsChecked == true;
        _config.Config.AutoJunkSweepOrphansOnly = SetAutoJunkSweepOrphansOnly.IsChecked == true;
        _config.Config.AutoCommitReliefEnabled = SetAutoCommitRelief.IsChecked == true;
        _config.Config.CommitReliefL3Enabled = SetCommitReliefL3.IsChecked == true;
        _config.Config.AutoOptimizeEnabled = SetAutoOptimize.IsChecked == true;
        _config.Config.AutoOptimizeIntervalEnabled = SetAutoOptimizeInterval.IsChecked == true;
        if (int.TryParse(TxtAutoOptimizeMinutes.Text, out var optMin) && optMin is >= 1 and <= 720)
            _config.Config.AutoOptimizeIntervalMinutes = optMin;
        if (int.TryParse(TxtAutoOptimizePercent.Text, out var optPct) && optPct is >= 1 and <= 90)
            _config.Config.AutoOptimizeThresholdPercent = optPct;
        _config.Config.AutoOptimizeOnLowMemory = SetAutoOptimizeOnLowMem.IsChecked == true;
        _config.Config.LeaseApiEnabled = SetLeaseApi.IsChecked == true;
        if (int.TryParse(SetLeasePort.Text, out var leasePort) && leasePort is >= 1024 and <= 65535)
            _config.Config.LeaseApiPort = leasePort;
        _config.Config.AutoLeaseForAiEnabled = SetAutoLeaseAi.IsChecked == true;
        if (double.TryParse(SetAutoLeaseAiGb.Text, out var autoGb))
            _config.Config.AutoLeaseForAiGb = Math.Clamp(autoGb, 1, 64);
        _config.Config.ExternalProjectsPath = (SetExternalProjectsPath.Text ?? "").Trim();   // v0.71.0
        // v0.97.0：节点以 nodeApiNodes 清单为准（表单「添加/更新节点」写入清单；旧单节点字段保留作兼容回退）。
        NodeRegistry.Normalize(_config.Config);
        _config.Config.ProjectHistoryEnabled = SetProjectHistory.IsChecked == true;          // v0.73.0
        _config.Config.ProjectAlertsEnabled = SetProjectAlerts.IsChecked == true;            // v0.73.0
        _config.Config.ProjectAlertsQuietHoursEnabled = SetProjectQuietEnabled.IsChecked == true;   // v0.74.0
        // v0.86.0（R-14）：非法时间不再静默沿用旧值。
        bool quietStartOk = MemPilot.Services.ProjectQuietHours.TryParse(SetProjectQuietStart.Text, out var qs);
        bool quietEndOk = MemPilot.Services.ProjectQuietHours.TryParse(SetProjectQuietEnd.Text, out var qe);
        if (quietStartOk) _config.Config.ProjectAlertsQuietStart = qs.ToString(@"hh\:mm");
        if (quietEndOk) _config.Config.ProjectAlertsQuietEnd = qe.ToString(@"hh\:mm");
        if (!quietStartOk || !quietEndOk)
            _vm.SetActionStatus(UiStrings.Get("Settings_QuietHoursInvalid"));
        _config.Config.ShowAlerts = SetShowAlerts.IsChecked == true;
        _config.Config.GpuSamplingEnabled = SetGpuSampling.IsChecked == true;
        _config.Config.GpuSampleIntervalSeconds = SelectedGpuInterval();
        _config.Config.NetworkSamplingEnabled = SetNetSampling.IsChecked == true;
        _config.Config.NetworkSampleIntervalSeconds = SelectedNetInterval();
        if (AutoSwitchCheck != null) _config.Config.AutoModeSwitch = AutoSwitchCheck.IsChecked == true;
        _config.Config.StartMinimizedToTray = SetStartMinimized.IsChecked == true;
        _config.Config.ShowHiddenPages = SetShowHiddenPages.IsChecked == true;
        _config.Config.WriteEventLogAudit = SetEventLog.IsChecked == true;
        _config.Config.ResumeSuspendedOnModeChange = SetResumeOnModeChange.IsChecked == true;
        WindowsEventLog.Enabled = _config.Config.WriteEventLogAudit;
        _config.Config.GlobalHotkeyEnabled = SetHotkeyEnabled.IsChecked == true;
        _config.Config.GlobalHotkey = SetHotkey.Text.Trim().ToUpperInvariant();
        var wantAutoStart = SetAutoStart.IsChecked == true;
        if (wantAutoStart != StartupService.IsAutoStart()) StartupService.SetAutoStart(wantAutoStart);
        _config.Config.ProtectedNames = ProtectedListEditor.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
        _config.Config.Whitelist = WhitelistEditor.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
        _config.Config.Blacklist = BlacklistEditor.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
        _config.Save();
        _vm.UnusedDetector.Config = _config.Config;
        _vm.OnlineLookup.Config = _config.Config;
        _vm.StartEngine(); // restart so the new refresh interval takes effect
        _ = _vm.RefreshNodePageAsync(force: true);   // v0.81.0：节点地址/token 变更后立即重连
        UpdateUiActivity();
        _hotkey?.Unregister();
        string hotkeyNote = "";
        if (_config.Config.GlobalHotkeyEnabled)
        {
            if (_hotkey != null && _hotkey.TryRegister(_config.Config.GlobalHotkey))
                hotkeyNote = UiStrings.Get("Settings_HotkeyOk");
            else
                hotkeyNote = UiStrings.Get("Settings_HotkeyFail");
        }
        _vm.Status = UiStrings.Get("Settings_Saved") + hotkeyNote;
        // v0.104.0（D23）：保存后刷新脏状态基线。
        _settingsBaseline = CaptureSettingsFingerprint();
        UpdateSettingsDirtyHint();
        // v0.11.0：删除"设置已保存"气球——routine 动作发托盘通知是噪音；热键注册失败等异常已在状态栏/日志可见
    }

    // ---- system memory areas ----

    private void CleanMemoryAreas_Click(object sender, RoutedEventArgs e)
    {
        var areas = new List<MemoryArea>();
        if (ChkModifiedFileCache.IsChecked == true) areas.Add(MemoryArea.ModifiedFileCache);
        if (ChkModifiedPageList.IsChecked == true) areas.Add(MemoryArea.ModifiedPageList);
        if (ChkRegistryCache.IsChecked == true) areas.Add(MemoryArea.RegistryCache);
        if (ChkStandbyList.IsChecked == true) areas.Add(MemoryArea.StandbyList);
        if (ChkStandbyListLow.IsChecked == true) areas.Add(MemoryArea.StandbyListLowPriority);
        if (ChkSystemFileCache.IsChecked == true) areas.Add(MemoryArea.SystemFileCache);
        if (ChkCombinedMemory?.IsChecked == true) areas.Add(MemoryArea.CombinedMemory);
        if (ChkWorkingSet.IsChecked == true) areas.Add(MemoryArea.WorkingSet);
        if (areas.Count == 0) { MessageBox.Show(UiStrings.Get("Settings_SelectArea"), UiStrings.Get("Common_Notice")); return; }

        // v0.9.0：WorkingSet 是全机/候选集压缩，给安全子集 + 全屏拒绝
        if (areas.Contains(MemoryArea.WorkingSet))
        {
            // v0.31.0：原来只挡独占全屏——窗口化/无边框全屏的游戏照压。
            // 与引擎统一用 IsGameActive（与 v0.29.0 的修复一致）。
            if (_vm.Engine.ForegroundFullscreen
                || TrimSelection.IsGameActive(_vm.Processes, _vm.Engine.LastForegroundPid, _vm.Engine.LastGpuPercent))
            {
                MessageBox.Show(UiStrings.Get("Settings_FullscreenRefused"), UiStrings.Get("Common_Rejected"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var audio = new HashSet<int>(_vm.Processes.Where(p => p.AudioActive).Select(p => p.Pid));
            // v0.31.0：补传游戏态与生长迟滞（与其它批量路径一致）
            var safe = TrimSelection.BuildSafeTrimSet(_vm.Processes.ToList(), _vm.Engine.LastForegroundPid, audio,
                releaseRatio: _vm.Cleanup.TrimFeedback.RatioOf,
                gameActive: false,   // 已在上面整体拒绝
                lastPostTrimBytes: name => _vm.Cleanup.TrimFeedback.LastPostTrimBytes(name),
                aiActive: _vm.Engine.IsAiActive(_vm.Processes),
                todayActiveNames: _vm.Behaviors.TodayActiveNames(),   // v0.40.2
                configuredMinAgeSeconds: _config.Config.MinProcessAgeSeconds,
                whitelist: _config.Config.Whitelist);
            if (safe.Count == 0)
            {
                MessageBox.Show(UiStrings.Get("Settings_NoSafeProcesses"), UiStrings.Get("Common_Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show(UiStrings.F("Settings_TrimConfirm", safe.Count, _vm.Processes.Count - safe.Count),
                    UiStrings.Get("Btn_ConfirmTrim"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            _memCleaner.SetWorkingSetAllowList(safe.Select(p => p.Pid).ToList());
        }
        if (areas.Contains(MemoryArea.StandbyList) &&
            MessageBox.Show(UiStrings.Get("Settings_StandbyWarning"), UiStrings.Get("Common_Confirm"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (!Elevation.IsAdmin())
        {
            var argList = areas.Select(MemoryAreaCli.ToSwitch).ToList();
            var res2 = MessageBox.Show(
                UiStrings.Get("Settings_ElevationPrompt"),
                UiStrings.Get("Settings_NeedElevation"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res2 == MessageBoxResult.Yes &&
                Elevation.RestartAsAdmin(string.Join(" ", argList)))
            {
                _allowClose = true;
                _tray?.Dispose();
                _hotkey?.Dispose();
                Application.Current.Shutdown();
            }
            return;
        }
        var results = _memCleaner.CleanAreas(areas);
        var sb = new System.Text.StringBuilder();
        foreach (var kv in results) sb.AppendLine($"{kv.Key}: {(kv.Value.success ? "OK" : "FAIL")} {kv.Value.message}");
        CleanResultText.Text = sb.ToString();
        _ = _vm.RefreshAsync();
    }

    /// <summary>设置页「立即检查垃圾建议」：忽略晚 19 点时间窗与当日标记，安全过滤照常。</summary>
    private void ForceJunkAdvice_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _vm.Engine.ForceJunkAdviceNow(_vm.LastProcessSnapshot());
            _vm.SetActionStatus(UiStrings.Get("Settings_JunkCheckTriggered"));
        }
        catch (Exception ex) { _vm.SetActionStatus(UiStrings.Get("Settings_JunkCheckFailed") + ex.Message); }
    }

    private void SelectAllAreas_Click(object sender, RoutedEventArgs e)
    {
        // v0.11.0 P0-4：漏了 ChkCombinedMemory——"全选"只勾 8/9，用户以为全选了其实没有
        // v0.33.0：删除 ChkCombinedPageList（与 StandbyList 语义重复），全选 = 8 项
        ChkModifiedFileCache.IsChecked = true; ChkModifiedPageList.IsChecked = true;
        ChkRegistryCache.IsChecked = true; ChkStandbyList.IsChecked = true; ChkStandbyListLow.IsChecked = true;
        ChkSystemFileCache.IsChecked = true; ChkWorkingSet.IsChecked = true; ChkCombinedMemory.IsChecked = true;
    }

    private void DeselectAllAreas_Click(object sender, RoutedEventArgs e)
    {
        ChkModifiedFileCache.IsChecked = false; ChkModifiedPageList.IsChecked = false;
        ChkRegistryCache.IsChecked = false; ChkStandbyList.IsChecked = false; ChkStandbyListLow.IsChecked = false;
        ChkSystemFileCache.IsChecked = false; ChkWorkingSet.IsChecked = false; ChkCombinedMemory.IsChecked = false;
    }

    // ---- 自动更新（v0.33.0）----
    // 流程：检查 → 用户确认 → 下载 → SHA256 校验 → 写替换脚本 → 退出。
    // 任何一步失败都停在原地、保留当前版本，绝不半途替换。

    private UpdateService? _updateService;

    private UpdateService Updater => _updateService ??= new UpdateService();

    private CancellationTokenSource? _updateCts;

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        CancelUpdateBtn.Visibility = Visibility.Visible;
        UpdateProgress.Visibility = Visibility.Collapsed;
        UpdateProgress.Value = 0;
        UpdateNotesExpander.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = UiStrings.Get("Update_Checking");

        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;

        try
        {
            var current = UpdateService.CurrentVersion;
            var check = await Updater.CheckAsync(current);

            if (!check.Checked)
            {
                UpdateStatusText.Text = UiStrings.F("Update_CheckFailed", check.Error ?? "?");
                return;
            }
            // v0.55.0：手动检查**不再**写 24h 节流时间戳。
            // 旧行为会把下一次自动检查推迟一天，等于"检查一下反而更晚收到更新"。

            if (!check.UpdateAvailable)
            {
                UpdateStatusText.Text = check.Error != null
                    ? UiStrings.F("Update_CheckFailed", check.Error)   // 有新版但缺资产/缺清单
                    : UiStrings.F("Update_UpToDate", current);
                return;
            }

            UpdateStatusText.Text = UiStrings.F("Update_Available", check.LatestVersion!, current);
            if (!string.IsNullOrWhiteSpace(check.ReleaseNotes))
            {
                UpdateNotesText.Text = check.ReleaseNotes;
                UpdateNotesExpander.Visibility = Visibility.Visible;
            }

            if (MessageBox.Show(
                    UiStrings.F("Update_ConfirmInstall", check.LatestVersion!),
                    UiStrings.Get("Settings_Update"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            var dir = Path.Combine(MemPilotPaths.ResolveDataDir(), "update");
            UpdateProgress.Visibility = Visibility.Visible;
            var progress = new Progress<(long received, long? total)>(t =>
            {
                double mb = t.received / 1048576.0;
                if (t.total is > 0)
                {
                    UpdateProgress.Value = (double)t.received / t.total.Value * 100;
                    UpdateStatusText.Text = UiStrings.F("Update_Downloading",
                        $"{mb:F1} MB", $"{t.total.Value / 1048576.0:F1} MB");
                }
                else
                {
                    UpdateStatusText.Text = UiStrings.F("Update_DownloadingUnknown", $"{mb:F1} MB");
                }
            });

            var dl = await Updater.DownloadVerifiedAsync(check, dir, progress, ct);
            if (!dl.Success)
            {
                UpdateStatusText.Text = dl.Error == UpdateDownloadError.Cancelled
                    ? UiStrings.Get("Update_Cancelled")
                    : UiStrings.F("Update_DownloadFailedReason", DescribeDownloadError(dl));
                if (dl.Error != UpdateDownloadError.Cancelled) TryCleanStaging(dir);
                return;
            }

            // 只有下载 + 校验都通过之后才说"准备替换"（旧文案在下载前就说了）。
            UpdateStatusText.Text = UiStrings.Get("Update_Installing");

            // 替换：把当前 exe 换成下载好的，由独立 cmd 在本次进程退出后执行
            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe))
            {
                UpdateStatusText.Text = UiStrings.Get("Update_DownloadFailed");
                return;
            }

            var script = UpdateInstaller.WriteScript(currentExe, dl.Path!, Environment.ProcessId, restart: true);
            if (!UpdateInstaller.StartScript(script))
            {
                UpdateStatusText.Text = UiStrings.Get("Update_DownloadFailed");
                return;
            }

            // 脚本已就绪：正常关闭，剩下的交给它
            _allowClose = true;
            _tray?.Dispose();
            _hotkey?.Dispose();
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = UiStrings.F("Update_CheckFailed", ex.Message);
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
            CancelUpdateBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void CancelUpdate_Click(object sender, RoutedEventArgs e)
    {
        try { _updateCts?.Cancel(); } catch { }
    }

    /// <summary>v0.55.0：开关即时保存（旧实现只在整页「保存设置」时落盘）。</summary>
    private void UpdateCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_config == null || SetUpdateCheckEnabled == null) return;
        _config.Config.UpdateCheckEnabled = SetUpdateCheckEnabled.IsChecked == true;
        _config.Save();
    }

    private static string DescribeDownloadError(UpdateDownloadResult r) => r.Error switch
    {
        UpdateDownloadError.HashMismatch => UiStrings.Get("Update_Err_HashMismatch"),
        UpdateDownloadError.ChecksumListFetchFailed => UiStrings.Get("Update_Err_ChecksumListFetchFailed"),
        UpdateDownloadError.AssetMissingFromList => UiStrings.Get("Update_Err_AssetMissingFromList"),
        UpdateDownloadError.AssetFetchFailed => UiStrings.Get("Update_Err_AssetFetchFailed"),
        UpdateDownloadError.NoChecksumList => UiStrings.Get("Update_Err_NoChecksumList"),
        UpdateDownloadError.NotAvailable => UiStrings.Get("Update_Err_NotAvailable"),
        UpdateDownloadError.Cancelled => UiStrings.Get("Update_Err_Cancelled"),
        _ => string.IsNullOrEmpty(r.Detail) ? UiStrings.Get("Update_Err_Failed") : r.Detail!
    };

    /// <summary>失败时清掉暂存目录里的半成品（成功时由替换脚本处理）。</summary>
    private static void TryCleanStaging(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir, "MemPilot-*.exe"))
                File.Delete(f);
        }
        catch { }
    }

    // ---------------- v0.86.0（R-21）：数据目录占用与安全清理 ----------------

    /// <summary>后台统计数据目录大小（目录可能有数百个文件），回 UI 线程显示。</summary>
    private void RefreshDataUsage()
    {
        var dir = _config.DataDirectory;
        _ = Task.Run(() => DataMaintenance.MeasureUsage(dir))
            .ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;
                Dispatcher.InvokeAsync(() =>
                {
                    if (DataUsageText == null) return;
                    var text = UiStrings.F("Settings_DataUsage",
                        DataMaintenance.Human(t.Result.TotalBytes), DataMaintenance.Human(t.Result.HistoryBytes));
                    // v0.88.0（R23-09）：不可读时明确提示（旧实现异常吞成 0，看起来像「没占用」）。
                    if (t.Result.Unreadable) text += UiStrings.Get("Settings_DataUsageUnreadable");
                    DataUsageText.Text = text;
                });
            });
    }

    private bool _cleanHistoryBusy;

    /// <summary>只删除 history/ 下 30 天以前的采样；配置、租约、挂起账本、审计/决策不受影响。
    /// v0.88.0（R23-09）：按文件名日期删除，放在 Task.Run 里执行（不阻塞 UI）。</summary>
    private async void CleanHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_cleanHistoryBusy) return;
        if (MessageBox.Show(UiStrings.Get("Settings_CleanHistoryConfirm"), UiStrings.Get("Common_Notice"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        _cleanHistoryBusy = true;
        var dir = _config.DataDirectory;
        _vm.SetActionStatus(UiStrings.Get("Settings_CleanHistoryBusy"));
        try
        {
            var r = await Task.Run(() => DataMaintenance.CleanHistory(dir, keepDays: 30));
            RefreshDataUsage();
            var msg = r.FailedFiles > 0
                ? UiStrings.F("Settings_CleanHistoryDonePartial", r.DeletedFiles, DataMaintenance.Human(r.FreedBytes), r.FailedFiles)
                : UiStrings.F("Settings_CleanHistoryDone", r.DeletedFiles, DataMaintenance.Human(r.FreedBytes));
            MessageBox.Show(msg, UiStrings.Get("Common_Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            _cleanHistoryBusy = false;
        }
    }

    // ---------- v0.97.0：算力节点多节点清单（设置页） ----------

    private string _editingNodeId = "";

    private void RefreshNodeSettingsList()
    {
        if (NodeSettingsList == null || _config == null) return;
        var nodes = NodeRegistry.Normalize(_config.Config);
        var rows = new List<NodeSettingsRow>();
        foreach (var n in nodes)
        {
            var parts = new List<string> { n.Endpoint };
            parts.Add(n.AllowWrites ? UiStrings.Get("Settings_NodeWritesOn") : UiStrings.Get("Settings_NodeWritesOff"));
            if (!n.Enabled) parts.Add(UiStrings.Get("Settings_NodeDisabled"));
            rows.Add(new NodeSettingsRow { Id = n.Id, Title = n.Name, Detail = string.Join(" · ", parts) });
        }
        NodeSettingsList.ItemsSource = rows;
        NodeSettingsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearNodeForm()
    {
        _editingNodeId = "";
        if (SetNodeName != null) SetNodeName.Text = "";
        if (SetNodeEndpoint != null) SetNodeEndpoint.Text = "";
        if (SetNodeToken != null) SetNodeToken.Password = "";
        if (SetNodeAllowWrites != null) SetNodeAllowWrites.IsChecked = true;
        if (SetNodeEnabled != null) SetNodeEnabled.IsChecked = true;
        if (NodeFormHint != null) NodeFormHint.Text = "";
    }

    private void ClearNodeForm_Click(object sender, RoutedEventArgs e) => ClearNodeForm();

    private void AddOrUpdateNode_Click(object sender, RoutedEventArgs e)
    {
        if (_config == null) return;
        var endpoint = (SetNodeEndpoint?.Text ?? "").Trim();
        var invalid = NodeApiClient.ValidateEndpoint(endpoint);
        if (invalid != null)
        {
            if (NodeFormHint != null) NodeFormHint.Text = UiStrings.F("Settings_NodeInvalidEndpoint", invalid);
            return;
        }
        var node = new NodeApiNode
        {
            Id = _editingNodeId,
            Name = (SetNodeName?.Text ?? "").Trim(),
            Endpoint = endpoint,
            Token = SetNodeToken?.Password ?? "",
            Enabled = SetNodeEnabled.IsChecked == true,
            AllowWrites = SetNodeAllowWrites.IsChecked == true,
            // 保存/更新视为重新确认信任该节点：清空旧 nodeId 绑定，下次刷新按 /api/node/meta 重新绑定。
            ExpectedNodeId = ""
        };
        var saved = NodeRegistry.Upsert(_config.Config, node);
        ClearNodeForm();
        RefreshNodeSettingsList();
        if (NodeFormHint != null) NodeFormHint.Text = UiStrings.F("Settings_NodeSaved", saved.Name);
        _ = _vm.RefreshNodePageAsync(force: true);
    }

    private void EditNode_Click(object sender, RoutedEventArgs e)
    {
        if (_config == null || (sender as FrameworkElement)?.DataContext is not NodeSettingsRow row) return;
        var node = NodeRegistry.Find(_config.Config, row.Id);
        if (node == null) return;
        _editingNodeId = node.Id;
        SetNodeName.Text = node.Name;
        SetNodeEndpoint.Text = node.Endpoint;
        SetNodeToken.Password = node.Token;
        SetNodeAllowWrites.IsChecked = node.AllowWrites;
        SetNodeEnabled.IsChecked = node.Enabled;
        if (NodeFormHint != null) NodeFormHint.Text = UiStrings.F("Settings_NodeEditing", node.Name);
    }

    private void DeleteNode_Click(object sender, RoutedEventArgs e)
    {
        if (_config == null || (sender as FrameworkElement)?.DataContext is not NodeSettingsRow row) return;
        if (!NodeRegistry.Remove(_config.Config, row.Id)) return;
        if (string.Equals(_editingNodeId, row.Id, StringComparison.Ordinal)) ClearNodeForm();
        RefreshNodeSettingsList();
        if (NodeFormHint != null) NodeFormHint.Text = UiStrings.Get("Settings_NodeDeleted");
        _ = _vm.RefreshNodePageAsync(force: true);
    }
}

/// <summary>v0.97.0：设置页节点清单的一行（只读展示，编辑/删除按钮用 Id 回查配置）。</summary>
internal sealed class NodeSettingsRow
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
}
