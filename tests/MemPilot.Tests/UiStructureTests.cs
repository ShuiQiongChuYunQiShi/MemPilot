using System.Text.RegularExpressions;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.6.0 UI 结构守卫：导航分组 / 稳定 Tag 路由 / 反馈降级为记录表 / 线程页下线 / 筛选芯片。
/// 这些约定一旦破坏（改 Header 文字、加回表单、丢了分组标题），用户可读性就回退。
/// </summary>
public class UiStructureTests
{
    private static string RepoRoot() => TestTmp.RepoRoot;

    private static string Xaml() => File.ReadAllText(
        Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.xaml"));

    private static string WindowCs() => File.ReadAllText(
        Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.xaml.cs"));

    private static string TabsCs() => File.ReadAllText(
        Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.Tabs.cs"));

    [Fact]
    public void Nav_HasThreeGroupHeaders()
    {
        var xaml = Xaml();
        // v0.19.0：分组标题也走资源键（文案在字典里，切换语言即时生效）
        foreach (var key in new[] { "Nav_GroupCore", "Nav_GroupObserve", "Nav_GroupAdvanced" })
            Assert.Contains($"Text=\"{{DynamicResource {key}}}\" Style=\"{{StaticResource NavGroup}}\"", xaml);
    }

    [Fact]
    public void Nav_TabsUseStableTags_RoutedByTagNotEmoji()
    {
        var xaml = Xaml();
        var expected = new[] { "home", "process", "projects", "programs", "policies", "cleanup", "makeroom", "suspend",
                               "leases", "decisions", "history", "network", "node", "audit", "feedback", "mode",
                               "sysmem", "settings" };
        foreach (var tag in expected)
            Assert.True(Regex.IsMatch(xaml, $"<TabItem Header=\"[^\"]+\" Tag=\"{tag}\""),
                $"缺页签 Tag：{tag}");

        // 路由必须走 Tag，不允许再依赖 emoji 前缀
        Assert.DoesNotContain("StartsWith(\"🚀\")", TabsCs());
        Assert.DoesNotContain("StartsWith(\"📊\")", WindowCs());
        Assert.Contains("Equals(item.Tag, key)", TabsCs());
    }

    [Fact]
    public void ThreadPage_IsRemoved_ManagementMovedToProcessMenu()
    {
        var xaml = Xaml();
        Assert.DoesNotContain("🧵", xaml);                       // 独立线程页下线
        Assert.DoesNotContain("ThreadSearchBox", xaml);
        Assert.Contains("{DynamicResource Menu_Threads}", xaml);  // 降级为进程页右键入口
        Assert.True(File.Exists(Path.Combine(RepoRoot(), "src", "MemPilot.App", "ThreadWindow.xaml")));
        // 线程数列改名后，列设置与表格必须一致（ProcessPageSettingTests 也会校验）
        Assert.Contains("Header=\"{DynamicResource Col_Threads}\"", xaml);
    }

    [Fact]
    public void FeedbackPage_IsRecordsTableOnly_NoManualForm()
    {
        var xaml = Xaml();
        Assert.Contains("Tag=\"feedback\"", xaml);
        Assert.Contains("FeedbackGrid", xaml);
        Assert.Contains("{DynamicResource Menu_UndoFeedback}", xaml);
        Assert.DoesNotContain("FbName", xaml);                   // 手工表单删除
        Assert.DoesNotContain("SubmitFeedback_Click", xaml);
        Assert.Contains("{DynamicResource Feedback_Hint}", xaml);  // 仍要指路
    }

    [Fact]
    public void ProcessToolbar_HasFilterChips_NotLegend()
    {
        var xaml = Xaml();
        foreach (var chip in new[] { "ChipAll", "ChipSystem", "ChipGame", "ChipAi", "ChipUnknown", "ChipOwn" })
            Assert.Contains($"x:Name=\"{chip}\"", xaml);
        Assert.DoesNotContain("系统/保护", xaml);                 // 旧图例文字（圆点）删除
        Assert.Contains("ToolBtn", xaml);                        // 工具栏统一样式
    }

    /// <summary>
    /// v0.89.0（T01）：空状态不得再用 CollEmpty 绑集合（原地 Clear+Add 的 ObservableCollection
    /// 启动为空后属性不变，转换器永不再求值——已有数据仍被空状态文案遮挡，负责人截图确认）。
    /// 每处空状态必须绑 VM 显式布尔属性（逐属性断言同一绑定串，不靠 Contains 宽松匹配）。
    /// </summary>
    [Fact]
    public void EmptyStateOverlays_UseExplicitBooleanProperties_NotCollectionConverter()
    {
        var xaml = Xaml();
        Assert.DoesNotContain("CollEmpty", xaml);
        Assert.DoesNotContain("CollectionEmptyToVisibility", xaml);
        foreach (var prop in new[]
                 {
                     "HasNoFilteredProcesses", "HasNoExternalProjects", "HasNoUnusedCandidates",
                     "HasNoDecisionEntries", "HasNoAuditEntries"
                 })
        {
            var binding = $"Visibility=\"{{Binding {prop}, Converter={{StaticResource BoolToVis}}}}\"";
            Assert.True(xaml.Contains(binding, StringComparison.Ordinal), $"缺少空状态显式布尔绑定：{prop}");
        }
        // 曾经出 bug 的两处：不得再把原地修改的集合本身绑到 Visibility
        Assert.DoesNotContain("Visibility=\"{Binding UnusedCandidates", xaml);
        Assert.DoesNotContain("Visibility=\"{Binding AuditEntries", xaml);
        Assert.DoesNotContain("Visibility=\"{Binding FilteredProcesses", xaml);
        Assert.DoesNotContain("Visibility=\"{Binding ExternalProjectRows", xaml);
        Assert.DoesNotContain("Visibility=\"{Binding DecisionEntries", xaml);
    }

    /// <summary>v0.89.0（T02）：复核队列按路径聚合（名称 ×N/合计工作集）+ 四个动作按钮。</summary>
    [Fact]
    public void ReviewQueue_HasAggregatedColumns_AndFourActions()
    {
        var xaml = Xaml();
        Assert.Contains("ItemsSource=\"{Binding ReviewQueue}\"", xaml);
        Assert.Contains("Binding=\"{Binding DisplayName}\"", xaml);
        Assert.Contains("Binding=\"{Binding ProcessCount}\"", xaml);
        Assert.Contains("Binding=\"{Binding TotalWorkingSetBytes, Converter={StaticResource Bytes}}\"", xaml);
        foreach (var handler in new[]
                 {
                     "ReviewMarkClean_Click", "ReviewMarkKeep_Click", "ReviewMarkOwn_Click", "ReviewLookup_Click"
                 })
            Assert.Contains($"Click=\"{handler}\"", xaml);
    }

    /// <summary>v0.89.0（T02）：进程页自有项目徽章 + 筛选芯片 + 右键标记/取消。</summary>
    [Fact]
    public void ProcessPage_HasOwnProjectBadgeChipAndContextActions()
    {
        var xaml = Xaml();
        Assert.Contains("Visibility=\"{Binding IsOwnProject, Converter={StaticResource BoolToVis}}\"", xaml);
        Assert.Contains("Click=\"CtxFeedbackOwn_Click\"", xaml);
        Assert.Contains("Click=\"CtxFeedbackOwnDir_Click\"", xaml);
        Assert.Contains("Click=\"CtxFeedbackOwnClear_Click\"", xaml);
    }

    /// <summary>v0.89.0（T03）：项目页双分区（本地项目 / 第三方应用），空状态为显式布尔属性。</summary>
    [Fact]
    public void ProjectsPage_HasDualSections_AndBooleanEmptyStates()
    {
        var xaml = Xaml();
        Assert.Contains("x:Name=\"ProjectsLocalPanel\"", xaml);
        Assert.Contains("x:Name=\"ProjectsAppsPanel\"", xaml);
        Assert.Contains("x:Name=\"ProjectsLocalToggle\"", xaml);
        Assert.Contains("x:Name=\"ProjectsAppsToggle\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding ThirdPartyAppRows}\"", xaml);
        Assert.Contains("SelectedItem=\"{Binding SelectedThirdPartyApp, Mode=TwoWay}\"", xaml);
        Assert.Contains("Visibility=\"{Binding HasNoExternalProjects, Converter={StaticResource BoolToVis}}\"", xaml);
        Assert.Contains("Visibility=\"{Binding HasNoThirdPartyAppRows, Converter={StaticResource BoolToVis}}\"", xaml);
        Assert.Contains("Click=\"OccupancyKill_Click\" Tag=\"{Binding SelectedThirdPartyApp}\"", xaml);

        var cs = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.ProjectsPage.cs"));
        Assert.Contains("ProjectsSection_Click", cs);
        Assert.Contains("ProjectsAppsPanel.Visibility", cs);
    }

    /// <summary>
    /// v0.90.0（程序管理 II）：程序总览页（核心组，项目之后）——三分区「已安装软件 / 服务（只读）/ 启动项」，
    /// 显式布尔空状态；服务只读（无启停/禁用入口）；启动项面板自「可清理」页迁入 + 恢复账本逐条恢复。
    /// </summary>
    [Fact]
    public void ProgramsPage_HasThreeSections_ReadOnlyServices_AndLedgerRestore()
    {
        var xaml = Xaml();
        Assert.Contains("Tag=\"programs\"", xaml);
        foreach (var name in new[]
                 {
                     "ProgramsAppsPanel", "ProgramsServicesPanel", "ProgramsStartupPanel",
                     "ProgramsAppsToggle", "ProgramsServicesToggle", "ProgramsStartupToggle",
                     "ProgramGrid", "ServiceGrid", "StartupGrid", "StartupLedgerGrid",
                     "ProgramFilterPanel", "ServiceFilterPanel", "StartupFilterPanel",
                 })
            Assert.Contains($"x:Name=\"{name}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding ProgramRows}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding ServiceRows}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding StartupRows}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding StartupLedgerRows}\"", xaml);
        foreach (var handler in new[]
                 {
                     "ProgramsSection_Click", "ProgramsRefresh_Click", "ProgramFilter_Click",
                     "ServiceFilter_Click", "StartupFilter_Click", "ProgramsMarkOwn_Click",
                     "ProgramsClearOwn_Click", "StartupDisable_Click", "StartupRestore_Click",
                     "StartupLedgerRestore_Click", "ProgramsOpenUninstallSettings_Click",
                 })
            Assert.Contains($"Click=\"{handler}\"", xaml);
        foreach (var prop in new[]
                 {
                     "HasNoProgramRows", "HasNoServiceRows", "HasNoStartupRows", "HasNoStartupLedgerRows",
                     "HasNoSelectedProgram",
                 })
        {
            var binding = $"Visibility=\"{{Binding {prop}, Converter={{StaticResource BoolToVis}}}}\"";
            Assert.True(xaml.Contains(binding, StringComparison.Ordinal), $"缺少空状态显式布尔绑定：{prop}");
        }
        // 服务严格只读：不得出现服务启停/禁用的处理入口或 P/Invoke
        foreach (var bad in new[]
                 {
                     "Click=\"ServiceStart", "Click=\"ServiceStop", "Click=\"ServiceDisable",
                     "Click=\"StartService", "Click=\"StopService", "Click=\"DisableService",
                 })
            Assert.DoesNotContain(bad, xaml);

        // 启动项面板已迁出「可清理」页（避免两套 UI/两个数据源）；旧绑定不得残留
        Assert.DoesNotContain("ItemsSource=\"{Binding StartupEntries}\"", xaml);
        Assert.DoesNotContain("Startup_Section", xaml);

        var cs = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.ProgramsPage.cs"));
        Assert.Contains("ProgramsSection_Click", cs);
        Assert.Contains("StartupLedgerRestore_Click", cs);
        // 软件不执行卸载：只打开系统入口/复制命令
        Assert.Contains("ms-settings:appsfeatures", cs);
        Assert.Contains("Clipboard.SetText", cs);
    }

    /// <summary>
    /// v0.91.0（程序管理 III）：策略页（核心组，程序总览之后）——三分区「策略规则 / 生效与命中 / 处置前预览」，
    /// 规则表单控件齐全，显式布尔空状态；预览只读（无执行/强杀/应用动作入口）。
    /// </summary>
    [Fact]
    public void PoliciesPage_HasThreeSections_RuleForm_AndReadOnlyPreview()
    {
        var xaml = Xaml();
        Assert.Contains("Tag=\"policies\"", xaml);
        foreach (var name in new[]
                 {
                     "PolicyRulesPanel", "PolicyHitsPanel", "PolicyPreviewPanel",
                     "PolicyRulesToggle", "PolicyHitsToggle", "PolicyPreviewToggle",
                     "PolicyRuleGrid", "PolicyAppGrid", "PolicyPreviewGrid",
                     "PolicyTargetKindCombo", "PolicyTargetBox", "PolicyModeCombo",
                     "PolicyBudgetBox", "PolicyNoteBox", "PolicySearchBox", "PolicyFilterPanel",
                 })
            Assert.Contains($"x:Name=\"{name}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding PolicyRules}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding PolicyAppRows}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding PolicyPreviewRows}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding SelectedPolicyApp.HitLines}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding SelectedPolicyApp.BoundaryLines}\"", xaml);
        foreach (var handler in new[]
                 {
                     "PolicySection_Click", "PolicyFilter_Click",
                     "PolicySaveRule_Click", "PolicyDeleteRule_Click", "PolicyClearForm_Click",
                     "PolicyPrefillSelected_Click", "PolicyRefreshPreview_Click",
                 })
            Assert.Contains($"Click=\"{handler}\"", xaml);
        Assert.Contains("SelectionChanged=\"PolicyRuleGrid_SelectionChanged\"", xaml);
        foreach (var prop in new[]
                 {
                     "HasNoPolicyRules", "HasNoPolicyAppRows", "HasNoPolicyPreviewRows", "HasNoSelectedPolicyApp",
                 })
        {
            var binding = $"Visibility=\"{{Binding {prop}, Converter={{StaticResource BoolToVis}}}}\"";
            Assert.True(xaml.Contains(binding, StringComparison.Ordinal), $"缺少空状态显式布尔绑定：{prop}");
        }
        // 处置前预览只读：不得出现执行/强杀/应用动作入口
        foreach (var bad in new[]
                 {
                     "Click=\"PolicyExecute", "Click=\"PolicyRun", "Click=\"PolicyKill",
                     "Click=\"PolicyApply", "Click=\"PolicyDisable", "Click=\"PolicyUninstall",
                 })
            Assert.DoesNotContain(bad, xaml);

        var cs = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.PoliciesPage.cs"));
        Assert.Contains("PolicySection_Click", cs);
        Assert.Contains("PolicySaveRule_Click", cs);
        Assert.Contains("PolicyPrefillSelected_Click", cs);
        Assert.Contains("PolicyRefreshPreview_Click", cs);
        // 预览处理器只调 RefreshPolicyPreview（不得直接调用任何执行器）
        Assert.DoesNotContain("Cleanup.Execute", cs);
        Assert.DoesNotContain("ProcessService", cs);
        Assert.DoesNotContain("KillExecution", cs);

        // 页签路由映射存在
        Assert.Contains("\"policies\" => \"policies\"", TabsCs());
        Assert.Contains("RefreshPoliciesPage", TabsCs());
    }

    /// <summary>
    /// v0.13.1 守卫："打开界面空白"根因——分组头（裸 TextBlock）占据 TabControl items[0]，
    /// WPF Selector 默认选中第一个 item 即它本身，内容区渲染出"核心"二字。
    /// 防线：① home TabItem 必须 IsSelected="True"；② SelectionChanged 必须有空 tag 兜底回主页。
    /// </summary>
    [Fact]
    public void Nav_HomeTabIsSelectedAtStartup_AndSelectionChangedHasFallback()
    {
        var xaml = Xaml();
        Assert.True(Regex.IsMatch(xaml, "<TabItem Header=\"[^\"]+\" Tag=\"home\"[^>]*IsSelected=\"True\""),
            "home TabItem 必须带 IsSelected=\"True\"（否则初始选中落在分组头 TextBlock 上，界面空白）");
        Assert.Contains("if (tag == \"\")", TabsCs());
        Assert.Contains("SwitchToTab(\"home\");", TabsCs());
    }

    /// <summary>
    /// v0.78.0（#11）：高级页面（审计 / 反馈 / 模式）由配置开关控制，不再在 XAML 里硬编码隐藏。
    /// 能力保留：模式档案编辑与反馈撤销仍是唯一入口。
    /// </summary>
    [Fact]
    public void HiddenPages_ControlledByConfigNotHardcodedCollapsed()
    {
        var xaml = Xaml();
        foreach (var tag in new[] { "audit", "feedback", "mode" })
        {
            Assert.Contains($"Tag=\"{tag}\"", xaml);
            Assert.False(Regex.IsMatch(xaml, $"<TabItem Header=\"[^\"]+\" Tag=\"{tag}\"[^>]*Visibility=\"Collapsed\""),
                $"Tag={tag} 不应再硬编码 Visibility=Collapsed");
        }
        Assert.Contains("x:Name=\"SetShowHiddenPages\"", xaml);
        Assert.Contains("Settings_ShowHiddenPages", xaml);
        Assert.Contains("ApplyHiddenPages", TabsCs());
        Assert.Contains("ApplyHiddenPages(_config.Config.ShowHiddenPages)", WindowCs());
        Assert.Contains("ShowHiddenPages", File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.SettingsPage.cs")));
        // 能力保留（隐藏不等于删除）
        Assert.Contains("ModeList", xaml);
        Assert.Contains("KeepPatternsEditor", xaml);
        Assert.Contains("CleanPatternsEditor", xaml);
        Assert.Contains("DeleteFeedback_Click", xaml);
    }

    /// <summary>
    /// v0.92.0/v0.93.0：租约页（Tag=leases）——活跃/排队/账本三表 + 右侧详情与证据面板 + 导出账本 +
    /// 取消排队 + 显式空态布尔；只读观测（无释放/续期/处置入口），路由映射与进入刷新。
    /// </summary>
    [Fact]
    public void LeasesPage_IsReadOnlyQueuePanel_WithExplicitEmptyStates()
    {
        var xaml = Xaml();
        Assert.Contains("Header=\"{DynamicResource Nav_Leases}\" Tag=\"leases\"", xaml);
        foreach (var name in new[] { "LeaseActiveGrid", "LeaseQueueGrid", "LeaseLedgerGrid", "LeaseEventsGrid" })
            Assert.Contains($"x:Name=\"{name}\"", xaml);
        foreach (var binding in new[] { "LeaseActiveRows", "LeaseQueueRows", "LeaseLedgerRows", "LeaseEventRows" })
            Assert.Contains($"ItemsSource=\"{{Binding {binding}}}\"", xaml);
        foreach (var prop in new[]
                 {
                     "HasNoLeaseActiveRows", "HasNoLeaseQueueRows", "HasNoLeaseLedgerRows",
                     "HasNoLeaseEventRows", "HasNoLeaseDetail"
                 })
        {
            var binding = $"Visibility=\"{{Binding {prop}, Converter={{StaticResource BoolToVis}}}}\"";
            Assert.Contains(binding, xaml);
        }
        Assert.Contains("SelectedItem=\"{Binding SelectedLeaseQueue, Mode=TwoWay}\"", xaml);
        Assert.Contains("SelectedItem=\"{Binding SelectedLeaseActive, Mode=TwoWay}\"", xaml);
        Assert.Contains("SelectedItem=\"{Binding SelectedLeaseLedger, Mode=TwoWay}\"", xaml);
        Assert.Contains("Click=\"LeaseCancelQueued_Click\"", xaml);
        Assert.Contains("Click=\"LeaseRefresh_Click\"", xaml);
        Assert.Contains("Click=\"LeaseExport_Click\"", xaml);

        // 详情与证据面板绑定（v0.93.0）：用带闭合引号的精确绑定，避免 `{Binding X` 前缀假绿
        // （把 LeaseDetailRestoreText 改成 LeaseDetailRestoreTextX 时旧断言仍然匹配）。
        foreach (var prop in new[]
                 {
                     "LeaseDetailTitle", "LeaseDetailVerdict", "LeaseDetailMeta",
                     "LeaseDetailPlanText", "LeaseDetailAcquireText", "LeaseDetailReliefText",
                     "LeaseDetailReleaseText", "LeaseDetailBudgetText", "LeaseDetailRestoreText",
                     "LeaseDetailEventsText"
                 })
            Assert.Contains($"Text=\"{{Binding {prop}}}\"", xaml);
        Assert.Contains("Text=\"{Binding LeaseEventSummary}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding LeaseDetailSuspendedRows}\"", xaml);
        Assert.Contains("Visibility=\"{Binding HasLeaseDetail, Converter={StaticResource BoolToVis}}\"", xaml);
        Assert.Contains("Visibility=\"{Binding HasLeaseDetailSuspended, Converter={StaticResource BoolToVis}}\"", xaml);
        Assert.DoesNotContain("LeaseRecentGrid", xaml);
        Assert.DoesNotContain("LeaseRecentRows", xaml);

        // 只读观测：不得出现释放/续期/处置入口（详情视图只展示证据）
        foreach (var bad in new[] { "LeaseRelease", "LeaseRenew", "LeaseKill", "LeaseDispose", "LeaseTrim", "Cleanup.Execute" })
            Assert.DoesNotContain(bad, xaml);

        var cs = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.LeasesPage.cs"));
        Assert.Contains("CancelSelectedQueuedLease", cs);
        Assert.Contains("RefreshLeasesPage", cs);
        Assert.Contains("ExportLeaseLedger", cs);
        Assert.DoesNotContain("Cleanup.Execute", cs);
        Assert.DoesNotContain("ProcessService", cs);
        Assert.DoesNotContain("KillExecution", cs);
        Assert.DoesNotContain("Release(", cs);

        // 路由与进入刷新
        Assert.Contains("\"leases\" => \"leases\"", TabsCs());
        Assert.Contains("RefreshLeasesPage", TabsCs());
        var vm = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "ViewModels", "MainViewModel.LeasesPage.cs"));
        Assert.Contains("CancelQueued", vm);
        Assert.Contains("LeaseLedger.Query", vm);
        Assert.Contains("LeaseVerification.ToLiveEntry", vm);
        Assert.Contains("LeaseEventLog.QueryRecent(50)", vm);
        Assert.Contains("LeaseEventLog.QueryRecent(200)", vm);
        Assert.Contains("BuildLeaseEventDetail", vm);
        Assert.DoesNotContain("Release(", vm);
    }

    /// <summary>
    /// v0.95.0：算力节点页健康状态卡片——健康状态/详情绑定存在且为精确闭合绑定，
    /// 健康文案走动态资源键，节点页仍不提供远程命令执行/强杀入口。
    /// </summary>
    [Fact]
    public void NodePage_HasHealthStatusBindings()
    {
        var xaml = Xaml();
        Assert.Contains("Text=\"{DynamicResource Node_HealthTitle}\"", xaml);
        foreach (var prop in new[] { "NodeHealthText", "NodeHealthDetailText" })
            Assert.Contains($"Text=\"{{Binding {prop}}}\"", xaml);
        // 精确闭合绑定，避免 NodeHealthTextX 之类前缀改坏仍匹配
        Assert.DoesNotContain("Text=\"{Binding NodeHealthTextX}", xaml);

        var vm = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "ViewModels", "MainViewModel.NodePage.cs"));
        Assert.Contains("/api/node/health", vm);
        Assert.Contains("BuildNodeHealthTexts", vm);
        Assert.Contains("Node_HealthUnavailable", vm);
        Assert.Contains("Node_HealthDegraded", vm);

        // v0.95.0：Run.Text 默认 TwoWay 绑定，绑定只读的 NodeScopeRow 属性会在有 scope 时抛
        // XamlParseException（真机截图才发现；单测曾只查 XAML 文本）。所有 scope 行的 Run 必须显式 OneWay。
        foreach (var prop in new[] { "Group", "PriorityText", "FrozenText", "MemoryText", "PidsText", "CpuText" })
            Assert.Contains($"<Run Text=\"{{Binding {prop}, Mode=OneWay}}\"/>", xaml);

        // 健康卡不改变节点页既有只读边界：没有远程执行/强杀入口
        foreach (var bad in new[] { "ToggleNodeKill", "NodeKill", "RunNodeCommand" })
            Assert.DoesNotContain(bad, xaml);
    }

    /// <summary>
    /// v0.96.0：算力节点页后台任务列表——列表绑定存在且为精确闭合绑定，
    /// 走只读 /api/node/jobs；不新增远程执行入口。
    /// </summary>
    [Fact]
    public void NodePage_HasJobsListBindings()
    {
        var xaml = Xaml();
        Assert.Contains("Text=\"{DynamicResource Node_JobsTitle}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding NodeJobRows}\"", xaml);
        Assert.DoesNotContain("ItemsSource=\"{Binding NodeJobRowsX}", xaml);
        foreach (var prop in new[] { "Id", "StatusText", "GroupText", "WhoText", "ExitText", "DurationText", "PeakText" })
            Assert.Contains($"Binding=\"{{Binding {prop}}}\"", xaml);

        var vm = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "ViewModels", "MainViewModel.NodePage.cs"));
        Assert.Contains("/api/node/jobs", vm);
        Assert.Contains("NodeJobsResponse", vm);
        Assert.Contains("NodeJobRow", vm);

        foreach (var bad in new[] { "ToggleNodeKill", "NodeKill", "RunNodeCommand" })
            Assert.DoesNotContain(bad, xaml);
    }

    /// <summary>
    /// v0.97.0：多节点看板——节点总览绑定、选中节点切换、受控远程取消按钮；
    /// 仍不提供远程命令执行/强杀入口。
    /// </summary>
    [Fact]
    public void NodePage_HasMultiNodeBindings()
    {
        var xaml = Xaml();
        Assert.Contains("Text=\"{DynamicResource Node_OverviewTitle}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding NodeOverviewRows}\"", xaml);
        Assert.Contains("Click=\"SelectNode_Click\"", xaml);
        Assert.Contains("Click=\"CancelNodeJob_Click\"", xaml);
        Assert.Contains("Visibility=\"{Binding CanCancel, Converter={StaticResource BoolToVis}}\"", xaml);
        Assert.Contains("Text=\"{Binding NodeDetailTitle}\"", xaml);
        Assert.Contains("Text=\"{Binding NodeDetailWarning}\"", xaml);
        Assert.DoesNotContain("ItemsSource=\"{Binding NodeOverviewRowsX", xaml);

        var vm = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "ViewModels", "MainViewModel.NodePage.cs"));
        Assert.Contains("SetNodeApiFactoryForTests", vm);
        Assert.Contains("CancelNodeJobAsync", vm);
        Assert.Contains("NodeMetaResponse", vm);
        Assert.Contains("NodeRegistry.Active", vm);
        Assert.Contains("Node_NodeIdMismatch", vm);
        Assert.Contains("/api/node/jobs/cancel", vm);

        var codeBehind = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.NodePage.cs"));
        Assert.Contains("SelectNode_Click", codeBehind);
        Assert.Contains("CancelNodeJob_Click", codeBehind);

        foreach (var bad in new[] { "ToggleNodeKill", "NodeKill", "RunNodeCommand", "POST /api/node/run" })
            Assert.DoesNotContain(bad, xaml);
    }

    /// <summary>v0.97.0：设置页节点清单（添加/编辑/删除 + 写开关 + nodeId 重新信任）。</summary>
    [Fact]
    public void SettingsPage_HasNodeListBindings()
    {
        var xaml = Xaml();
        Assert.Contains("x:Name=\"NodeSettingsList\"", xaml);
        Assert.Contains("x:Name=\"SetNodeName\"", xaml);
        Assert.Contains("x:Name=\"SetNodeAllowWrites\"", xaml);
        Assert.Contains("Click=\"AddOrUpdateNode_Click\"", xaml);
        Assert.Contains("Click=\"EditNode_Click\"", xaml);
        Assert.Contains("Click=\"DeleteNode_Click\"", xaml);

        var cs = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "MainWindow.SettingsPage.cs"));
        Assert.Contains("NodeRegistry.Upsert", cs);
        Assert.Contains("NodeRegistry.Remove", cs);
        Assert.Contains("NodeRegistry.Normalize", cs);
        Assert.Contains("NodeApiClient.ValidateEndpoint", cs);
        Assert.Contains("ExpectedNodeId = \"\"", cs);
    }


    /// <summary>
    /// v0.98.0：算力节点页 GPU 卡片——只读展示 GPU 快照与进程归属，不提供任何 GPU 修改/结束入口。
    /// </summary>
    [Fact]
    public void NodePage_HasGpuCardBindings()
    {
        var xaml = Xaml();
        Assert.Contains("Text=\"{DynamicResource Node_GpuTitle}\"", xaml);
        Assert.Contains("Text=\"{Binding NodeGpuSummaryText}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding NodeGpuRows}\"", xaml);
        Assert.Contains("Text=\"{Binding NodeGpuProcessText}\"", xaml);
        Assert.Contains("Text=\"{Binding LineText, Mode=OneWay}\"", xaml);

        var vm = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MemPilot.App", "ViewModels", "MainViewModel.NodePage.cs"));
        Assert.Contains("/api/node/gpu", vm);
        Assert.Contains("NodeGpuResponse", vm);
        Assert.Contains("NodeGpuRow", vm);
        Assert.Contains("BuildNodeGpuUi", vm);

        foreach (var bad in new[] { "ToggleNodeKill", "NodeKill", "RunNodeCommand", "ResetNodeGpu", "KillNodeGpu" })
            Assert.DoesNotContain(bad, xaml);
    }
}
