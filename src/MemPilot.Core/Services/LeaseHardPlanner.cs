using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>硬租约策略：soft 只压缩；hard 允许在"安全子集"里挂起进程（可恢复）。</summary>
public enum LeasePolicy
{
    Soft,
    Hard,
}

/// <summary>一次硬租约里被挂起的进程（归还时逐个恢复；PID+StartTime 防复用）。</summary>
public sealed class LeaseSuspendedProcess
{
    public int Pid { get; set; }
    public DateTime StartTime { get; set; }
    public string Name { get; set; } = "";
    public long PrivateBytes { get; set; }
    public bool Restored { get; set; }
    public string RestoreNote { get; set; } = "";
    /// <summary>
    /// v0.93.0 恢复结果稳定分类：pending（未恢复/活跃中）/ restored（已恢复）/ exited（进程已退出，中性）/
    /// failed（恢复失败或不可读）。旧数据为空时由 LeaseVerification 回退到 Restored。
    /// </summary>
    public string Outcome { get; set; } = "pending";
}

/// <summary>
/// 硬租约的挂起选择与恢复编排（v0.8.0 M2，纯函数 + 状态）。
///
/// 为什么需要：软租约（压缩工作集）只能把页面挪到页面文件，对"提交内存"和"真的需要物理内存"的
/// 大任务帮不上——实测压缩后提交余量不变。硬租约用 L2 挂起真正冻结进程并让出物理内存，
/// 归还时再恢复，这是"给工作让路"最直接的兑现方式。
///
/// 安全边界（比软租约更严）：只在 TrimSelection 的安全子集里挑；额外要求"足够闲"——
/// 无窗口 或 空闲 ≥10 分钟，避免挂起用户正在看但没在操作的程序。用户明确不要工作进程被回收，
/// 所以 Work/AI/娱乐用途、游戏、前台、发声、受保护的进程一律不进候选。
/// </summary>
public static class LeaseHardPlanner
{
    /// <summary>挂起的额外门槛：空闲至少这么久（配合"无窗口或已空闲"双条件）。</summary>
    public const double MinIdleMinutes = 10;

    /// <summary>
    /// 从当前快照挑出可挂起的候选，按可释放提交内存降序排列。
    /// 返回的列表供调用方按目标额度截断后实际挂起。
    /// <paramref name="excludedPids"/>：调用方自身及其子树（v0.23.0 硬不变式）。
    /// <paramref name="denyNames"/>：调用方点名的进程（精确名、忽略大小写）——这是**偏好**不是
    /// 安全规则，所以作用在候选集上，不进 TrimSelection。
    ///
    /// v0.68.0（Q03）：补齐游戏/AI/今日活跃/生长迟滞/最小年龄参数。旧实现只走默认的 IsSafe，
    /// 于是"排除统计"用的上下文与"候选入选"用的上下文不同：同一快照里被排除的进程
    /// 仍可能被预测为可挂起（预演对客户端撒谎），实际执行时又被 L2 网关拒绝。
    /// 调用方（LeasePlanner / ExecuteLeaseRelief）必须传与执行端一致的上下文。
    /// </summary>
    public static List<ProcessInfo> PickSuspendCandidates(
        IEnumerable<ProcessInfo> procs, int foregroundPid, IReadOnlySet<int> audioPids, DateTime now,
        IReadOnlySet<int>? excludedPids = null, IEnumerable<string>? denyNames = null,
        bool gameActive = false, bool aiActive = false,
        Func<string, long>? lastPostTrimBytes = null,
        IReadOnlySet<string>? todayActiveNames = null,
        int minAgeSeconds = (int)TrimSelection.MinAgeSeconds,
        IReadOnlyCollection<string>? whitelist = null,
        Func<ProcessInfo, int>? priorityOf = null,
        IReadOnlyList<PolicyRule>? pressureRules = null,
        IReadOnlyDictionary<int, string>? projectByPid = null,
        bool legacyCloseEnabled = false)
    {
        var result = new List<ProcessInfo>();
        if (procs == null) return result;
        var priorityByPid = new Dictionary<int, int>();
        // 默认名单（挂起即断网的那一类）总是生效，再并入调用方点名的
        var deny = MergeDenyNames(denyNames);
        // v0.68.0：用 **L2Suspend** 语义判定，而不是 L1Trim 的布尔投影。
        // 游戏/AI 活跃、多进程应用等在 L2 下必须拒绝；用 L1 会选出"实际执行时会被拒"的候选。
        var ctx = new DisposalContext
        {
            ForegroundPid = foregroundPid,
            AudioPids = audioPids ?? new HashSet<int>(),
            Whitelist = whitelist ?? Array.Empty<string>(),
            LeaseExcludedPids = excludedPids,
            GameActive = gameActive,
            AiActive = aiActive,
            MinAgeSeconds = minAgeSeconds,
            Now = now,
            LastPostTrimBytes = lastPostTrimBytes == null ? null : x => lastPostTrimBytes(x.Name),
            TodayActiveNames = todayActiveNames,
        };

        foreach (var p in procs)
        {
            var verdict = DisposalGuard.Check(p, DisposalKind.L2Suspend, ctx);
            if (!verdict.Allowed) continue;
            if (!string.IsNullOrEmpty(p.Name) && deny.Contains(p.Name)) continue;
            // 额外：必须"足够闲"——无窗口，或已空闲 ≥ MinIdleMinutes
            bool idle = !p.HasVisibleWindow || p.IdleMinutes >= MinIdleMinutes;
            if (!idle) continue;
            // v0.100.0：统一压力规划器（三域/默认排除/动作矩阵；inherit 保持既有行为）。
            var decision = ResourcePolicyReliefPlanner.Resolve(p, pressureRules, projectByPid,
                foregroundPid, excludedPids, legacyCloseEnabled);
            if (!decision.AllowSuspend) continue;
            priorityByPid[p.Pid] = decision.Priority;
            result.Add(p);
        }

        // v0.99.0：安全边界过滤后按有效优先级升序（低优先级先让出），同优先级按可回收提交降序、再按空闲度降序。
        return result
            .OrderBy(p => priorityOf?.Invoke(p)
                          ?? (priorityByPid.TryGetValue(p.Pid, out var pr) ? pr : LeasePriorityPolicy.Default))
            .ThenByDescending(p => p.Memory.PrivateBytes)
            .ThenByDescending(p => p.IdleMinutes)
            .ToList();
    }

    /// <summary>单次硬租约最多挂起几个——永不一次挂一片。单一来源：API 的 limits 也读它。</summary>
    public const int MaxSuspendCount = 8;

    /// <summary>
    /// 默认排除的进程名（v0.23.0）：**挂起即断网**的那一类。精确名、忽略大小写。
    ///
    /// 为什么必须默认排除：这些进程无窗口、空闲、体积够大，完美满足硬租约的挂起条件。
    /// 但挂起代理/VPN 内核会切断所有网络——包括调用方（agent）自己调 LLM API 的连接，
    /// 而 agent 看到的是"请求超时"，只会去重试，永远不会想到是内存工具干的。
    /// 这不是"腾内存腾多了"，是工具主动制造了它要解决的故障。
    ///
    /// 为什么放在这里而不是 TrimSelection：它是**默认偏好**不是**安全边界**——
    /// 安全边界回答"谁绝对不能动"，这份名单回答"默认别动谁"。调用方仍可通过
    /// denyNames 增补，也可以在被排除后自行决定不申请（但无法强行要求挂起它们）。
    ///
    /// 名单必然不全（新代理工具层出不穷）。漏了只是回到旧行为，不会更糟；
    /// 调用方发现漏网时用 denyNames 补。
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultDenyNames = new[]
    {
        // 代理 / 分流内核
        "FlClashCore", "FlClash", "clash", "clash-meta", "mihomo", "verge-mihomo",
        "sing-box", "v2ray", "xray", "hysteria", "trojan", "naive",
        // VPN / 远程访问
        "tailscaled", "wireguard", "wg", "openvpn", "zerotier-one", "netbird", "cloudflared",
        // 虚拟网卡 / 桥接
        "wintun", "tap-windows"
    };

    /// <summary>
    /// 合并"默认排除"与"调用方点名排除"。默认名单总是生效——传 null 也一样。
    /// 归一化（Trim / 去空 / 忽略大小写）在这里统一做，不假设调用方集合用了什么 comparer。
    /// </summary>
    public static HashSet<string> MergeDenyNames(IEnumerable<string>? callerDeny)
    {
        var set = new HashSet<string>(DefaultDenyNames, StringComparer.OrdinalIgnoreCase);
        if (callerDeny != null)
            foreach (var n in callerDeny)
                if (!string.IsNullOrWhiteSpace(n)) set.Add(n.Trim());
        return set;
    }

    /// <summary>按目标缺口截断候选：累计私有提交达到 needBytes 即停（最多 maxCount 个，避免一刀切挂一片）。</summary>
    public static List<ProcessInfo> TakeForShortfall(List<ProcessInfo> candidates, long needBytes,
        int maxCount = MaxSuspendCount)
    {
        var picked = new List<ProcessInfo>();
        if (candidates == null || needBytes <= 0) return picked;
        long sum = 0;
        foreach (var p in candidates)
        {
            if (picked.Count >= maxCount) break;
            picked.Add(p);
            sum += Math.Max(0, p.Memory.PrivateBytes);
            if (sum >= needBytes) break;
        }
        return picked;
    }
}
