namespace MemPilot.App;

public partial class MainWindow : Window
{
    private void Compact_Click(object sender, RoutedEventArgs e)
    {
        if (_compact != null) { _compact.Activate(); return; }
        _compact = new CompactWindow(_vm, _config, OnCompactMakeRoom, ShowWindow);
        _compact.Closed += (s, e) => _compact = null;
        _compact.Show();
        Hide(); // the mini bar replaces the main window; tray stays alive
        UpdateUiActivity();
    }

    private void LoadHistory_Click(object sender, RoutedEventArgs e) => _vm.LoadHistory();

    // ---- top bar ----

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await _vm.RefreshAsync();

    private void ToTray_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        UpdateUiActivity();
    }

    private void SyncModeRadios(AppMode mode)
    {
        if (ModeRbResident == null || ModeRbDevelopment == null || ModeRbGame == null ||
            ModeRbAiGeneration == null || ModeRbBalanced == null) return; // home tab not realized yet
        _syncingModeRadios = true;
        try
        {
            var map = new Dictionary<AppMode, RadioButton>
            {
                [AppMode.Resident] = ModeRbResident,
                [AppMode.Development] = ModeRbDevelopment,
                [AppMode.Game] = ModeRbGame,
                [AppMode.AiGeneration] = ModeRbAiGeneration,
                [AppMode.Balanced] = ModeRbBalanced
            };
            foreach (var kv in map) kv.Value.IsChecked = kv.Key == mode;
        }
        finally { _syncingModeRadios = false; }
    }

    private void HomeMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingModeRadios) return;
        if (sender is RadioButton { Tag: string s } && Enum.TryParse<AppMode>(s, out var m))
            _vm.CurrentMode = m;
    }

    private void AutoSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingModeRadios || AutoSwitchCheck == null) return;
        _config.Config.AutoModeSwitch = AutoSwitchCheck.IsChecked == true;
        _config.Save();
        _vm.Status = _config.Config.AutoModeSwitch ? UiStrings.Get("Tabs_AutoSwitchOn") : UiStrings.Get("Tabs_AutoSwitchOff");
    }

    // ---- home navigation ----

    /// <summary>v0.6.0：路由键从 emoji 前缀改为稳定 Tag（改 Header 文字/图标不再破坏路由）。</summary>
    private void SwitchToTab(string key)
    {
        foreach (var item in RootTabs.Items.OfType<TabItem>())
        {
            if (Equals(item.Tag, key)) { RootTabs.SelectedItem = item; return; }
        }
    }

    /// <summary>
    /// v0.78.0（#11）：高级页面（操作审计 / 模式）默认隐藏，设置页开关即时生效。
    /// v0.104.0（D24）：反馈记录页拆出隐藏组（标记后的状态提示都指向反馈页撤销，不能再把它藏起来）；
    /// 隐藏页能力保留（模式档案编辑）。
    /// </summary>
    private void ApplyHiddenPages(bool show)
    {
        var hiddenTags = new HashSet<string> { "audit", "mode" };
        foreach (var item in RootTabs.Items.OfType<TabItem>())
        {
            if (item.Tag is string tag && hiddenTags.Contains(tag))
                item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        if (!show && RootTabs.SelectedItem is TabItem { Tag: string current } && hiddenTags.Contains(current))
            SwitchToTab("home");
    }

    private void GoClean_Click(object sender, RoutedEventArgs e) => SwitchToTab("cleanup");
    private void GoDecisions_Click(object sender, RoutedEventArgs e) => SwitchToTab("decisions");
    private void GoSysMem_Click(object sender, RoutedEventArgs e) => SwitchToTab("sysmem");

    private string _lastSelectedTabTag = "home";

    private void TabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource is not TabControl) return;
        if (_vm == null) return;   // v0.13.1：IsSelected=True 在 BAML 加载期就触发本事件，_vm 尚未构造
        var tag = e.AddedItems.OfType<TabItem>().FirstOrDefault()?.Tag?.ToString() ?? "";
        // v0.13.1 兜底：分组头（裸 TextBlock）占据 items[0]，TabControl 初始默认选中可能落在
        // 它上面（v0.6.0 起的"打开界面空白"根因）。若选中项不是任何已知页签，强制回主页，
        // 使"分组头即 item"的结构永远不可能再产生空白窗。
        if (tag == "")
        {
            SwitchToTab("home");
            return;
        }
        // v0.104.0（D23）：离开设置页时若有未保存修改，提示保存/放弃/取消。
        if (_lastSelectedTabTag == "settings" && tag != "settings" && !_handlingSettingsLeave && SettingsDirty)
        {
            _handlingSettingsLeave = true;
            try
            {
                var choice = MessageBox.Show(UiStrings.Get("Settings_LeavePrompt"),
                    UiStrings.Get("Settings_LeaveTitle"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (choice == MessageBoxResult.Cancel)
                {
                    SwitchToTab("settings");
                    return;
                }
                if (choice == MessageBoxResult.Yes)
                {
                    SaveSettings_Click(this, new RoutedEventArgs());
                }
                else
                {
                    _vm.SetActionStatus(UiStrings.Get("Settings_Discarded"));
                    // 放弃修改：按已保存配置重新载入设置页控件。
                    _settingsTabInit = false;
                    InitSettingsTab();
                }
            }
            finally { _handlingSettingsLeave = false; }
        }
        _lastSelectedTabTag = tag;
        // 页签感知：VM 只重建当前可见页签的集合（性能优化，见 UpdateCollections 注释）。
        // 这里把稳定 Tag 翻译成 TabRebuildPolicy 的键（Core 不感知 UI 文案）。
        var key = tag switch
        {
            "home" => "🏠", "process" => "📋", "cleanup" => "🧹",
            "suspend" => "⏸", "decisions" => "🧠",
            "network" => "network",   // v0.77.0：网络页可见时每 tick 刷新实时部分（MainViewModel.RefreshAsync）
            "node" => "node",         // v0.90.0：修既有映射（曾映射 "other"，RefreshAsync 的 ActiveTabKey == "node" 永不成立）
            "projects" => "projects", // v0.89.0：项目页「第三方应用」分区需要在可见时重建占用账本
            "programs" => "programs", // v0.90.0：程序总览可见时用 tick 快照重建行
            "policies" => "policies", // v0.91.0：策略页可见时用 tick 快照重建行
            "leases" => "leases",     // v0.92.0：租约页可见时用 tick 快照重建活跃/队列/最近记录
            _ => "other"
        };
        _vm.OnTabActivated(key);
        if (tag == "mode") InitModeTab();
        else if (tag == "settings") InitSettingsTab();
        else if (tag == "history") _vm.LoadHistory();
        else if (tag == "projects") _vm.RefreshExternalProjects();   // v0.71.0：只读观测页，进入即刷新
        else if (tag == "programs") _vm.RefreshProgramsPage();       // v0.90.0：程序总览，进入即枚举/重建
        else if (tag == "policies") { InitPoliciesTab(); _vm.RefreshPoliciesPage(); }       // v0.91.0：策略页，进入即重建/重算预览
        else if (tag == "leases") _vm.RefreshLeasesPage();   // v0.92.0：租约页，进入即重建活跃/队列/最近记录
        else if (tag == "network") _vm.RefreshNetworkPage();   // v0.44.0：只读页，进入即刷新
        else if (tag == "node") _ = _vm.RefreshNodePageAsync(force: true);   // v0.81.0：算力节点页，进入即刷新
    }
    private void InitModeTab()
    {
        if (_modeTabInit || ModeList == null) return;
        _modeTabInit = true;
        foreach (var kv in _config.Config.ModeProfiles)
            ModeList.Items.Add(new ListBoxItem { Content = $"{kv.Value.Name} ({kv.Key})", Tag = kv.Key });
    }

    // ---- suspended tab ----

    private void ResumeSelected_Click(object sender, RoutedEventArgs e)
    {
        if (SuspendedList.SelectedItem is SuspendRecord rec)
            _vm.ResumeSuspended(rec);
        else _vm.Status = UiStrings.Get("Tabs_SelectSuspend");
    }

    private void ResumeAll_Click(object sender, RoutedEventArgs e) => _vm.ResumeAllSuspended();

    private void RestartDisposal_Click(object sender, RoutedEventArgs e)
    {
        if (DisposalsGrid == null || DisposalsGrid.SelectedItem is not DisposalRecord rec) { _vm.Status = UiStrings.Get("Tabs_SelectDisposal"); return; }
        if (MessageBox.Show(UiStrings.F("Tabs_RelaunchConfirm", rec.Name, rec.ExePath), UiStrings.Get("Common_Confirm"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        if (_vm.RestartDisposal(rec))
            _vm.Status = UiStrings.F("Tabs_Relaunched", rec.Name);
        else
        {
            _vm.Status = UiStrings.Get("Tabs_LaunchFailed");
            _tray?.ShowBalloon(UiStrings.Get("Tabs_RelaunchFailed"), UiStrings.Get("Tabs_ExeMissing"), warning: true);
        }
    }

    // ---- mode tab ----

    private void ApplyMode_Click(object sender, RoutedEventArgs e)
    {
        if (ModeList.SelectedItem is ListBoxItem { Tag: AppMode m })
        {
            _vm.CurrentMode = m;
            SyncModeRadios(m);
        }
    }

    private void ModeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModeList.SelectedItem is ListBoxItem { Tag: AppMode m } &&
            _vm.ConfigStore.Config.ModeProfiles.TryGetValue(m, out var profile))
        {
            KeepPatternsEditor.Text = string.Join("\n", profile.KeepPatterns);
            CleanPatternsEditor.Text = string.Join("\n", profile.CleanPatterns);
            ModeEditorHint.Text = UiStrings.F("Tabs_EditingMode", profile.Name);
        }
    }

    private void SaveModeRules_Click(object sender, RoutedEventArgs e)
    {
        if (ModeList.SelectedItem is not ListBoxItem { Tag: AppMode m } ||
            !_vm.ConfigStore.Config.ModeProfiles.TryGetValue(m, out var profile))
        {
            _vm.Status = UiStrings.Get("Tabs_SelectMode");
            return;
        }
        profile.KeepPatterns = KeepPatternsEditor.Text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0).ToList();
        profile.CleanPatterns = CleanPatternsEditor.Text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0).ToList();
        _vm.ConfigStore.Save();
        _vm.Engine.SampleForeground(); // no-op; rules apply on the next engine tick
        MessageBox.Show(UiStrings.F("Tabs_ModeRulesSaved", profile.Name), UiStrings.Get("Common_Done"));
    }

    /// <summary>撤销一条反馈（v0.3.7）：标记错了要能撤回，否则只能去改 feedback.json。</summary>
    private void DeleteFeedback_Click(object sender, RoutedEventArgs e)
    {
        if (FeedbackGrid?.SelectedItem is not FeedbackEntry fe)
        {
            _vm.Status = UiStrings.Get("Tabs_SelectFeedback");
            return;
        }
        if (_vm.RemoveFeedback(fe))
        {
            _vm.Status = UiStrings.F("Tabs_FeedbackUndone", fe.ProcessName);
            _ = _vm.RefreshAsync();
        }
        else _vm.Status = UiStrings.Get("Tabs_UndoFailed");
    }
}
