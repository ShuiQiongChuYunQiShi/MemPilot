using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>「项目」页签的一行（v0.71.0，只读展示；所有文本已本地化）。</summary>
public sealed class ExternalProjectRow
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "";
    /// <summary>ok / high / over / idle / unknown（XAML DataTrigger 用，不本地化）。</summary>
    public string RatingLevel { get; init; } = "unknown";
    public string RatingText { get; init; } = "";
    public string MemoryText { get; init; } = "";
    /// <summary>预算占比（0–100，超预算截断到 100 供进度条显示；无预算为 0）。</summary>
    public double MemoryBarPercent { get; init; }
    public bool HasBudget { get; init; }
    public string GpuText { get; init; } = "";
    public string CpuText { get; init; } = "";
    public string ProcessText { get; init; } = "";
    public string BasisText { get; init; } = "";
    /// <summary>有效优先级（v0.99.0：项目规则/清单 priority，默认 50）。</summary>
    public string PriorityText { get; init; } = "P50";
    /// <summary>该项目当前有活跃租约（v0.72.0；按规范 project id 匹配）。</summary>
    public bool HasLease { get; init; }
    public string LeaseText { get; init; } = "";
    /// <summary>24h 内存趋势 sparkline（v0.73.0；≥2 个历史采样点才绘制）。</summary>
    public bool HasTrend { get; init; }
    public string TrendPeakText { get; init; } = "";
    public PointCollection TrendPoints { get; init; } = new();
}

/// <summary>项目详情里的一个归属进程行（v0.73.0；仅内存展示，不落盘）。</summary>
public sealed class ExternalProjectProcessRow
{
    public string NamePid { get; init; } = "";
    public string MemoryText { get; init; } = "";
    public string GpuText { get; init; } = "";
    public string CpuText { get; init; } = "";
    public string BasisText { get; init; } = "";
}

/// <summary>项目强制结束的执行结果（v0.75.0）。</summary>
public sealed record ProjectKillOutcome(
    string ProjectId, string ProjectName, int Total, int Killed, int Failed, int Skipped, IReadOnlyList<string> Lines);

/// <summary>
/// 「项目」页签的 ViewModel（v0.71.0；v0.73.0 加 24h 占用历史/趋势、项目详情与超预算提示；
/// v0.75.0 加显式确认的项目强制结束 L4）。
///
/// 观测默认只读：不申请租约、不自动处置；唯一的处置是用户点击 + 双确认后的「强制结束项目进程」，
/// 仍经 DisposalGuard 安全网关与 CleanupEngine 的身份复核/审计。外部清单按 mtime 缓存，只有在文件变化或路径
/// 配置变更时才重新解析（避免每 tick 读文件）；进程聚合复用 tick 的 <c>_lastProcs</c> 与
/// <c>_lastGpuMem</c>（CPU 已经是双采样结果）。
///
/// 历史采样：每 5 分钟一条写 history/projects-*.jsonl（<see cref="ProjectHistoryRecorder"/>）；
/// 只记运行中项目的 id/评级/聚合数值，不记进程名/路径/命令行。内存里保留 24h 样本供趋势图。
/// 超预算提示由 <see cref="ProjectAlertPolicy"/> 判定（持续 60 秒 + 30 分钟冷却），经决策日志
/// 与托盘气泡发出，不占主页横幅。
/// </summary>
public partial class MainViewModel
{
    private string _projectsSourceStatus = "";
    public string ProjectsSourceStatus
    {
        get => _projectsSourceStatus;
        private set => SetUi(() => _projectsSourceStatus = value);
    }

    private string _projectsSummaryText = "";
    public string ProjectsSummaryText
    {
        get => _projectsSummaryText;
        private set => SetUi(() => _projectsSummaryText = value);
    }

    private string _projectsEmptyText = "";
    public string ProjectsEmptyText
    {
        get => _projectsEmptyText;
        private set => SetUi(() => _projectsEmptyText = value);
    }

    private ObservableCollection<ExternalProjectRow> _externalProjectRows = new();
    /// <summary>整体替换（不逐项 Add/Clear）：WPF 绑定直接重建 ItemsControl。</summary>
    public ObservableCollection<ExternalProjectRow> ExternalProjectRows
    {
        get => _externalProjectRows;
        private set => SetUi(() =>
        {
            if (ReferenceEquals(_externalProjectRows, value)) return;
            _externalProjectRows = value;
            OnPropertyChanged(nameof(HasNoExternalProjects));
        });
    }

    /// <summary>项目有效优先级（v0.99.0）：项目规则 Priority 优先于外部清单 priority，默认 50。</summary>
    private int ProjectPriorityOf(string projectId)
    {
        try
        {
            var rule = PolicyMatcher.MatchProject(Policies.Rules(), projectId);
            if (rule?.Priority is { } rp) return LeaseManager.ClampPriority(rp);
            var spec = _externalProjectStore.FindById(projectId);
            if (spec?.Priority is { } sp) return LeaseManager.ClampPriority(sp);
        }
        catch (Exception ex) { try { Diag.Record("projects:priority", ex); } catch { } }
        return LeasePriorityPolicy.Default;
    }

    /// <summary>v0.99.0：项目页快捷调级（保留既有项目规则的模式/预算/备注；新建用中性 inherit 模式）。</summary>
    public bool SetProjectPriority(string projectId, int value)
    {
        var id = (projectId ?? "").Trim();
        if (id.Length == 0) return false;
        int priority = LeaseManager.ClampPriority(value);
        try
        {
            var existing = Policies.Rules().FirstOrDefault(r =>
                r.TargetKind == PolicyTargetKinds.Project
                && string.Equals(r.Target, id, StringComparison.OrdinalIgnoreCase));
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
                saved = Policies.AddOrUpdate(PolicyTargetKinds.Project, id, PolicyModes.Inherit,
                    null, "ui-priority", null, priority, PolicyPressureActions.Inherit, PolicySources.Priority);
            }
            if (saved == null) return false;
            var msg = UiStrings.F("Projects_PrioritySet", id, priority);
            SetActionStatus(msg);
            RefreshExternalProjects();
            return true;
        }
        catch (Exception ex)
        {
            try { Diag.Record("projects:set-priority", ex); } catch { }
            return false;
        }
    }

    /// <summary>本地项目列表空状态（v0.89.0）：显式布尔，替代 CollEmpty 绑集合。</summary>
    public bool HasNoExternalProjects => ExternalProjectRows.Count == 0;

    // 外部清单缓存（v0.72.0 起统一由 Core 的 ExternalProjectStore 按 mtime 缓存；租约 API 共用同一身份源）
    private readonly ExternalProjectStore _externalProjectStore = new();
    private string _externalRowsFingerprint = "";

    // ---- v0.73.0：项目占用历史（24h 内存样本 + 趋势缓存） ----

    private sealed record ProjectTrendPoint(DateTime T, long? WsBytes, string Rating);

    private sealed class ProjectTrendData
    {
        public bool HasTrend;
        public PointCollection SparkPoints = new();
        public string PeakText = "";
        public PointCollection DetailPoints = new();
        public PointCollection DetailBudgetLine = new();
        public bool HasBudgetLine;
        public string Summary = "";
        public string ChangesText = "";
    }

    private ProjectHistoryRecorder? _projectHistory;
    private ProjectHistoryRecorder ProjectHistory =>
        _projectHistory ??= new ProjectHistoryRecorder(ConfigStore.DataDirectory, ConfigStore.Config.UsageRetentionDays);

    private readonly List<ProjectHistorySample> _projectHistorySamples = new();
    private bool _projectHistoryLoaded;
    private Dictionary<string, ProjectTrendData> _projectTrends = new(StringComparer.OrdinalIgnoreCase);
    private readonly ProjectAlertPolicy _projectAlertPolicy = new();
    private IReadOnlyList<ExternalProjectObservation> _lastExternalObservations = Array.Empty<ExternalProjectObservation>();
    private IReadOnlyList<LeaseInfo> _lastExternalLeases = Array.Empty<LeaseInfo>();

    // ---- v0.74.0：跨项目 24h 总览（项目页顶部） ----
    private ProjectOverviewSnapshot? _projectOverview;
    private PointCollection _overviewSparkPoints = EmptyPoints;   // 后台构建并冻结，供 UI 绑定
    private PointCollection _projectOverviewPoints = EmptyPoints;
    private string _projectsOverviewText = "";
    private bool _hasProjectsOverview;

    public bool HasProjectsOverview
    {
        get => _hasProjectsOverview;
        private set
        {
            if (_hasProjectsOverview == value) return;
            _hasProjectsOverview = value;
            OnPropertyChanged();
        }
    }

    public string ProjectsOverviewText
    {
        get => _projectsOverviewText;
        private set
        {
            if (_projectsOverviewText == value) return;
            _projectsOverviewText = value;
            OnPropertyChanged();
        }
    }

    public PointCollection ProjectsOverviewPoints
    {
        get => _projectOverviewPoints;
        private set
        {
            if (ReferenceEquals(_projectOverviewPoints, value)) return;
            _projectOverviewPoints = value;
            OnPropertyChanged();
        }
    }

    // ---- v0.73.0：选中项目与详情面板 ----

    private string? _selectedProjectId;
    private ExternalProjectRow? _selectedExternalProject;

    public ExternalProjectRow? SelectedExternalProject
    {
        get => _selectedExternalProject;
        set
        {
            if (ReferenceEquals(_selectedExternalProject, value)) return;
            if (value == null)
            {
                // 行集合整体替换时 ListBox 会把 SelectedItem 推成 null；目标项目仍在列表里就保持选中。
                if (_selectedProjectId is { } sid)
                {
                    var keep = ExternalProjectRows.FirstOrDefault(r =>
                        string.Equals(r.Id, sid, StringComparison.OrdinalIgnoreCase));
                    if (keep != null)
                    {
                        _selectedExternalProject = keep;
                        OnPropertyChanged();
                        return;
                    }
                }
                _selectedExternalProject = null;
                _selectedProjectId = null;
                OnPropertyChanged();
                RebuildSelectedProjectDetail();
                return;
            }
            _selectedExternalProject = value;
            _selectedProjectId = value.Id;
            OnPropertyChanged();
            RebuildSelectedProjectDetail();
        }
    }

    private bool _hasSelectedProject;
    public bool HasSelectedProject
    {
        get => _hasSelectedProject;
        private set
        {
            if (_hasSelectedProject == value) return;
            _hasSelectedProject = value;
            OnPropertyChanged();
        }
    }

    private PointCollection _selectedTrendPoints = new();
    public PointCollection SelectedTrendPoints { get => _selectedTrendPoints; private set { _selectedTrendPoints = value; OnPropertyChanged(); } }
    private PointCollection _selectedBudgetLinePoints = new();
    public PointCollection SelectedBudgetLinePoints { get => _selectedBudgetLinePoints; private set { _selectedBudgetLinePoints = value; OnPropertyChanged(); } }
    private bool _selectedHasBudgetLine;
    public bool SelectedHasBudgetLine { get => _selectedHasBudgetLine; private set { _selectedHasBudgetLine = value; OnPropertyChanged(); } }
    private bool _selectedHasTrend;
    public bool SelectedHasTrend { get => _selectedHasTrend; private set { _selectedHasTrend = value; OnPropertyChanged(); } }
    private string _selectedTrendSummary = "";
    public string SelectedTrendSummary { get => _selectedTrendSummary; private set { _selectedTrendSummary = value; OnPropertyChanged(); } }
    private string _selectedChangesText = "";
    public string SelectedChangesText { get => _selectedChangesText; private set { _selectedChangesText = value; OnPropertyChanged(); } }
    private List<ExternalProjectProcessRow> _selectedProcesses = new();
    public List<ExternalProjectProcessRow> SelectedProcesses { get => _selectedProcesses; private set { _selectedProcesses = value; OnPropertyChanged(); } }
    private string _selectedProcessesEmptyText = "";
    public string SelectedProcessesEmptyText { get => _selectedProcessesEmptyText; private set { _selectedProcessesEmptyText = value; OnPropertyChanged(); } }
    private string _selectedProcessesMoreText = "";
    public string SelectedProcessesMoreText { get => _selectedProcessesMoreText; private set { _selectedProcessesMoreText = value; OnPropertyChanged(); } }

    private bool _hasSelectedProcesses;
    /// <summary>选中项目当前有归属进程（v0.75.0：控制「强制结束项目进程」按钮显隐）。</summary>
    public bool HasSelectedProcesses
    {
        get => _hasSelectedProcesses;
        private set
        {
            if (_hasSelectedProcesses == value) return;
            _hasSelectedProcesses = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 重建外部项目观测（v0.71.0）。每 tick 调用一次（纯内存聚合 + 一次便宜的端口表读取；
    /// 清单文件只在 mtime 变化/路径变更时重读）。
    /// </summary>
    public void RefreshExternalProjects()
    {
        try
        {
            RefreshExternalProjectsCore();
        }
        catch (Exception ex) { Diag.Record("projects:observe", ex); }
    }

    private void RefreshExternalProjectsCore()
    {
        var dataDir = ConfigStore.DataDirectory;
        var configured = ConfigStore.Config.ExternalProjectsPath;
        var path = ExternalProjectSource.ResolveDefaultPath(configured, dataDir);
        var source = _externalProjectStore.Refresh(path);
        var now = DateTime.UtcNow;
        EnsureProjectHistoryLoaded(now);

        var rows = new ObservableCollection<ExternalProjectRow>();
        string status, summary, empty;
        IReadOnlyList<ExternalProjectObservation> obsSnapshot = Array.Empty<ExternalProjectObservation>();
        IReadOnlyList<LeaseInfo> leasesSnapshot = Array.Empty<LeaseInfo>();
        IReadOnlyDictionary<int, HashSet<int>>? listening = null;
        IReadOnlyList<PolicyRule> rulesNow = Array.Empty<PolicyRule>();

        // 注意：RefreshAsync 用 ConfigureAwait(false)，本方法跑在后台线程。
        // WPF 对象（PointCollection、绑定属性、选中行）一律用 ApplyOnUi 提交回 UI 线程；
        // 趋势点集也在后台创建后冻结（frozen Freezable 可跨线程绑定）。
        if (!source.Ok)
        {
            status = UiStrings.F("Projects_SourceError", source.Error ?? "unknown", path);
            summary = "";
            empty = UiStrings.Get("Projects_NoSource");
            // v0.99.0：数据源不可用 → 影子清除、服务租约失活释放（不保留可能过期的观测）。
            try { ShadowLeases.Observe(Array.Empty<ShadowObservation>(), now); }
            catch (Exception ex) { Diag.Record("shadow:observe", ex); }
            try { _serviceLeases.Clear(now); }
            catch (Exception ex) { Diag.Record("service-lease:sync", ex); }
        }
        else
        {
            listening = ExternalProjectLedger.SnapshotListeningTcpPortsByPid();
            // v0.91.0：项目策略的本地预算覆盖（policies.json）在评级前生效（告警/历史/趋势同口径）。
            var budgetOverrides = ProjectBudgetOverrides();
            var obs = ExternalProjectLedger.Observe(_lastProcs, source.Projects,
                _lastGpuMem, listening, cpuMeasured: true, memoryBudgetOverrides: budgetOverrides);
            obsSnapshot = obs;
            // v0.99.0：影子租约（外部项目/策略应用）与 serviceAttach 服务租约自动附着。
            rulesNow = Policies.Rules();
            try
            {
                var shadowObs = ShadowLeaseManager.BuildObservations(obs, source.Projects, rulesNow, _lastProcs, _lastGpuMem);
                ShadowLeases.Observe(shadowObs, now);
            }
            catch (Exception ex) { Diag.Record("shadow:observe", ex); }
            try
            {
                _serviceLeases.Sync(source.Projects, obs, listening, _lastProcs, rulesNow,
                    () => ProcessService.GetSystemMemory().AvailablePhysicalBytes / 1073741824.0, now);
            }
            catch (Exception ex) { Diag.Record("service-lease:sync", ex); }

            // v0.73.0：5 分钟一条历史采样（可在设置关闭）；失败不阻断观测。
            if (ConfigStore.Config.ProjectHistoryEnabled)
            {
                try
                {
                    var sample = ProjectHistory.RecordIfDue(obs, now);
                    if (sample != null)
                    {
                        _projectHistorySamples.Add(sample);
                        var cutoff = now.AddHours(-24);
                        _projectHistorySamples.RemoveAll(s => s.T.ToUniversalTime() < cutoff);
                        RebuildProjectTrends(now);
                    }
                }
                catch (Exception ex) { Diag.Record("projects:history-record", ex); }
            }

            // v0.73.0：持续超预算提示（决策日志 + 托盘气泡；受专用开关与总开关约束）。
            // v0.74.0：每次超预算只提醒一次（恢复后重新武装）；静默时段不发放、延后到静默后首次观测。
            var cfg = ConfigStore.Config;
            var quiet = cfg.ProjectAlertsQuietHoursEnabled
                && ProjectQuietHours.IsQuiet(now.ToLocalTime(), cfg.ProjectAlertsQuietStart, cfg.ProjectAlertsQuietEnd);
            var alertEvents = _projectAlertPolicy.Observe(obs, now, quiet, cfg.ProjectAlertsEnabled);
            if (alertEvents.Count > 0)
                RaiseProjectBudgetAlerts(alertEvents, now);

            var leases = LeaseManager.List(now);   // v0.72.0：项目页显示活跃租约态
            leasesSnapshot = leases;
            foreach (var o in obs)
            {
                _projectTrends.TryGetValue(o.Id, out var trend);
                rows.Add(BuildExternalProjectRow(o, leases, trend));
            }

            status = string.IsNullOrWhiteSpace(source.GeneratedAt)
                ? UiStrings.F("Projects_SourceOk", obs.Count)
                : UiStrings.F("Projects_SourceOkAt", obs.Count, source.GeneratedAt!);
            if (_externalProjectStore.IsStale(now))
                status += " · " + UiStrings.Get("Projects_SourceStale");
            int running = obs.Count(x => x.Running);
            int high = obs.Count(x => x.Rating.Level == ProjectRatingLevel.High);
            int over = obs.Count(x => x.Rating.Level == ProjectRatingLevel.Over);
            summary = UiStrings.F("Projects_Summary", obs.Count, running, high, over);
            empty = UiStrings.Get("Projects_Empty");
        }

        // v0.100.0：三域资源治理快照 + 预检建议（只读；预检不落盘，需用户点应用/CLI --apply）。
        ResourceGovernanceSnapshot? resourceSnap = null;
        ResourcePrecheckReport? precheckRep = null;
        var precheckRows = new List<ResourcePrecheckRow>();
        try
        {
            var specsNow = source.Ok ? source.Projects : Array.Empty<ExternalProjectSpec>();
            resourceSnap = ResourceGovernance.Build(_lastProcs, specsNow, rulesNow, ProjectBudgetOverrides(),
                _lastGpuMem, listening, SysMem, LeaseManager.List(now), ShadowLeases.List(), now);
            precheckRep = ResourcePrecheck.Build(_lastProcs, specsNow, obsSnapshot, rulesNow, now);
            precheckRows = precheckRep.Suggestions.Select(BuildResourcePrecheckRow).ToList();
        }
        catch (Exception ex) { Diag.Record("resources:governance", ex); }

        var fingerprint = string.Join("\n", rows.Select(r =>
            $"{r.Id}|{r.RatingLevel}|{r.MemoryText}|{r.GpuText}|{r.CpuText}|{r.ProcessText}|{r.BasisText}|{r.LeaseText}|{r.PriorityText}|{r.HasTrend}|{r.TrendPeakText}"));

        ApplyOnUi(() =>
        {
            if (status != _projectsSourceStatus) { _projectsSourceStatus = status; OnPropertyChanged(nameof(ProjectsSourceStatus)); }
            if (summary != _projectsSummaryText) { _projectsSummaryText = summary; OnPropertyChanged(nameof(ProjectsSummaryText)); }
            if (empty != _projectsEmptyText) { _projectsEmptyText = empty; OnPropertyChanged(nameof(ProjectsEmptyText)); }

            // v0.74.0：跨项目 24h 总览（文本/曲线）。v0.88.0（R23-13）：1 个样本点也显示
            // （旧实现 ≥2 才显示，冷启动第一点整卡消失）；0 点仍是「数据积累中」空态。
            var overviewText = BuildProjectsOverviewText(_projectOverview);
            if (overviewText != _projectsOverviewText) { _projectsOverviewText = overviewText; OnPropertyChanged(nameof(ProjectsOverviewText)); }
            var hasOverview = _projectOverview is { Samples: > 0 };
            if (hasOverview != _hasProjectsOverview) { _hasProjectsOverview = hasOverview; OnPropertyChanged(nameof(HasProjectsOverview)); }
            if (!ReferenceEquals(_projectOverviewPoints, _overviewSparkPoints))
            {
                _projectOverviewPoints = _overviewSparkPoints;
                OnPropertyChanged(nameof(ProjectsOverviewPoints));
            }

            if (fingerprint != _externalRowsFingerprint)
            {
                _externalRowsFingerprint = fingerprint;
                _externalProjectRows = rows;
                OnPropertyChanged(nameof(ExternalProjectRows));
                // v0.89.0：上面是字段直接赋值（不走属性 setter），空状态布尔属性必须在这里显式通知，
                // 否则首次有数据后「清单里没有项目」遮罩会一直盖在列表上。
                OnPropertyChanged(nameof(HasNoExternalProjects));
                if (_selectedProjectId is { } sid)
                {
                    var match = rows.FirstOrDefault(r =>
                        string.Equals(r.Id, sid, StringComparison.OrdinalIgnoreCase));
                    _selectedExternalProject = match;
                    OnPropertyChanged(nameof(SelectedExternalProject));
                    if (match == null) _selectedProjectId = null;
                }
            }
            _lastExternalObservations = obsSnapshot;
            _lastExternalLeases = leasesSnapshot;
            UpdateResourceInsightsView(resourceSnap, precheckRep, precheckRows);
            RebuildSelectedProjectDetail();
        });
    }

    /// <summary>后台刷新线程 → UI 线程同步提交（UI 线程直接执行）。</summary>
    private static void ApplyOnUi(Action apply)
    {
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp == null || disp.CheckAccess()) { apply(); return; }
        disp.Invoke(apply);
    }

    // ---------------- 历史与趋势（v0.73.0） ----------------

    private void EnsureProjectHistoryLoaded(DateTime nowUtc)
    {
        if (_projectHistoryLoaded) return;
        _projectHistoryLoaded = true;
        try
        {
            _projectHistorySamples.AddRange(ProjectHistory.ReadWindow(TimeSpan.FromHours(24), nowUtc));
            RebuildProjectTrends(nowUtc);
        }
        catch (Exception ex) { Diag.Record("projects:history-load", ex); }
    }

    private void RebuildProjectTrends(DateTime nowUtc)
    {
        var since = nowUtc.AddHours(-24);
        var recent = _projectHistorySamples
            .Where(s => s.T.ToUniversalTime() >= since)
            .OrderBy(s => s.T.ToUniversalTime())
            .ToList();
        var byProject = new Dictionary<string, List<ProjectTrendPoint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in recent)
        {
            var t = s.T.ToUniversalTime();
            foreach (var it in s.Items)
            {
                if (string.IsNullOrWhiteSpace(it.P)) continue;
                if (!byProject.TryGetValue(it.P, out var list))
                    byProject[it.P] = list = new List<ProjectTrendPoint>();
                list.Add(new ProjectTrendPoint(t, it.W, it.R ?? ""));
            }
        }

        var specs = _externalProjectStore.Result.Projects;
        var budgetOverrides = ProjectBudgetOverrides();
        var map = new Dictionary<string, ProjectTrendData>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in byProject)
        {
            double? budgetMb = ExternalProjectSource.FindById(specs, kv.Key)?.MemoryBudgetMb;
            if (budgetOverrides.TryGetValue(kv.Key, out var ov) && ov > 0) budgetMb = ov;   // v0.91.0：本地预算覆盖
            map[kv.Key] = BuildTrendData(kv.Value, budgetMb);
        }
        _projectTrends = map;

        // v0.74.0：跨项目总览（后台构建 + 冻结，UI 线程只做绑定提交）
        var overview = ProjectOverview.Build(recent);
        _projectOverview = overview;
        _overviewSparkPoints = BuildOverviewSparkPoints(overview.Points);
    }

    private static string BuildProjectsOverviewText(ProjectOverviewSnapshot? overview)
    {
        if (overview is not { Samples: > 0 }) return "";
        return UiStrings.F("Projects_OverviewText",
            ByteFormat.Human(overview.LatestBytes ?? 0),
            ByteFormat.Human(overview.PeakBytes ?? 0),
            overview.Samples,
            overview.OverEntries);
    }

    internal static PointCollection BuildOverviewSparkPointsForTests(IReadOnlyList<ProjectOverviewPoint> points)
        => BuildOverviewSparkPoints(points);

    private static PointCollection BuildOverviewSparkPoints(IReadOnlyList<ProjectOverviewPoint> points)
    {
        // v0.88.0（R23-13）：1 个点画成水平线（0 点才为空）。
        if (points.Count == 0) return EmptyPoints;
        if (points.Count == 1)
        {
            var single = new PointCollection { new Point(0, 20), new Point(320, 20) };
            FreezeIfPossible(single);
            return single;
        }
        const double W = 320, H = 40, pad = 3;
        var tMin = points[0].T;
        var tMax = points[^1].T;
        double span = Math.Max(1.0, (tMax - tMin).TotalSeconds);
        long peak = 0;
        foreach (var p in points)
            if (p.TotalWorkingSetBytes > peak) peak = p.TotalWorkingSetBytes;
        double axisMax = Math.Max(1.0, peak);
        var pc = new PointCollection();
        foreach (var p in points)
        {
            double frac = Math.Clamp((p.T - tMin).TotalSeconds / span, 0.0, 1.0);
            double v = Math.Clamp(p.TotalWorkingSetBytes / axisMax, 0.0, 1.0);
            pc.Add(new Point(frac * W, H - pad - v * (H - pad * 2)));
        }
        FreezeIfPossible(pc);
        return pc;
    }

    /// <summary>把某项目的样本序列转成 sparkline / 详情图点集、峰值文本、摘要与评级变化。</summary>
    private static ProjectTrendData BuildTrendData(List<ProjectTrendPoint> pts, double? budgetMb)
    {
        const double SparkW = 120, SparkH = 24;
        const double ChartW = 360, ChartH = 110;
        const double ChartPad = 6;

        var data = new ProjectTrendData();
        var withVal = pts.Where(p => p.WsBytes is >= 0).ToList();
        bool budgeted = budgetMb is > 0;
        double budgetBytes = budgeted ? budgetMb!.Value * 1048576.0 : 1;

        double ValueOf(ProjectTrendPoint p)
            => budgeted ? p.WsBytes!.Value / budgetBytes : p.WsBytes!.Value / 1048576.0;

        double peak = withVal.Count > 0 ? withVal.Max(ValueOf) : 0;
        double avg = withVal.Count > 0 ? withVal.Average(ValueOf) : 0;
        double axisMax = Math.Max(1.0, peak);

        if (budgeted)
        {
            data.PeakText = UiStrings.F("Projects_TrendPeakRatio", (int)Math.Round(peak * 100));
            data.Summary = withVal.Count == 0
                ? UiStrings.Get("Projects_DetailNoHistory")
                : UiStrings.F("Projects_DetailPeakAvgRatio",
                    (int)Math.Round(peak * 100), (int)Math.Round(avg * 100), withVal.Count);
        }
        else
        {
            data.PeakText = UiStrings.F("Projects_TrendPeakBytes", FormatBytes((long)Math.Round(peak * 1048576.0)));
            data.Summary = withVal.Count == 0
                ? UiStrings.Get("Projects_DetailNoHistory")
                : UiStrings.F("Projects_DetailPeakAvgBytes",
                    FormatBytes((long)Math.Round(peak * 1048576.0)),
                    FormatBytes((long)Math.Round(avg * 1048576.0)), withVal.Count);
        }

        if (withVal.Count >= 2)
        {
            data.HasTrend = true;
            var tMin = pts[0].T;
            var tMax = pts[^1].T;
            double span = Math.Max(1.0, (tMax - tMin).TotalSeconds);
            foreach (var p in withVal)
            {
                double frac = Math.Clamp((p.T - tMin).TotalSeconds / span, 0.0, 1.0);
                double v = Math.Clamp(ValueOf(p) / axisMax, 0.0, 1.0);
                data.SparkPoints.Add(new Point(frac * SparkW, SparkH - 2 - v * (SparkH - 4)));
                data.DetailPoints.Add(new Point(frac * ChartW, ChartH - ChartPad - v * (ChartH - ChartPad * 2)));
            }
            if (budgeted)
            {
                double y = ChartH - ChartPad - (1.0 / axisMax) * (ChartH - ChartPad * 2);
                data.DetailBudgetLine.Add(new Point(0, y));
                data.DetailBudgetLine.Add(new Point(ChartW, y));
                data.HasBudgetLine = true;
            }
        }

        // 评级变化（最多显示最近 5 条）
        var changes = new List<string>();
        string? prev = null;
        foreach (var p in pts)
        {
            if (string.IsNullOrEmpty(p.Rating)) continue;
            if (prev != null && !string.Equals(prev, p.Rating, StringComparison.OrdinalIgnoreCase))
                changes.Add($"{p.T.ToLocalTime():HH:mm}  {RatingTextOf(prev)} → {RatingTextOf(p.Rating)}");
            prev = p.Rating;
        }
        data.ChangesText = changes.Count == 0
            ? UiStrings.Get("Projects_DetailNoChanges")
            : string.Join("\n", changes.TakeLast(5));

        // 冻结：点集在后台线程创建、在 UI 线程绑定（frozen Freezable 可跨线程访问）。
        FreezeIfPossible(data.SparkPoints);
        FreezeIfPossible(data.DetailPoints);
        FreezeIfPossible(data.DetailBudgetLine);
        return data;
    }

    private static readonly PointCollection EmptyPoints = CreateFrozenEmptyPoints();

    private static PointCollection CreateFrozenEmptyPoints()
    {
        var pc = new PointCollection();
        pc.Freeze();
        return pc;
    }

    private static void FreezeIfPossible(PointCollection pc)
    {
        if (pc.CanFreeze) pc.Freeze();
    }

    private static string RatingTextOf(string level) => UiStrings.Get("Projects_Rating" +
        (level.ToLowerInvariant() switch
        {
            "ok" => "Ok",
            "high" => "High",
            "over" => "Over",
            "idle" => "Idle",
            _ => "Unknown"
        }));

    // ---------------- 超预算提示（v0.73.0） ----------------

    private void RaiseProjectBudgetAlerts(IReadOnlyList<ProjectAlertEvent> events, DateTime nowUtc)
    {
        var cfg = ConfigStore.Config;
        foreach (var ev in events)
        {
            try
            {
                var usedText = FormatBytes(ev.WorkingSetBytes ?? 0);
                var budgetBytes = (long)Math.Round((ev.BudgetMb ?? 0) * 1048576.0);
                var budgetText = FormatBytes(budgetBytes);
                var pct = ((int)Math.Round((ev.MemoryRatio ?? 0) * 100)) + "%";
                var minutes = Math.Max(1, (int)Math.Round((nowUtc - ev.SinceUtc).TotalMinutes)).ToString();
                var body = UiStrings.F("Projects_AlertBody", usedText, budgetText, pct, minutes);

                Decisions.Log(new DecisionEntry
                {
                    Kind = "ProjectBudget",
                    Target = $"{ev.Name} ({ev.Id})",
                    Decision = "提示",
                    Code = "project.over_budget",
                    Args = new[] { ev.Name, usedText, budgetText, pct, minutes },
                    Reason = body
                });

                var notify = NotificationPolicy.Decide(
                    NotifyKind.ProjectBudget, NotifyUrgency.Normal, UiActive, cfg);
                if (notify.UsesBalloon)
                    AlertRaised?.Invoke(UiStrings.F("Projects_AlertTitle", ev.Name), body, true);
            }
            catch (Exception ex) { Diag.Record("projects:alert", ex); }
        }
    }

    // ---------------- 选中项目详情（v0.73.0） ----------------

    private void RebuildSelectedProjectDetail()
    {
        var row = _selectedExternalProject;
        if (row == null)
        {
            HasSelectedProject = false;
            SelectedTrendPoints = EmptyPoints;
            SelectedBudgetLinePoints = EmptyPoints;
            SelectedHasBudgetLine = false;
            SelectedHasTrend = false;
            SelectedTrendSummary = "";
            SelectedChangesText = "";
            SelectedProcesses = new List<ExternalProjectProcessRow>();
            SelectedProcessesEmptyText = "";
            SelectedProcessesMoreText = "";
            HasSelectedProcesses = false;
            return;
        }

        HasSelectedProject = true;
        if (_projectTrends.TryGetValue(row.Id, out var trend))
        {
            SelectedTrendPoints = trend.DetailPoints;
            SelectedBudgetLinePoints = trend.DetailBudgetLine;
            SelectedHasBudgetLine = trend.HasBudgetLine;
            SelectedHasTrend = trend.HasTrend;
            SelectedTrendSummary = trend.Summary;
            SelectedChangesText = trend.ChangesText;
        }
        else
        {
            SelectedTrendPoints = EmptyPoints;
            SelectedBudgetLinePoints = EmptyPoints;
            SelectedHasBudgetLine = false;
            SelectedHasTrend = false;
            SelectedTrendSummary = UiStrings.Get("Projects_DetailNoHistory");
            SelectedChangesText = UiStrings.Get("Projects_DetailNoChanges");
        }

        var obs = _lastExternalObservations.FirstOrDefault(o =>
            string.Equals(o.Id, row.Id, StringComparison.OrdinalIgnoreCase));
        var procs = obs?.Processes ?? new List<ExternalProjectProcess>();
        SelectedProcesses = procs.Take(50).Select(p => new ExternalProjectProcessRow
        {
            NamePid = $"{p.Name} ({p.Pid})",
            MemoryText = FormatBytes(p.WorkingSetBytes),
            GpuText = p.GpuBytes is { } g ? FormatBytes(g) : "—",
            CpuText = p.CpuPercent is { } c ? $"{c:F1}%" : "—",
            BasisText = UiStrings.Get("Projects_Basis_" + p.Basis)
        }).ToList();
        SelectedProcessesEmptyText = procs.Count == 0 ? UiStrings.Get("Projects_DetailProcessesEmpty") : "";
        SelectedProcessesMoreText = procs.Count > 50
            ? UiStrings.F("Projects_DetailProcessesMore", procs.Count - 50)
            : "";
        HasSelectedProcesses = procs.Count > 0;
    }

    // ---------------- v0.75.0：项目强制结束（显式点击 + 双确认；复用安全网关） ----------------

    /// <summary>构建项目强制结束预览（纯计算，不执行动作）。未知项目返回空预览。</summary>
    public ProjectKillPreview BuildProjectKillPreview(string projectId)
    {
        var obs = FindExternalObservation(projectId);
        if (obs == null) return new ProjectKillPreview(Array.Empty<ProjectKillItem>(), Array.Empty<ProjectKillSkip>());
        var guard = BuildGuardContext(manualOverride: true);
        return ProjectKillPlan.Build(obs.Processes, _lastProcs, guard);
    }

    private ExternalProjectObservation? FindExternalObservation(string projectId)
        => _lastExternalObservations.FirstOrDefault(o =>
            string.Equals(o.Id, projectId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 执行已确认的项目结束计划（v0.84.0，R-08）。确认时的 preview 冻结目标集合；
    /// 执行只处理该集合，并用当前 live 快照再核对身份（±2s）。确认后新增的进程不会被静默纳入。
    /// 逐项调用 <see cref="CleanupEngine.Execute"/>（内含 DisposalGuard + OpenVerified 身份复核 + 审计/可重启记录）；
    /// 写 ProjectKill 决策日志。调用方（UI）必须已经完成双确认；本方法不做确认。
    /// </summary>
    public async Task<ProjectKillOutcome> ExecuteProjectKillAsync(string projectId, ProjectKillPreview confirmed)
    {
        var obs = FindExternalObservation(projectId);
        var name = obs?.Name ?? projectId;
        if (obs == null || confirmed == null)
            return new ProjectKillOutcome(projectId, name, 0, 0, 0, 0, Array.Empty<string>());
        if (Interlocked.Exchange(ref _killInProgress, 1) == 1)
            return new ProjectKillOutcome(projectId, name, 0, 0, 0, 0, new[] { UiStrings.Get("Projects_ForceKillBusy") });

        try
        {
            var guard = BuildGuardContext(manualOverride: true);
            // v0.88.0（R23-03/R23-12）：共享执行核；执行时刻重新枚举 live 快照。
            var exec = await RunConfirmedKillAsync(confirmed, guard).ConfigureAwait(true);

            int skipped = confirmed.Skipped.Count + exec.Skipped;
            Decisions.Log(new DecisionEntry
            {
                Kind = "ProjectKill",
                Target = $"{name} ({obs.Id})",
                Decision = "强制结束",
                Code = "project.kill",
                Args = new[] { name, exec.Requested.ToString(), exec.Killed.ToString(), skipped.ToString(), exec.Failed.ToString() },
                Reason = $"项目 {name} 强制结束归属进程：请求 {exec.Requested}，成功 {exec.Killed}，跳过 {skipped}，失败 {exec.Failed}"
            });
            ReloadAudit();
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                DisposalRecords.Clear();
                foreach (var r in Cleanup.Disposals.All()) DisposalRecords.Add(r);
            });
            return new ProjectKillOutcome(obs.Id, name, exec.Requested, exec.Killed, exec.Failed, skipped, exec.Lines);
        }
        finally
        {
            Interlocked.Exchange(ref _killInProgress, 0);
        }
    }

    // ---------------- 行构建 ----------------

    private ExternalProjectRow BuildExternalProjectRow(ExternalProjectObservation o, IReadOnlyList<LeaseInfo> leases,
        ProjectTrendData? trend)
    {
        var level = o.Rating.Level switch
        {
            ProjectRatingLevel.Ok => "ok",
            ProjectRatingLevel.High => "high",
            ProjectRatingLevel.Over => "over",
            ProjectRatingLevel.Idle => "idle",
            _ => "unknown"
        };
        var ratingText = UiStrings.Get("Projects_Rating" + o.Rating.Level);

        string memText;
        double bar = 0;
        bool hasBudget = o.MemoryBudgetMb is > 0;
        if (!o.Running)
        {
            memText = UiStrings.Get("Projects_NotRunning");
        }
        else if (o.WorkingSetBytes is { } ws)
        {
            if (o.MemoryBudgetMb is { } bmb && bmb > 0)
            {
                var ratio = ws / (bmb * 1048576.0);
                memText = UiStrings.F("Projects_UsedOfBudget", FormatBytes(ws), FormatBytes((long)(bmb * 1048576)),
                    (int)Math.Round(ratio * 100));
                bar = Math.Clamp(ratio * 100, 0, 100);
            }
            else
            {
                memText = FormatBytes(ws);
            }
        }
        else
        {
            memText = "—";
        }

        var gpuText = "—";
        if (o.GpuBytes is { } g)
        {
            if (o.VramBudgetMb is { } vb && vb > 0)
            {
                var ratio = g / (vb * 1048576.0);
                gpuText = UiStrings.F("Projects_UsedOfBudget", FormatBytes(g), FormatBytes((long)(vb * 1048576)),
                    (int)Math.Round(ratio * 100));
            }
            else
            {
                gpuText = FormatBytes(g);
            }
        }

        var cpuText = o.CpuPercent is { } c ? $"{c:F1}%" : "—";
        var basisText = o.BasisCounts.Count == 0
            ? UiStrings.Get("Projects_BasisEmpty")
            : string.Join(" · ", o.BasisCounts.OrderBy(kv => kv.Key)
                .Select(kv => $"{UiStrings.Get("Projects_Basis_" + kv.Key)} {kv.Value}"));

        // v0.72.0：活跃租约（按规范 project id 匹配；多租约取最近到期并显示条数）
        var mine = leases
            .Where(l => !string.IsNullOrEmpty(l.Project) && string.Equals(l.Project, o.Id, StringComparison.OrdinalIgnoreCase))
            .OrderBy(l => l.ExpiresUtc)
            .ToList();
        string leaseText = "";
        if (mine.Count > 0)
        {
            var first = mine[0];
            var achieved = first.AchievedAvailableGb.ToString("F1");
            var target = first.TargetAvailableGb.ToString("F1");
            var expires = first.ExpiresUtc.ToLocalTime().ToString("HH:mm");
            leaseText = mine.Count == 1
                ? UiStrings.F("Projects_LeaseActive", achieved, target, expires)
                : UiStrings.F("Projects_LeaseMulti", mine.Count, achieved, target, expires);
        }

        return new ExternalProjectRow
        {
            Id = o.Id,
            Name = o.Name,
            Kind = o.Kind ?? "",
            RatingLevel = level,
            RatingText = ratingText,
            MemoryText = memText,
            MemoryBarPercent = bar,
            HasBudget = hasBudget && o.Running,
            GpuText = gpuText,
            CpuText = cpuText,
            ProcessText = o.ProcessCount.ToString(),
            BasisText = basisText,
            PriorityText = $"P{ProjectPriorityOf(o.Id)}",
            HasLease = leaseText.Length > 0,
            LeaseText = leaseText,
            HasTrend = trend?.HasTrend == true && trend.SparkPoints.Count >= 2,
            TrendPeakText = trend?.PeakText ?? "",
            TrendPoints = trend?.SparkPoints ?? EmptyPoints
        };
    }
}
