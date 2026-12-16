using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 一条租约保护依据（v0.69.0，匿名：只含租约 id / 根 PID / 状态 / 数量，不含进程名或路径）。
/// State 取值见 <see cref="LeaseProtection"/> 的常量。
/// </summary>
public sealed record LeaseProtectionBasis(
    string LeaseId, int RequesterPid, string State, int ProtectedCount, int Priority);

/// <summary>保护投影快照：并集 PID 集合 + 已验证根 + 逐租约依据。</summary>
public sealed class LeaseProtectionSnapshot
{
    public HashSet<int> Pids { get; } = new();
    public HashSet<int> Roots { get; } = new();
    public List<LeaseProtectionBasis> Basis { get; } = new();
    public bool IsEmpty => Pids.Count == 0;

    public LeaseProtectionBasis? Find(string leaseId)
        => Basis.FirstOrDefault(b => string.Equals(b.LeaseId, leaseId, StringComparison.Ordinal));
}

/// <summary>
/// 租约保护投影（v0.69.0，纯函数）。保护是**并集**，与优先级排序无关：
/// 任一活跃/占位租约的申请方根及其子树都不能被自动/半自动路径处置。
///
/// 根身份规则（A03）：
/// - 记录过 <c>RequesterStartTime</c>：快照里必须存在同 PID 且启动时间一致才保护；
///   已退出 → <c>root-exited</c>，PID 被复用（启动时间不同）→ <c>pid-reused</c>，都不保护新身份。
/// - 旧租约没有启动时间：若同 PID 进程的启动时间晚于租约开始时间，判为 PID 复用；
///   否则标 <c>unverified-root</c> 并沿用旧行为保护（兼容旧数据）。
/// - <c>RequesterPid ≤ 0</c>（例如无根自动会话）：<c>no-root</c>，**绝不按项目名匹配同名进程**。
/// </summary>
public static class LeaseProtection
{
    public const string StateVerified = "verified-root";
    public const string StateUnverified = "unverified-root";
    public const string StateRootExited = "root-exited";
    public const string StatePidReused = "pid-reused";
    public const string StateNoRoot = "no-root";

    public static LeaseProtectionSnapshot Compute(
        IReadOnlyList<ProcessInfo>? procs,
        IEnumerable<LeaseInfo>? leases,
        int extraRoot = 0,
        DateTime? extraRootStartTime = null,
        string? extraLeaseId = null,
        int extraPriority = 0,
        DateTime? extraLeaseStartUtc = null)
    {
        var snap = new LeaseProtectionSnapshot();
        var byPid = new Dictionary<int, ProcessInfo>();
        if (procs != null)
            foreach (var p in procs)
                if (p.Pid > 0) byPid.TryAdd(p.Pid, p);

        void Add(string id, int pid, DateTime? recordedStart, DateTime leaseStartUtc, int priority)
        {
            if (pid <= 0)
            {
                snap.Basis.Add(new LeaseProtectionBasis(id, pid, StateNoRoot, 0, priority));
                return;
            }
            if (!byPid.TryGetValue(pid, out var root))
            {
                snap.Basis.Add(new LeaseProtectionBasis(id, pid, StateRootExited, 0, priority));
                return;
            }

            var liveStart = root.StartTime == DateTime.MinValue ? (DateTime?)null : root.StartTime.ToUniversalTime();
            string state;
            if (recordedStart is { } expected)
            {
                state = liveStart is { } actual && actual == expected.ToUniversalTime()
                    ? StateVerified : StatePidReused;
            }
            else if (liveStart is { } actual && leaseStartUtc != DateTime.MaxValue
                     && actual > leaseStartUtc.AddSeconds(2))
            {
                // 进程启动时间晚于租约开始 → 不可能是申请方，必然是 PID 复用。
                state = StatePidReused;
            }
            else
            {
                state = StateUnverified;
            }

            if (state is not (StateVerified or StateUnverified))
            {
                snap.Basis.Add(new LeaseProtectionBasis(id, pid, state, 0, priority));
                return;
            }

            var subtree = ProcessTreeBuilder.BuildSubtreePids(procs!, pid);
            foreach (var x in subtree)
                if (byPid.ContainsKey(x)) snap.Pids.Add(x);
            // 即使全部 PID 已在其他租约的保护集合里，这条依据仍记它自己的子树大小。
            int subtreeCount = subtree.Count(x => byPid.ContainsKey(x));
            snap.Roots.Add(pid);
            snap.Basis.Add(new LeaseProtectionBasis(id, pid, state, subtreeCount, priority));
        }

        if (leases != null)
        {
            foreach (var lease in leases)
            {
                if (lease == null) continue;
                // 只处理有效 lease（调用方传 List 已过滤；这里再保守过滤空/已释放）。
                if (!string.IsNullOrEmpty(lease.State) && lease.State is not ("active" or "reserving"))
                    continue;
                Add(lease.Id ?? "", lease.RequesterPid, lease.RequesterStartTime,
                    lease.StartUtc == default ? DateTime.MaxValue : lease.StartUtc, lease.Priority);
            }
        }
        if (!string.IsNullOrEmpty(extraLeaseId))
        {
            Add(extraLeaseId!, extraRoot, extraRootStartTime,
                extraLeaseStartUtc ?? DateTime.MaxValue, extraPriority);
        }
        return snap;
    }
}

/// <summary>
/// 租约执行前的保守门（v0.69.0）。无法确认根身份或快照过旧时，只观察、不执行任何腾挪：
/// 返回的 reason 写入决策日志与响应，让调用方知道"为什么什么都没做"。
/// </summary>
public static class LeaseActionGate
{
    /// <summary>保护/候选判断可用快照的最大年龄（秒）。超过后先等下一次枚举。</summary>
    public const double MaxSnapshotAgeSeconds = 60;

    public static (bool ObserveOnly, string Reason) Evaluate(
        LeaseRequest req, DateTime snapshotUtc, DateTime nowUtc,
        IReadOnlyList<ProcessInfo>? procs, double maxSnapshotAgeSeconds = MaxSnapshotAgeSeconds)
    {
        if (procs == null || procs.Count == 0 || snapshotUtc == DateTime.MinValue)
            return (true, "snapshot-unavailable");
        var age = (nowUtc - snapshotUtc).TotalSeconds;
        if (age > maxSnapshotAgeSeconds)
            return (true, "snapshot-stale");
        if (AutoLeaseCoordinator.IsObservationOnly(req))
            return (true, "no-trusted-root");
        if (req.RequesterPid > 0)
        {
            var root = procs.FirstOrDefault(p => p.Pid == req.RequesterPid);
            if (root == null) return (true, "root-exited");
            if (req.RequesterStartTime is { } expected &&
                root.StartTime.ToUniversalTime() != expected.ToUniversalTime())
                return (true, "pid-reused");
        }
        return (false, "");
    }
}
