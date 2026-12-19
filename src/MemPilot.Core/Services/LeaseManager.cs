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
    /// </summary>
    public int Priority { get; set; } = 50;

    /// <summary>项目名（v0.60.0，可空）。自家程序声明归属；第三方程序由项目账本推断。</summary>
    public string? Project { get; set; }

    /// <summary>
    /// 是否愿意在资源紧张时让位（v0.60.0 记录，v0.62 消费）。
    /// 默认 true；自动预留固定为低优先级且可让位。真正的处置永远要用户确认。
    /// </summary>
    public bool Preemptible { get; set; } = true;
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
    /// <summary>是否可让位（v0.60.0）。</summary>
    public bool Preemptible { get; set; } = true;

    /// <summary>
    /// 本租约是否已经发过守护告警（v0.60.0：每个租约各自记账）。
    /// 内部状态，不进 API 响应。
    /// </summary>
    [JsonIgnore]
    public bool GuardAlerted { get; set; }
}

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
    IReadOnlyList<LeaseProtectionBasis>? Protection = null);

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
    /// <summary>活跃/占位中的租约，key = id（v0.60.0：单槽 → 账本）。</summary>
    private readonly Dictionary<string, LeaseInfo> _leases = new(StringComparer.Ordinal);
    /// <summary>正在执行腾挪的租约 id（同一时刻只允许一个 relief：它操作的是全局内存）。</summary>
    private string? _reservingId;

    /// <summary>授予时承诺的"可用内存下限"——守护线 = AfterGb（实测值）- 1GB。</summary>
    public const double GuardErosionGb = 1.0;
    public const int MaxTtlSeconds = 24 * 3600;
    public const int DefaultTtlSeconds = 3600;

    /// <summary>租约事件（开始/结束/守护告警），由调用方接决策日志与横幅。</summary>
    public event Action<LeaseInfo, string>? LeaseEvent;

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
        foreach (var l in expired) FinishLease(l, "过期");
    }

    /// <summary>统一收尾：先同步恢复挂起的进程，再发事件（顺序很重要，见 RestoreHook 注释）。</summary>
    private void FinishLease(LeaseInfo lease, string ev)
    {
        try { RestoreHook?.Invoke(lease); } catch { }
        LeaseEvent?.Invoke(lease, ev);
    }

    /// <summary>直接授予一个租约（不占位；v0.60.0 起可多个并存）。</summary>
    public LeaseInfo? Acquire(LeaseRequest req, LeaseReliefResult relief, DateTime nowUtc,
        LeasePolicy policy = LeasePolicy.Soft, List<LeaseSuspendedProcess>? suspended = null)
    {
        if (req == null) return null;
        lock (_lock)
        {
            var ttl = Math.Clamp(req.TtlSeconds <= 0 ? DefaultTtlSeconds : req.TtlSeconds, 30, MaxTtlSeconds);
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
            LeaseEvent?.Invoke(lease, "开始");
            return lease;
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
        Preemptible = req.Preemptible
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

    /// <summary>
    /// 占位式申请（v0.9.0 修并发泄漏）：先原子占位，再让调用方去执行腾挪，最后回填结果。
    /// 旧实现是「检查 null → 执行 relief → Acquire」，两个并发 POST 都能通过检查，
    /// 第二个 Acquire 返回 null 但它的 relief 已经挂起了进程 → 那批进程不在任何账本里，永不恢复。
    /// </summary>
    public LeaseInfo? TryReserve(LeaseRequest req, DateTime nowUtc)
    {
        lock (_lock)
        {
            // 多租约（v0.60.0）：已有租约不阻止新租约授予；只有"另一个腾挪正在执行"才占位失败，
            // 因为 relief 操作的是全局内存（清 standby/压缩/挂起），并发执行会互相抢目标。
            if (_reservingId != null) return null;
            var ttl = Math.Clamp(req.TtlSeconds <= 0 ? DefaultTtlSeconds : req.TtlSeconds, 30, MaxTtlSeconds);
            var lease = NewLease(req, nowUtc, ttl, state: "reserving");
            lease.Details = "腾挪中…";
            _leases[lease.Id] = lease;
            _reservingId = lease.Id;
            return lease;
        }
    }

    /// <summary>腾挪完成，回填实测结果并转 active。</summary>
    public LeaseInfo? CompleteReservation(string id, LeaseReliefResult relief, DateTime nowUtc,
        LeasePolicy policy, List<LeaseSuspendedProcess>? suspended)
    {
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
            LeaseEvent?.Invoke(lease, "开始");
            return lease;
        }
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
        FinishLease(done, reason);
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
                var ttl = Math.Clamp(ttlSeconds <= 0 ? DefaultTtlSeconds : ttlSeconds, 30, MaxTtlSeconds);
                lease.ExpiresUtc = nowUtc.AddSeconds(ttl);
                lease.RenewCount++;
                return (lease, false);
            }
        }
        // 锁外恢复：与 Current() 同一套收尾（先同步恢复挂起进程，再发事件）
        FinishLease(justExpired!, "过期");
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
        foreach (var a in alerts) LeaseEvent?.Invoke(a, "守护告警");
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
        Priority = s.Priority, Project = s.Project, Preemptible = s.Preemptible,
        Protection = s.Protection?.ToList() ?? new List<LeaseProtectionBasis>(),
        GuardAlerted = s.GuardAlerted,
        // 深拷贝：归还/过期事件里恢复流程会改写 Restored/RestoreNote，
        // 如果共享同一个 list，API 返回的副本就看不到这些结果（v0.8.0 实测踩到：日志说恢复 8，接口说 0）
        Suspended = s.Suspended.Select(x => new LeaseSuspendedProcess
        {
            Pid = x.Pid, StartTime = x.StartTime, Name = x.Name,
            PrivateBytes = x.PrivateBytes, Restored = x.Restored, RestoreNote = x.RestoreNote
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
