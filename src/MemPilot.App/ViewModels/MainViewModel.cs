using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

public partial class MainViewModel : INotifyPropertyChanged
{
    public ProcessService ProcessService { get; } = new();
    public ServiceService ServiceService { get; } = new();
    public AudioSessionService AudioService { get; } = new();
    public GpuInfoService GpuService { get; } = new();
    /// <summary>显存读取（PDH，逐进程 + 适配器）；GpuMonitor 内另有一份用于独立采样。</summary>
    public GpuMemoryService GpuMemory { get; } = new();
    public GpuMonitor GpuMonitor { get; }
    /// <summary>网络健康采样（v0.44.0）：独立节奏，异常时自动加密并保留现场。</summary>
    public NetworkMonitor NetworkMonitor { get; }
    public ClassificationEngine Classification { get; }
    public UnusedDetector UnusedDetector { get; } = new();
    public OnlineLookupService OnlineLookup { get; } = new();
    public ModeManager ModeManager { get; }
    public CleanupEngine Cleanup { get; }
    public ResidentEngine Engine { get; }
    public DecisionLog Decisions { get; }
    public UsageRecorder Usage { get; }
    /// <summary>自身开销记录（v0.18.0）：调度内存的工具必须能自证开销。</summary>
    public SelfCostRecorder SelfCost { get; }
    public BehaviorLedger Behaviors { get; }
    public ConfigStore ConfigStore { get; }
    public AuditLogger Audit { get; }
    public FeedbackStore Feedback { get; }
    /// <summary>策略存储（v0.91.0）：按应用/项目的策略规则（policies.json）。</summary>
    public PolicyStore Policies { get; }

    private ObservableCollection<ProcessInfo> _processes = new();
    public ObservableCollection<UnusedCandidate> UnusedCandidates { get; } = new();
    public ObservableCollection<AuditEntry> AuditEntries { get; } = new();
    /// <summary>可清理页空状态（v0.89.0）：显式布尔，替代 CollEmpty 绑原地 Clear+Add 集合（空态会遮挡已有数据）。</summary>
    public bool HasNoUnusedCandidates => UnusedCandidates.Count == 0;
    /// <summary>审计列表空状态（v0.89.0）：AuditEntries 原地 Clear+Add，重建后必须显式通知。</summary>
    public bool HasNoAuditEntries => AuditEntries.Count == 0;
    public ObservableCollection<FeedbackEntry> FeedbackEntries { get; } = new();
    public ObservableCollection<SuspendRecord> SuspendedProcesses { get; } = new();
    private ObservableCollection<DecisionEntry> _decisionEntries = new();
    public ObservableCollection<DecisionEntry> DecisionEntries
    {
        get => _decisionEntries;
        private set
        {
            _decisionEntries = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoDecisionEntries));
        }
    }
    /// <summary>决策日志空状态（v0.89.0）：显式布尔，替代 CollEmpty 绑集合。</summary>
    public bool HasNoDecisionEntries => DecisionEntries.Count == 0;
    private ObservableCollection<DecisionEntry> _homeDecisions = new();
    public ObservableCollection<DecisionEntry> HomeDecisions
    {
        get => _homeDecisions;
        private set { _homeDecisions = value; OnPropertyChanged(); }
    }

    private bool _showNoise;
    /// <summary>
    /// 决策日志是否显示「建议/增长观察」噪声（v0.20.0，默认折叠）。
    /// 实测 11 天 5,000 条记录中 JunkAdvice 占 87.7%——用户要滚过几百条建议才能看到真实动作。
    /// 注意挂起/自动恢复属于真实动作，不受此开关影响（判定见 DecisionLogFilter）。
    /// </summary>
    public bool ShowNoise
    {
        get => _showNoise;
        set
        {
            if (_showNoise == value) return;
            _showNoise = value;
            OnPropertyChanged();
            ReloadDecisions();
        }
    }

    private string _decisionEmptyText = UiStrings.Get("Empty_Decisions");
    /// <summary>
    /// 决策日志空状态文案（v0.22.0）：有记录但被折叠/筛选隐藏时，
    /// 不能再说"还没有记录"——那会把"用户自己折叠了"误导成"什么都没发生"。
    /// </summary>
    public string DecisionEmptyText
    {
        get => _decisionEmptyText;
        private set { _decisionEmptyText = value; OnPropertyChanged(); }
    }

    /// <summary>按"总记录数 vs 当前显示数"更新决策页空状态文案。</summary>
    private void UpdateDecisionEmptyText(int recentCount, int shownCount)
        => DecisionEmptyText = recentCount > 0 && shownCount == 0
            ? UiStrings.F("Decisions_HiddenByFilter", recentCount)
            : UiStrings.Get("Empty_Decisions");

    /// <summary>决策日志 Kind 下拉项（v0.22.0）。ToString 返回显示名——自定义 ComboBox 模板
    /// 的 SelectionBox 走 ContentPresenter，不依赖 DisplayMemberPath。</summary>
    public sealed record DecisionKindOption(string Kind, string Display)
    {
        public override string ToString() => Display;
    }

    public ObservableCollection<DecisionKindOption> DecisionKindOptions { get; } = new();

    private string _selectedDecisionKind = DecisionLogFilter.AllKinds;
    /// <summary>决策日志 Kind 筛选（v0.22.0）：空串 = 全部。与 ShowNoise 是两个独立过滤（AND）。</summary>
    public string SelectedDecisionKind
    {
        get => _selectedDecisionKind;
        set
        {
            var v = value ?? DecisionLogFilter.AllKinds;
            if (_selectedDecisionKind == v) return;
            _selectedDecisionKind = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedDecisionKindOption));
            ReloadDecisions();
        }
    }

    /// <summary>
    /// 下拉框的选中项（v0.22.0）。用 SelectedItem 而不是 SelectedValue：
    /// 后者在初始值 `""` 时不会与第一项（Kind=""）匹配，下拉框会显示空白。
    /// </summary>
    public DecisionKindOption? SelectedDecisionKindOption
    {
        get => DecisionKindOptions.FirstOrDefault(o => o.Kind == _selectedDecisionKind)
               ?? DecisionKindOptions.FirstOrDefault();
        set
        {
            var v = value?.Kind ?? DecisionLogFilter.AllKinds;
            if (_selectedDecisionKind == v) return;
            _selectedDecisionKind = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedDecisionKindOption));
            ReloadDecisions();
        }
    }

    /// <summary>重建 Kind 下拉：包含当前日志里出现过的全部 Kind（按条数降序），首项"全部类型"。</summary>
    private void RebuildDecisionKindOptions()
    {
        var current = _selectedDecisionKind;
        DecisionKindOptions.Clear();
        DecisionKindOptions.Add(new DecisionKindOption(DecisionLogFilter.AllKinds,
            UiStrings.Get("Decisions_KindFilterAll")));
        foreach (var kv in Decisions.CountByKind()
                     .Where(kv => !string.IsNullOrEmpty(kv.Key))
                     .OrderByDescending(kv => kv.Value)
                     .ThenBy(kv => kv.Key, StringComparer.Ordinal))
            DecisionKindOptions.Add(new DecisionKindOption(kv.Key, UiTerms.OfKind(kv.Key)));

        // 旧选择已不在列表里（日志轮转/清空）→ 回到"全部"
        if (!DecisionKindOptions.Any(o => o.Kind == current))
        {
            _selectedDecisionKind = DecisionLogFilter.AllKinds;
            OnPropertyChanged(nameof(SelectedDecisionKind));
        }
        OnPropertyChanged(nameof(SelectedDecisionKindOption));
    }
    public ObservableCollection<DisposalRecord> DisposalRecords { get; } = new();

    private SystemMemoryInfo _sysMem = new();
    public SystemMemoryInfo SysMem
    {
        get => _sysMem;
        private set
        {
            _sysMem = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TotalMemoryText));
            OnPropertyChanged(nameof(AvailableMemoryText));
            OnPropertyChanged(nameof(CommitText));
            OnPropertyChanged(nameof(CommitFreeText));
            OnPropertyChanged(nameof(UsedPercent));
            OnPropertyChanged(nameof(UsedPercentText));
            OnPropertyChanged(nameof(UsedDetailText));
        }
    }

    // v0.31.0：删掉了 VM 侧的 AiSessionActive。它从未被任何 XAML 绑定，
    // 主页实际显示的是 AiSessionText。引擎侧的同名属性（ResidentEngine.AiSessionActive）
    // 是另一回事，那个仍被 CommitReliefPolicy 消费。
    private string _aiSessionText = UiStrings.Get("Home_NoAiSession");
    public string AiSessionText { get => _aiSessionText; private set { _aiSessionText = value; OnPropertyChanged(); } }

    /// <summary>租约管理器 + 本地 API（v0.7.0）。</summary>
    public LeaseManager LeaseManager { get; }
    public LeaseApiService LeaseApi { get; }
    /// <summary>租约终态证据账本（v0.93.0；%APPDATA%\MemPilot\lease-ledger.jsonl）。</summary>
    public LeaseLedgerStore LeaseLedger { get; }
    /// <summary>租约生命周期事件存储（v0.94.0；%APPDATA%\MemPilot\lease-events.jsonl）。</summary>
    public LeaseEventStore LeaseEventLog { get; }
    /// <summary>影子租约（v0.99.0）：外部项目/策略应用自动登记观测。</summary>
    public ShadowLeaseManager ShadowLeases { get; }
    private ServiceLeaseCoordinator _serviceLeases = null!;
    private string _leaseToken = "";
    public string LeaseToken => _leaseToken;

    private List<GpuAdapterInfo> _gpu = new();
    private GpuMemorySnapshot? _lastGpuMem;
    public string GpuSummaryText => _gpu.Count == 0 ? UiStrings.Get("Home_NoGpu") : string.Join("  |  ", _gpu.Select(g => g.Summary));

    /// <summary>自身开销一行（主页卡片，v0.18.0）。数据来自 SelfCostRecorder 的分钟聚合，
    /// 读的是内存预热值，不落每次刷新读盘。</summary>
    public string SelfCostText
    {
        get
        {
            var s = SelfCost.Latest();
            if (s == null) return UiStrings.F("SelfCost_Collecting", ResidentEngine.LightProbeIntervalSeconds);
            var text = UiStrings.F("SelfCost_Summary", s.Rss, s.Cpu, s.P95, s.N);
            if (s.Fails > 0) text += UiStrings.F("SelfCost_StageFailures", s.Fails);
            return text;
        }
    }

    /// <summary>显存用量一行（主页 GPU 卡第二行）：已用/总量（百分比）· 来源。不可用就说不可用。</summary>
    public string GpuMemorySummaryText
    {
        get
        {
            var snap = _lastGpuMem;
            if (snap == null || !snap.Available) return "";
            var used = snap.UsedBytes ?? 0;
            var total = _gpu.Sum(a => a.DedicatedVideoMemoryBytes);
            var src = snap.Source switch
            {
                "pdh-adapter" => UiStrings.Get("Gpu_SourcePdhAdapter"),
                "pdh-process" => UiStrings.Get("Gpu_SourcePdhProcess"),
                _ => "DXGI"   // v0.10.0：DXGI 已不再提供适配器用量，理论上不会走到这里
            };
            return total > 0
                ? UiStrings.F("Gpu_UsageWithTotal", ByteFormat.Human(used), ByteFormat.Human(total), used * 100.0 / total, src)
                : UiStrings.F("Gpu_UsageOnly", ByteFormat.Human(used), src);
        }
    }

    public string TotalMemoryText => FormatBytes(SysMem.TotalPhysicalBytes);
    public string AvailableMemoryText => FormatBytes(SysMem.AvailablePhysicalBytes);
    public string CommitText => $"{FormatBytes(SysMem.TotalCommittedBytes)} / {FormatBytes(SysMem.TotalCommitLimitBytes)}";
    public string CommitFreeText => FormatBytes(SysMem.TotalCommitLimitBytes - SysMem.TotalCommittedBytes);
    public double UsedPercent => SysMem.TotalPhysicalBytes <= 0 ? 0 : SysMem.MemoryLoadPercent;
    public string UsedPercentText => $"{UsedPercent:F0}%";
    public string UsedDetailText => UiStrings.F("Home_UsedOfTotal",
        FormatBytes(SysMem.TotalPhysicalBytes - SysMem.AvailablePhysicalBytes), TotalMemoryText);
    /// <summary>左下角「内存」标签（v0.19.0，随语言切换）。</summary>
    public string MemoryLabel => UiStrings.Get("Home_MemoryLabel");

    private string _candidateRuleText = "";
    public string CandidateRuleText
    {
        get => _candidateRuleText;
        private set { _candidateRuleText = value; OnPropertyChanged(); }
    }

    private AppMode _currentMode = AppMode.Resident;
    private DateTime _lastModeSwitchUtc = DateTime.MinValue;
    private string _lastModeTarget = "";
    private readonly List<DateTime> _modeSwitchTimes = new();

    public AppMode CurrentMode
    {
        get => _currentMode;
        set => SetMode(value, "ui");
    }

    /// <summary>
    /// 模式切换统一入口（v0.5.0）：带来源归因（ui / startup / engine），并抑制 60 秒内同目标重复切换。
    /// 数据依据：51 条审计全标 Manual、其中 15 次挤在 20 分钟内——无法归因就无法判断是 UI 误触还是别处调用。
    /// startup 是「恢复上次模式」，不是一次切换：只更新字段与通知，不写审计、不落盘、不触发挂起恢复。
    /// </summary>
    public void SetMode(AppMode mode, string source)
    {
        if (_currentMode == mode) return;

        if (source == "startup")
        {
            _currentMode = mode;
            _lastModeTarget = mode.ToString();
            OnPropertyChanged(nameof(CurrentMode));
            OnPropertyChanged(nameof(CurrentModeText));
            OnPropertyChanged(nameof(ModeDescription));
            return;
        }

        var now = DateTime.UtcNow;
        var decision = ModeSwitchPolicy.Decide(_lastModeTarget, mode.ToString(), _lastModeSwitchUtc, now, _modeSwitchTimes);
        bool engineDriven = source == "engine";

        // 引擎侧已有自己的滞回（连续 2 轮 + 60s 冷却），这里不再抑制，只记录；
        // UI 侧重复点击同一目标则忽略并留痕（真机密集簇的来源待这条日志确认）。
        if (!engineDriven && !decision.Apply)
        {
            Decisions.Log(new DecisionEntry
            {
                Kind = "ModeSwitchSuppressed",
                Target = mode.ToString(),
                Decision = "忽略",
                Code = "mode_switch.suppressed",
                Args = new[] { source },
                Reason = $"同一目标 60 秒内重复切换（来源 {source}）"
            });
            return;
        }

        var previous = _currentMode;
        _currentMode = mode;
        _lastModeSwitchUtc = now;
        _lastModeTarget = mode.ToString();
        _modeSwitchTimes.Add(now);
        if (_modeSwitchTimes.Count > 20) _modeSwitchTimes.RemoveRange(0, _modeSwitchTimes.Count - 20);

        if (!engineDriven)
        {
            ConfigStore.Config.CurrentMode = mode;
            ConfigStore.Save();
        }

        Audit.Log(new AuditEntry
        {
            Action = "ModeSwitch",
            Target = $"{previous} → {mode}",
            Level = engineDriven ? "Auto" : "Manual",
            Result = source,
            Code = "mode.switch",
            Args = new[] { source }
        });

        if (decision.Storm)
            Decisions.Log(new DecisionEntry
            {
                Kind = "ModeSwitchStorm",
                Target = mode.ToString(),
                Decision = "提示",
                Code = "mode_switch.storm",
                Args = new[] { ModeSwitchPolicy.StormThreshold.ToString(), source },
                Reason = $"10 分钟内切换超过 {ModeSwitchPolicy.StormThreshold} 次（来源 {source}）"
            });

        OnPropertyChanged(nameof(CurrentMode));
        OnPropertyChanged(nameof(CurrentModeText));
        OnPropertyChanged(nameof(ModeDescription));

        // 引擎侧自己已经做过挂起恢复（ApplySceneDecision），这里只处理 UI 切换
        if (!engineDriven && ConfigStore.Config.ResumeSuspendedOnModeChange)
        {
            var records = Cleanup.Suspended.LiveRecords();
            foreach (var rec in records)
                Cleanup.Resume(rec.Pid, rec.Name);
            if (records.Count > 0)
            {
                SuspendedProcesses.Clear();
                Status = UiStrings.F("Tabs_ModeResumed", records.Count);
            }
        }
    }
    public string CurrentModeText => ModeManager.Profile.Name;
    public string AppVersionText => "v" + UpdateService.CurrentVersion;

    public string ModeDescription => CurrentMode switch
    {
        AppMode.Resident => UiStrings.Get("Mode_ResidentDesc"),
        AppMode.Development => UiStrings.Get("Mode_DevelopmentDesc"),
        AppMode.Game => UiStrings.Get("Mode_GameDesc"),
        AppMode.AiGeneration => UiStrings.Get("Mode_AiDesc"),
        AppMode.Balanced => UiStrings.Get("Mode_BalancedDesc"),
        _ => ""
    };

    private string _status = UiStrings.Get("Common_Ready");
    /// <summary>
    /// 动作反馈（v0.11.0 P0-1）：写入即进入 60 秒保留窗口，刷新循环不会覆盖它。
    /// 绝大多数写入点（64 处）都是用户操作的结果，理应可见——只有刷新循环两处
    /// 改用 <see cref="RefreshStatus"/> 写入。
    /// </summary>
    public string Status
    {
        get => _status;
        set => SetUi(() =>
        {
            _status = value;
            _actionStatus = value;
            _actionStatusUtc = DateTime.UtcNow;
            OnPropertyChanged(nameof(StatusDisplay));
            OnPropertyChanged(nameof(HasActionStatus));
        });
    }

    /// <summary>刷新循环专用：写周期性噪音文案，不进入动作保留窗口。</summary>
    public void RefreshStatus(string message) => SetUi(() =>
    {
        _status = message;
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(HasActionStatus));
    });

    // ---- 状态双轨（v0.11.0，UX 摸排 P0-1）----
    // 故障：刷新循环每 ≤10s 把 Status 覆写两次（"正在枚举…"/"已枚举 N 个…"），
    // 所有动作反馈（"已标记用途"/"恢复 N 个挂起"/错误）10 秒内被抹掉——用户根本看不到。
    // 现在动作反馈走 ActionStatus（保留到下一次动作或 60s），刷新噪音留在 Status；
    // 状态栏 UI 把 ActionStatus 显示为加粗前景段，Status 为次要段。
    private string _actionStatus = "";
    private DateTime _actionStatusUtc = DateTime.MinValue;
    /// <summary>动作反馈（用户操作的结果/错误）。比刷新文案优先显示，60 秒后自动让位。</summary>
    public string ActionStatus
    {
        get => _actionStatus;
        private set => SetUi(() => { _actionStatus = value; _actionStatusUtc = DateTime.UtcNow; OnPropertyChanged(nameof(HasActionStatus)); });
    }
    /// <summary>状态栏是否处于"动作反馈"态（决定 UI 用哪种前景色）。</summary>
    public bool HasActionStatus => _actionStatus.Length > 0 && (DateTime.UtcNow - _actionStatusUtc).TotalSeconds < 60;

    /// <summary>写一条动作反馈。之后 RefreshStatus 不再覆盖它（见 StatusDisplay）。</summary>
    public void SetActionStatus(string message) => ActionStatus = message;

    /// <summary>状态栏实际显示的文本：动作反馈优先（60 秒内），否则刷新文案。</summary>
    public string StatusDisplay => HasActionStatus ? ActionStatus : Status;

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set => SetUi(() => { _isBusy = value; OnPropertyChanged(nameof(BusyText)); });
    }
    public string BusyText => IsBusy ? UiStrings.Get("Common_Refreshing") : UiStrings.Get("Common_Idle");

    /// <summary>Raised after the UI collections were rebuilt; the view re-applies selection.</summary>
    public event EventHandler? CollectionsRebuilt;
    // v0.31.0：删掉了 AuditChanged —— 零订阅。审计页是用户切到该页时主动 ReloadAudit()，
    // 从没有过"写入后通知视图刷新"的订阅方。

    private List<ProcessInfo> _lastProcs = new();
    /// <summary>快照时间（UTC）。/api/plan 靠它如实报告 snapshotAgeSeconds——
    /// plan 基于上一次 tick 的进程列表，不是实时枚举，隐瞒年龄会让 agent 高估可行量。</summary>
    private DateTime _lastProcsUtc = DateTime.MinValue;
    /// <summary>完整枚举次数。/api/plan 靠它判断 CPU/IO 采样是否预热：
    /// 首次枚举没有上一次的 CPU 时间基线，会把大量进程算成"忙"（真机 inUse 从 1 涨到 62），
    /// 于是 plan 报"什么都腾不出来"——方向保守但会误导 agent 放弃。</summary>
    private int _enumerationCount;

    /// <summary>v0.107.0：输入法优先级守护"失败"审计的节流时间（成功修复不节流——一次性事件）。</summary>
    private DateTime _lastImePriorityFailAuditUtc = DateTime.MinValue;

    /// <summary>Window visible? When hidden, refreshes skip rebuilding UI collections
    /// (tray lightweight mode — the engine keeps working, the UI stays cheap).</summary>
    public bool UiActive { get; set; } = true;

    /// <summary>
    /// 构造函数是否跳过自动后台扫描（程序清单 / 在线查询缓存）。
    ///
    /// 存在的理由是可测性：构造函数会 <c>Task.Run</c> 起一条扫描注册表的后台链，
    /// 它通过 <see cref="RefreshStatus"/> 往状态栏写文案。测试并行跑时会落在别的
    /// 测试的断言窗口里，把双轨状态断言盖掉（CI 实测：StatusTwoTrack_* 偶发红，
    /// 期望「刷新噪音文案」实际「程序清单：注册表 28 条」）。
    ///
    /// 生产恒为 true —— 默认参数保证既有调用点一字不改。用实例参数而不是静态开关，
    /// 是因为测试并行跑，静态状态会跨测试互相污染。
    /// </summary>
    private readonly bool _backgroundScan;

    public MainViewModel(ConfigStore config, AuditLogger audit, FeedbackStore feedback, bool backgroundScan = true)
    {
        _backgroundScan = backgroundScan;
        ConfigStore = config;
        Audit = audit;
        Feedback = feedback;
        _workloadFilter = config.Config.WorkloadFilter ?? "";
        GpuMonitor = new GpuMonitor(ConfigStore.DataDirectory, ConfigStore.Config.UsageRetentionDays);
        // v0.44.0：网络健康采样。异常回调接到决策日志（Core 不直接依赖日志）。
        NetworkMonitor = new NetworkMonitor(
            new NetworkHealthSampler(),
            new NetworkHealthRecorder(ConfigStore.DataDirectory, ConfigStore.Config.UsageRetentionDays),
            OnNetworkIncident);
        _workloadRules = WorkloadRules.LoadOrCreate(ConfigStore.DataDirectory);
        // v0.28.0：垃圾证据规则（外置 junk-rules.json；空/损坏回落内置并记诊断）
        _junkRules = JunkRuleSet.LoadOrCreate(ConfigStore.DataDirectory);
        // v0.40.0：规则到期自检。8 条内置规则原本全部 2027-02-28 到期，旧实现
        // 到期后整条跳过 → 判红能力静默归零。现在过期会降级为 Stale 继续参与，
        // 但门槛实际提高，所以这里主动记一条诊断，让"该复核规则了"可见。
        try
        {
            var (soon, expired) = JunkRuleSet.AuditExpiry(_junkRules.Rules, DateTime.UtcNow);
            if (expired.Count > 0)
                MemPilot.Helpers.Diag.Record("junk-rules:expired",
                    $"{expired.Count} 条垃圾规则已过期并降级为 Stale（判红门槛已提高）：{string.Join(", ", expired)}");
            else if (soon.Count > 0)
                MemPilot.Helpers.Diag.Record("junk-rules:expiring",
                    $"{soon.Count} 条垃圾规则将在 30 天内到期，请复核：{string.Join(", ", soon)}");
        }
        catch { /* 自检失败不影响识别 */ }
        // v0.70.0：未开启租约 API 时不创建令牌文件（默认关闭时启动也会写 lease-token.txt 的副作用）。
        _leaseToken = ConfigStore.Config.LeaseApiEnabled
            ? LeaseTokenStore.LoadOrCreate(ConfigStore.DataDirectory)
            : LeaseTokenStore.ReadExisting(ConfigStore.DataDirectory);
        // v0.61.0：项目资源账本（只持久化用户偏好，观测值每 tick 在内存重建）。
        ProjectCatalog = new ProjectCatalogService(ConfigStore.DataDirectory);
        // v0.93.0：租约终态证据账本（构造只读不建文件；Append 时才落盘）。
        LeaseLedger = new LeaseLedgerStore(ConfigStore.DataDirectory);
        // v0.94.0：生命周期事件存储（同样构造只读、Append 才落盘）。
        LeaseEventLog = new LeaseEventStore(ConfigStore.DataDirectory);
        LeaseManager = new LeaseManager { Ledger = LeaseLedger, Events = LeaseEventLog };
        ShadowLeases = new ShadowLeaseManager { Events = LeaseEventLog };
        LeaseManager.GpuDevicesProvider = SnapshotGpuDevices;
        LeaseManager.RequesterAlive = IsProcessAlive;
        _serviceLeases = new ServiceLeaseCoordinator(LeaseManager);
        // v0.27.0：自动预留在进程内完成（不再依赖租约 API/令牌/端口），竞态由协调器处理。
        _autoLease = new AutoLeaseCoordinator(LeaseManager, ExecuteLeaseRelief,
            availableGb: () => ProcessService.GetSystemMemory().AvailablePhysicalBytes / 1073741824.0);
        LeaseApi = new LeaseApiService(
            () => ProcessService.GetSystemMemory(),
            ExecuteLeaseRelief,
            LeaseManager,
            () => _leaseToken,
            () => ConfigStore.Config.LeaseApiPort,
            BuildLeasePlan,
            ResolveRequesterStartTime,
            _externalProjectStore.CanonicalizeProject,   // v0.72.0：project 命中外部项目 id → 规范 Id
            ResolveLeaseBudgets,                         // v0.93.0：项目/应用级租约预算
            ResolveLeasePriority,                        // v0.99.0：项目/应用规则优先级（显式传入优先）
            () => ShadowLeases.List(),                   // v0.99.0：影子租约视图
            () => _lastResourceGovernance);              // v0.100.0：三域资源治理快照
        _workloadLookup = p => Feedback.FindWorkload(p.Name, p.ExecutablePath);
        ModeManager = new ModeManager(config.Config);
        ProgramCatalog = ProgramCatalogService.TryLoad(Path.Combine(ConfigStore.DataDirectory, "programs.json"))
                         ?? new ProgramCatalogService();
        // v0.91.0：策略规则存储 + 分类器读取（应用级策略 → PolicyMode/PolicySource）。
        Policies = new PolicyStore(ConfigStore.DataDirectory);
        Classification = new ClassificationEngine(feedback, ProgramCatalog, Policies);
        UnusedDetector.Config = config.Config;
        OnlineLookup.Config = config.Config;
        Decisions = new DecisionLog(ConfigStore.DataDirectory, ConfigStore.Config.ArchiveRetentionMonths);
        Usage = new UsageRecorder(ConfigStore.DataDirectory, ConfigStore.Config.UsageRetentionDays);
        SelfCost = new SelfCostRecorder(ConfigStore.DataDirectory, ConfigStore.Config.UsageRetentionDays);
        Cleanup = new CleanupEngine(ProcessService, audit, ConfigStore.DataDirectory);
        Behaviors = BehaviorLedger.Load(Path.Combine(ConfigStore.DataDirectory, "behavior.json"));
        Engine = new ResidentEngine(config, Cleanup, new NativeMemoryCleanerService(), audit, Decisions, Usage, Behaviors);
        Engine.SelfCost = SelfCost;
        Engine.Alert += (title, message, warning) =>
        {
            RaiseAlert(title, message);            // 主页横幅（引擎线程 → SetUi 内部 marshal）
            AlertRaised?.Invoke(title, message, warning); // 托盘气泡（由 MainWindow 订阅）
        };

        // v0.36.0：时段提醒按 **code** 识别，不再比对标题文本。
        // 旧写法 `title.Contains(UiStrings.Get("Habit_Period"))` 拿界面文案当逻辑键——
        // 切到英文/日语后 Get 返回译文，比对永远失败，功能静默失效。
        Engine.Notice += n =>
        {
            if (n.Code == AlertNotice.CodeHabitHint) SetUi(() => HabitHintText = n.Message);
        };
        Engine.ModeChanged += (s, e) =>
        {
            SetMode(e.Mode, "engine");
            ReloadDecisions();
        };

        // 归还/过期前先同步恢复挂起的进程（HTTP 响应要带恢复结果）
        LeaseManager.RestoreHook = RestoreLeaseSuspended;

        // v0.7.0：租约事件 → 决策日志 + 横幅/托盘（Start/Expire/Guard）
        LeaseManager.LeaseEvent += (lease, ev) => SetUi(() =>
        {
            // v0.27.0：自动预留的租约由 HandleAutoLeaseForAi 统一记一条 lease.auto_* 日志，
            // 这里跳过它的开始/归还/过期，避免同一事件两条记录。守护告警仍要上报——
            // "租约期间内存被侵蚀"对自动租约同样重要。
            if (AutoLeaseCoordinator.IsAutoLease(lease) && ev != "守护告警") return;

            double achieved = lease.AchievedAvailableGb;
            double peak = lease.TargetAvailableGb;
            switch (ev)
            {
                case "开始":
                    // v0.24.1：把申请方 PID 同步给引擎——自动兜底（FloorTrim / CommitRelief 的
                    // TrimSafe）也必须排除它及其子树，不能压缩"为工作让路"的那一方。
                    // v0.60.0：多租约下取最高优先级租约，而不是最后开始的那个。
                    RefreshLeaseProtection();
                    BindLeaseSuspends(lease);
                    MaybeSchedulePriorityRelief(lease);   // v0.62.0：缺口 → 通知 + 确认卡
                    Decisions.Log(new DecisionEntry { Kind = "Lease", Target = lease.Id, Decision = "开始",
                        Code = "lease.started",
                        Args = new[] { lease.Requester, lease.TargetAvailableGb.ToString("F1"),
                                       lease.Policy, lease.Suspended.Count.ToString(), achieved.ToString("F1") },
                        Reason = $"{lease.Requester} 申请 {lease.TargetAvailableGb:F1} GB（策略 {lease.Policy}，挂起 {lease.Suspended.Count} 个）；实测达成 {achieved:F1} GB（{lease.Details}）" });
                    RaiseAlert(UiStrings.Get("Lease_Active"), UiStrings.F("Lease_ActiveBody",
                        lease.Requester, achieved, peak, lease.ExpiresUtc.ToLocalTime().ToString("HH:mm")));
                    AlertRaised?.Invoke(UiStrings.Get("Lease_Active"), $"{achieved:F1} / {peak:F1} GB", false);
                    break;
                case "归还":
                    RefreshLeaseProtection();
                    Decisions.Log(new DecisionEntry { Kind = "Lease", Target = lease.Id, Decision = "归还",
                        Code = "lease.returned",
                        Args = new[] { lease.Requester,
                                       ((lease.EndUtc - lease.StartUtc)?.TotalMinutes ?? 0).ToString("F0"),
                                       lease.Policy },
                        Reason = $"{lease.Requester} 主动归还（占用 {(lease.EndUtc - lease.StartUtc)?.TotalMinutes:F0} 分钟，策略 {lease.Policy}）" });
                    RaiseAlert(UiStrings.Get("Lease_ReturnedTitle"), UiStrings.F("Lease_ReturnedBody", lease.Requester));
                    NotifyRestoreIncomplete(lease);
                    break;
                case "过期":
                    RefreshLeaseProtection();
                    Decisions.Log(new DecisionEntry { Kind = "Lease", Target = lease.Id, Decision = "过期",
                        Code = "lease.expired",
                        Args = new[] { lease.ExpiresUtc.ToLocalTime().ToString("HH:mm"), lease.Policy },
                        Reason = $"TTL 到期自动结束（占用至 {lease.ExpiresUtc.ToLocalTime():HH:mm}，策略 {lease.Policy}）" });
                    RaiseAlert(UiStrings.Get("Lease_ExpiredTitle"), UiStrings.Get("Lease_ExpiredBody"));
                    NotifyRestoreIncomplete(lease);
                    break;
                case "守护告警":
                    Decisions.Log(new DecisionEntry { Kind = "Lease", Target = lease.Id, Decision = "守护告警",
                        Code = "lease.eroded",
                        Args = new[] { lease.Details },
                        Reason = lease.Details });
                    RaiseAlert(UiStrings.Get("Lease_ErodedTitle"), UiStrings.Get("Lease_ErodedBody"));
                    AlertRaised?.Invoke(UiStrings.Get("Lease_ErodedTitle"), lease.Details, true);
                    break;
                // v0.92.0：服务端排队事件
                case "排队":
                    Decisions.Log(new DecisionEntry { Kind = "Lease", Target = lease.Id, Decision = "排队",
                        Code = "lease.queued",
                        Args = new[] { lease.Requester, lease.Priority.ToString(),
                                       lease.TargetAvailableGb.ToString("F1"),
                                       lease.QueueTimeoutSeconds.ToString() },
                        Reason = $"{lease.Requester} 入队排队（P{lease.Priority}，目标 {lease.TargetAvailableGb:F1} GB，等待上限 {lease.QueueTimeoutSeconds}s）" });
                    break;
                case "排队超时":
                    Decisions.Log(new DecisionEntry { Kind = "Lease", Target = lease.Id, Decision = "排队超时",
                        Code = "lease.queue_timeout",
                        Args = new[] { lease.Requester, lease.WaitedSeconds.ToString("F1"),
                                       lease.QueueTimeoutSeconds.ToString() },
                        Reason = $"{lease.Requester} 排队超时（等待 {lease.WaitedSeconds:F1}s，上限 {lease.QueueTimeoutSeconds}s），未创建租约" });
                    break;
                case "排队取消":
                    Decisions.Log(new DecisionEntry { Kind = "Lease", Target = lease.Id, Decision = "排队取消",
                        Code = "lease.queue_cancelled",
                        Args = new[] { lease.Requester, lease.WaitedSeconds.ToString("F1") },
                        Reason = $"{lease.Requester} 排队已取消（等待 {lease.WaitedSeconds:F1}s），未创建租约" });
                    break;
                case "排队失败":
                    Decisions.Log(new DecisionEntry { Kind = "Lease", Target = lease.Id, Decision = "排队失败",
                        Code = "lease.queue_failed",
                        Args = new[] { lease.Requester, lease.WaitedSeconds.ToString("F1") },
                        Reason = $"{lease.Requester} 排队后腾挪失败：{lease.Details}" });
                    break;
                // v0.93.0：直连占位腾挪失败（v0.92 之前是静默 AbortReservation）
                case "失败":
                    RefreshLeaseProtection();
                    Decisions.Log(new DecisionEntry { Kind = "Lease", Target = lease.Id, Decision = "失败",
                        Code = "lease.failed",
                        Args = new[] { lease.Requester, lease.TargetAvailableGb.ToString("F1"), lease.Details },
                        Reason = $"{lease.Requester} 租约腾挪失败（目标 {lease.TargetAvailableGb:F1} GB）：{lease.Details}" });
                    // v0.94.0：失败走托盘气泡（不抢主页横幅），排队类事件仍只记决策日志/事件流。
                    AlertRaised?.Invoke(UiStrings.Get("Lease_FailedTitle"),
                        UiStrings.F("Lease_FailedBody",
                            string.IsNullOrEmpty(lease.Requester) ? lease.Id : lease.Requester, lease.Details), true);
                    break;
            }
            // v0.60.0：多租约列表随事件刷新（开始/归还/过期都会改变它）。
            RefreshLeaseList();
            // v0.92.0：租约页可见时同步刷新（排队/取消/超时/授予都会改变队列）。
            if (string.Equals(ActiveTabKey, "leases", StringComparison.Ordinal)) RefreshLeasesPage();
        });

        // v0.5.0：AI 会话只观测与记录，不做任何处置（处置留给下一轮租约）
        // v0.5.1：提交告急且用户允许时，征得同意后优雅关闭闲置后台（唯一能降低提交计数的动作）
        // v0.9.1：BeginInvoke 而不是 Invoke——引擎 tick 线程不能被 UI 阻塞
        // v0.11.0（UX 摸排 P1-3）：模态 MessageBox 改为**主页非模态确认卡**。
        // 模态框的问题：提交 <5% 时随时弹出抢焦点；无人值守时永远没人点，引擎只能一直等。
        // 现在渲染成确认卡（候选名单+确认/放弃），30 分钟冷却；用户不在场（托盘模式）则
        // 记决策日志后自动放弃——引擎从不被 UI 阻塞，安全确认依然存在。
        // v0.15.0：垃圾进程建议卡片接线 + 学习账本
        Engine.JunkAdvice = new JunkAdviceStore(ConfigStore.DataDirectory);
        // v0.31.0：证据规则集注入引擎——这是 v0.28 的四轴证据引擎第一次真正参与决策。
        // 此前它只往进程页写两列，3886 条建议里被建议对象 100% 来自内置 12 个名字。
        Engine.JunkRules = _junkRules;
        // v0.38.0：证据语料收集——每次判红落一条带信号快照的记录，
        // 供将来按 docs/JUNK-CALIBRATION.md 的流程标定阈值（当前阈值是先验值）。
        Engine.EvidenceCorpus = new EvidenceCorpusStore(ConfigStore.DataDirectory);
        Engine.MarkedCleanableProvider = () => Feedback.All()
            .Where(f => f.MarkCleanable && f.Status == "applied")
            .Select(f => f.ProcessName).ToList();   // v0.15.1：用户标记直接喂给建议器
        AttachJunkAdvice();
        AttachWslHint();

        Engine.CommitReliefL3Suggested += (candidates, reclaimBytes) =>
            System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (candidates.Count == 0) return;
                if (!UiActive)
                {
                    Decisions.Log(new DecisionEntry
                    {
                        Kind = "CommitRelief",
                        Target = "L3Request",
                        Decision = "跳过",
                        Code = "commit_relief.user_absent",
                        Args = new[] { candidates.Count.ToString(), (reclaimBytes / 1048576.0).ToString("F0") },
                        Reason = $"提交告急但用户不在场（托盘模式），已放弃本次优雅关闭请求（候选 {candidates.Count} 个，预计释放 {reclaimBytes / 1048576.0:F0} MB）"
                    });
                    return;
                }
                if ((DateTime.UtcNow - _lastL3CardUtc).TotalMinutes < 30)
                {
                    Decisions.Log(new DecisionEntry
                    {
                        Kind = "CommitRelief",
                        Target = "L3Request",
                        Decision = "跳过",
                        Code = "commit_relief.cooldown",
                        Args = System.Array.Empty<string>(),
                        Reason = "确认卡冷却中（30 分钟内已请求过），未重复打扰"
                    });
                    return;
                }
                _lastL3CardUtc = DateTime.UtcNow;
                CommitReliefCandidates = candidates;
                CommitReliefReclaimMb = (long)(reclaimBytes / 1048576.0);
                CommitReliefPending = true;
            }));

        // v0.24.0：低可用兜底的阶段通知（温和完成 / 全量完成 / 询问继续 / 用户关闭后跳过）
        Engine.FloorTrim += notice => SetUi(() => HandleFloorTrim(notice));

        GpuMonitor.AiSessionChanged += (summary, started) => SetUi(() =>
        {
            // v0.27.0：自动预留改为进程内（只依赖 AutoLeaseForAiEnabled，不再要求租约 API）。
            // 放在会话状态同步之前，返回值供结束摘要使用。
            var autoLease = HandleAutoLeaseForAi(started);
            Engine.AiSessionActive = started;
            double peakGb = summary.PeakUsedBytes / 1073741824.0;
            double sharedGb = summary.PeakSharedBytes / 1073741824.0;
            var cfg = ConfigStore.Config;
            var notify = NotificationPolicy.Decide(NotifyKind.AiSession, NotifyUrgency.Normal, UiActive, cfg);

            if (started)
            {
                AiSessionText = UiStrings.F("Ai_InProgressText", peakGb, summary.DominantName);
                Decisions.Log(new DecisionEntry
                {
                    Kind = "AiSession",
                    Target = summary.DominantName,
                    Decision = "开始",
                    Code = "ai_session.started",
                    Reason = $"显存 {peakGb:F1} GB（共享 {sharedGb:F1} GB）；判定阈值 8GB、" +
                             $"最近 5 个样本中 ≥3 个（高位期 15 秒采样）"
                });
                if (notify.Notify)
                {
                    var title = UiStrings.Get("Ai_SessionTitle");
                    var body = UiStrings.F("Ai_StartedBody", peakGb, summary.DominantName);
                    if (notify.UsesBanner) RaiseAlert(title, body, autoLeaseCta: !cfg.AutoLeaseForAiEnabled);
                    if (notify.UsesBalloon)
                        AlertRaised?.Invoke(title, UiStrings.F("Ai_ShortBody", peakGb, summary.DominantName), false);
                }
            }
            else
            {
                // v0.27.0：结束摘要要回答"这次工具有没有帮上忙"——峰值、时长之外，
                // 还要写清本次自动预留的结果（达成多少/为什么没有）。
                var leaseNote = autoLease switch
                {
                    { Kind: AutoLeaseOutcomeKind.Released } => $"本次自动预留：{autoLease.Detail}",
                    { Kind: AutoLeaseOutcomeKind.Nothing } => "本次自动预留：未启用或未生效",
                    { Kind: AutoLeaseOutcomeKind.Skipped } => $"本次自动预留：跳过（{autoLease.Detail}）",
                    _ => ""
                };
                AiSessionText = UiStrings.F("Ai_LastSessionText", summary.Duration.TotalMinutes, peakGb)
                                + (leaseNote.Length > 0 ? "；" + leaseNote : "");
                Decisions.Log(new DecisionEntry
                {
                    Kind = "AiSession",
                    Target = summary.DominantName,
                    Decision = "结束",
                    Code = "ai_session.ended",
                    Reason = $"时长 {summary.Duration.TotalMinutes:F0} 分钟；峰值显存 {peakGb:F1} GB（共享 {sharedGb:F1} GB）；" +
                             (summary.PeakCommitFreePct is { } cf ? $"峰值提交余量 {cf:F1}%；" : "") +
                             $"主导进程出现过 {summary.PidCount} 个 PID" +
                             (leaseNote.Length > 0 ? "；" + leaseNote : "")
                });
                if (notify.Notify)
                {
                    var title = UiStrings.Get("Ai_SessionEnded");
                    var body = UiStrings.F("Ai_EndedBody", summary.Duration.TotalMinutes, peakGb, summary.DominantName)
                               + (leaseNote.Length > 0 ? "；" + leaseNote : "");
                    if (notify.UsesBanner) RaiseAlert(title, body, autoLeaseCta: !cfg.AutoLeaseForAiEnabled);
                    if (notify.UsesBalloon) AlertRaised?.Invoke(title, body, false);
                }
            }
        });
        OnlineLookup.LoadCache(ConfigStore.DataDirectory);
        ProgramCatalogInfo = ProgramCatalog.Count > 0
            ? UiStrings.F("Settings_CatalogInfo", ProgramCatalog.Count, ProgramCatalog.BuiltUtc.ToLocalTime().ToString("MM-dd HH:mm"))
            : UiStrings.Get("Settings_CatalogNotBuilt");
        if (_backgroundScan && ProgramCatalog.Count == 0) _ = Task.Run(BuildProgramCatalogInBackground);
        WindowsEventLog.Enabled = config.Config.WriteEventLogAudit;
        SetMode(config.Config.CurrentMode, "startup");
        foreach (var a in audit.Recent(200)) AuditEntries.Add(a);
        foreach (var d in DecisionLogFilter.Filter(Decisions.Recent(200), ShowNoise, SelectedDecisionKind)) DecisionEntries.Add(d);
        RebuildDecisionKindOptions();
        foreach (var r in Cleanup.Disposals.All()) DisposalRecords.Add(r);
        foreach (var f in feedback.All()) FeedbackEntries.Add(f);
        ReloadOwnProjectEntries();
        ScheduleOrphanLeaseResume();
    }

    /// <summary>
    /// 租约的软腾挪执行（v0.7.0）：清低优先级备用列表 + 压缩"安全子集"（与提交兜底同一套排除规则，
    /// 绝不碰工作/游戏/前台/忙碌进程），返回**实测**前后可用内存。显存无法凭空释放，租约只承诺可用内存。
    /// </summary>
    /// <summary>v0.94.0：恢复不完整时补一条托盘告警（决策日志已由 RestoreLeaseSuspended 写入）。</summary>
    private void NotifyRestoreIncomplete(LeaseInfo lease)
    {
        try
        {
            if (lease.RestoreSummary.Verdict != "incomplete") return;
            var unresolved = lease.RestoreSummary.Failed + lease.RestoreSummary.Pending;
            AlertRaised?.Invoke(UiStrings.Get("Lease_RestoreIncompleteTitle"),
                UiStrings.F("Lease_RestoreIncompleteBody", lease.Id, unresolved, lease.RestoreSummary.Total), true);
        }
        catch { }
    }

    /// <summary>
    /// v0.8.0：恢复硬租约挂起的进程。**同步执行**（由 LeaseManager.RestoreHook 在归还/过期前调用），
    /// 保证 HTTP 响应里带上恢复结果；UI 更新另外 marshal。
    /// </summary>
    private (int restored, int failed) RestoreLeaseSuspended(LeaseInfo lease)
    {
        if (lease.Suspended.Count == 0) return (0, 0);
        int restored = 0, failed = 0, exited = 0;
        foreach (var s in lease.Suspended)
        {
            try
            {
                if (s.Restored)
                {
                    s.Outcome = "restored";
                    restored++;
                    continue;              // 避免重置已恢复的
                }
                var live = Cleanup.Suspended.LiveRecords().Any(r => r.Pid == s.Pid);
                if (!live)
                {
                    // v0.93.0：进程已退出是中性结果（无需恢复），不算失败。
                    s.RestoreNote = UiStrings.Get("Common_ProcessExited");
                    s.Outcome = "exited";
                    exited++;
                    continue;
                }
                var r = Cleanup.Resume(s.Pid, s.Name, s.StartTime);
                s.Restored = r.Success;
                s.RestoreNote = r.Message;
                s.Outcome = r.Success ? "restored" : "failed";
                if (r.Success) restored++; else failed++;
            }
            catch (Exception ex)
            {
                failed++;
                s.Outcome = "failed";
                s.RestoreNote = ex.Message;
            }
        }

        int total = lease.Suspended.Count;
        var failedPart = failed > 0 ? UiStrings.F("Lease_RestoreFailedPart", failed) : "";
        SetUi(() => Status = UiStrings.F("Lease_RestoreSummary", restored, failedPart));
        Decisions.Log(new DecisionEntry
        {
            Kind = "Lease", Target = lease.Id, Decision = "恢复",
            Code = "lease.restored",
            Args = new[] { total.ToString(), restored.ToString(), failed.ToString() },
            Reason = $"硬租约挂起的 {total} 个进程中恢复 {restored} 个"
                     + (exited > 0 ? $"，已退出 {exited} 个" : "")
                     + (failed > 0 ? $"，失败 {failed}" : "")
        });
        if (failed > 0)
        {
            Decisions.Log(new DecisionEntry
            {
                Kind = "Lease", Target = lease.Id, Decision = "恢复不完整",
                Code = "lease.restore_incomplete",
                Args = new[] { total.ToString(), restored.ToString(), failed.ToString() },
                Reason = $"恢复不完整：{total} 个挂起进程中 {failed} 个未能恢复"
            });
        }
        return (restored, failed);
    }

    /// <summary>
    /// 从最近快照读取申请方根进程的启动时间（v0.69.0）。找不到返回 null——
    /// 只信任宿主快照，不接受客户端自报的 requesterStartTime。
    /// </summary>
    private DateTime? ResolveRequesterStartTime(int pid)
    {
        if (pid <= 0) return null;
        var procs = _lastProcs;
        foreach (var p in procs)
            if (p.Pid == pid && p.StartTime != DateTime.MinValue)
                return p.StartTime.ToUniversalTime();
        return null;
    }

    private LeaseProtectionSnapshot ComputeLeaseProtection(IReadOnlyList<ProcessInfo> procs,
        int extraRoot = 0, DateTime? extraRootStartTime = null)
    {
        bool hasExtra = extraRoot > 0 || extraRootStartTime != null;
        return LeaseProtection.Compute(procs, LeaseManager.List(DateTime.UtcNow), extraRoot, extraRootStartTime,
            extraLeaseId: hasExtra ? "extra-request" : null);
    }

    /// <summary>
    /// 同步租约保护集合（v0.69.0）：全部 active/reserving 租约的申请方根都参与，
    /// 按 (pid, startTime) 校验；保护是并集，与优先级排序无关，无根租约不按名称猜。
    /// </summary>
    private void RefreshLeaseProtection(int extraRoot = 0, DateTime? extraRootStartTime = null)
    {
        var snap = ComputeLeaseProtection(_lastProcs, extraRoot, extraRootStartTime);
        Engine.LeaseRequesterPids = snap.Roots;
        Engine.LeaseProtectedPids = snap.Pids;
    }

    /// <summary>租约保护子树并集（无租约或无法确认身份时 null）。所有 UI/自动处置路径共用。</summary>
    private IReadOnlySet<int>? LeaseExcludedSubtree(IReadOnlyList<ProcessInfo> procs, int extraRoot = 0,
        DateTime? extraRootStartTime = null)
    {
        var snap = ComputeLeaseProtection(procs, extraRoot, extraRootStartTime);
        return snap.Pids.Count > 0 ? snap.Pids : null;
    }

    /// <summary>
    /// 把租约挂起的进程绑定到租约 id（v0.60.0）。挂起账本按 (pid, startTime) 精确匹配；
    /// 失败只记诊断，不影响租约本身。
    /// </summary>
    private void BindLeaseSuspends(LeaseInfo lease)
    {
        if (lease.Suspended.Count == 0 || Cleanup?.Suspended == null) return;
        try
        {
            Cleanup.Suspended.AssignLeaseId(
                lease.Suspended.Select(s => (s.Pid, s.StartTime)), lease.Id);
        }
        catch (Exception ex) { Diag.Record("lease:bind-suspends", ex); }
    }

    /// <summary>退出前释放资源（v0.3.8，棱镜 backend/resource-lifecycle）：
    /// 显存采样定时器 + PDH 查询句柄 + 引擎定时器。进程退出虽会回收，但 Dispose 存在就该有人调。</summary>
    public void Shutdown()
    {
        // v0.41.0（P1）：**先把本程序挂起的进程全部恢复**，再关组件。
        //
        // 缺口现场（2026-11-18 实证，证据链完整）：
        //   13:43:24  挂起 wetype_update(12924) / wps(12516)，审计写明「定时挂起 8 小时，到期自动恢复」
        //   14:53:34  最后一条审计记录（ModeSwitch）
        //   14:57:32  决策日志中断 —— 程序在这里正常退出（crash.log 最后写入是 11-15，不是崩溃）
        //   21:43:24  本该恢复的时刻，一行记录都没有
        // 后果：两个进程永久挂起，直到用户自己发现。
        //
        // 为什么放在 Shutdown() 而不是 MainWindow_Closing：
        // 托盘退出（MainWindow.xaml.cs:92）直接调 _vm.Shutdown() 然后 Application.Shutdown()，
        // **根本不过 Closing**。只有这里是两条退出路径的公共收口。
        //
        // 顺序：必须在 Engine.Stop() 之前 —— 引擎还活着时 Suspended 账本才可用。
        try { RestoreAllSuspendedOnExit(); }
        catch (Exception ex) { Diag.Record("shutdown-restore", ex); }

        // v0.9.2：决策/审计日志改为合并写，退出前必须显式落盘，否则最后 1.5 秒的记录丢失
        try { Decisions.Flush(); } catch { }
        try { Audit.Flush(); } catch { }
        try { LeaseApi.Dispose(); } catch { }
        try { NetworkMonitor.Dispose(); } catch { }
        try { GpuMonitor.Dispose(); } catch { }
        try { GpuMemory.Dispose(); } catch { }
        try { Engine.Stop(); } catch { }
    }

    /// <summary>
    /// 退出前恢复所有由本程序挂起的进程（v0.41.0）。
    ///
    /// ## 为什么必须做
    /// 挂起是「暂时借内存」，工具退出了这个约定就结束。旧实现把挂起状态当成
    /// 可以跨会话持久的东西——隐含假设「程序会一直跑着到期」。那个假设从来不成立：
    /// 用户关程序、更新、断电，任何一次都让到期恢复永远等不到。
    ///
    /// ## 为什么不在这里恢复"提权重启 / 更新替换"的场景
    /// 那两条路径（SettingsPage.cs:314 / :424）**故意不调 Shutdown()** ——
    /// 它们要让新进程接过挂起状态继续管，所以天然不受这里影响。这是有意的设计。
    ///
    /// ## 为什么走 ResumeRecord 而不是裸 Resume
    /// 退出时机不确定（用户可能几小时后才关），PID 可能已被复用。
    /// <see cref="CleanupEngine.ResumeRecord"/> 带 (pid, startTime) 句柄级复检，
    /// 按裸 PID 恢复有可能恢复错进程——那比不恢复更糟。
    ///
    /// ## 失败处理
    /// 逐条 try/catch：一个进程恢复失败不能阻止其余恢复，也不能阻止程序退出。
    /// 失败条目会被 <see cref="CleanupEngine.ResumeRecord"/> 保留在账本里，
    /// 下次启动的 LiveRecords 自检还能看到它。
    /// </summary>
    private void RestoreAllSuspendedOnExit()
    {
        if (Cleanup?.Suspended == null) return;
        var records = Cleanup.Suspended.LiveRecords();
        if (records.Count == 0) return;

        int ok = 0, failed = 0;
        foreach (var rec in records)
        {
            try
            {
                var r = Cleanup.ResumeRecord(rec);
                if (r.Success) ok++; else failed++;
            }
            catch { failed++; }
        }
        if (ok + failed > 0)
            Diag.Record("shutdown-restore", $"恢复挂起进程 ok={ok} failed={failed}");
    }

    public void StartEngine()
    {
        Engine.Start(ct => RefreshAsync(ct));
        // 显存采样：独立 30 秒节奏（窗口最小化也照采）；配置改动在 Tick 内实时读取
        GpuMonitor.Start(ConfigStore.Config.GpuSampleIntervalSeconds,
            () => ConfigStore.Config.GpuSamplingEnabled && ConfigStore.Config.GpuSampleIntervalSeconds > 0,
            () => _lastProcs,
            () => Engine.LastGpuPercent,
            () =>
            {
                var s = SysMem;
                return s.TotalCommitLimitBytes > 0
                    ? (s.TotalCommitLimitBytes - s.TotalCommittedBytes) * 100.0 / s.TotalCommitLimitBytes
                    : null;
            });
        // v0.44.0：网络健康采样。开关与间隔都是闭包实时读取，改设置立即生效。
        NetworkMonitor.Start(ConfigStore.Config.NetworkSampleIntervalSeconds,
            () => ConfigStore.Config.NetworkSamplingEnabled);
        RestartLeaseApi();   // v0.7.0：租约 API 监听（127.0.0.1 + 令牌）
    }

    /// <summary>One refresh cycle. Runs enumeration/classification on a background thread,
    /// marshals only the collection updates to the UI thread. Concurrent calls coalesce.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (!await _refreshGate.WaitAsync(0, ct).ConfigureAwait(false)) return; // a refresh is already running
        try
        {
            RefreshStatus(UiStrings.Get("Process_Enumerating"));
            IsBusy = true;

            long enumMs = 0, classifyMs = 0, gpuMs = 0, lookupMs = 0;
            long prepMs = 0, detectMs = 0, otherMs = 0;
            var data = await Task.Run(() =>
            {
                // v0.26.0：枚举之前的 5 个动作此前完全不计时（含 SCM 服务枚举，最可疑的一段）
                var swP = System.Diagnostics.Stopwatch.StartNew();
                Engine.SampleForeground();
                var audio = AudioService.GetActiveAudioPids();
                var suspended = Cleanup.Suspended.SuspendedPids();
                var services = ServiceService.EnumerateServices();
                var svcByPid = ServiceService.MapByPid(services);
                prepMs = swP.ElapsedMilliseconds;

                var swE = System.Diagnostics.Stopwatch.StartNew();
                var procs = ProcessService.EnumerateProcesses();
                enumMs = swE.ElapsedMilliseconds;

                // v0.40.2（P2 修复）：**先把显存与 CPU/IO 速率填进去，再分类**。
                //
                // 缺陷现场：Classify 在下一段，而 GpuMemory.Sample 原本在 30 行之后，
                // CPU 速率更晚（在 UnusedDetector.Detect 里）。于是分类器读到的
                // GpuDedicatedMemoryBytes 与 CpuPercent **恒为 0**——
                // ClassificationEngine 里 AI 判定的两条加权证据（vram / busy）永远不可达，
                // 只剩命令行强证据能救。这不是"少一个字段"，是整条加权路径死掉。
                //
                // UnusedDetector.SampleRates 只算速率、不判候选（v0.40.2 新拆出）。
                // 注意下面的 Detect 必须带 ratesAlreadySampled=true，否则同一轮的
                // delta 会被消费两次（第二次恒 0）→ 所有"在干活"的进程被算成 CPU 0%。
                var swG = System.Diagnostics.Stopwatch.StartNew();
                var gpuMem = GpuMemory.Sample();          // 显存：逐进程 + 适配器（PDH，独立于 UI 可见性）
                gpuMs = swG.ElapsedMilliseconds;          // v0.20.0：慢 tick 常见元凶单独计量
                ApplyGpuMemory(procs, gpuMem);            // 填 ProcessInfo.Gpu*（不可用则保持 false → UI 显示 "-"）
                UnusedDetector.SampleRates(procs);        // 填 Memory.CpuPercent / Io*Rate（供分类器）

                var swC = System.Diagnostics.Stopwatch.StartNew();
                var protectedNames = new HashSet<string>(ConfigStore.Config.ProtectedNames, StringComparer.OrdinalIgnoreCase);
                foreach (var p in procs)
                {
                    Classification.Classify(p, svcByPid, protectedNames);
                    // a mode KeepPattern pins the process from auto-actions, not from manual ones
                    p.ModeKeep = ModeManager.ShouldKeep(p);
                    WorkloadClassifier.Apply(p, _workloadRules, _workloadLookup); // v0.4.0：用户标记 > 强类别 > 外置名单（展示/排序用，不构成处置依据）
                }
                classifyMs = swC.ElapsedMilliseconds;

                // v0.28.0：垃圾证据评估（纯函数，只算不处置）。
                // 放在分类之后、UI 之前——需要 Category/签名/路径都已就绪；
                // 且必须早于任何建议/自动处置使用它的地方。
                ApplyJunkEvidence(procs, audio);

                var swL = System.Diagnostics.Stopwatch.StartNew();
                LookupUnknowns(procs, ct);
                lookupMs = swL.ElapsedMilliseconds;          // v0.22.0：非阻塞后应接近 0

                var swO = System.Diagnostics.Stopwatch.StartNew();
                MaybeSuggestPromotions();
                otherMs += swO.ElapsedMilliseconds;

                var mem = ProcessService.GetSystemMemory();

                // v0.26.0：未使用判定（显存已在分类前填好，见上方 v0.40.2 注记）
                var swD = System.Diagnostics.Stopwatch.StartNew();
                // ratesAlreadySampled=true：CPU/IO 速率已在分类前用 SampleRates 算过，
                // 这里再算一次会把 delta 消费成 0（后果是所有进程看起来都没在干活）。
                var unused = UnusedDetector.DetectCore(procs, mem, Engine.LastForegroundPid, audio, suspended,
                    ratesAlreadySampled: true);
                detectMs = swD.ElapsedMilliseconds;

                var swA = System.Diagnostics.Stopwatch.StartNew();
                var gpu = GpuService.GetAdapters(gpuMem); // 名称/容量 + DXGI 缺失时的 PDH 用量兜底
                otherMs += swA.ElapsedMilliseconds;

                // v0.107.0：输入法内存优先级守护——外部/继承降级（如开机时从 Armoury Crate 链
                // 继承 LOW(2)）自动恢复为 NORMAL(5)。只动输入法组件，不碰其他进程。
                var imeRepair = InputMethodPriorityGuard.Repair(procs,
                    pid => ProcessService.GetMemoryPriority(pid),
                    (pid, prio) => ProcessService.SetMemoryPriority(pid, prio));
                return (procs, mem, unused, gpu, gpuMem, services, imeRepair);
            }, ct).ConfigureAwait(false);

            _lastProcs = data.procs;
            _lastProcsUtc = DateTime.UtcNow;
            _enumerationCount++;

            // v0.107.0：输入法优先级守护的审计（仅在实际修复或失败时写）。
            // 成功修复是一次性事件（修复后优先级回到 5，不会重复）；失败可能是权限/竞争，按 10 分钟节流。
            if (data.imeRepair.Repaired > 0 || data.imeRepair.Failed > 0)
            {
                bool write = data.imeRepair.Repaired > 0
                    || (DateTime.UtcNow - _lastImePriorityFailAuditUtc).TotalMinutes >= 10;
                if (write)
                {
                    if (data.imeRepair.Repaired == 0) _lastImePriorityFailAuditUtc = DateTime.UtcNow;
                    try
                    {
                        var targets = data.imeRepair.RepairedTargets.Concat(data.imeRepair.FailedTargets).ToList();
                        Audit.Log(new AuditEntry
                        {
                            Action = "PriorityRestore",
                            Target = string.Join("、", targets),
                            Level = "Auto",
                            Result = $"输入法组件内存优先级低于 NORMAL(5)：已恢复 {data.imeRepair.Repaired} 个，失败 {data.imeRepair.Failed} 个",
                            Code = "priority.ime_restored",
                            Args = new[] { data.imeRepair.Repaired.ToString(), data.imeRepair.Failed.ToString() },
                        });
                    }
                    catch { }
                }
            }

            // v0.42.0：第一次枚举完成后写一条会话基线。
            //
            // 为什么在这里：此时才知道进程数。为什么需要它：审计日志只在真正处置时才有内容，
            // 一个整天零动作的运行不会产生任何文件——于是「认真跑了一天没动手」和
            // 「账本被删了」在外部完全无法区分（2026-12-07 排查断网时卡在这里）。
            // 同一天只写一条，不刷屏。
            if (_enumerationCount == 1)
            {
                try { Audit.LogDailyBaseline(UpdateService.CurrentVersion, data.procs.Count); } catch { }
                // v0.52.0：开机垃圾清理（默认关；开启后默认影子模式）。延迟执行，避开开机高峰。
                MaybeScheduleStartupJunkPolicy();
            }
            var memOut = data.mem;
            var unusedOut = data.unused;
            var gpuOut = data.gpu;
            var gpuMemOut = data.gpuMem;

            // v0.77.0（复盘 B2）：外部项目观测必须在 UI 重建之前刷新——否则启动首个 tick 里
            // UpdateCollections → RebuildOccupancyLedger 读到的是空的 ExternalProjectStore，
            // 主页占用账本会缺项目行（下一 tick 才补上）。RefreshExternalProjectsCore 自己用
            // ApplyOnUi 回 UI 线程，提前到线程池这一段调用是安全的。
            _lastGpuMem = gpuMemOut;
            RefreshExternalProjects();                          // v0.71.0：外部项目（码头）只读观测与评级
            // v0.91.0：项目级策略按归属 PID 应用到仍为 Inherit 的进程（须在 UI 重建与 Engine.AfterRefresh 之前）。
            ApplyProjectPolicies();
            // v0.100.0：统一压力规划器输入（三域/动作矩阵/优先级）。
            // v0.106.0（D30）：策略文件损坏降级时暂停自动处置。
            Engine.PressureRules = Policies.Rules();
            Engine.PolicyDataUnreliable = Policies.LoadDegraded;
            Engine.ProjectByPid = ProjectByPidMap();
            // v0.86.0（R-14）：只在节点页可见时轮询（5s 节流；未配置不联网）。
            if (ActiveTabKey == "node") _ = RefreshNodePageAsync();

            var uiActive = UiActive;
            var swU = System.Diagnostics.Stopwatch.StartNew();
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                // v0.90.0：服务快照交给程序总览（与分类 svcByPid 同一轮枚举，不重复枚举）。
                _lastServices = data.services;
                if (uiActive)
                {
                    UpdateCollections(_lastProcs, memOut, unusedOut);
                    if (ActiveTabKey == "network") UpdateNetworkLive();   // v0.77.0：网络页可见时每 tick 刷新实时部分
                    UpdateScenePanel();
                    UpdateTrend(memOut);
                }
                else
                {
                    SysMem = memOut; // tray tooltip still needs fresh numbers
                }
                // GPU 字段与窗口可见性无关：StartMinimizedToTray 下首刷走隐藏分支，
                // 若只在 uiActive 里赋值，托盘模式永远显示"GPU 信息不可用"（2026-10-31 实测）
                _gpu = gpuOut;
                _lastGpuMem = gpuMemOut;
                OnPropertyChanged(nameof(GpuSummaryText));
                OnPropertyChanged(nameof(GpuMemorySummaryText));
                OnPropertyChanged(nameof(SelfCostText));
                OnPropertyChanged(nameof(MemoryLabel));
                RefreshStatus(UiStrings.F("Status_Enumerated",
                    _lastProcs.Count, unusedOut.Count, enumMs, classifyMs));
            });
            // v0.20.0：分段耗时交给引擎落盘（self-*.jsonl），慢 tick 可定位到具体阶段
            Engine.LastTimings = new RefreshTimings(
                EnumMs: enumMs, ClassifyMs: classifyMs, GpuMs: gpuMs, UiMs: swU.ElapsedMilliseconds,
                LookupMs: lookupMs, PrepMs: prepMs, DetectMs: detectMs, OtherMs: otherMs);
            Engine.LastTimingsUtc = DateTime.UtcNow;   // v0.25.0：给"分段过期"判定用

            Engine.AfterRefresh(_lastProcs, memOut);
            RefreshLeaseProtection();                           // v0.69.0：按最新快照校验根身份并刷新保护
            RefreshProjectCatalog();                            // v0.61.0：项目资源账本
            LeaseManager.CheckGuard(memOut, DateTime.UtcNow);   // v0.7.0：占用期守护
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Status = UiStrings.Get("Common_RefreshFailed") + ex.Message;
        }
        finally
        {
            IsBusy = false;
            _refreshGate.Release();
        }
    }

    // ---- 告警触达（v0.1.8）：主页横幅 + 托盘气泡双通道 ----

    public event Action<string, string, bool>? AlertRaised;

    private string _alertBannerTitle = "";
    public string AlertBannerTitle { get => _alertBannerTitle; private set { _alertBannerTitle = value; OnPropertyChanged(); } }
    private string _alertBannerText = "";
    public string AlertBannerText { get => _alertBannerText; private set { _alertBannerText = value; OnPropertyChanged(); } }
    // ---- 场景识别诊断（v0.2.2 影子模式） ----
    private string _sceneSummary = UiStrings.Get("Habit_Waiting");
    public string SceneSummary { get => _sceneSummary; private set { _sceneSummary = value; OnPropertyChanged(); } }
    private string _sceneReason = "";
    public string SceneReason { get => _sceneReason; private set { _sceneReason = value; OnPropertyChanged(); } }
    private double _sceneGame, _sceneAi, _sceneDev;
    public double SceneGame { get => _sceneGame; private set { _sceneGame = value; OnPropertyChanged(); } }
    public double SceneAi { get => _sceneAi; private set { _sceneAi = value; OnPropertyChanged(); } }
    public double SceneDev { get => _sceneDev; private set { _sceneDev = value; OnPropertyChanged(); } }

    private string _habitHintText = UiStrings.Get("Habit_NoHint");
    public string HabitHintText { get => _habitHintText; private set { _habitHintText = value; OnPropertyChanged(); } }

    private bool _hasAlert;
    public bool HasAlert { get => _hasAlert; private set { _hasAlert = value; OnPropertyChanged(); } }

    private bool _autoLeaseCta;
    /// <summary>横幅是否显示「为 AI 会话自动预留」按钮（仅 AI 会话提示且开关关闭时）。</summary>
    public bool ShowAutoLeaseCta
    {
        get => _autoLeaseCta;
        private set { if (_autoLeaseCta == value) return; _autoLeaseCta = value; OnPropertyChanged(); }
    }

    public void RaiseAlert(string title, string message, bool autoLeaseCta = false)
        => SetUi(() =>
        {
            ShowAutoLeaseCta = autoLeaseCta;
            AlertBannerTitle = title;
            AlertBannerText = message;
            HasAlert = true;
        });

    public void DismissAlert() => SetUi(() => { HasAlert = false; ShowAutoLeaseCta = false; });

    /// <summary>
    /// v0.27.0：从 AI 会话横幅一键开启自动预留（soft，不挂起进程）。
    /// 只改这一个开关——不再要求同时开租约 API（进程内申请不需要端口/令牌）。
    /// </summary>
    public void EnableAutoLeaseForAi()
    {
        var cfg = ConfigStore.Config;
        cfg.AutoLeaseForAiEnabled = true;
        ConfigStore.Save();
        ShowAutoLeaseCta = false;
        Status = UiStrings.Get("Ai_AutoLeaseEnabled");
        Decisions.Log(new DecisionEntry
        {
            Kind = "Lease", Target = "AI 自动预留", Decision = "开启",
            Code = "lease.auto_enabled",
            Reason = "用户从 AI 会话横幅开启「为 AI 会话自动预留」（soft，不挂起进程）"
        });
    }

    /// <summary>一键低风险腾挪：全机工作集压缩 + 孤儿残留清扫（不含 L3/L4）。</summary>
    public async Task<string> QuickReliefAsync()
    {
        var trimMsg = await TrimAllWorkingSetsAsync();
        var plan = BuildJunkSweepPlan(orphansOnly: true);
        var sweepMsg = await ExecuteJunkSweepAsync(plan);
        DismissAlert();
        return $"{trimMsg}；{sweepMsg}";
    }

    /// <summary>撤销一条反馈（v0.3.7）：删库 + 从列表移除，下次刷新分类即恢复。</summary>
    public bool RemoveFeedback(FeedbackEntry e)
    {
        if (e == null || !Feedback.Remove(e.Id)) return false;
        FeedbackEntries.Remove(e);
        if (e.MarkOwnProject) ReloadOwnProjectEntries();
        return true;
    }

    public void AddFeedback(FeedbackEntry e)
    {
        Feedback.Add(e);
        FeedbackEntries.Insert(0, e);
        e.Status = "applied";
        Feedback.UpdateStatus(e.Id, "applied");
    }

    private static string CategoryText(ProcessCategory c) => UiTerms.OfCategory(c);

    private void SetUi(Action assign, [CallerMemberName] string? name = null)
    {
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess()) { disp.InvokeAsync(() => { assign(); OnPropertyChanged(name); }); return; }
        assign();
        OnPropertyChanged(name);
    }

    private static string FormatBytes(long b)
    {
        if (b < 1024) return b + " B";
        double v = b;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:F1} {units[i]}";
    }

    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
