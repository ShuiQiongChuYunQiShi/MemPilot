using System.Collections.ObjectModel;
using System.Windows.Media;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>主页「谁在占内存」的一行（v0.76.0：项目 / 应用族，可展开 + 一键结束）。</summary>
public sealed class OccupancyRowViewModel : INotifyPropertyChanged
{
    public string Key { get; init; } = "";
    public string Kind { get; init; } = OccupancyLedger.KindApp;

    private string _displayName = "";
    public string DisplayName { get => _displayName; internal set { if (_displayName == value) return; _displayName = value; OnPropertyChanged(); } }
    private string _kindText = "";
    public string KindText { get => _kindText; internal set { if (_kindText == value) return; _kindText = value; OnPropertyChanged(); } }
    private string _countText = "";
    public string CountText { get => _countText; internal set { if (_countText == value) return; _countText = value; OnPropertyChanged(); } }
    private string _memoryText = "";
    public string MemoryText { get => _memoryText; internal set { if (_memoryText == value) return; _memoryText = value; OnPropertyChanged(); } }
    private string _commitText = "";
    public string CommitText { get => _commitText; internal set { if (_commitText == value) return; _commitText = value; OnPropertyChanged(); } }
    private string _gpuText = "";
    public string GpuText { get => _gpuText; internal set { if (_gpuText == value) return; _gpuText = value; OnPropertyChanged(); } }
    private string _cpuText = "";
    public string CpuText { get => _cpuText; internal set { if (_cpuText == value) return; _cpuText = value; OnPropertyChanged(); } }
    private double _memoryBarPercent;
    /// <summary>工作集占整机物理内存的百分比（进度条用；0 表示不显示条）。</summary>
    public double MemoryBarPercent { get => _memoryBarPercent; internal set { if (Math.Abs(_memoryBarPercent - value) < 0.01) return; _memoryBarPercent = value; OnPropertyChanged(); } }
    private string _processesHeader = "";
    public string ProcessesHeader { get => _processesHeader; internal set { if (_processesHeader == value) return; _processesHeader = value; OnPropertyChanged(); } }
    private IReadOnlyList<OccupancyProcessRow> _processes = Array.Empty<OccupancyProcessRow>();
    public IReadOnlyList<OccupancyProcessRow> Processes { get => _processes; internal set { if (ReferenceEquals(_processes, value)) return; _processes = value; OnPropertyChanged(); } }
    private bool _hasProcesses;
    public bool HasProcesses { get => _hasProcesses; internal set { if (_hasProcesses == value) return; _hasProcesses = value; OnPropertyChanged(); } }
    private bool _canKill;
    /// <summary>该行有进程时可显示「一键结束」（是否真正可结束由点击后的 Gate/Guard 决定）。</summary>
    public bool CanKill { get => _canKill; internal set { if (_canKill == value) return; _canKill = value; OnPropertyChanged(); } }
    public string ExpandGlyph => Expanded ? "▾" : "▸";

    /// <summary>就地更新（v0.76.0 修复）：行对象身份稳定，避免每秒重建导致按钮按下/抬起跨对象而不触发 Click。</summary>
    public void Update(OccupancyRowViewModel src)
    {
        DisplayName = src.DisplayName;
        KindText = src.KindText;
        CountText = src.CountText;
        MemoryText = src.MemoryText;
        CommitText = src.CommitText;
        GpuText = src.GpuText;
        CpuText = src.CpuText;
        MemoryBarPercent = src.MemoryBarPercent;
        ProcessesHeader = src.ProcessesHeader;
        Processes = src.Processes;
        HasProcesses = src.HasProcesses;
        CanKill = src.CanKill;
    }

    private bool _expanded;
    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            OnPropertyChanged(nameof(Expanded));
            OnPropertyChanged(nameof(ExpandGlyph));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>展开区里的进程子行（v0.76.0）。</summary>
public sealed class OccupancyProcessRow
{
    public string NamePid { get; init; } = "";
    public string MemoryText { get; init; } = "";
    public string GpuText { get; init; } = "—";
    public string CpuText { get; init; } = "—";
    public string BasisText { get; init; } = "";
}

/// <summary>占用账本结束的执行结果（v0.76.0）。</summary>
public sealed record OccupancyKillOutcome(
    string RowKey, string DisplayName, int Total, int Killed, int Failed, int Skipped, IReadOnlyList<string> Lines);

/// <summary>
/// 主页「谁在占内存」的统一占用账本（v0.76.0）：把码头项目 + 主流软件应用族聚合成可展开的行；
/// 一键结束复用 v0.75 的 L4 双确认流程与 <see cref="CleanupEngine.Execute"/>（内置 DisposalGuard + 身份复核 + 审计）。
/// </summary>
public partial class MainViewModel
{
    private OccupancyLedgerSnapshot? _occupancySnapshot;
    private ObservableCollection<OccupancyRowViewModel> _occupancyRows = new();
    private string _occupancySummaryText = "";
    private bool _hasOccupancyRows;
    private string _occupancyEmptyText = "";

    /// <summary>主页「谁在占内存」行集合（整体替换；后台构建时在 UI 线程提交）。</summary>
    public ObservableCollection<OccupancyRowViewModel> OccupancyRows
    {
        get => _occupancyRows;
        private set
        {
            if (ReferenceEquals(_occupancyRows, value)) return;
            _occupancyRows = value;
            OnPropertyChanged();
        }
    }

    public string OccupancySummaryText
    {
        get => _occupancySummaryText;
        private set
        {
            if (_occupancySummaryText == value) return;
            _occupancySummaryText = value;
            OnPropertyChanged();
        }
    }

    public bool HasOccupancyRows
    {
        get => _hasOccupancyRows;
        private set
        {
            if (_hasOccupancyRows == value) return;
            _hasOccupancyRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoOccupancyRows));
        }
    }

    public string OccupancyEmptyText
    {
        get => _occupancyEmptyText;
        private set
        {
            if (_occupancyEmptyText == value) return;
            _occupancyEmptyText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>没有占用行时显示空状态（v0.76.0；简单布尔，避免 CollEmpty 对 ObservableCollection 替换的坑）。</summary>
    public bool HasNoOccupancyRows => !_hasOccupancyRows;

    // ---- v0.89.0（T03）：项目页「第三方应用」分区（复用同一占用账本快照的 app 行） ----

    private ObservableCollection<OccupancyRowViewModel> _thirdPartyAppRows = new();
    /// <summary>
    /// 第三方应用族行（只含 <see cref="OccupancyLedger.KindApp"/>，与主页同轮快照构建）。
    /// 行对象按 Key 复用就地更新（避免点击跨对象）；整体替换集合时属性通知。
    /// </summary>
    public ObservableCollection<OccupancyRowViewModel> ThirdPartyAppRows
    {
        get => _thirdPartyAppRows;
        private set
        {
            if (ReferenceEquals(_thirdPartyAppRows, value)) return;
            _thirdPartyAppRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoThirdPartyAppRows));
            OnPropertyChanged(nameof(HasThirdPartyAppRows));
        }
    }

    public bool HasNoThirdPartyAppRows => ThirdPartyAppRows.Count == 0;
    public bool HasThirdPartyAppRows => ThirdPartyAppRows.Count > 0;

    private string _thirdPartyAppsSummaryText = "";
    public string ThirdPartyAppsSummaryText
    {
        get => _thirdPartyAppsSummaryText;
        private set { if (_thirdPartyAppsSummaryText == value) return; _thirdPartyAppsSummaryText = value; OnPropertyChanged(); }
    }

    private OccupancyRowViewModel? _selectedThirdPartyApp;
    private string? _selectedThirdPartyAppKey;
    /// <summary>项目页第三方应用分区当前选中的应用族行（集合整体替换时按 Key 保持选中）。</summary>
    public OccupancyRowViewModel? SelectedThirdPartyApp
    {
        get => _selectedThirdPartyApp;
        set
        {
            if (ReferenceEquals(_selectedThirdPartyApp, value)) return;
            if (value == null)
            {
                // 行集合整体替换时 ListBox 会把 SelectedItem 推成 null；按 Key 在现有行里找回。
                if (_selectedThirdPartyAppKey is { } key)
                {
                    var keep = ThirdPartyAppRows.FirstOrDefault(r =>
                        string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
                    if (keep != null)
                    {
                        _selectedThirdPartyApp = keep;
                        OnPropertyChanged();
                        OnPropertyChanged(nameof(HasSelectedThirdPartyApp));
                        return;
                    }
                }
                _selectedThirdPartyApp = null;
                _selectedThirdPartyAppKey = null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelectedThirdPartyApp));
                return;
            }
            _selectedThirdPartyApp = value;
            _selectedThirdPartyAppKey = value.Key;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedThirdPartyApp));
        }
    }

    public bool HasSelectedThirdPartyApp => _selectedThirdPartyApp != null;

    private static bool SameOccupancyOrder(ObservableCollection<OccupancyRowViewModel> current,
        List<OccupancyRowViewModel> next)
    {
        if (current.Count != next.Count) return false;
        for (int i = 0; i < next.Count; i++)
            if (!ReferenceEquals(current[i], next[i])) return false;
        return true;
    }

    private static OccupancyRowViewModel BuildOccupancyRowVm(OccupancyRow r, IReadOnlyList<OccupancyProcessRow> processes,
        string header, long totalPhysical, bool canKill) => new()
    {
        Key = r.Key,
        Kind = r.Kind,
        DisplayName = r.DisplayName,
        KindText = UiStrings.Get(r.Kind == OccupancyLedger.KindProject ? "Home_OccupancyKindProject" : "Home_OccupancyKindApp"),
        CountText = UiStrings.F("Home_OccupancyCount", r.ProcessCount),
        MemoryText = FormatBytes(r.TotalWorkingSetBytes),
        CommitText = FormatBytes(r.TotalCommitBytes),
        GpuText = r.GpuBytes is { } gpu ? FormatBytes(gpu) : "—",
        CpuText = r.CpuPercent is { } cpu ? $"{cpu:F1}%" : "—",
        MemoryBarPercent = totalPhysical > 0 ? Math.Clamp(r.TotalWorkingSetBytes * 100.0 / totalPhysical, 0, 100) : 0,
        ProcessesHeader = header,
        Processes = processes,
        HasProcesses = processes.Count > 0,
        CanKill = canKill,
    };

    /// <summary>
    /// 重建主页占用账本（v0.76.0）。在 UI 线程调用（RebuildActiveTab 的 Home 分支）；
    /// 数据来自最新进程快照 + 外部项目清单（mtime 缓存）+ 显存快照。
    /// </summary>
    private void RebuildOccupancyLedger()
    {
        try
        {
            var specs = _externalProjectStore.Result.Projects;
            var listening = specs.Count > 0 ? ExternalProjectLedger.SnapshotListeningTcpPortsByPid() : null;
            var snapshot = OccupancyLedger.Build(_lastProcs, specs, _lastGpuMem, listening, DateTime.UtcNow, cpuMeasured: true);
            _occupancySnapshot = snapshot;

            var totalPhysical = SysMem.TotalPhysicalBytes;
            var existing = new Dictionary<string, OccupancyRowViewModel>(StringComparer.OrdinalIgnoreCase);
            foreach (var oldRow in OccupancyRows) existing[oldRow.Key] = oldRow;
            var existingApps = new Dictionary<string, OccupancyRowViewModel>(StringComparer.OrdinalIgnoreCase);
            foreach (var oldRow in ThirdPartyAppRows) existingApps[oldRow.Key] = oldRow;

            var rows = new List<OccupancyRowViewModel>(snapshot.Rows.Count);
            var appRows = new List<OccupancyRowViewModel>();
            // v0.86.0（R-15）：按钮是否可用按真正可结束的预览算，
            // 不再只按「这一行有进程」显示（全被安全网关拦住时点了也只会提示）。
            var killGuard = BuildGuardContext(manualOverride: true);
            foreach (var r in snapshot.Rows)
            {
                var processes = r.Processes.Take(60).Select(p => new OccupancyProcessRow
                {
                    NamePid = $"{p.Name} ({p.Pid})",
                    MemoryText = FormatBytes(p.WorkingSetBytes),
                    GpuText = p.GpuBytes is { } g ? FormatBytes(g) : "—",
                    CpuText = p.CpuPercent is { } c ? $"{c:F1}%" : "—",
                    BasisText = UiStrings.Get(OccupancyLedger.BasisLabelKey(p.Basis))
                }).ToList();

                var more = r.Processes.Count > 60 ? UiStrings.F("Home_OccupancyMore", r.Processes.Count - 60) : "";
                var header = string.IsNullOrEmpty(more)
                    ? UiStrings.F("Home_OccupancyProcesses", r.Processes.Count)
                    : UiStrings.F("Home_OccupancyProcesses", r.Processes.Count) + " · " + more;

                var canKill = processes.Count > 0
                    && KillPlan.Build(OccupancyLedger.ToKillCandidates(r), _lastProcs, killGuard).Killable.Count > 0;

                var data = BuildOccupancyRowVm(r, processes, header, totalPhysical, canKill);
                // v0.76.0 修复：复用已存在的行对象并就地更新——每秒刷新若整体替换集合，
                // WPF 按钮在鼠标按下/抬起之间跨了对象，Click 不会触发（用户和你都会以为按钮失效）。
                if (existing.TryGetValue(r.Key, out var current))
                {
                    current.Update(data);
                    rows.Add(current);
                }
                else
                {
                    rows.Add(data);
                }

                // v0.89.0（T03）：项目页「第三方应用」分区——同一快照的 app 行，独立行对象（展开态互不干扰）。
                if (string.Equals(r.Kind, OccupancyLedger.KindApp, StringComparison.OrdinalIgnoreCase))
                {
                    var appData = BuildOccupancyRowVm(r, processes, header, totalPhysical, canKill);
                    if (existingApps.TryGetValue(r.Key, out var curApp))
                    {
                        curApp.Update(appData);
                        appRows.Add(curApp);
                    }
                    else
                    {
                        appRows.Add(appData);
                    }
                }
            }

            if (!SameOccupancyOrder(OccupancyRows, rows))
                OccupancyRows = new ObservableCollection<OccupancyRowViewModel>(rows);
            if (!SameOccupancyOrder(ThirdPartyAppRows, appRows))
                ThirdPartyAppRows = new ObservableCollection<OccupancyRowViewModel>(appRows);

            var sumBytes = snapshot.Rows.Sum(r => r.TotalWorkingSetBytes);
            var top = rows.FirstOrDefault();
            var summary = rows.Count == 0
                ? ""
                : UiStrings.F("Home_OccupancySummary", rows.Count, FormatBytes(sumBytes), top?.DisplayName ?? "", top?.MemoryText ?? "");
            OccupancySummaryText = summary;
            HasOccupancyRows = rows.Count > 0;
            OccupancyEmptyText = rows.Count == 0 ? UiStrings.Get("Home_OccupancyEmpty") : "";

            // 项目页第三方应用摘要（与主页同轮快照，数字不漂移）
            var appSnapshotRows = snapshot.Rows
                .Where(r => string.Equals(r.Kind, OccupancyLedger.KindApp, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var appSum = appSnapshotRows.Sum(r => r.TotalWorkingSetBytes);
            var topApp = appRows.FirstOrDefault();
            ThirdPartyAppsSummaryText = appRows.Count == 0
                ? ""
                : UiStrings.F("Projects_AppsSummary", appRows.Count, FormatBytes(appSum),
                    topApp?.DisplayName ?? "", topApp?.MemoryText ?? "");
            if (_selectedThirdPartyAppKey is { } sk)
            {
                var match = appRows.FirstOrDefault(r =>
                    string.Equals(r.Key, sk, StringComparison.OrdinalIgnoreCase));
                if (!ReferenceEquals(_selectedThirdPartyApp, match))
                {
                    _selectedThirdPartyApp = match;
                    OnPropertyChanged(nameof(SelectedThirdPartyApp));
                    OnPropertyChanged(nameof(HasSelectedThirdPartyApp));
                }
                if (match == null) _selectedThirdPartyAppKey = null;
            }

            var topSnapshotRow = snapshot.Rows.OrderByDescending(r => r.TotalWorkingSetBytes).FirstOrDefault();
            RebuildAttribution(topRowName: topSnapshotRow?.DisplayName, topRowBytes: topSnapshotRow?.TotalWorkingSetBytes);
        }
        catch (Exception ex)
        {
            Diag.Record("occupancy:build", ex);
        }
    }

    /// <summary>切换某行的展开状态（v0.76.0）。</summary>
    public void ToggleOccupancyExpanded(OccupancyRowViewModel row)
    {
        if (row == null) return;
        row.Expanded = !row.Expanded;
    }

    private OccupancyRow? FindOccupancyRow(string rowKey)
        => _occupancySnapshot?.Rows.FirstOrDefault(r =>
            string.Equals(r.Key, rowKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 构建某行的强制结束预览（v0.76.0；纯计算，不执行动作）。未知行返回空预览。
    /// </summary>
    public ProjectKillPreview BuildOccupancyKillPreview(string rowKey)
    {
        var row = FindOccupancyRow(rowKey);
        if (row == null) return new ProjectKillPreview(Array.Empty<ProjectKillItem>(), Array.Empty<ProjectKillSkip>());
        var guard = BuildGuardContext(manualOverride: true);
        return KillPlan.Build(OccupancyLedger.ToKillCandidates(row), _lastProcs, guard);
    }

    /// <summary>项目页与占用账本共用一把互斥（v0.84.0）：两处都会走 L4，不能并发执行。</summary>
    private int _killInProgress;

    /// <summary>
    /// 执行已确认的占用账本结束计划（v0.84.0，R-08）。确认框展示的 preview 冻结了目标集合；
    /// 本方法只执行该集合，并在执行时对每个目标用当前 live 快照再核对身份（±2s）。
    /// 确认之后新增的进程不会被静默纳入。逐项调用 <see cref="CleanupEngine.Execute"/>
    /// （内含 DisposalGuard + OpenVerified 身份复核 + 审计/可重启记录）。
    /// 调用方（UI）必须已经完成双确认；本方法不做确认。
    /// </summary>
    public async Task<OccupancyKillOutcome> ExecuteOccupancyKillAsync(string rowKey, ProjectKillPreview confirmed)
    {
        var row = FindOccupancyRow(rowKey);
        var name = row?.DisplayName ?? rowKey;
        if (row == null || confirmed == null)
            return new OccupancyKillOutcome(rowKey, name, 0, 0, 0, 0, Array.Empty<string>());
        if (Interlocked.Exchange(ref _killInProgress, 1) == 1)
            return new OccupancyKillOutcome(rowKey, name, 0, 0, 0, 0, new[] { UiStrings.Get("Projects_ForceKillBusy") });

        try
        {
            var guard = BuildGuardContext(manualOverride: true);
            // v0.88.0（R23-03/R23-12）：共享执行核；执行时刻重新枚举 live 快照。
            var exec = await RunConfirmedKillAsync(confirmed, guard).ConfigureAwait(true);

            int skipped = confirmed.Skipped.Count + exec.Skipped;
            Decisions.Log(new DecisionEntry
            {
                Kind = "OccupancyKill",
                Target = $"{name} ({row.Key})",
                Decision = "强制结束",
                Code = "occupancy.kill",
                Args = new[] { name, exec.Requested.ToString(), exec.Killed.ToString(), skipped.ToString(), exec.Failed.ToString() },
                Reason = $"占用对象 {name} 强制结束进程：请求 {exec.Requested}，成功 {exec.Killed}，跳过 {skipped}，失败 {exec.Failed}"
            });
            ReloadAudit();
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                DisposalRecords.Clear();
                foreach (var r in Cleanup.Disposals.All()) DisposalRecords.Add(r);
            });
            return new OccupancyKillOutcome(row.Key, name, exec.Requested, exec.Killed, exec.Failed, skipped, exec.Lines);
        }
        finally
        {
            Interlocked.Exchange(ref _killInProgress, 0);
        }
    }
}
