using System.Collections.ObjectModel;
using MemPilot.Helpers;
using MemPilot.Localization;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>
/// 「策略」页（v0.91.0）：按应用/项目的策略规则（保护/白名单/仅自动压缩/允许自动 + 预算）、
/// 生效与命中说明、处置前预览（只读）。
///
/// 纪律：策略规则只在 <see cref="DisposalGuard"/> 偏好层生效，安全不变式顺序不变（手动可越过偏好）；
/// 处置前预览只计算不执行；应用预算仅提示不自动处置；项目预算本地覆盖外部清单预算（评级/告警/趋势/lease run）。
/// </summary>
public partial class MainViewModel
{
    private const int PolicyPreviewPerSourceCap = 20;

    // ================= 规则列表 =================

    public ObservableCollection<PolicyRuleRow> PolicyRules { get; } = new();
    public bool HasNoPolicyRules => PolicyRules.Count == 0;

    private PolicyRuleRow? _selectedPolicyRule;
    private Guid? _selectedPolicyRuleId;
    public PolicyRuleRow? SelectedPolicyRule
    {
        get => _selectedPolicyRule;
        set
        {
            if (ReferenceEquals(_selectedPolicyRule, value)) return;
            _selectedPolicyRule = value;
            _selectedPolicyRuleId = value?.Id;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedPolicyRule));
        }
    }
    public bool HasSelectedPolicyRule => _selectedPolicyRule != null;

    private string _policySummaryText = "";
    public string PolicySummaryText
    {
        get => _policySummaryText;
        private set { if (_policySummaryText == value) return; _policySummaryText = value; OnPropertyChanged(); }
    }

    private string _policyFormHint = "";
    /// <summary>规则表单内联提示（校验失败/保存成功；不做 MessageBox，便于测试与中英文）。</summary>
    public string PolicyFormHint
    {
        get => _policyFormHint;
        private set { if (_policyFormHint == value) return; _policyFormHint = value; OnPropertyChanged(); }
    }

    // ================= 生效与命中（按 exe 聚合） =================

    private List<PolicyAppRow> _allPolicyAppRows = new();

    private ObservableCollection<PolicyAppRow> _policyAppRows = new();
    public ObservableCollection<PolicyAppRow> PolicyAppRows
    {
        get => _policyAppRows;
        private set
        {
            if (ReferenceEquals(_policyAppRows, value)) return;
            _policyAppRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoPolicyAppRows));
        }
    }
    public bool HasNoPolicyAppRows => PolicyAppRows.Count == 0;

    private string _policyEmptyText = UiStrings.Get("Policy_EmptyNoProcs");
    public string PolicyEmptyText
    {
        get => _policyEmptyText;
        private set { if (_policyEmptyText == value) return; _policyEmptyText = value; OnPropertyChanged(); }
    }

    private string _policySearchText = "";
    public string PolicySearchText
    {
        get => _policySearchText;
        set
        {
            var v = value ?? "";
            if (_policySearchText == v) return;
            _policySearchText = v;
            OnPropertyChanged();
            ApplyPolicyAppFilter();
        }
    }

    private string _policyFilter = "all";
    /// <summary>all / ruled / blocked / over / own（XAML 筛选芯片 Tag）。</summary>
    public string PolicyFilter
    {
        get => _policyFilter;
        set
        {
            var v = string.IsNullOrEmpty(value) ? "all" : value;
            if (_policyFilter == v) return;
            _policyFilter = v;
            OnPropertyChanged();
            ApplyPolicyAppFilter();
        }
    }

    private PolicyAppRow? _selectedPolicyApp;
    private string? _selectedPolicyAppKey;
    public PolicyAppRow? SelectedPolicyApp
    {
        get => _selectedPolicyApp;
        set
        {
            if (ReferenceEquals(_selectedPolicyApp, value)) return;
            if (value == null && _selectedPolicyAppKey is { } key)
            {
                var keep = PolicyAppRows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
                if (keep != null)
                {
                    _selectedPolicyApp = keep;
                    NotifyPolicyAppSelection();
                    return;
                }
            }
            _selectedPolicyApp = value;
            _selectedPolicyAppKey = value?.Key;
            NotifyPolicyAppSelection();
        }
    }

    public bool HasSelectedPolicyApp => _selectedPolicyApp != null;
    public bool HasNoSelectedPolicyApp => _selectedPolicyApp == null;

    private void NotifyPolicyAppSelection()
    {
        OnPropertyChanged(nameof(SelectedPolicyApp));
        OnPropertyChanged(nameof(HasSelectedPolicyApp));
        OnPropertyChanged(nameof(HasNoSelectedPolicyApp));
    }

    private void SyncPolicyAppSelection()
    {
        PolicyAppRow? match = null;
        if (_selectedPolicyAppKey is { } key)
            match = PolicyAppRows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
        _selectedPolicyApp = match;
        if (match == null) _selectedPolicyAppKey = null;
        NotifyPolicyAppSelection();
    }

    // ================= 处置前预览（只读） =================

    private ObservableCollection<PolicyPreviewRow> _policyPreviewRows = new();
    public ObservableCollection<PolicyPreviewRow> PolicyPreviewRows
    {
        get => _policyPreviewRows;
        private set
        {
            if (ReferenceEquals(_policyPreviewRows, value)) return;
            _policyPreviewRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoPolicyPreviewRows));
        }
    }
    public bool HasNoPolicyPreviewRows => PolicyPreviewRows.Count == 0;

    private string _policyPreviewSummaryText = "";
    public string PolicyPreviewSummaryText
    {
        get => _policyPreviewSummaryText;
        private set { if (_policyPreviewSummaryText == value) return; _policyPreviewSummaryText = value; OnPropertyChanged(); }
    }

    private string _policyPreviewStateText = "";
    /// <summary>四条路径的开关状态行（自动清理 / 垃圾清扫 / 开机清理 / 未用候选）。</summary>
    public string PolicyPreviewStateText
    {
        get => _policyPreviewStateText;
        private set { if (_policyPreviewStateText == value) return; _policyPreviewStateText = value; OnPropertyChanged(); }
    }

    // ================= 刷新与构建 =================

    /// <summary>进入策略页 / 点刷新：重读规则、重建应用行、重算预览；必要时补服务/任务快照（开机清理预览用）。</summary>
    public void RefreshPoliciesPage()
    {
        RebuildPoliciesPage();
        _ = RefreshPolicySupportDataAsync();
    }

    private bool _policySupportRefreshing;

    private async Task RefreshPolicySupportDataAsync()
    {
        if (_policySupportRefreshing || (_lastServices.Count > 0 && _lastTasks.Count > 0)) return;
        _policySupportRefreshing = true;
        try
        {
            if (_lastServices.Count == 0)
            {
                try { _lastServices = await Task.Run(() => new ServiceService().EnumerateServices()).ConfigureAwait(true); }
                catch (Exception ex) { Diag.Record("policies:services", ex); }
            }
            if (_lastTasks.Count == 0)
            {
                try { _lastTasks = await Task.Run(() => new ScheduledTaskService().Enumerate()).ConfigureAwait(true); }
                catch (Exception ex) { Diag.Record("policies:tasks", ex); }
            }
            RebuildPoliciesPage();
        }
        finally { _policySupportRefreshing = false; }
    }

    /// <summary>只重建（不读盘/不额外枚举任务服务）；供 tick 重建（仅当策略页可见）与动作后调用。</summary>
    private void RebuildPoliciesPage()
    {
        ReloadPolicyRules();
        RebuildPolicyAppRows();
        RebuildPolicyPreview();
        UpdatePolicySummary();
    }

    private void UpdatePolicySummary()
    {
        var rules = Policies.Rules();
        int protect = rules.Count(r => r.Mode == PolicyModes.Protect);
        int whitelist = rules.Count(r => r.Mode == PolicyModes.Whitelist);
        int trim = rules.Count(r => r.Mode == PolicyModes.Trim);
        int allow = rules.Count(r => r.Mode == PolicyModes.Allow);
        int blocked = _allPolicyAppRows.Count(r => r.IsAutoBlocked);
        int over = _allPolicyAppRows.Count(r => r.BudgetOver);
        PolicySummaryText = UiStrings.F("Policy_Summary", rules.Count, protect, whitelist, trim, allow,
            _allPolicyAppRows.Count, blocked, over);
    }

    private void ReloadPolicyRules()
    {
        var rows = Policies.Rules()
            .OrderBy(r => KindRank(r.TargetKind))
            .ThenBy(r => r.Target, StringComparer.OrdinalIgnoreCase)
            .Select(r => new PolicyRuleRow
            {
                Id = r.Id,
                TargetKind = r.TargetKind,
                TargetKindText = TargetKindTextOf(r.TargetKind),
                Target = r.Target,
                Mode = r.Mode,
                ModeText = UiStrings.Get(PolicyModes.TextKey(r.Mode)),
                BudgetText = r.BudgetMb is > 0 ? $"{r.BudgetMb.Value} MB" : "—",
                PriorityText = r.Priority is { } pri ? $"P{pri}" : "—",
                PressureAction = r.PressureAction,
                PressureActionText = UiStrings.Get(PolicyPressureActions.TextKey(r.PressureAction)),
                Source = r.Source,
                Note = r.Note,
                UpdatedText = r.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                SearchText = $"{r.Target} {r.Note} {r.Mode} {r.TargetKind} {r.Priority}".ToLowerInvariant(),
            })
            .ToList();
        PolicyRules.Clear();
        foreach (var r in rows) PolicyRules.Add(r);
        OnPropertyChanged(nameof(HasNoPolicyRules));

        PolicyRuleRow? match = null;
        if (_selectedPolicyRuleId is { } id)
            match = PolicyRules.FirstOrDefault(r => r.Id == id);
        _selectedPolicyRule = match;
        if (match == null) _selectedPolicyRuleId = null;
        OnPropertyChanged(nameof(SelectedPolicyRule));
        OnPropertyChanged(nameof(HasSelectedPolicyRule));
    }

    private static int KindRank(string kind) => kind switch
    {
        PolicyTargetKinds.Path => 0,
        PolicyTargetKinds.Directory => 1,
        PolicyTargetKinds.Name => 2,
        PolicyTargetKinds.App => 2,
        PolicyTargetKinds.Project => 3,
        _ => 4,
    };

    private static string TargetKindTextOf(string kind)
        => UiStrings.Get(kind switch
        {
            PolicyTargetKinds.Path => "Policy_Target_path",
            PolicyTargetKinds.Directory => "Policy_Target_directory",
            PolicyTargetKinds.Name => "Policy_Target_name",
            PolicyTargetKinds.App => "Policy_Target_app",
            PolicyTargetKinds.Project => "Policy_Target_project",
            _ => "Policy_Target_unknown",
        });

    private ModeProfile CurrentModeProfileForPolicies()
    {
        var cfg = ConfigStore.Config;
        return cfg.ModeProfiles.TryGetValue(cfg.CurrentMode, out var pr)
            ? pr
            : new ModeProfile { Mode = cfg.CurrentMode, Name = cfg.CurrentMode.ToString() };
    }

    /// <summary>PID→项目 id（来自外部项目观测；用于策略解析/预算/应用聚合）。</summary>
    private Dictionary<int, string> ProjectByPidMap()
    {
        var map = new Dictionary<int, string>();
        foreach (var o in _lastExternalObservations)
        {
            if (string.IsNullOrWhiteSpace(o.Id)) continue;
            foreach (var pid in o.Pids) map[pid] = o.Id;
        }
        return map;
    }

    private Dictionary<string, string> ProjectNameMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in _lastExternalObservations)
            if (!string.IsNullOrWhiteSpace(o.Id) && !string.IsNullOrWhiteSpace(o.Name))
                map[o.Id] = o.Name;
        return map;
    }

    /// <summary>项目预算本地覆盖（policies.json 里 TargetKind=project 且 BudgetMb&gt;0 的规则）。</summary>
    public Dictionary<string, int> ProjectBudgetOverrides() => Policies.ProjectBudgetOverrides();

    /// <summary>生效项目预算（外部清单有效值 + 本地覆盖；用于策略页预算列）。</summary>
    private Dictionary<string, int> EffectiveProjectBudgets()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in _lastExternalObservations)
            if (!string.IsNullOrWhiteSpace(o.Id) && o.MemoryBudgetMb is > 0)
                map[o.Id] = (int)Math.Round(o.MemoryBudgetMb!.Value);
        foreach (var kv in ProjectBudgetOverrides()) map[kv.Key] = kv.Value;
        return map;
    }

    /// <summary>
    /// 项目级策略应用到进程（v0.91.0）：按外部项目观测的归属 PID，仅对仍为 Inherit 的进程写入
    /// 项目规则模式（应用级规则优先）。在 RefreshExternalProjects 之后、UI 重建与 Engine.AfterRefresh 之前调用。
    /// </summary>
    private void ApplyProjectPolicies()
    {
        try
        {
            var rules = Policies.Rules();
            bool hasProjectRules = false;
            foreach (var r in rules) if (r.TargetKind == PolicyTargetKinds.Project) { hasProjectRules = true; break; }
            if (!hasProjectRules) return;
            var byPid = ProjectByPidMap();
            if (byPid.Count == 0) return;
            foreach (var p in _lastProcs)
            {
                if (p.PolicyMode != PolicyMode.Inherit) continue;
                if (!byPid.TryGetValue(p.Pid, out var projectId)) continue;
                var rule = PolicyMatcher.MatchProject(rules, projectId);
                if (rule == null) continue;
                p.PolicyMode = PolicyModes.ToMode(rule.Mode);
                p.PolicySource = rule.Target;
                p.PolicyPressureAction = rule.PressureAction;
            }
        }
        catch (Exception ex) { Diag.Record("policies:apply-project", ex); }
    }

    private void RebuildPolicyAppRows()
    {
        var cfg = ConfigStore.Config;
        var profile = CurrentModeProfileForPolicies();
        var groups = PolicyEvaluator.BuildAppGroups(_lastProcs, Policies.Rules(), cfg, profile,
            ProjectByPidMap(), EffectiveProjectBudgets(), ProjectNameMap());
        var autoCtx = BuildGuardContext(manualOverride: false, policyOptIn: true);
        var manualCtx = BuildGuardContext(manualOverride: true);
        _allPolicyAppRows = groups.Select(g => BuildPolicyAppRow(g, autoCtx, manualCtx)).ToList();
        ApplyPolicyAppFilter();
    }

    private PolicyAppRow BuildPolicyAppRow(PolicyAppGroup g, DisposalContext autoCtx, DisposalContext manualCtx)
    {
        var rep = g.Representative;
        var vL1 = DisposalGuard.Check(rep, DisposalKind.L1Trim, autoCtx);
        var vL2 = DisposalGuard.Check(rep, DisposalKind.L2Suspend, autoCtx);
        var vL3 = DisposalGuard.Check(rep, DisposalKind.L3Close, autoCtx);
        var vL4 = DisposalGuard.Check(rep, DisposalKind.L4Kill, autoCtx);
        var vManual = DisposalGuard.Check(rep, DisposalKind.L4Kill, manualCtx);

        string autoBoundary;
        if (vL1.Allowed && vL3.Allowed) autoBoundary = UiStrings.Get("Policy_Auto_AllowL13");
        else if (vL1.Allowed) autoBoundary = UiStrings.Get("Policy_Auto_AllowL1");
        else autoBoundary = UiStrings.F("Policy_Auto_Blocked", RejectText(vL1));

        string manualBoundary;
        if (!vManual.Allowed) manualBoundary = UiStrings.F("Policy_Manual_Blocked", RejectText(vManual));
        else if (g.Mode == PolicyMode.Protect) manualBoundary = UiStrings.Get("Policy_Manual_AllowProtect");
        else if (g.IsOwnProject) manualBoundary = UiStrings.Get("Policy_Manual_AllowOwn");
        else manualBoundary = UiStrings.Get("Policy_Manual_Allow");

        var boundaryLines = new List<string>
        {
            UiStrings.F("Policy_BoundaryLine", UiTerms.L1Trim, BoundaryOutcome(vL1)),
            UiStrings.F("Policy_BoundaryLine", UiTerms.L2Suspend, BoundaryOutcome(vL2)),
            UiStrings.F("Policy_BoundaryLine", UiTerms.L3Graceful, BoundaryOutcome(vL3)),
            UiStrings.F("Policy_BoundaryLine", UiTerms.L4Kill, BoundaryOutcome(vL4)),
            UiStrings.F("Policy_BoundaryLine", UiStrings.Get("Policy_BoundaryManualLabel"), manualBoundary),
        };

        var hitLines = g.Hits.Select(FormatPolicyHit).ToList();
        var modeText = g.Mode != PolicyMode.Inherit
            ? UiStrings.Get(PolicyModes.TextKey(PolicyModes.IdOf(g.Mode)))
            : g.IsOwnProject ? UiStrings.Get("Policy_Mode_ownProject") : UiStrings.Get("Policy_Mode_inherit");
        var sourceText = g.SourceKind switch
        {
            "rule" => UiStrings.F("Policy_Source_rule", g.SourceTarget),
            "project" => UiStrings.F("Policy_Source_project", g.SourceTarget),
            _ => g.IsOwnProject ? UiStrings.Get("Policy_Source_ownProject") : UiStrings.Get("Policy_Source_default"),
        };

        string budgetText = "—";
        if (g.BudgetMb is > 0)
        {
            budgetText = g.BudgetMb.Value >= 1024
                ? $"{g.BudgetUsedBytes / 1073741824.0:F1} / {g.BudgetMb.Value / 1024.0:F1} GB"
                : $"{g.BudgetUsedBytes / 1048576.0:F1} / {g.BudgetMb.Value} MB";
        }

        int appPriority = LeasePriorityPolicy.ResolveProcessPriority(rep, Policies.Rules(), ProjectByPidMap());
        return new PolicyAppRow
        {
            Key = g.Key,
            Name = g.Name,
            NameText = g.ProcessCount > 1 ? $"{g.Name} ×{g.ProcessCount}" : g.Name,
            PriorityText = $"P{appPriority}",
            ExecutablePath = g.ExecutablePath,
            Publisher = g.Publisher,
            ProcessCount = g.ProcessCount,
            ProcessCountText = g.ProcessCount > 1 ? $"×{g.ProcessCount}" : "1",
            TotalWorkingSetBytes = g.TotalWorkingSetBytes,
            WorkingSetText = FormatBytes(g.TotalWorkingSetBytes),
            CategoryText = CategoryText(g.Category),
            WorkloadText = WorkloadText.Of(g.Workload),
            Mode = PolicyModes.IdOf(g.Mode),
            ModeText = modeText,
            SourceText = sourceText,
            ProjectId = g.ProjectId,
            ProjectText = string.IsNullOrEmpty(g.ProjectId)
                ? "—"
                : string.IsNullOrEmpty(g.ProjectName) ? g.ProjectId : $"{g.ProjectName} ({g.ProjectId})",
            AutoBoundaryText = autoBoundary,
            ManualBoundaryText = manualBoundary,
            BudgetText = budgetText,
            BudgetPercent = g.BudgetPercent,
            HasBudget = g.BudgetMb is > 0,
            BudgetOver = g.BudgetOver,
            IsOwnProject = g.IsOwnProject,
            HasRule = g.SourceKind is "rule" or "project",
            IsAutoBlocked = !vL1.Allowed,
            IsUnknownReview = g.IsUnknownReview,
            HitLines = hitLines,
            HitsText = string.Join(UiStrings.Get("Common_ListSeparator"), hitLines),
            BoundaryLines = boundaryLines,
            SearchText = $"{g.SearchText} {modeText} {sourceText} {string.Join(" ", hitLines)}".ToLowerInvariant(),
        };
    }

    private static string BoundaryOutcome(DisposalVerdict v)
        => v.Allowed
            ? UiStrings.Get("Policy_Boundary_Allowed")
            : UiStrings.F("Policy_Boundary_Rejected", RejectText(v));

    /// <summary>DisposalReject → 本地化守卫原因（Guard_* 键；与决策日志/审计同一份映射）。</summary>
    private static string RejectText(DisposalVerdict v)
        => UiStrings.Get(AuditText.GuardKey(v.Reason));

    private static string FormatPolicyHit(PolicyHit h) => h.Kind switch
    {
        PolicyHitKind.Rule => UiStrings.F("Policy_Hit_rule", UiStrings.Get(PolicyModes.TextKey(h.Arg1)), h.Arg2),
        PolicyHitKind.ProjectRule => UiStrings.F("Policy_Hit_projectRule", UiStrings.Get(PolicyModes.TextKey(h.Arg1)), h.Arg2),
        PolicyHitKind.OwnProject => UiStrings.F("Policy_Hit_ownProject", h.Arg1),
        PolicyHitKind.FeedbackKeep => UiStrings.F("Policy_Hit_feedbackKeep", h.Arg1),
        PolicyHitKind.FeedbackCleanable => UiStrings.F("Policy_Hit_feedbackCleanable", h.Arg1),
        PolicyHitKind.FeedbackSystem => UiStrings.F("Policy_Hit_feedbackSystem", h.Arg1),
        PolicyHitKind.ConfigWhitelist => UiStrings.F("Policy_Hit_configWhitelist", h.Arg1),
        PolicyHitKind.ConfigProtected => UiStrings.F("Policy_Hit_configProtected", h.Arg1),
        PolicyHitKind.ConfigBlacklist => UiStrings.F("Policy_Hit_configBlacklist", h.Arg1),
        PolicyHitKind.ModeKeep => UiStrings.F("Policy_Hit_modeKeep", h.Arg1),
        PolicyHitKind.ModeClean => UiStrings.F("Policy_Hit_modeClean", h.Arg1),
        PolicyHitKind.UnknownReview => UiStrings.Get("Policy_Hit_unknownReview"),
        _ => "",
    };

    private void ApplyPolicyAppFilter()
    {
        IEnumerable<PolicyAppRow> q = _allPolicyAppRows;
        q = _policyFilter switch
        {
            "ruled" => q.Where(r => r.HasRule),
            "blocked" => q.Where(r => r.IsAutoBlocked),
            "over" => q.Where(r => r.BudgetOver),
            "own" => q.Where(r => r.IsOwnProject),
            _ => q,
        };
        var s = (_policySearchText ?? "").Trim();
        if (s.Length > 0) q = q.Where(r => r.SearchText.Contains(s, StringComparison.OrdinalIgnoreCase));
        PolicyEmptyText = _allPolicyAppRows.Count == 0
            ? UiStrings.Get("Policy_EmptyNoProcs")
            : UiStrings.Get("Policy_EmptyFiltered");
        PolicyAppRows = new ObservableCollection<PolicyAppRow>(q.ToList());
        SyncPolicyAppSelection();
    }

    // ================= 处置前预览 =================

    private void RebuildPolicyPreview()
    {
        var cfg = ConfigStore.Config;
        var profile = CurrentModeProfileForPolicies();
        var startupByPid = new Dictionary<int, StartupEntry>();
        if (cfg.StartupJunkPolicyEnabled)
        {
            try
            {
                var entries = new StartupService().EnumerateDetailed(_lastProcs, _lastTasks, _lastServices);
                foreach (var e in entries)
                    if (e.RunningPid is int pid && !startupByPid.ContainsKey(pid)) startupByPid[pid] = e;
            }
            catch (Exception ex) { Diag.Record("policies:startup-enum", ex); }
        }
        var result = PolicyPreview.Build(new PolicyPreviewInput
        {
            Processes = _lastProcs,
            Config = cfg,
            Profile = profile,
            ForegroundPid = Engine.LastForegroundPid,
            AutoContext = BuildGuardContext(manualOverride: false, policyOptIn: true),
            StrictContext = BuildGuardContext(manualOverride: false, policyOptIn: false),
            StartupByPid = startupByPid,
            UnusedCandidates = _lastUnused,
            PerSourceCap = PolicyPreviewPerSourceCap,
        });
        var rows = result.Items.Select(BuildPreviewRow).ToList();
        PolicyPreviewRows = new ObservableCollection<PolicyPreviewRow>(rows);
        int allowed = rows.Count(r => r.Allowed);
        var summary = UiStrings.F("Policy_PreviewSummary", rows.Count, allowed, rows.Count - allowed);
        if (result.Truncated)
            summary += " · " + UiStrings.F("Policy_PreviewTruncated", rows.Count, result.Total);
        PolicyPreviewSummaryText = summary;
        PolicyPreviewStateText = BuildPreviewStateText(cfg, profile);
    }

    private string BuildPreviewStateText(AppConfig cfg, ModeProfile profile)
    {
        bool modeEligible = cfg.CurrentMode is AppMode.Development or AppMode.Game or AppMode.AiGeneration;
        string auto = !cfg.AutoCleanupEnabled
            ? UiStrings.Get("Policy_Path_Off")
            : modeEligible ? UiStrings.F("Policy_Path_OnMode", profile.Name) : UiStrings.Get("Policy_Path_OnModeNotEligible");
        string sweep = cfg.AutoJunkSweepEnabled ? UiStrings.Get("Policy_Path_On") : UiStrings.Get("Policy_Path_Off");
        string startup = !cfg.StartupJunkPolicyEnabled
            ? UiStrings.Get("Policy_Path_Off")
            : cfg.StartupJunkShadowMode ? UiStrings.Get("Policy_Path_Shadow") : UiStrings.Get("Policy_Path_On");
        string unused = UiStrings.F("Policy_Path_Unused", _lastUnused.Count);
        return UiStrings.F("Policy_PreviewStateLine",
            UiStrings.F("Policy_PathState", UiStrings.Get("Policy_Source_autoclean"), auto),
            UiStrings.F("Policy_PathState", UiStrings.Get("Policy_Source_junksweep"), sweep),
            UiStrings.F("Policy_PathState", UiStrings.Get("Policy_Source_startupjunk"), startup),
            UiStrings.F("Policy_PathState", UiStrings.Get("Policy_Source_unused"), unused));
    }

    private PolicyPreviewRow BuildPreviewRow(PolicyPreviewItem item)
    {
        var sourceText = UiStrings.Get(item.SourceKey switch
        {
            "autoclean" => "Policy_Source_autoclean",
            "junksweep" => "Policy_Source_junksweep",
            "startupjunk" => "Policy_Source_startupjunk",
            _ => "Policy_Source_unused",
        });
        string stateText = item.SourceKey switch
        {
            "startupjunk" when item.Shadow => UiStrings.Get("Policy_PreviewState_shadow"),
            "unused" => UiStrings.Get("Policy_PreviewState_candidate"),
            _ => UiStrings.Get("Policy_PreviewState_enabled"),
        };
        string verdict;
        if (item.BlockId == "guard")
            verdict = UiStrings.F("Policy_Preview_Blocked", RejectText(new DisposalVerdict(false, item.Reject, "")));
        else if (item.BlockId == "suspend_never")
            verdict = UiStrings.Get("Policy_Preview_BlockedSuspend");
        else if (item.BlockId == "kill_disabled")
            verdict = UiStrings.Get("Policy_Preview_BlockedKill");
        else if (item.SourceKey == "startupjunk" && item.Shadow)
            verdict = UiStrings.Get("Policy_Preview_Shadow");
        else if (item.SourceKey == "unused")
            verdict = UiStrings.Get("Policy_Preview_CandidateOk");
        else
            verdict = UiStrings.Get("Policy_Preview_WillRun");

        string reason = "";
        switch (item.SourceKey)
        {
            case "autoclean":
                reason = item.ReasonId == "pattern"
                    ? UiStrings.Get("Policy_Preview_ReasonPattern")
                    : UiStrings.F("Policy_Preview_ReasonPolicy",
                        UiStrings.Get(PolicyModes.TextKey(item.ReasonId)));
                break;
            case "junksweep":
                reason = UiStrings.F("Policy_Preview_ReasonEvidence", EvidenceTextOf(item.ReasonId));
                break;
            case "startupjunk":
                reason = UiStrings.F("Policy_Preview_ReasonStartupScore", item.EvidenceScore);
                break;
            case "unused":
                reason = UiStrings.Get("Policy_Preview_ReasonUnused");
                break;
        }
        return new PolicyPreviewRow
        {
            SourceKey = item.SourceKey,
            SourceText = sourceText,
            StateText = stateText,
            TargetText = item.Target,
            ActionText = UiTerms.OfLevel(item.Action.ToString()),
            VerdictText = verdict,
            ReasonText = reason,
            Allowed = item.Allowed && item.BlockId.Length == 0,
            SearchText = $"{sourceText} {item.Target} {verdict} {reason}".ToLowerInvariant(),
        };
    }

    private static string EvidenceTextOf(string? evidence)
    {
        var e = (evidence ?? "").Trim().ToLowerInvariant();
        return e switch
        {
            "vendor-signature" => UiStrings.Get("Policy_Evidence_vendor"),
            "exact-name" => UiStrings.Get("Policy_Evidence_exactName"),
            "host-relation" => UiStrings.Get("Policy_Evidence_hostRelation"),
            _ => e,
        };
    }

    /// <summary>手动刷新处置前预览（按钮）。</summary>
    public void RefreshPolicyPreview()
    {
        RebuildPolicyPreview();
        Status = UiStrings.Get("Policy_PreviewRefreshed");
    }

    // ================= 规则编辑（表单保存/删除/预填） =================

    /// <summary>
    /// 保存规则（表单入口）：校验目标类型/目标/模式/预算，写 policies.json，重建页面。
    /// 返回本地化结果文本（同时写入 Status 与 PolicyFormHint）。
    /// </summary>
    public string SavePolicyRule(string? kind, string? target, string? mode, string? budgetText, string? note,
        Guid? id = null, string? pressureAction = null)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        if (!PolicyTargetKinds.IsValid(k)) return SetPolicyFormHint("Policy_Error_Kind");
        var t = (target ?? "").Trim();
        if (t.Length == 0) return SetPolicyFormHint("Policy_Error_Target");
        var m = (mode ?? "").Trim().ToLowerInvariant();
        if (!PolicyModes.IsValid(m)) return SetPolicyFormHint("Policy_Error_Mode");

        int? budget = null;
        var bt = (budgetText ?? "").Trim();
        if (bt.Length > 0)
        {
            if (!int.TryParse(bt, out var mb) || mb <= 0 || mb > 1024 * 1024)
                return SetPolicyFormHint("Policy_Error_Budget");
            budget = mb;
        }

        Guid? existingId = id;
        var existing = existingId is { } eid ? Policies.FindById(eid) : null;
        if (existing == null)
        {
            var normalizedTarget = k is PolicyTargetKinds.Name or PolicyTargetKinds.App
                ? PolicyStore.NormalizeName(t)
                : PolicyStore.NormalizePath(t);
            existing = Policies.Rules().FirstOrDefault(r =>
                string.Equals(r.TargetKind, k, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.Target, normalizedTarget, StringComparison.OrdinalIgnoreCase));
        }
        string pa = pressureAction == null
            ? (existing?.PressureAction ?? PolicyPressureActions.Inherit)
            : pressureAction.Trim().ToLowerInvariant();
        if (!PolicyPressureActions.IsValid(pa))
            return SetPolicyFormHint("Policy_Error_PressureAction");
        string src = existing?.Source ?? PolicySources.Manual;

        var saved = Policies.AddOrUpdate(k, t, m, budget, note ?? "", existing?.Id,
            null, pa, src);
        if (saved == null) return SetPolicyFormHint("Policy_Error_Save");

        _selectedPolicyRuleId = saved.Id;
        RebuildPoliciesPage();
        var msg = UiStrings.F("Policy_RuleSaved", TargetKindTextOf(saved.TargetKind), saved.Target,
            UiStrings.Get(PolicyModes.TextKey(saved.Mode)));
        PolicyFormHint = msg;
        Status = msg;
        return msg;
    }

    /// <summary>删除选中的规则；无选中时提示先选择。</summary>
    public string DeleteSelectedPolicyRule()
    {
        var row = SelectedPolicyRule;
        if (row == null) return SetPolicyFormHint("Policy_SelectRuleFirst");
        if (!Policies.Remove(row.Id)) return SetPolicyFormHint("Policy_DeleteFailed");
        _selectedPolicyRuleId = null;
        _selectedPolicyRule = null;
        RebuildPoliciesPage();
        var msg = UiStrings.F("Policy_RuleDeleted", row.Target);
        PolicyFormHint = msg;
        Status = msg;
        return msg;
    }

    private string SetPolicyFormHint(string key)
    {
        var msg = UiStrings.Get(key);
        PolicyFormHint = msg;
        Status = msg;
        return msg;
    }

    /// <summary>v0.99.0：快捷设置选中策略规则的优先级（保留模式/预算/备注）。</summary>
    public string SetSelectedPolicyRulePriority(int value)
    {
        var row = SelectedPolicyRule;
        if (row == null) return SetPolicyFormHint("Policy_SelectRuleFirst");
        var existing = Policies.FindById(row.Id);
        if (existing == null) return SetPolicyFormHint("Policy_SelectRuleFirst");
        int priority = LeaseManager.ClampPriority(value);
        var saved = Policies.Upsert(new PolicyRule
        {
            Id = existing.Id,
            TargetKind = existing.TargetKind,
            Target = existing.Target,
            Mode = existing.Mode,
            BudgetMb = existing.BudgetMb,
            Priority = priority,
            PressureAction = existing.PressureAction,
            Source = existing.Source,
            Note = existing.Note,
            UpdatedUtc = DateTime.UtcNow
        });
        if (saved == null) return SetPolicyFormHint("Policy_Error_Save");
        RebuildPoliciesPage();
        var msg = UiStrings.F("Policy_PrioritySet", priority);
        PolicyFormHint = msg;
        Status = msg;
        return msg;
    }

    /// <summary>v0.99.0：快捷设置选中应用行的优先级（新建/更新 app 规则，中性 inherit 模式）。</summary>
    public string SetSelectedPolicyAppPriority(int value)
    {
        var row = SelectedPolicyApp;
        if (row == null) return SetPolicyFormHint("Policy_SelectAppFirst");
        int priority = LeaseManager.ClampPriority(value);
        var rules = Policies.Rules();
        var existing = rules.FirstOrDefault(r => r.TargetKind == PolicyTargetKinds.App
                                                 && string.Equals(r.Target, row.Name, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
        {
            var nameNorm = row.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? row.Name[..^4] : row.Name;
            existing = rules.FirstOrDefault(r => r.TargetKind == PolicyTargetKinds.Name
                                                 && string.Equals(r.Target, nameNorm, StringComparison.OrdinalIgnoreCase));
        }
        PolicyRule? saved;
        if (existing != null)
        {
            saved = Policies.Upsert(new PolicyRule
            {
                Id = existing.Id,
                TargetKind = existing.TargetKind,
                Target = existing.Target,
                Mode = existing.Mode,
                BudgetMb = existing.BudgetMb,
                Priority = priority,
                PressureAction = existing.PressureAction,
                Source = existing.Source,
                Note = existing.Note,
                UpdatedUtc = DateTime.UtcNow
            });
        }
        else
        {
            saved = Policies.Upsert(new PolicyRule
            {
                TargetKind = PolicyTargetKinds.App,
                Target = row.Name,
                Mode = PolicyModes.Inherit,
                Priority = priority,
                Source = PolicySources.Priority,
                Note = "ui-priority",
                UpdatedUtc = DateTime.UtcNow
            });
        }
        if (saved == null) return SetPolicyFormHint("Policy_Error_Save");
        RebuildPoliciesPage();
        var msg = UiStrings.F("Policy_PrioritySet", priority);
        PolicyFormHint = msg;
        Status = msg;
        return msg;
    }

    /// <summary>「为此应用新建规则」：取选中应用行，返回预填 (kind, target, mode)；无选中返回 null。</summary>
    public (string Kind, string Target, string Mode)? PrefillPolicyTarget()
    {
        var row = SelectedPolicyApp;
        if (row == null) return null;
        if (!string.IsNullOrWhiteSpace(row.ExecutablePath))
            return (PolicyTargetKinds.Path, row.ExecutablePath, PolicyModes.Whitelist);
        if (!string.IsNullOrWhiteSpace(row.Name))
            return (PolicyTargetKinds.Name, row.Name, PolicyModes.Whitelist);
        return null;
    }
}
