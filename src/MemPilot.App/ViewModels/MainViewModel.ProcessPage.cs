using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>进程页（v0.3.3 拆自 MainViewModel god-class）：集合、树/用途筛选、线程与未识别复核队列。</summary>
public partial class MainViewModel
{
    public ObservableCollection<ProcessInfo> Processes
    {
        get => _processes;
        private set { _processes = value; OnPropertyChanged(); }
    }
    public ObservableCollection<ThreadInfo> Threads { get; } = new();
    private ObservableCollection<ProcessGroup> _groups = new();
    public ObservableCollection<ProcessGroup> Groups
    {
        get => _groups;
        private set { _groups = value; OnPropertyChanged(); }
    }

    private bool _treeMode;
    /// <summary>Process page tree mode: children grouped under parents, collapsible.</summary>
    public bool TreeMode
    {
        get => _treeMode;
        set { _treeMode = value; OnPropertyChanged(); ApplyFilter(); }
    }
    private readonly HashSet<int> _collapsedPids = new();

    /// <summary>分类筛选芯片（v0.6.0）：null=全部；game/system/ai/unknown。</summary>
    private string? _categoryChip;
    public string? CategoryChip
    {
        get => _categoryChip;
        set
        {
            if (_categoryChip == value) return;
            _categoryChip = value;
            OnPropertyChanged();
            ApplyFilter();
        }
    }

    /// <summary>用途名单（v0.4.0，来自 %APPDATA%\MemPilot\workload-rules.json；改文件后重启生效）。</summary>
    private readonly WorkloadRules _workloadRules;
    private readonly Func<ProcessInfo, WorkloadKind?> _workloadLookup;

    /// <summary>垃圾证据规则（v0.28.0，来自 %APPDATA%\MemPilot\junk-rules.json；空/损坏回落内置）。</summary>
    private readonly JunkRuleSet _junkRules;

    /// <summary>
    /// 为每个进程计算垃圾证据（v0.28.0）。纯计算，不做任何处置。
    ///
    /// 为什么在分类之后调用：需要 Category / 签名 / 路径 / 启动项都已就绪。
    /// 为什么不做处置：证据分只是"该不该动"的输入，最终门控仍是 JunkSafetyFilter。
    /// </summary>
    private void ApplyJunkEvidence(List<ProcessInfo> procs, HashSet<int> audioPids)
    {
        var behaviors = Behaviors.Entries;
        int fg = Engine.LastForegroundPid;
        var nowUtc = DateTime.UtcNow;
        // v0.31.0：启动项组合判据需要"今天是否用过"
        var dayStartUtc = nowUtc.ToLocalTime().Date.ToUniversalTime();
        foreach (var p in procs)
        {
            var r = JunkEvidenceEngine.Evaluate(p, procs, behaviors, _junkRules.Rules, fg, audioPids, nowUtc, dayStartUtc);
            p.JunkEvidenceScore = r.Score;
            p.JunkGrade = r.Grade;
            p.JunkTier = r.BestTier;
            p.JunkBasis = r.Basis;
            // v0.53.0：判红样本限流落语料（同名同日一次）。此前 AutoRedUnconfirmed
            // 只在每天 19 点后的建议通道写入，每轮评估的判红根本不进语料。
            if (r.Grade == AxisVerdict.Fail) SampleCorpusOnce(p, r, nowUtc);
            // v0.58.0：阈值附近（30–60）也分层采样，否则只看到过线的样本，
            // 永远拟合不出"降低阈值会多出多少误报"。
            else if (r.Score >= 30 && r.Score < JunkEvidenceEngine.RedThreshold)
                SampleCorpusOnce(p, r, nowUtc);
            // v0.39.0 删除了 JunkSignals / JunkUnknownAxes 的物化：它们写进去从未被读取
            // （XAML 只绑 JunkBasis），却每轮对全部进程各分配两个 List。
            // 信号明细仍完整保留在 r（证据结果）里，需要时从决策日志/语料取。
        }
    }

    private readonly HashSet<string> _corpusSampledToday = new();
    private DateTime _corpusSampleDate = DateTime.MinValue;

    /// <summary>同名进程每天只落一条判红样本，避免每轮评估把语料刷爆（v0.53.0）。</summary>
    private void SampleCorpusOnce(ProcessInfo p, JunkEvidenceResult r, DateTime nowUtc)
    {
        var day = nowUtc.ToLocalTime().Date;
        if (day != _corpusSampleDate) { _corpusSampleDate = day; _corpusSampledToday.Clear(); }
        if (!_corpusSampledToday.Add(p.Name)) return;
        try { Engine.EvidenceCorpus?.Record(p, r, CorpusLabel.AutoRedUnconfirmed, "每轮评估采样（同名每日一次）"); }
        catch { /* 语料是辅助数据 */ }
    }

    private string _workloadFilter = "";
    /// <summary>
    /// 用途筛选（"" = 全部）。取值是**稳定 id**（work/entertainment/ai/system/other/unknown，
    /// 见 `PersistedIds.Workload`），不是显示文本——v0.10.0 改，否则加语言会静默重置用户筛选。
    /// </summary>
    public string WorkloadFilter
    {
        get => _workloadFilter;
        set
        {
            var v = value ?? "";
            if (_workloadFilter == v) return;
            _workloadFilter = v;
            OnPropertyChanged();
            ConfigStore.Config.WorkloadFilter = v;
            ConfigStore.Save();
            ApplyFilter();
        }
    }

    public void ToggleCollapse(int pid)
    {
        if (!_collapsedPids.Remove(pid)) _collapsedPids.Add(pid);
        ApplyFilter();
    }

    private ObservableCollection<ProcessInfo> _filteredProcesses = new();
    public ObservableCollection<ProcessInfo> FilteredProcesses
    {
        get => _filteredProcesses;
        private set
        {
            _filteredProcesses = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoFilteredProcesses));
        }
    }

    /// <summary>进程表空状态（v0.89.0）：显式布尔，替代 CollEmpty 绑集合。</summary>
    public bool HasNoFilteredProcesses => FilteredProcesses.Count == 0;

    /// <summary>
    /// 未识别复核队列（P3.3；v0.89.0 改为按 exe 路径聚合）：高占用×高频的 Unknown 进程，
    /// 供人工核实/投票。自有项目不进队列（独立归属状态）。
    /// </summary>
    public System.Collections.ObjectModel.ObservableCollection<ReviewQueueRow> ReviewQueue { get; } = new();
    private string _reviewQueueHeader = UiStrings.Get("Process_ReviewQueue");
    public string ReviewQueueHeader { get => _reviewQueueHeader; private set { _reviewQueueHeader = value; OnPropertyChanged(); } }

    private void RebuildReviewQueue()
    {
        ReviewQueue.Clear();
        foreach (var r in ReviewQueueBuilder.Build(_lastProcs))
            ReviewQueue.Add(r);
        var processCount = ReviewQueue.Sum(r => r.ProcessCount);
        ReviewQueueHeader = ReviewQueue.Count == 0
            ? UiStrings.Get("Process_ReviewQueueEmpty")
            : UiStrings.F("Process_ReviewQueueCount", ReviewQueue.Count, processCount);
    }

    /// <summary>Thread rows are built on demand (thread tab) — one syscall per thread makes
    /// this far too expensive to run inside the refresh loop.</summary>
    private void ApplyFilter()
    {
        IEnumerable<ProcessInfo> src = Processes;
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            // v0.39.0：用 OrdinalIgnoreCase 替代"先 ToLowerInvariant 再 Contains"。
            // 旧写法每次搜索对全部进程做 3 次 ToLowerInvariant（440×3=1320 个临时字符串），
            // 而 StringComparison 版本不需要任何中间字符串分配。
            var q = SearchText;
            src = src.Where(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                              || p.ExecutablePath.Contains(q, StringComparison.OrdinalIgnoreCase)
                              || p.MainWindowTitle.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        // 用途筛选先于树构建：树里只留命中的节点，避免"筛了工作却还看到游戏父节点"
        // v0.10.0：筛选值改为稳定 id，显示文本只在 UI 层出现。
        if (!string.IsNullOrEmpty(_workloadFilter))
            src = src.Where(p => WorkloadText.IdOf(p.Workload) == _workloadFilter);
        // v0.6.0 分类芯片：系统·保护 / 游戏 / AI / 未识别（互斥，null=全部）；v0.89.0 加「自有项目」
        switch (_categoryChip)
        {
            case "system":
                src = src.Where(p => p.IsProtected ||
                    p.Category is ProcessCategory.SystemCritical or ProcessCategory.SystemService
                        or ProcessCategory.Driver or ProcessCategory.SecuritySoftware);
                break;
            case "game":
                src = src.Where(p => p.Category is ProcessCategory.Game or ProcessCategory.GameLauncher);
                break;
            case "ai":
                src = src.Where(p => p.Category == ProcessCategory.AiImageVideo);
                break;
            case "unknown":
                src = src.Where(p => p.Category == ProcessCategory.Unknown);
                break;
            case "own":
                src = src.Where(p => p.IsOwnProject);
                break;
        }
        if (TreeMode) src = ProcessTreeBuilder.Build(src, _collapsedPids);
        // swap the whole collection instead of Clear+Add: one Reset notification beats
        // 500 Add notifications every refresh (the periodic-jank fix)
        FilteredProcesses = new ObservableCollection<ProcessInfo>(src);
        // v0.22.0：空状态要能区分"还在枚举"与"筛选后没有匹配"
        OnPropertyChanged(nameof(HasProcessFilter));
        OnPropertyChanged(nameof(ProcessEmptyText));
    }

    /// <summary>当前是否叠加了任一进程筛选（v0.22.0）。</summary>
    public bool HasProcessFilter =>
        !string.IsNullOrWhiteSpace(SearchText)
        || !string.IsNullOrEmpty(_workloadFilter)
        || _categoryChip != null;

    /// <summary>空状态文案：有筛选 → "没有匹配结果"；无筛选 → 按当前刷新间隔格式化"正在枚举"。</summary>
    public string ProcessEmptyText => HasProcessFilter
        ? UiStrings.Get("Process_NoMatch")
        : UiStrings.F("Empty_Processes", ConfigStore.Config.RefreshIntervalSeconds);

    /// <summary>可清理页空状态：按当前观察轮数格式化（v0.22.0，原本文案硬编码 6 轮）。</summary>
    public string CleanupEmptyText => UiStrings.F("Empty_Cleanup", ConfigStore.Config.RequiredIdleObservations);

    /// <summary>一键清除搜索 / 用途 / 类别三个筛选（v0.22.0，空状态里的按钮与快捷键共用）。</summary>
    public void ClearProcessFilters()
    {
        if (!string.IsNullOrWhiteSpace(SearchText)) SearchText = "";
        if (!string.IsNullOrEmpty(_workloadFilter)) WorkloadFilter = "";
        if (_categoryChip != null) CategoryChip = null;
        ApplyFilter();
    }
}
