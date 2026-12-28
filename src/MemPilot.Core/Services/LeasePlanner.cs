using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>plan 里一个"将会被挂起"的进程（只读快照，不动作）。</summary>
public sealed class LeasePlanSuspend
{
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public long PrivateBytes { get; set; }
}

/// <summary>
/// 被安全边界挡住的进程统计（v0.23.0）。
/// 存在的意义：让"L4 永不自动 / Unknown 永不自动"从 README 里的一句话变成调用方看得见的数字。
/// </summary>
public sealed class LeasePlanExcluded
{
    public int Total { get; set; }
    public Dictionary<string, int> ByReason { get; set; } = new();
}

/// <summary>
/// 被排除的进程统计。
/// 与 <see cref="LeasePlanExcluded"/> 刻意分开：这个是"别动"，不是"安全边界挡住了"。
/// 混在一起会让 agent 误判成"这些进程有风险"。
///
/// `DefaultCount` 与 `CallerCount` 分开报，是因为默认排除（网络基础设施）会自己生效——
/// 调用方没传 denyNames 也会看到非零的 total，不拆开就没法解释这个数字。
/// </summary>
public sealed class LeasePlanDenied
{
    public int Total { get; set; }
    public List<string> Names { get; set; } = new();
    /// <summary>来自内置名单（挂起即断网：代理/VPN 内核等）。</summary>
    public int DefaultCount { get; set; }
    /// <summary>来自调用方 denyNames。</summary>
    public int CallerCount { get; set; }
}

/// <summary>
/// 零动作预演结果（`POST /api/plan`）。
///
/// 为什么需要：agent 在起一个 12GB 任务之前想知道"能不能拿到"，而现在唯一的办法是真申请——
/// 真申请会真的挂起进程。plan 只读快照、只跑纯函数，不调用任何处置原语。
///
/// 诚实性约束：soft 策略下 trim/purge 的实际收益不可预测，所以 ProjectedAvailableGb 只报**下界**
/// （= 当前可用），并用 ProjectionBasis 告诉调用方这个数字是怎么来的。
/// </summary>
public sealed class LeasePlan
{
    public double TargetAvailableGb { get; set; }
    /// <summary>整机实测可用物理内存水位（不是独占分配，也不是上界）。</summary>
    public double CurrentAvailableGb { get; set; }
    /// <summary>预计可用：current-only 时等于当前水位（下界）；hard-upper-bound 时是当前 + 计划挂起私有提交的上界估计。</summary>
    public double ProjectedAvailableGb { get; set; }
    /// <summary>对 ProjectedAvailableGb 的缺口（max(0, target - projected)）；不是对当前水位的缺口。</summary>
    public double ShortfallGb { get; set; }
    public bool Feasible { get; set; }
    public string Policy { get; set; } = "soft";
    /// <summary>
    /// `hard-upper-bound`：projected = 当前 + 将要挂起的私有提交合计（乐观上界，实际释放 ≤ 此值）。
    /// `current-only`：不动任何进程就有这么多（soft 的下界，或 hard 已达标）。
    /// </summary>
    public string ProjectionBasis { get; set; } = "current-only";
    /// <summary>快照年龄（秒）。plan 基于上一次 tick 的进程快照，不是实时枚举——过期的快照会低估可用量。</summary>
    public double SnapshotAgeSeconds { get; set; }
    public List<LeasePlanSuspend> WouldSuspend { get; set; } = new();
    public LeasePlanExcluded Excluded { get; set; } = new();
    public LeasePlanDenied Denied { get; set; } = new();
    /// <summary>
    /// CPU/IO 采样是否已预热（v0.23.0）。首次枚举没有上一次的 CPU 时间基线，
    /// 会把大量进程算成"正在干活"（真机：inUse 从 1 涨到 62），于是 plan 报"什么都腾不出来"。
    /// false 时调用方应**稍后重试**，而不是据此判断机器没余量。
    /// </summary>
    public bool SamplingWarm { get; set; } = true;
    /// <summary>
    /// 保护依据（v0.69.0，匿名）：每条活跃租约的根身份状态与保护数量，加本次请求根。
    /// 预演与控制台/MCP 读同一快照下同一份依据；不含进程名或路径。
    /// </summary>
    public List<LeaseProtectionBasis> Protection { get; set; } = new();
    /// <summary>v0.93.0：预演 id（12 hex），可随 POST /api/lease 的 planId 携带以关联验证链。</summary>
    public string PlanId { get; set; } = "";
    /// <summary>v0.93.0：预演生成时刻（UTC）。</summary>
    public DateTime GeneratedUtc { get; set; }
    /// <summary>v0.93.0：项目/应用预算评估（未配置预算为 null；不改变 feasible 语义）。</summary>
    public LeaseBudgetEvaluation? Budget { get; set; }
    /// <summary>v0.99.0：CPU/GPU 资源准入评估（未请求相关资源时为 null 或 Ok；不满足时 Feasible=false）。</summary>
    public LeaseAdmissionEvaluation? Admission { get; set; }
    /// <summary>v0.99.0：仅内存预演是否可行（未合并资源准入前的原始结论）。</summary>
    public bool MemoryFeasible { get; set; }
}

/// <summary>
/// 租约预演（v0.23.0 MCP/agent 接入）：复用调度器的候选选择，不做任何动作。
///
/// 为什么单独一个类而不是塞进 LeaseManager：LeaseManager 是状态机（有账本、有锁、有恢复钩子），
/// plan 是无状态纯函数。混进去会让"预演"有机会碰到真实状态——那就不再是零动作了。
/// </summary>
public static class LeasePlanner
{
    private static readonly HashSet<int> EmptyAudio = new();
    private const double Gb = 1073741824.0;

    /// <remarks>
    /// 参数已到 11 个：下次再扩字段时应改成 input record（LeasePlanInput），
    /// 这次不动是为了让本次 diff 只包含功能改动。
    /// </remarks>
    public static LeasePlan Build(
        IEnumerable<ProcessInfo>? procs, int foregroundPid, IReadOnlySet<int>? audioPids,
        DateTime now, double targetAvailableGb, LeasePolicy policy, double currentAvailableGb,
        double snapshotAgeSeconds, IReadOnlySet<int>? excludedPids = null,
        IEnumerable<string>? denyNames = null, bool samplingWarm = true,
        // v0.57.0：与实际执行同口径的判定输入。此前 plan 不传这些，于是
        // wouldSuspend 可能列出真正执行时不会被挂起的进程，excluded.byReason 也无法解释。
        bool gameActive = false, bool aiActive = false,
        Func<string, long>? lastPostTrimBytes = null,
        IReadOnlySet<string>? todayActiveNames = null,
        int minAgeSeconds = (int)TrimSelection.MinAgeSeconds,
        IReadOnlyCollection<string>? whitelist = null,
        IEnumerable<LeaseInfo>? activeLeases = null,
        int extraRequesterPid = 0,
        DateTime? extraRequesterStartTime = null,
        Func<ProcessInfo, int>? priorityOf = null,
        IReadOnlyList<PolicyRule>? pressureRules = null,
        IReadOnlyDictionary<int, string>? projectByPid = null)
    {
        var plan = new LeasePlan
        {
            TargetAvailableGb = Math.Round(Math.Max(0, targetAvailableGb), 2),
            CurrentAvailableGb = Math.Round(Math.Max(0, currentAvailableGb), 2),
            Policy = policy == LeasePolicy.Hard ? "hard" : "soft",
            // -1 = 还没有进程快照（刚启动）。保留负值，别钳成 0 —— 0 会被误读成"刚刚枚举过"。
            SnapshotAgeSeconds = snapshotAgeSeconds < 0 ? -1 : Math.Round(snapshotAgeSeconds, 1),
            SamplingWarm = samplingWarm,
        };

        var list = procs as IList<ProcessInfo> ?? procs?.ToList() ?? new List<ProcessInfo>();
        var audio = audioPids ?? EmptyAudio;

        // 默认排除（挂起即断网）与调用方点名的分开记，plan 才能解释"你没传也非零"
        var defaultDeny = new HashSet<string>(LeaseHardPlanner.DefaultDenyNames, StringComparer.OrdinalIgnoreCase);
        var callerDeny = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (denyNames != null)
            foreach (var n in denyNames)
                if (!string.IsNullOrWhiteSpace(n))
                {
                    var trimmed = n.Trim();
                    if (!defaultDeny.Contains(trimmed)) callerDeny.Add(trimmed);
                }

        // 被安全边界挡住多少：这是"excluded.byReason.unknown > 0"能成为可见证据的地方
        var byReason = new Dictionary<string, int>();
        var deniedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int defaultDenied = 0, callerDenied = 0;
        foreach (var p in list)
        {
            // v0.40.1：**先**统计网络基础设施。
            //
            // 为什么顺序重要：DisposalGuard 现在会把代理/VPN 内核直接拒掉
            // （Reason=NetworkInfra），于是下面 ExplainUnsafe 会先返回 Category 拒绝，
            // 走不到 defaultDenied 统计——denied.total 变成 0，失去"为什么预演会缺口"的解释力。
            // 这里提前判一次，保证统计口径不变。
            if (!string.IsNullOrEmpty(p.Name) && defaultDeny.Contains(p.Name))
            {
                defaultDenied++;
                deniedNames.Add(p.Name);
                continue;
            }

            var reject = TrimSelection.ExplainUnsafe(p, foregroundPid, audio, now, excludedPids,
                gameActive, lastPostTrimBytes, aiActive, todayActiveNames, minAgeSeconds, whitelist);
            if (reject != TrimSelection.TrimReject.None)
            {
                var key = ReasonKey(reject);
                byReason[key] = byReason.TryGetValue(key, out var n) ? n + 1 : 1;
                continue;
            }
            // 只统计"本来是候选、被排除的"——这样数字才有解释力
            if (string.IsNullOrEmpty(p.Name)) continue;
            if (callerDeny.Contains(p.Name))
            {
                callerDenied++;
                deniedNames.Add(p.Name);
            }
        }
        plan.Excluded = new LeasePlanExcluded { Total = byReason.Values.Sum(), ByReason = byReason };
        plan.Denied = new LeasePlanDenied
        {
            Total = defaultDenied + callerDenied,
            Names = deniedNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            DefaultCount = defaultDenied,
            CallerCount = callerDenied
        };

        double projected = Math.Max(0, currentAvailableGb);

        if (policy == LeasePolicy.Hard && targetAvailableGb > currentAvailableGb)
        {
            long needBytes = (long)((targetAvailableGb - currentAvailableGb) * Gb);
            // v0.68.0（Q03）：候选选择与 Excluded 统计使用**同一份上下文**。
            // 旧实现重选候选时丢了 game/AI/today/minAge，同一快照里"被排除 5 个、预测挂起 1 个"。
            var candidates = LeaseHardPlanner.PickSuspendCandidates(list, foregroundPid, audio, now,
                excludedPids, denyNames,
                gameActive: gameActive, aiActive: aiActive,
                lastPostTrimBytes: lastPostTrimBytes,
                todayActiveNames: todayActiveNames,
                minAgeSeconds: minAgeSeconds,
                whitelist: whitelist,
                priorityOf: priorityOf,
                pressureRules: pressureRules,
                projectByPid: projectByPid);
            var picked = LeaseHardPlanner.TakeForShortfall(candidates, needBytes);
            foreach (var p in picked)
            {
                long priv = Math.Max(0, p.Memory.PrivateBytes);
                plan.WouldSuspend.Add(new LeasePlanSuspend { Pid = p.Pid, Name = p.Name, PrivateBytes = priv });
                projected += priv / Gb;
            }
            plan.ProjectionBasis = "hard-upper-bound";
        }

        plan.ProjectedAvailableGb = Math.Round(projected, 2);
        plan.ShortfallGb = Math.Round(Math.Max(0, targetAvailableGb - plan.ProjectedAvailableGb), 2);
        plan.Feasible = plan.ProjectedAvailableGb >= targetAvailableGb - 1e-9;
        plan.MemoryFeasible = plan.Feasible;
        // v0.69.0（A03）：匿名保护依据（与 MainViewModel 的排除集同一算法）。
        plan.Protection = LeaseProtection.Compute(
            list as IReadOnlyList<ProcessInfo> ?? list.ToList(), activeLeases,
            extraRoot: extraRequesterPid,
            extraRootStartTime: extraRequesterStartTime,
            extraLeaseId: "request",
            extraPriority: 0).Basis;
        return plan;
    }

    /// <summary>拒绝原因的稳定英文 key（对外 JSON 用，不随界面语言变）。</summary>
    public static string ReasonKey(TrimSelection.TrimReject reject) => reject switch
    {
        TrimSelection.TrimReject.Caller => "caller",
        TrimSelection.TrimReject.Self => "self",
        TrimSelection.TrimReject.Protected => "protected",
        TrimSelection.TrimReject.Category => "category",
        TrimSelection.TrimReject.Workload => "workload",
        TrimSelection.TrimReject.InUse => "inUse",
        _ => "invalid",
    };
}
