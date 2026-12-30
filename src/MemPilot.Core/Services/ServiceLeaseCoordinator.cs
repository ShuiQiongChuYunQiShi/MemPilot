using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 服务租约自动附着协调器（v0.99.0）：
/// 外部项目清单 `serviceAttach=true` 且项目正在运行时，按清单声明的本机端口找到监听进程，
/// 建立 Service=true / observe-only 租约（不计任务预算、根存活自动续期、退出自动释放）。
/// 去重：同一项目已有活跃服务租约且根进程未变时保持不动；端口监听者变化或项目失活时释放旧租约。
/// </summary>
public sealed class ServiceLeaseCoordinator
{
    private readonly LeaseManager _manager;
    private readonly object _lock = new();
    private readonly Dictionary<string, string> _projectToLease = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _leaseToProject = new(StringComparer.OrdinalIgnoreCase);

    public ServiceLeaseCoordinator(LeaseManager manager)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
    }

    /// <summary>当前跟踪的项目→租约 id 快照（测试/诊断用）。</summary>
    public IReadOnlyDictionary<string, string> Tracked
    {
        get { lock (_lock) return new Dictionary<string, string>(_projectToLease, StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>
    /// 服务器重启/清空后同步内部映射：仅保留仍在管理器里活跃的租约。
    /// </summary>
    public void Prune(DateTime nowUtc)
    {
        List<string> stale = new();
        lock (_lock)
        {
            foreach (var kv in _projectToLease.ToList())
            {
                var live = _manager.FindById(kv.Value);
                if (live == null || live.State != "active") stale.Add(kv.Key);
            }
        }
        foreach (var p in stale) Forget(p);
    }

    /// <summary>一轮项目观测对账（由 Projects tick 调用）。</summary>
    public void Sync(IReadOnlyList<ExternalProjectSpec>? specs,
        IReadOnlyList<ExternalProjectObservation>? observations,
        IReadOnlyDictionary<int, HashSet<int>>? listeningPortsByPort,
        IReadOnlyList<ProcessInfo>? procs,
        IReadOnlyList<PolicyRule>? rules,
        Func<double>? availableGb,
        DateTime nowUtc)
    {
        var now = nowUtc.ToUniversalTime();
        var obsById = new Dictionary<string, ExternalProjectObservation>(StringComparer.OrdinalIgnoreCase);
        if (observations != null)
            foreach (var o in observations)
                if (o != null && !string.IsNullOrWhiteSpace(o.Id)) obsById[o.Id] = o;
        var procsById = new Dictionary<int, ProcessInfo>();
        if (procs != null)
            foreach (var p in procs)
                if (p != null && p.Pid > 0) procsById.TryAdd(p.Pid, p);

        var eligible = new Dictionary<string, ExternalProjectSpec>(StringComparer.OrdinalIgnoreCase);
        if (specs != null)
            foreach (var s in specs)
                if (s != null && s.ServiceAttach && !string.IsNullOrWhiteSpace(s.Id)) eligible[s.Id] = s;

        // 1) 不再符合条件（清单移除/关闭 serviceAttach/项目未运行）→ 释放旧租约。
        List<string> tracked;
        lock (_lock) tracked = _projectToLease.Keys.ToList();
        foreach (var projectId in tracked)
        {
            if (!eligible.TryGetValue(projectId, out _))
            {
                ReleaseTracked(projectId, now, "服务失活");
                continue;
            }
            if (!obsById.TryGetValue(projectId, out var o) || !o.Running)
                ReleaseTracked(projectId, now, "服务失活");
        }

        // 2) 对运行中的 serviceAttach 项目找监听 PID，去重或建租约。
        foreach (var kv in eligible)
        {
            var spec = kv.Value;
            if (!obsById.TryGetValue(spec.Id, out var obs) || !obs.Running) continue;
            int pid = FindListeningPid(spec, obs, listeningPortsByPort, procsById);
            if (pid <= 0) continue;
            procsById.TryGetValue(pid, out var proc);
            DateTime? startUtc = proc != null && proc.StartTime != DateTime.MinValue
                ? proc.StartTime.ToUniversalTime() : null;
            // v0.106.0（D34）：监听者身份（启动时间）不可验证 → fail-closed：释放旧租约、不自动附着，
            // 避免把服务租约挂到无法核对身份的 PID 上（PID 复用 / 端口被无关进程占用）。
            if (startUtc == null)
            {
                string? staleId;
                lock (_lock) _projectToLease.TryGetValue(spec.Id, out staleId);
                if (!string.IsNullOrEmpty(staleId)) ReleaseTracked(spec.Id, now, "root_identity_unverified");
                try { Helpers.Diag.Record("service-attach", $"{spec.Id}: root_identity_unverified (pid {pid})"); } catch { }
                continue;
            }

            string? existingId;
            lock (_lock) _projectToLease.TryGetValue(spec.Id, out existingId);
            if (!string.IsNullOrEmpty(existingId))
            {
                var live = _manager.FindById(existingId);
                if (live != null && live.State == "active" && live.Service)
                {
                    bool sameRoot = live.RequesterPid == pid
                                    && live.RequesterStartTime is { } liveStart
                                    && Math.Abs((liveStart - startUtc.Value).TotalSeconds) <= 2;
                    if (sameRoot) continue;   // 去重：已有服务租约且根未变
                }
                ReleaseTracked(spec.Id, now, live == null || live.State != "active" ? "服务失活" : "服务进程变化");
            }

            var rule = PolicyMatcher.MatchProject(rules, spec.Id);
            double budgetMb = rule?.BudgetMb is > 0 ? rule.BudgetMb!.Value
                : (obs.MemoryBudgetMb is > 0 ? obs.MemoryBudgetMb!.Value
                    : (spec.MemoryBudgetMb is > 0 ? spec.MemoryBudgetMb!.Value : 0));
            double targetGb = budgetMb > 0 ? Math.Max(0.5, Math.Round(budgetMb / 1024.0, 2)) : 0.5;
            int priority = rule?.Priority ?? spec.Priority ?? LeasePriorityPolicy.Default;

            var req = new LeaseRequest
            {
                TargetAvailableGb = targetGb,
                TtlSeconds = 3600,
                Policy = "soft",
                Requester = "service:" + spec.Id,
                RequesterPid = pid,
                RequesterStartTime = startUtc,
                Priority = LeaseManager.ClampPriority(priority),
                Project = spec.Id,
                Domain = ResourceDomain.Project,
                Service = true,
                AutoRenew = true
            };
            double avail = Math.Max(0, availableGb?.Invoke() ?? 0);
            var lease = _manager.TryAttachService(req, avail, now, out var rejected);
            if (lease == null)
            {
                if (rejected != null)
                {
                    try { Helpers.Diag.Record("service-attach", $"{spec.Id}: {rejected.Code} {rejected.Detail}"); } catch { }
                }
                continue;
            }
            lock (_lock)
            {
                _projectToLease[spec.Id] = lease.Id;
                _leaseToProject[lease.Id] = spec.Id;
            }
        }
    }

    /// <summary>释放全部跟踪的服务租约（数据源不可用时调用）。</summary>
    public void Clear(DateTime nowUtc, string reason = "服务失活")
    {
        List<string> projects;
        lock (_lock) projects = _projectToLease.Keys.ToList();
        foreach (var p in projects) ReleaseTracked(p, nowUtc.ToUniversalTime(), reason);
    }

    private void ReleaseTracked(string projectId, DateTime nowUtc, string reason)
    {
        string? leaseId;
        lock (_lock)
        {
            _projectToLease.TryGetValue(projectId, out leaseId);
            _projectToLease.Remove(projectId);
            if (!string.IsNullOrEmpty(leaseId)) _leaseToProject.Remove(leaseId);
        }
        if (!string.IsNullOrEmpty(leaseId))
            _manager.Release(leaseId, nowUtc, reason);
    }

    private void Forget(string projectId)
    {
        lock (_lock)
        {
            if (_projectToLease.Remove(projectId, out var leaseId))
                _leaseToProject.Remove(leaseId);
        }
    }

    private static int FindListeningPid(ExternalProjectSpec spec, ExternalProjectObservation obs,
        IReadOnlyDictionary<int, HashSet<int>>? listeningByPort, Dictionary<int, ProcessInfo> procsById)
    {
        if (listeningByPort == null || spec.Ports == null || spec.Ports.Count == 0) return 0;
        // v0.106.0（D34）：监听 PID 必须命中项目观测到的 PID（独立归属证据）；无观测 PID 时
        // fail-closed 返回 0，不再回退到"任意监听该端口的进程"（端口被无关进程占用会挂错根）。
        if (obs.Pids == null || obs.Pids.Count == 0) return 0;
        var observedPids = new HashSet<int>(obs.Pids);
        var candidates = new List<int>();
        foreach (var port in spec.Ports)
        {
            if (!listeningByPort.TryGetValue(port, out var pids) || pids == null) continue;
            foreach (var pid in pids.OrderBy(x => x))
            {
                if (pid <= 0 || !procsById.ContainsKey(pid)) continue;
                if (!observedPids.Contains(pid)) continue;
                candidates.Add(pid);
            }
        }
        return candidates.Count > 0 ? candidates[0] : 0;
    }
}
