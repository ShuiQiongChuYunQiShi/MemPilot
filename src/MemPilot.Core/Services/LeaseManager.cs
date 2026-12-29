using System.Text.Json.Serialization;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>租约申请（AI 任务开跑前发出）。</summary>
public sealed class LeaseRequest
{
    public double TargetAvailableGb { get; set; } = 8;
    public int TtlSeconds { get; set; } = 3600;
    public string Requester { get; set; } = "";
    /// <summary>soft（默认，只压缩）/ hard（允许挂起安全子集，归还时恢复）。</summary>
    public string Policy { get; set; } = "soft";
    /// <summary>
    /// v0.23.0：调用方 PID（可选）。传入后该进程及其子树**永不进入处置候选**——
    /// agent 的 worker 通常是"无窗口 + 空闲"，恰好满足硬租约的挂起条件，
    /// 不排除就会把自己挂起然后一直等（见 ProcessTreeBuilder.BuildSubtreePids）。
    /// <summary>
    /// 0 = 未指定，行为与旧版一致。
    /// </summary>
    public int RequesterPid { get; set; }

    /// <summary>
    /// 申请方根进程的启动时间（v0.69.0，由宿主从进程快照解析，不接受客户端自报）。
    /// 用来校验保护根仍是原身份：根退出 / PID 被复用后，旧租约的保护义务不得转移给新进程。
    /// </summary>
    public DateTime? RequesterStartTime { get; set; }

    /// <summary>
    /// 调用方明确不想被处置的进程名（v0.23.0，精确匹配、忽略大小写）。
    ///
    /// 为什么是"偏好"而不是"安全规则"：它作用在候选集上（LeaseHardPlanner / trim 集合），
    /// 不进 TrimSelection —— 安全边界回答"谁绝对不能动"，这个字段回答"这次别动谁"。
    /// 两者混在一起会让安全判定重新分叉（v0.9.2 的教训）。
    ///
    /// 典型用途：plan 告诉 agent "会挂起 Weixin"，agent 传 denyNames 把它排除，
    /// 再重新 plan —— 而不是只能选择放弃这次任务。
    /// </summary>
    public List<string>? DenyNames { get; set; }

    /// <summary>
    /// 租约优先级（v0.60.0，0–100，默认 50）。
    ///
    /// 它不改变"授予多少内存"（租约返回的始终是实测达成量），只用于三件事：
    /// 列表排序、缺额时生成"让谁让出"的建议、以及（v0.62 起）用户确认后的分级处置。
    /// 多个租约同时存在时**不叠加保证**：总可用内存是共享的，后申请的达成量自然更低。
    ///
    /// v0.99.0：未显式传入时由宿主按项目/应用策略规则补齐（PrioritySpecified=false 才解析）。
    /// </summary>
    public int Priority
    {
        get => _priority;
        set { _priority = value; PrioritySpecified = true; }
    }
    private int _priority = 50;
    /// <summary>请求体是否显式带了 priority（JSON 缺省时为 false；C# 赋值视为显式）。</summary>
    [JsonIgnore]
    public bool PrioritySpecified { get; internal set; }

    /// <summary>项目名（v0.60.0，可空）。自家程序声明归属；第三方程序由项目账本推断。</summary>
    public string? Project { get; set; }

    /// <summary>
    /// 是否愿意在资源紧张时让位（v0.60.0 记录，v0.62 消费）。
    /// 默认 true；自动预留固定为低优先级且可让位。真正的处置永远要用户确认。
    /// </summary>
    public bool Preemptible { get; set; } = true;

    /// <summary>
    /// 服务端排队等待上限（v0.92.0，秒；0 = 不等待，保持旧的 409 即时返回；上限 600）。
    /// 槽空闲且无人排队时直接占位，不产生等待；槽被占时入队并等待授予/超时/取消。
    /// </summary>
    public int WaitSeconds { get; set; }

    /// <summary>
    /// 幂等键（v0.92.0，可选；也可用 Idempotency-Key 请求头）。同 key 同请求重放同一租约，
    /// 同 key 不同请求 409 idempotency_conflict；超时/取消/失败不占用 key。
    /// </summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>预演 id（v0.93.0，可选）：来自 POST /api/plan 的 planId；不匹配/未知由 API 层 400 拒绝。</summary>
    public string? PlanId { get; set; }

    /// <summary>任务 id（v0.94.0，可选）：同一工作负载跨租约/事件/证据的统一标识；规范化 ≤64 字符。</summary>
    public string? TaskId { get; set; }

    // ===== v0.99.0：三域 + 多维资源准入/服务租约 =====
    /// <summary>资源域：system / third_party / project（缺省 project）。</summary>
    public string? Domain { get; set; }
    /// <summary>CPU 承诺百分比（1–100，可选；全部在途租约之和 ≤100）。</summary>
    public int? CpuPercent { get; set; }
    /// <summary>GPU 显存需求 MB（可选；设置后参与 GPU 准入）。</summary>
    public int? GpuVramMb { get; set; }
    /// <summary>shared（默认）| exclusive（跨项目互斥）。</summary>
    public string? GpuMode { get; set; }
    /// <summary>目标 GPU 索引（可选；唯一 GPU 自动定位，多 GPU 未指定 fail-closed）。</summary>
    public int? GpuIndex { get; set; }
    /// <summary>Job 级内存硬限 MB（可选；lease run 绑定 JobObject 时使用）。</summary>
    public int? MaxMemoryMb { get; set; }
    /// <summary>租约存续期自动续期（service 租约由宿主按根存活续期；lease run --auto-renew 由 CLI 续期）。</summary>
    public bool AutoRenew { get; set; }
    /// <summary>服务租约（附着已有进程，observe-only 不腾挪、不计任务预算、根失活自动释放）。</summary>
    public bool Service { get; set; }

    /// <summary>由宿主解析的预算作用域（v0.93.0；不接受客户端自报）。</summary>
    [JsonIgnore]
    public IReadOnlyList<LeaseBudgetScope>? BudgetScopes { get; set; }

    /// <summary>由 API 层在 planId 匹配后写入的预演关联（v0.93.0）。</summary>
    [JsonIgnore]
    public LeasePlanLink? PlanLink { get; set; }
}

/// <summary>租约状态：active → released / expired。软租约只压缩"安全子集"，没有需要恢复的东西。</summary>
public sealed class LeaseInfo
{
    public string Id { get; set; } = "";
    public double TargetAvailableGb { get; set; }
    public double AchievedAvailableGb { get; set; }
    public double BeforeAvailableGb { get; set; }
    public double AfterAvailableGb { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public string State { get; set; } = "active";   // active / released / expired
    public string Requester { get; set; } = "";
    /// <summary>调用方 PID（0 = 未指定）。审计用，也用于核对"未处置调用方自身"。</summary>
    public int RequesterPid { get; set; }
    /// <summary>申请方根进程启动时间（v0.69.0；null = 未捕获/旧记录，不能据此判定 PID 复用）。</summary>
    public DateTime? RequesterStartTime { get; set; }
    public string Details { get; set; } = "";
    /// <summary>结构化腾挪明细（v0.57.0；与 Details 文案并存，旧客户端仍读 Details）。</summary>
    public LeaseReliefResult? Relief { get; set; }
    public DateTime? EndUtc { get; set; }
    /// <summary>实际生效的策略：soft / hard。</summary>
    public string Policy { get; set; } = "soft";
    /// <summary>续期次数（v0.23.0）。审计用：一个租约续了 20 次说明 TTL 设得太短。</summary>
    public int RenewCount { get; set; }
    /// <summary>剩余秒数（只读，序列化时给 agent 看"还能用多久"）。</summary>
    public double RemainingSeconds => Math.Max(0, (ExpiresUtc - DateTime.UtcNow).TotalSeconds);
    /// <summary>硬租约挂起的进程（归还时逐个恢复）。</summary>
    public List<LeaseSuspendedProcess> Suspended { get; set; } = new();
    public double ShortfallGb => Math.Max(0, TargetAvailableGb - AchievedAvailableGb);

    /// <summary>本次租约的匿名保护依据（v0.69.0）：根身份状态与保护数量，不含进程名/路径。</summary>
    public List<LeaseProtectionBasis> Protection { get; set; } = new();
    /// <summary>租约优先级（v0.60.0，0–100）。</summary>
    public int Priority { get; set; } = 50;
    /// <summary>项目名（v0.60.0，可空）。</summary>
    public string? Project { get; set; }
    /// <summary>资源域（v0.99.0，system / third_party / project，默认 project）。</summary>
    public string Domain { get; set; } = ResourceDomain.Project;
    /// <summary>CPU 承诺百分比（v0.99.0，可空）。</summary>
    public int? CpuPercent { get; set; }
    /// <summary>GPU 显存需求 MB（v0.99.0，可空）。</summary>
    public int? GpuVramMb { get; set; }
    /// <summary>GPU 模式 shared / exclusive（v0.99.0，可空 = 未申请 GPU）。</summary>
    public string? GpuMode { get; set; }
    /// <summary>解析后的目标 GPU 索引（v0.99.0，可空）。</summary>
    public int? GpuIndex { get; set; }
    /// <summary>Job 级内存硬限 MB（v0.99.0，可空）。</summary>
    public int? MaxMemoryMb { get; set; }
    /// <summary>自动续期标记（v0.99.0）。</summary>
    public bool AutoRenew { get; set; }
    /// <summary>服务租约（v0.99.0，observe-only、不占任务预算）。</summary>
    public bool Service { get; set; }
    /// <summary>任务 id（v0.94.0，可空）：一次工作负载的统一标识（跨事件/证据/租约）。</summary>
    public string? TaskId { get; set; }
    /// <summary>是否可让位（v0.60.0）。</summary>
    public bool Preemptible { get; set; } = true;

    /// <summary>v0.92.0：入队时刻（未排队的租约为 null）。</summary>
    public DateTime? EnqueuedUtc { get; set; }
    /// <summary>v0.92.0：排队等待截止时刻（仅 queued 状态有意义）。</summary>
    public DateTime? QueueDeadlineUtc { get; set; }
    /// <summary>v0.92.0：请求的排队等待上限（秒）。</summary>
    public int QueueTimeoutSeconds { get; set; }
    /// <summary>v0.92.0：已等待秒数（排队中为实时值，晋升后固定为等待耗时）。</summary>
    public double WaitedSeconds { get; set; }
    /// <summary>v0.92.0：队列位置（1 = 队首；仅 /api/queue 快照填充，其余响应为 0）。</summary>
    public int QueuePosition { get; set; }
    /// <summary>v0.92.0：本次请求附带的幂等键（可空）。</summary>
    public string? IdempotencyKey { get; set; }
    /// <summary>v0.92.0：本次响应是幂等重放（未新建租约）。</summary>
    public bool IdempotentReplay { get; set; }
    /// <summary>申请时的 TTL（秒，内部用：排队项晋升时重算到期时刻；不进 API 响应）。</summary>
    [JsonIgnore]
    public int TtlSeconds { get; set; }
    /// <summary>v0.93.0：预演关联（planId 匹配成功后写入）。</summary>
    public LeasePlanLink? Plan { get; set; }
    /// <summary>v0.93.0：项目/应用预算评估快照（未配置预算为 null）。</summary>
    public LeaseBudgetEvaluation? Budget { get; set; }
    /// <summary>v0.93.0：恢复汇总（由 Suspended 的 Outcome 派生）。</summary>
    public LeaseRestoreSummary RestoreSummary =>
        LeaseVerification.SummarizeRestore(Suspended, State is "released" or "expired" or "failed");
    /// <summary>v0.93.0：验证链结论（active/shortfall/verified/observed_only/restore_incomplete/failed…）。</summary>
    public string Verdict => LeaseVerification.VerdictOf(this);

    /// <summary>
    /// 本租约是否已经发过守护告警（v0.60.0：每个租约各自记账）。
    /// 内部状态，不进 API 响应。
    /// </summary>
    [JsonIgnore]
    public bool GuardAlerted { get; set; }
}

/// <summary>v0.92.0：最近排队记录（内存环形，供 /api/queue 与租约面板展示）。</summary>
public sealed class LeaseQueueHistoryEntry
{
    public string Id { get; set; } = "";
    /// <summary>granted / timed_out / cancelled / failed。</summary>
    public string State { get; set; } = "";
    public string Requester { get; set; } = "";
    public string? Project { get; set; }
    public int Priority { get; set; } = 50;
    public bool Preemptible { get; set; } = true;
    public string Policy { get; set; } = "soft";
    public double TargetAvailableGb { get; set; }
    public DateTime EnqueuedUtc { get; set; }
    public DateTime ResolvedUtc { get; set; }
    public double WaitedSeconds { get; set; }
    /// <summary>授予成功时 = 租约 id；超时/取消/失败为 null。</summary>
    public string? LeaseId { get; set; }
}

/// <summary>v0.92.0：排队项晋升（queued → reserving）的结果——租约快照 + 原始请求（供执行 relief）。</summary>
public sealed record LeasePromotion(LeaseInfo Lease, LeaseRequest Request, LeasePolicy Policy);

/// <summary>v0.92.0：幂等键查询结果状态。</summary>
public enum IdempotencyClaimStatus
{
    /// <summary>新 key：已占位，调用方继续创建租约后 Bind。</summary>
    New,
    /// <summary>已有同 key 同指纹的租约：返回其当前/终态快照重放。</summary>
    Replay,
    /// <summary>同 key 不同指纹：409。</summary>
    Conflict,
    /// <summary>同 key 的另一个请求正在创建租约（尚未绑定 id）：稍后重查。</summary>
    Pending
}

/// <summary>v0.92.0：幂等键查询结果。</summary>
public sealed record IdempotencyClaim(IdempotencyClaimStatus Status, string? LeaseId, LeaseInfo? Snapshot);

/// <summary>
/// 软腾挪执行结果（由调用方注入：清备用列表 + 安全子集压缩，实测量）。
///
/// v0.57.0：除人读的 <paramref name="Details"/> 外补结构化字段。此前 agent 只能拿到一句
/// 本地化中文，无法知道"压了几个、跳过了几个、挂起了几个"，也就无法据此调整下一次请求。
/// 默认值保证旧的 <c>new LeaseReliefResult(before, after, details)</c> 调用不变。
/// </summary>
public sealed record LeaseReliefResult(
    double BeforeGb, double AfterGb, string Details,
    int Purged = 0, bool PurgeOk = false, int Trimmed = 0,
    int Excluded = 0, int Denied = 0, int Suspended = 0,
    int Failed = 0, int Skipped = 0, int ReadFailed = 0,
    IReadOnlyList<LeaseProtectionBasis>? Protection = null,
    // v0.93.0：结构化 relief 阶段/字节/错误/回滚（全部可选，旧调用与旧 JSON 读取保持兼容）
    string Action = "full",
    string? ObserveReason = null,
    string? Error = null,
    int TrimAttempted = 0,
    long TrimFreedBytes = 0,
    long TrimSignedFreedBytes = 0,
    int SuspendCandidates = 0,
    int SuspendFailed = 0,
    long SuspendBytes = 0,
    int RollbackRestored = 0,
    int RollbackFailed = 0);

/// <summary>
/// 单活跃租约状态机（v0.7.0 M1，纯逻辑）。
///
/// 语义照搬码头 `res lease`：申请 → 返回**实测达成量**（不是承诺量）；占用期守护（可用内存跌破
/// 授予值 1GB 以上 → 告警一次）；归还 = 主动 DELETE 或 TTL 到期。软租约只做 L1/备用列表，
/// 没有挂起需要恢复，所以"归还"只是记账与告警解除。
/// </summary>
public sealed class LeaseManager
{
    private readonly object _lock = new();
    /// <summary>活跃/占位/排队中的租约，key = id（v0.60.0：单槽 → 账本；v0.92.0 含 queued）。</summary>
    private readonly Dictionary<string, LeaseInfo> _leases = new(StringComparer.Ordinal);
    /// <summary>正在执行腾挪的租约 id（同一时刻只允许一个 relief：它操作的是全局内存）。</summary>
    private string? _reservingId;
    /// <summary>排队项的原始请求（晋升时执行 relief 需要 DenyNames 等请求字段）。</summary>
    private readonly Dictionary<string, LeaseRequest> _queueRequests = new(StringComparer.Ordinal);
    /// <summary>最近排队记录（环形，最多 RecentQueueCapacity 条）。</summary>
    private readonly List<LeaseQueueHistoryEntry> _recentQueue = new();
    /// <summary>排队项的终态快照（超时/取消/失败；供等待中的 HTTP 处理器查询结果，10 分钟/256 条上限）。</summary>
    private readonly Dictionary<string, LeaseInfo> _queueResults = new(StringComparer.Ordinal);
    /// <summary>幂等记录（v0.92.0，内存）。key → 记录。</summary>
    private readonly Dictionary<string, IdempotencyRecord> _idempotency = new(StringComparer.Ordinal);

    private sealed class IdempotencyRecord
    {
        public string Key = "";
        public string Fingerprint = "";
        public string? LeaseId;
        public DateTime CreatedUtc;
        public DateTime ExpiresUtc;
        public LeaseInfo? TerminalSnapshot;
    }

    /// <summary>授予时承诺的"可用内存下限"——守护线 = AfterGb（实测值）- 1GB。</summary>
    public const double GuardErosionGb = 1.0;
    public const int MinTtlSeconds = 30;
    public const int MaxTtlSeconds = 24 * 3600;
    public const int DefaultTtlSeconds = 3600;
    public const int MaxQueueWaitSeconds = LeaseQueuePolicy.MaxWaitSeconds;
    public const int MaxQueueLength = LeaseQueuePolicy.MaxQueueLength;

    /// <summary>租约事件（开始/结束/守护告警），由调用方接决策日志与横幅。</summary>
    public event Action<LeaseInfo, string>? LeaseEvent;

    /// <summary>v0.93.0：终态证据账本（可空；为空时不落盘，仅保持内存行为）。</summary>
    public LeaseLedgerStore? Ledger { get; set; }

    /// <summary>v0.94.0：生命周期事件存储（可空；为空时不落盘，仅保持内存行为；fail-soft）。</summary>
    public LeaseEventStore? Events { get; set; }

    /// <summary>v0.99.0：GPU 探测快照提供者（宿主注入；null = GPU 探测不可用 → GPU 请求 fail-closed）。</summary>
    public Func<IReadOnlyList<LeaseGpuDevice>?>? GpuDevicesProvider { get; set; }

    /// <summary>v0.99.0：服务租约根进程存活判定（宿主注入；null = 无自动失活释放）。</summary>
    public Func<int, DateTime?, bool>? RequesterAlive { get; set; }

    /// <summary>
    /// 同步恢复钩子（v0.8.0）：硬租约结束**之前**必须把挂起的进程恢复回来，
    /// 且必须在 API 返回响应之前完成——否则调用方拿到的是"未恢复"的账本
    /// （实测：决策日志说恢复 8 个、HTTP 响应写 0 个，因为事件走的 UI 线程是异步的）。
    /// </summary>
    public Func<LeaseInfo, (int restored, int failed)>? RestoreHook { get; set; }

    /// <summary>
    /// 当前租约，**包含 reserving 占位**（v0.57.0）。
    /// 旧代码里 409 只读 Current，于是"另一个请求正在腾挪"时 holder 为 null，
    /// 客户端既拿不到持有者信息，也无法让位。
    /// </summary>
    public LeaseInfo? PeekAny()
    {
        lock (_lock)
            return _reservingId != null && _leases.TryGetValue(_reservingId, out var r)
                ? r
                : Best(_leases.Values);
    }

    /// <summary>最高优先级的活跃租约（兼容单租约客户端）；TTL 到期自动过期并发事件。</summary>
    public LeaseInfo? Current(DateTime nowUtc)
    {
        CheckExpirations(nowUtc);
        lock (_lock) return Best(_leases.Values);
    }

    /// <summary>全部活跃/占位中的租约快照，按优先级降序（v0.60.0）。</summary>
    public IReadOnlyList<LeaseInfo> List(DateTime nowUtc)
    {
        CheckExpirations(nowUtc);
        lock (_lock)
            return _leases.Values
                .Where(l => l.State is "active" or "reserving")
                .OrderByDescending(l => l.Priority).ThenByDescending(l => l.StartUtc)
                .Select(Clone).ToList();
    }

    /// <summary>当前正在执行腾挪的租约（state=reserving）；没有则为 null（v0.92.0：/api/queue 与租约页展示用）。</summary>
    public LeaseInfo? CurrentReserving(DateTime nowUtc)
    {
        CheckExpirations(nowUtc);
        lock (_lock)
        {
            var lease = _leases.Values.FirstOrDefault(l => l.State == "reserving");
            return lease == null ? null : Clone(lease);
        }
    }

    /// <summary>
    /// 全部有效租约（active + reserving）的申请方根 PID 集合（v0.68.0）。
    ///
    /// 为什么必须有它：多租约并存后，保护投影仍取 <c>List().FirstOrDefault().RequesterPid</c>，
    /// 两个申请方只有排序第一的子树被排除；自动预留的 RequesterPid=0 还会让投影归零。
    /// 保护集合是"谁都不能动"的并集，不是"谁的优先级最高"。
    /// 0（未指定）不参与，重复去重。
    /// </summary>
    public IReadOnlySet<int> ActiveRequesterPids(DateTime nowUtc)
    {
        var set = new HashSet<int>();
        foreach (var lease in List(nowUtc))
            if (lease.RequesterPid > 0) set.Add(lease.RequesterPid);
        return set;
    }

    /// <summary>按 id 查租约快照（v0.60.0）。</summary>
    public LeaseInfo? FindById(string id)
    {
        lock (_lock) return _leases.TryGetValue(id, out var l) ? Clone(l) : null;
    }

    /// <summary>按 requester 查最高优先级活跃租约（v0.60.0，自动预留对账用）。</summary>
    public LeaseInfo? FindByRequester(string requester)
    {
        lock (_lock)
            return Best(_leases.Values.Where(l =>
                string.Equals(l.Requester, requester, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>最高优先级活跃租约；同优先级取最新开始的。</summary>
    private static LeaseInfo? Best(IEnumerable<LeaseInfo> leases)
    {
        LeaseInfo? best = null;
        foreach (var l in leases)
        {
            if (l.State != "active") continue;
            if (best == null || l.Priority > best.Priority ||
                (l.Priority == best.Priority && l.StartUtc > best.StartUtc)) best = l;
        }
        return best;
    }

    /// <summary>
    /// 批量处理过期租约（v0.60.0）。锁内只标记与摘除，恢复与事件在锁外逐个完成。
    /// </summary>
    private void CheckExpirations(DateTime nowUtc)
    {
        List<LeaseInfo> expired = new();
        lock (_lock)
        {
            foreach (var l in _leases.Values.ToList())
            {
                if ((l.State is "active" or "reserving") && nowUtc >= l.ExpiresUtc)
                {
                    l.State = "expired";
                    l.EndUtc = nowUtc;
                    expired.Add(l);
                    _leases.Remove(l.Id);
                    if (_reservingId == l.Id) _reservingId = null;
                }
            }
        }
        foreach (var l in expired) FinishLease(l, "过期", "expired", "expired", nowUtc);
    }

    /// <summary>
    /// 统一收尾：先同步恢复挂起的进程，再刷新幂等终态快照（恢复结果必须可见），
    /// 然后写账本并发出事件（顺序很重要，见 RestoreHook 注释）。
    /// </summary>
    private void FinishLease(LeaseInfo lease, string ev, string outcome = "released",
        string? endReason = null, DateTime? recordedUtc = null)
    {
        try { RestoreHook?.Invoke(lease); } catch { }
        lock (_lock) { CaptureTerminalForIdempotencyLocked(lease); }
        var endedUtc = recordedUtc ?? lease.EndUtc ?? DateTime.UtcNow;
        RecordLedgerTerminal(lease, "lease", outcome, endReason ?? outcome, endedUtc);
        // v0.94.0：生命周期事件（终态）+ 恢复不完整时的追加事件（恢复结果在 RestoreHook 后已写回）
        var terminalType = outcome == "expired" ? LeaseEventTypes.Expired
            : outcome == "failed" ? LeaseEventTypes.Failed
            : LeaseEventTypes.Released;
        RecordEvent(terminalType, lease, endReason ?? outcome, endedUtc);
        if (lease.RestoreSummary.Verdict == "incomplete")
            RecordEvent(LeaseEventTypes.RestoreIncomplete, lease, "restore_incomplete", endedUtc);
        LeaseEvent?.Invoke(lease, ev);
    }

    /// <summary>写一条终态证据到账本（写失败 fail-soft，不影响租约状态机）。</summary>
    private void RecordLedgerTerminal(LeaseInfo lease, string kind, string outcome, string? endReason, DateTime recordedUtc)
    {
        try
        {
            Ledger?.Append(LeaseVerification.ToEntry(lease, kind, outcome, endReason, recordedUtc));
        }
        catch (Exception ex)
        {
            try { Helpers.Diag.Record("lease:ledger", ex); } catch { }
        }
    }

    /// <summary>写一条生命周期事件（v0.94.0；写失败 fail-soft，不影响租约状态机）。</summary>
    private void RecordEvent(string type, LeaseInfo lease, string? detail = null, DateTime? timeUtc = null)
    {
        try { Events?.Append(LeaseEvents.FromLease(type, lease, detail, timeUtc)); }
        catch (Exception ex)
        {
            try { Helpers.Diag.Record("lease:events", ex); } catch { }
        }
    }

    /// <summary>预算拒绝事件（v0.94.0）：API 层 409 前调用；没有创建租约，实体按 task 记录。</summary>
    public void RecordBudgetRejected(LeaseRequest req, LeaseBudgetEvaluation? eval, DateTime nowUtc)
    {
        try { Events?.Append(LeaseEvents.BudgetRejected(req, eval, nowUtc)); }
        catch (Exception ex)
        {
            try { Helpers.Diag.Record("lease:events", ex); } catch { }
        }
    }

    /// <summary>直接授予一个租约（不占位；v0.60.0 起可多个并存）。</summary>
    public LeaseInfo? Acquire(LeaseRequest req, LeaseReliefResult relief, DateTime nowUtc,
        LeasePolicy policy = LeasePolicy.Soft, List<LeaseSuspendedProcess>? suspended = null)
    {
        if (req == null) return null;
        LeaseInfo copy;
        lock (_lock)
        {
            var ttl = Math.Clamp(req.TtlSeconds <= 0 ? DefaultTtlSeconds : req.TtlSeconds, MinTtlSeconds, MaxTtlSeconds);
            var lease = NewLease(req, nowUtc, ttl, state: "active");
            lease.BeforeAvailableGb = relief.BeforeGb;
            lease.AfterAvailableGb = relief.AfterGb;
            lease.AchievedAvailableGb = relief.AfterGb;
            lease.Details = relief.Details;
            lease.Relief = relief;
            lease.Policy = policy == LeasePolicy.Hard ? "hard" : "soft";
            lease.Suspended = suspended ?? new List<LeaseSuspendedProcess>();
            lease.Protection = relief.Protection?.ToList() ?? new List<LeaseProtectionBasis>();
            _leases[lease.Id] = lease;
            RecordEvent(LeaseEventTypes.Started, lease, "started", nowUtc);
            copy = Clone(lease);
        }
        // v0.103.0：回调移到锁外，订阅方慢/抛异常不阻塞状态机；返回克隆，防与 Release/恢复并发竞争。
        InvokeLeaseEvent(copy, "开始");
        return copy;
    }

    private void InvokeLeaseEvent(LeaseInfo? lease, string message)
    {
        if (lease == null) return;
        var handler = LeaseEvent;
        if (handler == null) return;
        try { handler(lease, message); }
        catch (Exception ex)
        {
            try { Helpers.Diag.Record("lease:event", ex); } catch { }
        }
    }

    /// <summary>v0.103.0：GPU 探测移出锁；provider 异常按不可用处理（admission 会 fail-closed）。</summary>
    private IReadOnlyList<LeaseGpuDevice>? ReadGpuDevices()
    {
        var provider = GpuDevicesProvider;
        if (provider == null) return null;
        try { return provider(); }
        catch (Exception ex)
        {
            try { Helpers.Diag.Record("lease:gpu-provider", ex); } catch { }
            return null;
        }
    }

    private static LeaseInfo NewLease(LeaseRequest req, DateTime nowUtc, int ttl, string state) => new()
    {
        Id = Guid.NewGuid().ToString("N")[..12],
        TargetAvailableGb = Math.Max(0.5, req.TargetAvailableGb),
        StartUtc = nowUtc,
        ExpiresUtc = nowUtc.AddSeconds(ttl),
        State = state,
        Requester = req.Requester ?? "",
        RequesterPid = req.RequesterPid,
        RequesterStartTime = req.RequesterStartTime?.ToUniversalTime(),
        Priority = ClampPriority(req.Priority),
        Project = NormalizeProject(req.Project),
        Domain = ResourceDomain.Normalize(req.Domain) ?? ResourceDomain.Project,
        CpuPercent = req.CpuPercent is { } cpu ? Math.Clamp(cpu, 1, LeaseResourceAdmission.CpuLimitPercent) : null,
        GpuVramMb = req.GpuVramMb is > 0 ? req.GpuVramMb : null,
        GpuMode = req.GpuVramMb is > 0 ? LeaseResourceAdmission.NormalizeGpuMode(req.GpuMode) : null,
        GpuIndex = req.GpuIndex,
        MaxMemoryMb = req.MaxMemoryMb is > 0 ? req.MaxMemoryMb : null,
        AutoRenew = req.AutoRenew,
        Service = req.Service,
        TaskId = NormalizeTaskId(req.TaskId),
        Preemptible = req.Preemptible,
        Policy = string.Equals(req.Policy, "hard", StringComparison.OrdinalIgnoreCase) ? "hard" : "soft",
        TtlSeconds = ttl,
        IdempotencyKey = LeaseQueuePolicy.TryNormalizeIdempotencyKey(req.IdempotencyKey, out var ik) ? ik : null,
        Plan = ClonePlanLink(req.PlanLink)
    };

    private static LeasePlanLink? ClonePlanLink(LeasePlanLink? p) => p == null ? null : new LeasePlanLink
    {
        PlanId = p.PlanId, Status = p.Status, Feasible = p.Feasible,
        ProjectedAvailableGb = p.ProjectedAvailableGb, ShortfallGb = p.ShortfallGb,
        ProjectionBasis = p.ProjectionBasis, WouldSuspendCount = p.WouldSuspendCount,
        ExcludedTotal = p.ExcludedTotal, GeneratedUtc = p.GeneratedUtc
    };

    /// <summary>优先级钳到 0–100（v0.60.0）。越界不是错误，钳制即可。</summary>
    public static int ClampPriority(int priority) => Math.Clamp(priority, 0, 100);

    /// <summary>项目名归一化：去空白，超长截断（对外契约 ≤64 字符）。</summary>
    public static string? NormalizeProject(string? project)
    {
        if (string.IsNullOrWhiteSpace(project)) return null;
        var p = project.Trim();
        return p.Length <= 64 ? p : p[..64];
    }

    /// <summary>任务 id 归一化（v0.94.0）：去空白，空 → null，超长截断（对外契约 ≤64 字符）。</summary>
    public static string? NormalizeTaskId(string? taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId)) return null;
        var t = taskId.Trim();
        return t.Length <= 64 ? t : t[..64];
    }

    /// <summary>
    /// 占位式申请（v0.9.0 修并发泄漏）：先原子占位，再让调用方去执行腾挪，最后回填结果。
    /// 旧实现是「检查 null → 执行 relief → Acquire」，两个并发 POST 都能通过检查，
    /// 第二个 Acquire 返回 null 但它的 relief 已经挂起了进程 → 那批进程不在任何账本里，永不恢复。
    /// </summary>
    public LeaseInfo? TryReserve(LeaseRequest req, DateTime nowUtc)
        => TryReserve(req, nowUtc, out _);

    /// <summary>
    /// 占位式申请（v0.9.0 修并发泄漏）：先原子占位，再让调用方去执行腾挪，最后回填结果。
    /// v0.93.0：在锁内原子评估预算（配置了预算时超限直接拒绝，不占位/不排队），
    /// 通过后把评估快照写进租约（后续在途合计据此计算）。
    /// </summary>
    public LeaseInfo? TryReserve(LeaseRequest req, DateTime nowUtc, out LeaseBudgetEvaluation? budgetRejected)
        => TryReserve(req, nowUtc, out budgetRejected, out _);

    /// <summary>
    /// 占位式申请（v0.99.0：锁内原子校验预算 + CPU/GPU 准入；GPU 请求在解析出唯一索引后写回租约）。
    /// </summary>
    public LeaseInfo? TryReserve(LeaseRequest req, DateTime nowUtc, out LeaseBudgetEvaluation? budgetRejected,
        out LeaseAdmissionEvaluation? admissionRejected)
    {
        budgetRejected = null;
        admissionRejected = null;
        if (req == null) return null;
        var gpuDevices = ReadGpuDevices();
        lock (_lock)
        {
            var live = LiveForBudgetLocked(nowUtc);
            var budget = LeaseBudgetPolicy.Evaluate(req.BudgetScopes, live, req.TargetAvailableGb, nowUtc);
            if (budget?.Exceeded == true) { budgetRejected = budget; return null; }
            var admission = LeaseResourceAdmission.Evaluate(req, live, gpuDevices);
            if (!admission.Ok) { admissionRejected = admission; return null; }
            // 多租约（v0.60.0）：已有租约不阻止新租约授予；只有"另一个腾挪正在执行"才占位失败，
            // 因为 relief 操作的是全局内存（清 standby/压缩/挂起），并发执行会互相抢目标。
            if (_reservingId != null) return null;
            // v0.92.0 公平性：有未超时的排队项时，新请求（含自动预留）不得插队；
            // 队列泵用 TryPromoteQueued 直接晋升队首。
            if (HasQueuedLocked(nowUtc)) return null;
            var ttl = Math.Clamp(req.TtlSeconds <= 0 ? DefaultTtlSeconds : req.TtlSeconds, MinTtlSeconds, MaxTtlSeconds);
            var lease = NewLease(req, nowUtc, ttl, state: "reserving");
            lease.Details = "腾挪中…";
            lease.Budget = budget;
            if (admission.Gpu?.GpuIndex is { } resolvedGpu) lease.GpuIndex = resolvedGpu;
            _leases[lease.Id] = lease;
            _reservingId = lease.Id;
            return lease;
        }
    }

    /// <summary>供 /api/plan 在调用方未真正申请前评估预算（不占位、不改账本）。</summary>
    public LeaseBudgetEvaluation? EvaluateBudget(LeaseRequest req, DateTime nowUtc)
    {
        if (req?.BudgetScopes == null || req.BudgetScopes.Count == 0) return null;
        ExpireQueued(nowUtc);
        lock (_lock)
            return LeaseBudgetPolicy.Evaluate(req.BudgetScopes, LiveForBudgetLocked(nowUtc), req.TargetAvailableGb, nowUtc);
    }

    /// <summary>锁内：计入预算的在途租约（active + reserving + 未超时 queued）。</summary>
    private List<LeaseInfo> LiveForBudgetLocked(DateTime nowUtc)
        => _leases.Values.Where(l => l.State is "active" or "reserving"
            || (l.State == "queued" && (l.QueueDeadlineUtc is null || nowUtc < l.QueueDeadlineUtc))).ToList();

    /// <summary>腾挪完成，回填实测结果并转 active。</summary>
    public LeaseInfo? CompleteReservation(string id, LeaseReliefResult relief, DateTime nowUtc,
        LeasePolicy policy, List<LeaseSuspendedProcess>? suspended)
    {
        LeaseInfo copy;
        lock (_lock)
        {
            if (string.Equals(_reservingId, id, StringComparison.Ordinal)) _reservingId = null;
            if (!_leases.TryGetValue(id, out var lease) || lease.State != "reserving") return null;
            lease.State = "active";
            lease.BeforeAvailableGb = relief.BeforeGb;
            lease.AfterAvailableGb = relief.AfterGb;
            lease.AchievedAvailableGb = relief.AfterGb;
            lease.Details = relief.Details;
            lease.Relief = relief;
            lease.Policy = policy == LeasePolicy.Hard ? "hard" : "soft";
            lease.Suspended = suspended ?? new List<LeaseSuspendedProcess>();
            lease.Protection = relief.Protection?.ToList() ?? new List<LeaseProtectionBasis>();
            lease.GuardAlerted = false;
            // v0.92.0：从排队晋升的租约记录实际等待耗时 + 最近排队记录（granted）。
            if (lease.EnqueuedUtc != null)
            {
                lease.WaitedSeconds = Math.Max(0, (nowUtc - lease.EnqueuedUtc.Value).TotalSeconds);
                AddRecentLocked(lease, "granted", nowUtc);
            }
            RecordEvent(LeaseEventTypes.Started, lease, "started", nowUtc);
            copy = Clone(lease);
        }
        InvokeLeaseEvent(copy, "开始");
        return copy;
    }

    /// <summary>
    /// 占位在腾挪期间丢失（被让位/归还/过期）时，恢复本次 relief 已挂起的进程（v0.57.0）。
    /// 用临时 LeaseInfo 调 RestoreHook，不动当前账本。
    /// </summary>
    public (int restored, int failed) RestoreOrphanedRelief(List<LeaseSuspendedProcess> suspended)
    {
        if (suspended == null || suspended.Count == 0 || RestoreHook == null) return (0, 0);
        try { return RestoreHook(new LeaseInfo { Suspended = suspended, State = "orphaned" }); }
        catch { return (0, suspended.Count); }
    }

    /// <summary>腾挪失败/取消：释放占位。</summary>
    public void AbortReservation(string id)
    {
        lock (_lock)
        {
            if (string.Equals(_reservingId, id, StringComparison.Ordinal)) _reservingId = null;
            if (_leases.TryGetValue(id, out var lease) && lease.State == "reserving")
                _leases.Remove(id);
        }
    }

    // ================= v0.92.0：服务端排队 =================

    /// <summary>有未超时的排队项（锁内；不触发超时清理，过期项不阻挡新请求）。</summary>
    private bool HasQueuedLocked(DateTime nowUtc)
        => _leases.Values.Any(l => l.State == "queued"
            && (l.QueueDeadlineUtc is null || nowUtc < l.QueueDeadlineUtc));

    /// <summary>是否有未超时的排队项（对外只读；会先清理超时项）。</summary>
    public bool HasQueued(DateTime nowUtc)
    {
        ExpireQueued(nowUtc);
        lock (_lock) return HasQueuedLocked(nowUtc);
    }

    /// <summary>
    /// 入队一个排队请求（state=queued）。队满返回 null。
    /// 排队项在晋升（queued→reserving）前不占用腾挪槽、不开始 TTL 计时。
    /// </summary>
    public LeaseInfo? TryEnqueue(LeaseRequest req, DateTime nowUtc)
        => TryEnqueue(req, nowUtc, out _);

    /// <summary>
    /// 入队一个排队请求（state=queued）。队满/预算超限返回 null（预算原因见 budgetRejected）。
    /// 排队项在晋升（queued→reserving）前不占用腾挪槽、不开始 TTL 计时；但计入同 scope 预算在途量。
    /// </summary>
    public LeaseInfo? TryEnqueue(LeaseRequest req, DateTime nowUtc, out LeaseBudgetEvaluation? budgetRejected)
        => TryEnqueue(req, nowUtc, out budgetRejected, out _);

    /// <summary>
    /// 入队一个排队请求（state=queued）。队满/预算超限/准入拒绝返回 null（原因见对应 out 参数）。
    /// 排队项在晋升（queued→reserving）前不占用腾挪槽、不开始 TTL 计时；但计入同 scope 预算在途量
    /// 与 CPU/GPU 承诺在途量。
    /// </summary>
    public LeaseInfo? TryEnqueue(LeaseRequest req, DateTime nowUtc, out LeaseBudgetEvaluation? budgetRejected,
        out LeaseAdmissionEvaluation? admissionRejected)
    {
        budgetRejected = null;
        admissionRejected = null;
        if (req == null) return null;
        var gpuDevices = ReadGpuDevices();
        ExpireQueued(nowUtc);
        LeaseInfo? created;
        lock (_lock)
        {
            var live = LiveForBudgetLocked(nowUtc);
            var budget = LeaseBudgetPolicy.Evaluate(req.BudgetScopes, live, req.TargetAvailableGb, nowUtc);
            if (budget?.Exceeded == true) { budgetRejected = budget; return null; }
            var admission = LeaseResourceAdmission.Evaluate(req, live, gpuDevices);
            if (!admission.Ok) { admissionRejected = admission; return null; }
            if (_leases.Values.Count(l => l.State == "queued") >= MaxQueueLength) return null;
            int wait = LeaseQueuePolicy.NormalizeWaitSeconds(req.WaitSeconds);
            if (wait <= 0) wait = 1;
            var ttl = Math.Clamp(req.TtlSeconds <= 0 ? DefaultTtlSeconds : req.TtlSeconds, MinTtlSeconds, MaxTtlSeconds);
            var lease = NewLease(req, nowUtc, ttl, state: "queued");
            lease.EnqueuedUtc = nowUtc;
            lease.QueueDeadlineUtc = nowUtc.AddSeconds(wait);
            lease.QueueTimeoutSeconds = wait;
            lease.Details = "排队中…";
            lease.Budget = budget;
            if (admission.Gpu?.GpuIndex is { } resolvedGpu) lease.GpuIndex = resolvedGpu;
            _leases[lease.Id] = lease;
            _queueRequests[lease.Id] = CloneRequest(req);
            created = Clone(lease);
        }
        LeaseEvent?.Invoke(created, "排队");
        RecordEvent(LeaseEventTypes.Queued, created, "queued", nowUtc);
        return created;
    }

    /// <summary>v0.99.0：评估一次请求的资源准入（只读，不占位/不改账本；/api/plan、lease check 用）。</summary>
    public LeaseAdmissionEvaluation EvaluateAdmission(LeaseRequest req, DateTime nowUtc)
    {
        ExpireQueued(nowUtc);
        var gpuDevices = ReadGpuDevices();
        lock (_lock)
            return LeaseResourceAdmission.Evaluate(req, LiveForBudgetLocked(nowUtc), gpuDevices);
    }

    private static LeaseRequest CloneRequest(LeaseRequest r)
    {
        var copy = new LeaseRequest
        {
            TargetAvailableGb = r.TargetAvailableGb, TtlSeconds = r.TtlSeconds,
            Requester = r.Requester, Policy = r.Policy, RequesterPid = r.RequesterPid,
            RequesterStartTime = r.RequesterStartTime, DenyNames = r.DenyNames?.ToList(),
            Priority = r.Priority, Project = r.Project, TaskId = r.TaskId, Preemptible = r.Preemptible,
            WaitSeconds = r.WaitSeconds, IdempotencyKey = r.IdempotencyKey,
            PlanId = r.PlanId, PlanLink = ClonePlanLink(r.PlanLink),
            BudgetScopes = r.BudgetScopes?.ToList(),
            Domain = r.Domain, CpuPercent = r.CpuPercent, GpuVramMb = r.GpuVramMb,
            GpuMode = r.GpuMode, GpuIndex = r.GpuIndex, MaxMemoryMb = r.MaxMemoryMb,
            AutoRenew = r.AutoRenew, Service = r.Service
        };
        copy.PrioritySpecified = r.PrioritySpecified;
        return copy;
    }

    /// <summary>清理超时排队项：queued → timed_out，写账本队列终态并触发「排队超时」事件。</summary>
    public IReadOnlyList<LeaseInfo> ExpireQueued(DateTime nowUtc)
    {
        List<LeaseInfo> expired;
        lock (_lock) expired = ExpireQueuedLocked(nowUtc);
        foreach (var l in expired)
        {
            RecordLedgerTerminal(l, "queue", "timed_out", "queue_timeout", nowUtc);
            LeaseEvent?.Invoke(l, "排队超时");
            RecordEvent(LeaseEventTypes.QueuedTimeout, l, "queue_timeout", nowUtc);
        }
        return expired;
    }

    private List<LeaseInfo> ExpireQueuedLocked(DateTime nowUtc)
    {
        List<LeaseInfo> expired = new();
        foreach (var l in _leases.Values.ToList())
        {
            if (l.State != "queued") continue;
            if (l.QueueDeadlineUtc is { } deadline && nowUtc < deadline) continue;
            l.State = "timed_out";
            l.EndUtc = nowUtc;
            l.WaitedSeconds = Math.Max(0, (nowUtc - (l.EnqueuedUtc ?? l.StartUtc)).TotalSeconds);
            _leases.Remove(l.Id);
            _queueRequests.Remove(l.Id);
            ReleaseIdempotencyByLeaseLocked(l.Id);
            var copy = Clone(l);
            _queueResults[l.Id] = copy;
            AddRecentLocked(l, "timed_out", nowUtc);
            expired.Add(copy);
        }
        if (expired.Count > 0) PruneQueueResultsLocked(nowUtc);
        return expired;
    }

    /// <summary>按队列排序返回排队快照（位置 1..N、实时已等待秒数）；先清理超时项。</summary>
    public IReadOnlyList<LeaseInfo> QueueSnapshot(DateTime nowUtc)
    {
        ExpireQueued(nowUtc);
        lock (_lock)
        {
            var ordered = _leases.Values.Where(l => l.State == "queued").ToList();
            ordered.Sort((a, b) => LeaseQueuePolicy.CompareQueueEntries(a, b));
            var result = new List<LeaseInfo>(ordered.Count);
            int pos = 1;
            foreach (var l in ordered)
            {
                var c = Clone(l);
                c.QueuePosition = pos++;
                c.WaitedSeconds = Math.Max(0, (nowUtc - (l.EnqueuedUtc ?? l.StartUtc)).TotalSeconds);
                result.Add(c);
            }
            return result;
        }
    }

    /// <summary>队首快照（无排队、槽被占或队首已超时返回 null）。供队列泵派发。</summary>
    public LeaseInfo? NextQueued(DateTime nowUtc)
    {
        ExpireQueued(nowUtc);
        lock (_lock)
        {
            if (_reservingId != null) return null;
            LeaseInfo? head = null;
            foreach (var l in _leases.Values)
            {
                if (l.State != "queued") continue;
                if (head == null || LeaseQueuePolicy.CompareQueueEntries(l, head) < 0) head = l;
            }
            return head == null ? null : Clone(head);
        }
    }

    /// <summary>
    /// 晋升队首：queued → reserving（设置 _reservingId、从此刻起算 TTL、记录已等待耗时），
    /// 返回租约快照 + 原始请求（供执行 relief）。队首已超时/槽被占返回 null。
    /// </summary>
    public LeasePromotion? TryPromoteQueued(string id, DateTime nowUtc)
    {
        var gpuDevices = ReadGpuDevices();
        LeaseInfo? admissionFailed = null;
        LeaseEventEntry? admissionEvent = null;
        lock (_lock)
        {
            if (_reservingId != null) return null;
            if (!_leases.TryGetValue(id, out var lease) || lease.State != "queued") return null;
            if (lease.QueueDeadlineUtc is { } deadline && nowUtc >= deadline) return null;
            if (!_queueRequests.TryGetValue(id, out var req)) return null;
            // v0.99.0：队列晋升时重新校验 CPU/GPU 准入（资源状态可能在排队期间变化）。
            // 排队项自身已在 _leases 中，必须排除它自己再评估。
            var others = LiveForBudgetLocked(nowUtc).Where(l => !string.Equals(l.Id, id, StringComparison.Ordinal)).ToList();
            var admission = LeaseResourceAdmission.Evaluate(req, others, gpuDevices);
            if (!admission.Ok)
            {
                lease.State = "failed";
                lease.EndUtc = nowUtc;
                lease.WaitedSeconds = Math.Max(0, (nowUtc - (lease.EnqueuedUtc ?? lease.StartUtc)).TotalSeconds);
                lease.Details = $"admission_rejected: {admission.Code ?? "rejected"}";
                _leases.Remove(id);
                _queueRequests.Remove(id);
                ReleaseIdempotencyByLeaseLocked(id);
                var failedCopy = Clone(lease);
                _queueResults[id] = failedCopy;
                AddRecentLocked(lease, "failed", nowUtc);
                PruneQueueResultsLocked(nowUtc);
                admissionFailed = failedCopy;
                admissionEvent = LeaseEvents.FromLease(LeaseEventTypes.QueuedFailed, failedCopy, lease.Details, nowUtc);
            }
            else
            {
                int ttl = lease.TtlSeconds > 0 ? lease.TtlSeconds : DefaultTtlSeconds;
                lease.State = "reserving";
                lease.StartUtc = nowUtc;
                lease.ExpiresUtc = nowUtc.AddSeconds(ttl);
                lease.WaitedSeconds = Math.Max(0, (nowUtc - (lease.EnqueuedUtc ?? nowUtc)).TotalSeconds);
                lease.Details = "腾挪中…";
                if (admission.Gpu?.GpuIndex is { } resolvedGpu) lease.GpuIndex = resolvedGpu;
                _reservingId = id;
                _queueRequests.Remove(id);
                var policy = string.Equals(lease.Policy, "hard", StringComparison.OrdinalIgnoreCase)
                    ? LeasePolicy.Hard : LeasePolicy.Soft;
                RecordEvent(LeaseEventTypes.Promoted, lease, "promoted", nowUtc);
                return new LeasePromotion(Clone(lease), req, policy);
            }
        }
        if (admissionFailed != null)
        {
            RecordLedgerTerminal(admissionFailed, "queue", "failed", "queue_failed", nowUtc);
            try { if (admissionEvent != null) Events?.Append(admissionEvent); }
            catch (Exception ex) { try { Helpers.Diag.Record("lease:events", ex); } catch { } }
            LeaseEvent?.Invoke(admissionFailed, "排队失败");
        }
        return null;
    }

    /// <summary>
    /// v0.99.0：服务租约附着（附着已有运行进程）。原子校验 GPU/CPU 准入后直接创建 active 租约：
    /// observe-only（不清理/不压缩/不挂起）、不计任务预算（LeaseBudgetPolicy 跳过 Service 租约）、
    /// 默认自动续期；RequesterPid 必填（根失活由宿主自动释放）。
    /// </summary>
    public LeaseInfo? TryAttachService(LeaseRequest req, double currentAvailableGb, DateTime nowUtc,
        out LeaseAdmissionEvaluation? admissionRejected)
    {
        admissionRejected = null;
        if (req == null) return null;
        if (req.RequesterPid <= 0)
        {
            admissionRejected = new LeaseAdmissionEvaluation
            {
                Ok = false, Code = LeaseAdmissionCodes.ServiceRequiresPid,
                Detail = "service lease requires requesterPid > 0 (attach by pid or port)"
            };
            return null;
        }
        var gpuDevices = ReadGpuDevices();
        LeaseInfo copy;
        lock (_lock)
        {
            var live = LiveForBudgetLocked(nowUtc);
            var admission = LeaseResourceAdmission.Evaluate(req, live, gpuDevices);
            if (!admission.Ok) { admissionRejected = admission; return null; }
            var ttl = Math.Clamp(req.TtlSeconds <= 0 ? DefaultTtlSeconds : req.TtlSeconds, MinTtlSeconds, MaxTtlSeconds);
            var lease = NewLease(req, nowUtc, ttl, state: "active");
            lease.Service = true;
            lease.AutoRenew = true;
            lease.Policy = "soft";
            lease.BeforeAvailableGb = currentAvailableGb;
            lease.AfterAvailableGb = currentAvailableGb;
            lease.AchievedAvailableGb = currentAvailableGb;
            lease.Details = "服务附着（仅观察）：未执行腾挪";
            lease.Relief = new LeaseReliefResult(currentAvailableGb, currentAvailableGb,
                lease.Details, Action: "observe-only", ObserveReason: "service-attach");
            if (admission.Gpu?.GpuIndex is { } resolvedGpu) lease.GpuIndex = resolvedGpu;
            _leases[lease.Id] = lease;
            RecordEvent(LeaseEventTypes.Started, lease, "service_attach", nowUtc);
            copy = Clone(lease);
        }
        InvokeLeaseEvent(copy, "开始");
        return copy;
    }

    /// <summary>
    /// v0.99.0：服务租约维护（供 API 后台循环周期调用）：根进程失活 → 归还（"服务退出"）；
    /// 根存活且 autoRenew → 剩余时间不足 TTL/2 时自动续期一次。
    /// </summary>
    public (int released, int renewed) MaintainServiceLeases(DateTime nowUtc)
    {
        List<LeaseInfo> snapshots;
        lock (_lock)
            snapshots = _leases.Values
                .Where(l => l.State == "active" && l.Service)
                .Select(Clone).ToList();
        int released = 0, renewed = 0;
        foreach (var lease in snapshots)
        {
            bool alive = true;
            if (lease.RequesterPid > 0 && RequesterAlive != null)
            {
                try { alive = RequesterAlive(lease.RequesterPid, lease.RequesterStartTime); }
                catch { alive = true; }   // 判定故障不误杀租约；下一轮再判
            }
            if (!alive)
            {
                if (Release(lease.Id, nowUtc, "服务退出") != null) released++;
                continue;
            }
            if (!lease.AutoRenew) continue;
            int ttl = lease.TtlSeconds > 0 ? lease.TtlSeconds : DefaultTtlSeconds;
            if ((lease.ExpiresUtc - nowUtc).TotalSeconds > ttl / 2.0) continue;
            LeaseInfo? renewedLease = null;
            lock (_lock)
            {
                if (!_leases.TryGetValue(lease.Id, out var live) || live.State != "active" || !live.Service) continue;
                live.ExpiresUtc = nowUtc.AddSeconds(ttl);
                live.RenewCount++;
                renewedLease = Clone(live);
            }
            if (renewedLease != null)
            {
                RecordEvent(LeaseEventTypes.Renewed, renewedLease, "service_auto_renew", nowUtc);
                renewed++;
            }
        }
        return (released, renewed);
    }

    /// <summary>取消排队项：queued → cancelled。不存在/非 queued 返回 null。</summary>
    public LeaseInfo? CancelQueued(string id, DateTime nowUtc)
    {
        LeaseInfo? cancelled;
        lock (_lock)
        {
            if (!_leases.TryGetValue(id, out var lease) || lease.State != "queued") return null;
            lease.State = "cancelled";
            lease.EndUtc = nowUtc;
            lease.WaitedSeconds = Math.Max(0, (nowUtc - (lease.EnqueuedUtc ?? lease.StartUtc)).TotalSeconds);
            _leases.Remove(id);
            _queueRequests.Remove(id);
            ReleaseIdempotencyByLeaseLocked(id);
            cancelled = Clone(lease);
            _queueResults[id] = cancelled;
            AddRecentLocked(lease, "cancelled", nowUtc);
            PruneQueueResultsLocked(nowUtc);
        }
        RecordLedgerTerminal(cancelled, "queue", "cancelled", "queue_cancelled", nowUtc);
        LeaseEvent?.Invoke(cancelled, "排队取消");
        RecordEvent(LeaseEventTypes.QueuedCancelled, cancelled, "queue_cancelled", nowUtc);
        return cancelled;
    }

    /// <summary>
    /// 腾挪失败（v0.93.0：覆盖直连 reserving 与 queued）：reserving|queued → failed，记录原因、写账本并触发事件。
    /// 直连失败触发「失败」（决策日志 lease.failed）；排队/晋升失败保持「排队失败」。
    /// 返回失败快照；非 reserving/queued 返回 null。
    /// </summary>
    public LeaseInfo? FailReservation(string id, string detail, DateTime nowUtc,
        LeaseReliefResult? relief = null, List<LeaseSuspendedProcess>? suspended = null)
    {
        LeaseInfo? failed = null;
        bool wasQueued = false, wasReserving = false;
        lock (_lock)
        {
            if (string.Equals(_reservingId, id, StringComparison.Ordinal)) _reservingId = null;
            if (!_leases.TryGetValue(id, out var lease)) return null;
            if (lease.State != "reserving" && lease.State != "queued") return null;
            wasReserving = lease.State == "reserving";
            wasQueued = lease.EnqueuedUtc != null;
            lease.State = "failed";
            lease.EndUtc = nowUtc;
            lease.Details = detail ?? "";
            if (relief != null) lease.Relief = relief;                 // v0.93.0：失败也保留结构化回滚证据
            if (suspended != null) lease.Suspended = suspended;
            if (wasQueued)
            {
                lease.WaitedSeconds = Math.Max(0, (nowUtc - (lease.EnqueuedUtc ?? lease.StartUtc)).TotalSeconds);
                AddRecentLocked(lease, "failed", nowUtc);
            }
            // 失败不占用幂等键（v0.92.0 语义；v0.93.0 起直连失败也在账本层释放）
            ReleaseIdempotencyByLeaseLocked(id);
            _leases.Remove(id);
            _queueRequests.Remove(id);
            failed = Clone(lease);
            _queueResults[id] = failed;
            PruneQueueResultsLocked(nowUtc);
        }
        RecordLedgerTerminal(failed, wasReserving ? "lease" : "queue", "failed",
            wasReserving ? "relief_failed" : "queue_failed", nowUtc);
        RecordEvent(wasReserving ? LeaseEventTypes.Failed : LeaseEventTypes.QueuedFailed,
            failed, detail ?? "", nowUtc);
        if (wasQueued) LeaseEvent?.Invoke(failed, "排队失败");
        else if (wasReserving) LeaseEvent?.Invoke(failed, "失败");
        return failed;
    }

    /// <summary>排队项的终态快照（超时/取消/失败），供等待方读取。</summary>
    public LeaseInfo? FindQueueResult(string id)
    {
        lock (_lock) return _queueResults.TryGetValue(id, out var l) ? Clone(l) : null;
    }

    /// <summary>最近排队记录（最多 20 条，旧 → 新）。</summary>
    public IReadOnlyList<LeaseQueueHistoryEntry> RecentQueue()
    {
        lock (_lock)
            return _recentQueue.Select(e => new LeaseQueueHistoryEntry
            {
                Id = e.Id, State = e.State, Requester = e.Requester, Project = e.Project,
                Priority = e.Priority, Preemptible = e.Preemptible, Policy = e.Policy,
                TargetAvailableGb = e.TargetAvailableGb, EnqueuedUtc = e.EnqueuedUtc,
                ResolvedUtc = e.ResolvedUtc, WaitedSeconds = e.WaitedSeconds, LeaseId = e.LeaseId
            }).ToList();
    }

    /// <summary>
    /// 让位建议（只读，v0.92.0）：存在排队项时，列出低优先级且 Preemptible=true 的活跃租约。
    /// **绝不自动释放**——只是告诉调用方/用户"若愿意，可让谁让位"。
    /// </summary>
    public IReadOnlyList<LeaseInfo> YieldSuggestions(DateTime nowUtc)
    {
        ExpireQueued(nowUtc);
        lock (_lock)
        {
            LeaseInfo? head = null;
            foreach (var l in _leases.Values)
            {
                if (l.State != "queued") continue;
                if (head == null || LeaseQueuePolicy.CompareQueueEntries(l, head) < 0) head = l;
            }
            if (head == null) return Array.Empty<LeaseInfo>();
            return _leases.Values
                .Where(l => l.State == "active" && l.Preemptible && l.Priority < head.Priority)
                .OrderBy(l => l.Priority).ThenBy(l => l.StartUtc)
                .Select(Clone).ToList();
        }
    }

    private void AddRecentLocked(LeaseInfo lease, string state, DateTime resolvedUtc)
    {
        var enq = lease.EnqueuedUtc ?? lease.StartUtc;
        double waited = lease.WaitedSeconds > 0 ? lease.WaitedSeconds
            : Math.Max(0, (resolvedUtc - enq).TotalSeconds);
        _recentQueue.Add(new LeaseQueueHistoryEntry
        {
            Id = lease.Id, State = state, Requester = lease.Requester, Project = lease.Project,
            Priority = lease.Priority, Preemptible = lease.Preemptible, Policy = lease.Policy,
            TargetAvailableGb = lease.TargetAvailableGb, EnqueuedUtc = enq,
            ResolvedUtc = resolvedUtc, WaitedSeconds = waited,
            LeaseId = state == "granted" ? lease.Id : null
        });
        while (_recentQueue.Count > LeaseQueuePolicy.RecentQueueCapacity) _recentQueue.RemoveAt(0);
    }

    private void PruneQueueResultsLocked(DateTime nowUtc)
    {
        foreach (var kv in _queueResults.ToList())
        {
            var end = kv.Value.EndUtc ?? kv.Value.StartUtc;
            if ((nowUtc - end).TotalMinutes > 10) _queueResults.Remove(kv.Key);
        }
        while (_queueResults.Count > 256)
        {
            var oldest = _queueResults.OrderBy(kv => kv.Value.EndUtc ?? kv.Value.StartUtc).First();
            _queueResults.Remove(oldest.Key);
        }
    }

    // ================= v0.92.0：幂等键 =================

    /// <summary>
    /// 查询/占位幂等键（锁内原子）：新 key → New（已占位，调用方创建租约后 Bind）；
    /// 同 key 同指纹 → Replay（返回租约当前/终态快照 + IdempotentReplay=true）；
    /// 同 key 不同指纹 → Conflict；同 key 另一请求尚在创建 → Pending。
    /// </summary>
    public IdempotencyClaim BeginIdempotent(string key, string fingerprint, DateTime nowUtc)
    {
        // 先把已到期的租约收尾：否则重放会看到"过期但仍是 active"的快照。
        CheckExpirations(nowUtc);
        lock (_lock)
        {
            PruneIdempotencyLocked(nowUtc);
            if (_idempotency.TryGetValue(key, out var rec))
            {
                if (!string.Equals(rec.Fingerprint, fingerprint, StringComparison.Ordinal))
                    return new IdempotencyClaim(IdempotencyClaimStatus.Conflict, rec.LeaseId, null);
                if (string.IsNullOrEmpty(rec.LeaseId))
                    return new IdempotencyClaim(IdempotencyClaimStatus.Pending, null, null);
                LeaseInfo? snap = null;
                if (_leases.TryGetValue(rec.LeaseId!, out var live)) snap = Clone(live);
                else if (rec.TerminalSnapshot != null) snap = Clone(rec.TerminalSnapshot);
                if (snap == null)
                {
                    // 记录指向的租约已不可得（例如进程重启/被清理）：释放后按新请求处理。
                    _idempotency.Remove(key);
                }
                else
                {
                    snap.IdempotentReplay = true;
                    return new IdempotencyClaim(IdempotencyClaimStatus.Replay, rec.LeaseId, snap);
                }
            }
            _idempotency[key] = new IdempotencyRecord
            {
                Key = key, Fingerprint = fingerprint, LeaseId = null,
                CreatedUtc = nowUtc,
                ExpiresUtc = nowUtc.AddHours(LeaseQueuePolicy.IdempotencyRetentionHours)
            };
            PruneIdempotencyLocked(nowUtc);
            return new IdempotencyClaim(IdempotencyClaimStatus.New, null, null);
        }
    }

    /// <summary>把占位绑定到实际租约 id（重放时据此查当前快照）。</summary>
    public void BindIdempotent(string key, string leaseId, DateTime nowUtc)
    {
        lock (_lock)
        {
            if (!_idempotency.TryGetValue(key, out var rec)) return;
            rec.LeaseId = leaseId;
            rec.ExpiresUtc = nowUtc.AddHours(LeaseQueuePolicy.IdempotencyRetentionHours);
        }
    }

    /// <summary>释放幂等占位（创建失败/未排队/被拒时调用；超时/取消/失败在终态路径内部已释放）。</summary>
    public void ForgetIdempotent(string key)
    {
        lock (_lock) _idempotency.Remove(key);
    }

    /// <summary>排队项超时/取消/失败：不占用 key（客户端可用同 key 重试）。</summary>
    private void ReleaseIdempotencyByLeaseLocked(string leaseId)
    {
        foreach (var kv in _idempotency.ToList())
            if (string.Equals(kv.Value.LeaseId, leaseId, StringComparison.Ordinal))
                _idempotency.Remove(kv.Key);
    }

    /// <summary>active 租约归还/过期时保留终态快照：幂等重放返回的是终态而不是伪造 active。</summary>
    private void CaptureTerminalForIdempotencyLocked(LeaseInfo lease)
    {
        LeaseInfo? snap = null;
        foreach (var rec in _idempotency.Values)
        {
            if (!string.Equals(rec.LeaseId, lease.Id, StringComparison.Ordinal)) continue;
            snap ??= Clone(lease);
            rec.TerminalSnapshot = snap;
        }
    }

    private void PruneIdempotencyLocked(DateTime nowUtc)
    {
        foreach (var kv in _idempotency.ToList())
            if (nowUtc >= kv.Value.ExpiresUtc) _idempotency.Remove(kv.Key);
        while (_idempotency.Count > LeaseQueuePolicy.MaxIdempotencyEntries)
        {
            var oldest = _idempotency.Values.OrderBy(r => r.CreatedUtc).First();
            _idempotency.Remove(oldest.Key);
        }
    }

    /// <summary>归还（主动 DELETE）。id 不存在或不是 active 返回 null。</summary>
    public LeaseInfo? Release(string id, DateTime nowUtc, string reason = "归还")
    {
        LeaseInfo? done;
        lock (_lock)
        {
            if (!_leases.TryGetValue(id, out var lease) || lease.State != "active") return null;
            lease.State = "released";
            lease.EndUtc = nowUtc;
            _leases.Remove(id);
            done = lease;
        }
        // v0.99.0：自定义释放原因（服务退出/服务失活等）写入账本 endReason；默认归还保持 "released" 兼容。
        var endReason = string.IsNullOrWhiteSpace(reason) || reason == "归还" ? "released" : reason;
        FinishLease(done, reason, "released", endReason, nowUtc);
        return done;
    }

    /// <summary>
    /// 续期（v0.23.0）。长任务跑过 TTL 时，原行为是到期即恢复所有挂起进程——
    /// **正好在任务吃满内存的时候**把内存还给别人。Renew 让调用方把占用延长到任务结束。
    ///
    /// 返回 (null, expired: true) 表示"已经过期"：此时管理员已经走完恢复流程，
    /// 调用方只能重新申请（API 映射 410，与 404 的"id 不对"区分开）。
    /// </summary>
    public (LeaseInfo? lease, bool expired) Renew(string id, int ttlSeconds, DateTime nowUtc)
    {
        LeaseInfo? justExpired = null;
        lock (_lock)
        {
            if (!_leases.TryGetValue(id, out var lease)) return (null, false);
            if (lease.State != "active") return (null, false);

            if (nowUtc >= lease.ExpiresUtc)
            {
                lease.State = "expired";
                lease.EndUtc = nowUtc;
                _leases.Remove(id);
                justExpired = lease;
            }
            else
            {
                var ttl = Math.Clamp(ttlSeconds <= 0 ? DefaultTtlSeconds : ttlSeconds, MinTtlSeconds, MaxTtlSeconds);
                lease.ExpiresUtc = nowUtc.AddSeconds(ttl);
                lease.RenewCount++;
                RecordEvent(LeaseEventTypes.Renewed, lease, "renewed", nowUtc);
                return (Clone(lease), false);
            }
        }
        // 锁外恢复：与 Current() 同一套收尾（先同步恢复挂起进程，再刷新终态快照/账本/事件）
        FinishLease(justExpired!, "过期", "expired", "expired", nowUtc);
        return (null, true);
    }

    /// <summary>
    /// 占用期守护：可用内存跌破某租约授予值 - 1GB → 该租约告警一次（v0.60.0：每租约独立）。
    /// 返回本次新触发的告警（调用方负责合并展示，避免多租约同时告警刷屏）。
    /// </summary>
    public IReadOnlyList<LeaseInfo> CheckGuard(SystemMemoryInfo mem, DateTime nowUtc)
    {
        CheckExpirations(nowUtc);
        double availGb = mem.AvailablePhysicalBytes / 1073741824.0;
        var alerts = new List<LeaseInfo>();
        lock (_lock)
        {
            foreach (var lease in _leases.Values)
            {
                if (lease.State != "active" || lease.GuardAlerted) continue;
                if (availGb >= lease.AfterAvailableGb - GuardErosionGb) continue;
                lease.GuardAlerted = true;
                var copy = Clone(lease);
                copy.Details = $"租约被侵蚀：可用 {availGb:F1} GB < 授予下限 {lease.AfterAvailableGb - GuardErosionGb:F1} GB";
                alerts.Add(copy);
            }
        }
        foreach (var a in alerts)
        {
            LeaseEvent?.Invoke(a, "守护告警");
            RecordEvent(LeaseEventTypes.GuardAlert, a, a.Details, nowUtc);
        }
        return alerts;
    }

    private static LeaseInfo Clone(LeaseInfo s) => new()
    {
        Id = s.Id, TargetAvailableGb = s.TargetAvailableGb, AchievedAvailableGb = s.AchievedAvailableGb,
        BeforeAvailableGb = s.BeforeAvailableGb, AfterAvailableGb = s.AfterAvailableGb,
        StartUtc = s.StartUtc, ExpiresUtc = s.ExpiresUtc, State = s.State,
        Requester = s.Requester, RequesterPid = s.RequesterPid,
        RequesterStartTime = s.RequesterStartTime, Details = s.Details, EndUtc = s.EndUtc,
        Policy = s.Policy, RenewCount = s.RenewCount,
        Priority = s.Priority, Project = s.Project, TaskId = s.TaskId, Preemptible = s.Preemptible,
        Domain = s.Domain, CpuPercent = s.CpuPercent, GpuVramMb = s.GpuVramMb, GpuMode = s.GpuMode,
        GpuIndex = s.GpuIndex, MaxMemoryMb = s.MaxMemoryMb, AutoRenew = s.AutoRenew, Service = s.Service,
        Protection = s.Protection?.ToList() ?? new List<LeaseProtectionBasis>(),
        Relief = s.Relief,
        Plan = ClonePlanLink(s.Plan),
        Budget = s.Budget == null ? null : LeaseBudgetPolicy.CloneEvaluation(s.Budget),
        EnqueuedUtc = s.EnqueuedUtc, QueueDeadlineUtc = s.QueueDeadlineUtc,
        QueueTimeoutSeconds = s.QueueTimeoutSeconds, WaitedSeconds = s.WaitedSeconds,
        QueuePosition = s.QueuePosition, IdempotencyKey = s.IdempotencyKey,
        IdempotentReplay = s.IdempotentReplay, TtlSeconds = s.TtlSeconds,
        GuardAlerted = s.GuardAlerted,
        // 深拷贝：归还/过期事件里恢复流程会改写 Restored/RestoreNote/Outcome，
        // 如果共享同一个 list，API 返回的副本就看不到这些结果（v0.8.0 实测踩到：日志说恢复 8，接口说 0）
        Suspended = s.Suspended.Select(x => new LeaseSuspendedProcess
        {
            Pid = x.Pid, StartTime = x.StartTime, Name = x.Name,
            PrivateBytes = x.PrivateBytes, Restored = x.Restored, RestoreNote = x.RestoreNote,
            Outcome = x.Outcome
        }).ToList()
    };
}

/// <summary>租约 API 令牌的存取（明文落盘 lease-token.txt；仅本机可用，权限即用户目录）。</summary>
public static class LeaseTokenStore
{
    public static string PathFor(string dataDir) => Path.Combine(dataDir, "lease-token.txt");

    /// <summary>只读已有令牌（v0.70.0）：未开启租约 API 时不要在启动阶段凭白生成凭证文件；不存在返回 ""。</summary>
    public static string ReadExisting(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            if (!File.Exists(path)) return "";
            var t = File.ReadAllText(path).Trim();
            return t.Length >= 16 ? t : "";
        }
        catch { return ""; }
    }

    public static string LoadOrCreate(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            if (File.Exists(path))
            {
                var t = File.ReadAllText(path).Trim();
                if (t.Length >= 16) return t;
            }
            return Regenerate(dataDir);
        }
        catch { return Guid.NewGuid().ToString("N"); }
    }

    public static string Regenerate(string dataDir)
    {
        var token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")[..8];
        try { File.WriteAllText(PathFor(dataDir), token); } catch { }
        return token;
    }
}
