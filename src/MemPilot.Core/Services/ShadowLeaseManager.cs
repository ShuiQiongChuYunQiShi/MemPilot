using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 影子租约（v0.99.0）：对运行中的外部项目/策略应用自动登记的只读观测。
/// 不占腾挪槽、不申请权益、不执行任何处置；只记录观测/预算比/超预算/优先级/建议，
/// 并发出 shadow.registered / shadow.exceeded / shadow.cleared 生命周期事件。
/// </summary>
public sealed class ShadowLease
{
    public int SchemaVersion { get; set; } = 1;
    /// <summary>稳定 id：shadow-&lt;kind&gt;-&lt;target&gt;。</summary>
    public string Id { get; set; } = "";
    /// <summary>project | app。</summary>
    public string Kind { get; set; } = "project";
    public string Target { get; set; } = "";
    /// <summary>资源域：system / third_party / project。</summary>
    public string Domain { get; set; } = ResourceDomain.Project;
    /// <summary>所属项目 id（project 影子 = target；app 影子为 null）。</summary>
    public string? Project { get; set; }
    /// <summary>内存预算 MB（null = unbudgeted）。</summary>
    public int? BudgetMb { get; set; }
    public double? VramBudgetMb { get; set; }
    public long? WorkingSetBytes { get; set; }
    public long? PrivateBytes { get; set; }
    public long? GpuBytes { get; set; }
    public double? CpuPercent { get; set; }
    public int ProcessCount { get; set; }
    public double? MemoryRatio { get; set; }
    public double? GpuRatio { get; set; }
    /// <summary>取内存/显存比中较大者（都不可得为 null）。</summary>
    public double? Ratio { get; set; }
    public bool OverBudget { get; set; }
    public int Priority { get; set; } = 50;
    /// <summary>ok / watch / over-budget / unbudgeted / unknown。</summary>
    public string Advice { get; set; } = "ok";
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }

    public ShadowLease Clone() => (ShadowLease)MemberwiseClone();
}

/// <summary>喂给 ShadowLeaseManager 的一次观测（纯数据，由宿主/纯函数构建）。</summary>
public sealed class ShadowObservation
{
    public string Kind { get; set; } = "project";
    public string Target { get; set; } = "";
    public string Domain { get; set; } = ResourceDomain.Project;
    public string? Project { get; set; }
    public int? BudgetMb { get; set; }
    public double? VramBudgetMb { get; set; }
    public long? WorkingSetBytes { get; set; }
    public long? PrivateBytes { get; set; }
    public long? GpuBytes { get; set; }
    public double? CpuPercent { get; set; }
    public int ProcessCount { get; set; }
    public int Priority { get; set; } = 50;
}

/// <summary>
/// 影子租约管理器（v0.99.0，进程内纯状态机）：
/// - Observe 用最新一轮观测整体对账：新增 → registered；首次/新近超预算 → exceeded；消失 → cleared；
/// - 事件写入注入的 LeaseEventStore（fail-soft）；
/// - 线程安全；查询返回深拷贝快照。
/// </summary>
public sealed class ShadowLeaseManager
{
    private readonly object _lock = new();
    private readonly Dictionary<string, ShadowLease> _shadows = new(StringComparer.OrdinalIgnoreCase);

    public LeaseEventStore? Events { get; set; }

    public IReadOnlyList<ShadowLease> List()
    {
        lock (_lock)
            return _shadows.Values
                .OrderByDescending(s => s.OverBudget)
                .ThenByDescending(s => s.Ratio ?? -1)
                .ThenBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
                .Select(s => s.Clone()).ToList();
    }

    public ShadowLease? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_lock) return _shadows.TryGetValue(id.Trim(), out var s) ? s.Clone() : null;
    }

    public int Count { get { lock (_lock) return _shadows.Count; } }

    public static string IdOf(string kind, string target) => $"shadow-{kind}-{target}";

    /// <summary>本轮观测对账；返回本轮产生的事件条目（同时已尝试写入 Events，失败 fail-soft）。</summary>
    public IReadOnlyList<LeaseEventEntry> Observe(IEnumerable<ShadowObservation>? observations, DateTime nowUtc)
    {
        var now = nowUtc.ToUniversalTime();
        var incoming = new Dictionary<string, ShadowLease>(StringComparer.OrdinalIgnoreCase);
        if (observations != null)
        {
            foreach (var o in observations)
            {
                if (o == null) continue;
                var kind = (o.Kind ?? "").Trim().ToLowerInvariant();
                var target = (o.Target ?? "").Trim();
                if (kind.Length == 0 || target.Length == 0) continue;
                var id = IdOf(kind, target);
                var shadow = Build(id, kind, target, o, now);
                incoming[id] = shadow;
            }
        }

        var events = new List<LeaseEventEntry>();
        lock (_lock)
        {
            foreach (var kv in _shadows.ToList())
            {
                if (incoming.ContainsKey(kv.Key)) continue;
                var old = kv.Value;
                _shadows.Remove(kv.Key);
                events.Add(LeaseEvents.FromShadow(LeaseEventTypes.ShadowCleared, old,
                    $"{old.Kind}:{old.Target} cleared", now));
            }
            foreach (var kv in incoming)
            {
                var next = kv.Value;
                if (!_shadows.TryGetValue(kv.Key, out var existing))
                {
                    _shadows[kv.Key] = next;
                    events.Add(LeaseEvents.FromShadow(LeaseEventTypes.ShadowRegistered, next,
                        $"{next.Kind}:{next.Target} registered ({AdviceDetail(next)})", now));
                    if (next.OverBudget)
                    {
                        events.Add(LeaseEvents.FromShadow(LeaseEventTypes.ShadowExceeded, next,
                            $"{next.Kind}:{next.Target} exceeded ({AdviceDetail(next)})", now));
                    }
                }
                else
                {
                    bool wasOver = existing.OverBudget;
                    next.FirstSeenUtc = existing.FirstSeenUtc;
                    _shadows[kv.Key] = next;
                    if (!wasOver && next.OverBudget)
                    {
                        events.Add(LeaseEvents.FromShadow(LeaseEventTypes.ShadowExceeded, next,
                            $"{next.Kind}:{next.Target} exceeded ({AdviceDetail(next)})", now));
                    }
                }
            }
        }

        foreach (var ev in events)
        {
            try { Events?.Append(ev, now); }
            catch (Exception ex)
            {
                try { Helpers.Diag.Record("shadow:events", ex); } catch { }
            }
        }
        return events;
    }

    private static ShadowLease Build(string id, string kind, string target, ShadowObservation o, DateTime nowUtc)
    {
        double? memRatio = null;
        if (o.BudgetMb is > 0 && o.WorkingSetBytes is { } ws && ws >= 0)
            memRatio = Math.Round(ws / (o.BudgetMb.Value * 1048576.0), 4);
        double? gpuRatio = null;
        if (o.VramBudgetMb is > 0 && o.GpuBytes is { } g && g >= 0)
            gpuRatio = Math.Round(g / (o.VramBudgetMb.Value * 1048576.0), 4);
        double? ratio = null;
        if (memRatio != null) ratio = memRatio;
        if (gpuRatio != null && (ratio == null || gpuRatio > ratio)) ratio = gpuRatio;

        bool over = ratio is > 1.0;
        string advice;
        if (ratio == null)
            advice = o.BudgetMb is > 0 || o.VramBudgetMb is > 0 ? "unknown" : "unbudgeted";
        else if (over) advice = "over-budget";
        else if (ratio >= 0.7) advice = "watch";
        else advice = "ok";

        return new ShadowLease
        {
            Id = id,
            Kind = kind,
            Target = target,
            Domain = ResourceDomain.Normalize(o.Domain) ?? ResourceDomain.Project,
            Project = o.Kind == "project" ? target : o.Project,
            BudgetMb = o.BudgetMb is > 0 ? o.BudgetMb : null,
            VramBudgetMb = o.VramBudgetMb is > 0 ? o.VramBudgetMb : null,
            WorkingSetBytes = o.WorkingSetBytes,
            PrivateBytes = o.PrivateBytes,
            GpuBytes = o.GpuBytes,
            CpuPercent = o.CpuPercent,
            ProcessCount = Math.Max(0, o.ProcessCount),
            MemoryRatio = memRatio,
            GpuRatio = gpuRatio,
            Ratio = ratio,
            OverBudget = over,
            Priority = LeaseManager.ClampPriority(o.Priority),
            Advice = advice,
            FirstSeenUtc = nowUtc,
            LastSeenUtc = nowUtc
        };
    }

    private static string AdviceDetail(ShadowLease s)
    {
        var ws = s.WorkingSetBytes is { } w ? $"{w / 1048576.0:F0} MB" : "?";
        var budget = s.BudgetMb is { } b ? $"{b} MB" : s.VramBudgetMb is { } v ? $"VRAM {v:0} MB" : "unbudgeted";
        var ratio = s.Ratio is { } r ? $"{r * 100:F0}%" : "?";
        return $"{ws} / {budget} ({ratio})";
    }

    /// <summary>
    /// 构建一轮观测（v0.99.0，纯函数）：
    /// - 外部项目（ExternalProjectLedger.Observe 的运行项目）→ kind=project，domain=project；
    ///   预算 = 项目策略规则 BudgetMb 优先于外部清单 memoryBudgetMb；优先级 = 规则 Priority 优先于清单 priority；
    /// - 策略应用规则（path/directory/name/app）匹配运行中进程 → kind=app，domain=third_party；
    ///   排除已归属外部项目的进程，避免双重登记。
    /// </summary>
    public static IReadOnlyList<ShadowObservation> BuildObservations(
        IReadOnlyList<ExternalProjectObservation>? externalProjects,
        IReadOnlyList<ExternalProjectSpec>? specs,
        IReadOnlyList<PolicyRule>? rules,
        IReadOnlyList<ProcessInfo>? procs,
        GpuMemorySnapshot? gpuMem)
    {
        var output = new List<ShadowObservation>();
        var externalPids = new HashSet<int>();

        if (externalProjects != null)
        {
            foreach (var o in externalProjects)
            {
                if (o == null || string.IsNullOrWhiteSpace(o.Id)) continue;
                if (!o.Running) continue;
                foreach (var pid in o.Pids) externalPids.Add(pid);
                var spec = specs == null ? null : ExternalProjectSource.FindById(specs, o.Id);
                var rule = PolicyMatcher.MatchProject(rules, o.Id);
                int? budgetMb = rule?.BudgetMb is > 0
                    ? rule.BudgetMb
                    : (o.MemoryBudgetMb is > 0 ? (int)Math.Round(o.MemoryBudgetMb!.Value) : null);
                double? vramBudget = o.VramBudgetMb is > 0 ? o.VramBudgetMb : null;
                int priority = rule?.Priority ?? spec?.Priority ?? 50;
                output.Add(new ShadowObservation
                {
                    Kind = "project",
                    Target = spec?.Id ?? o.Id,
                    Domain = ResourceDomain.Project,
                    Project = spec?.Id ?? o.Id,
                    BudgetMb = budgetMb,
                    VramBudgetMb = vramBudget,
                    WorkingSetBytes = o.WorkingSetBytes,
                    PrivateBytes = o.PrivateBytes,
                    GpuBytes = o.GpuBytes,
                    CpuPercent = o.CpuPercent,
                    ProcessCount = o.ProcessCount,
                    Priority = LeaseManager.ClampPriority(priority)
                });
            }
        }

        if (rules != null && procs != null)
        {
            var gpuAvailable = gpuMem?.ProcessDedicatedAvailable == true;
            foreach (var rule in rules)
            {
                if (rule == null || string.IsNullOrWhiteSpace(rule.Target)) continue;
                if (rule.TargetKind == PolicyTargetKinds.Project) continue;
                var matched = new List<ProcessInfo>();
                foreach (var p in procs)
                {
                    if (p == null || externalPids.Contains(p.Pid)) continue;
                    if (RuleMatchesProcess(rule, p)) matched.Add(p);
                }
                if (matched.Count == 0) continue;
                long ws = 0, priv = 0, gpu = 0;
                bool anyGpu = false;
                double cpu = 0;
                foreach (var p in matched)
                {
                    ws += Math.Max(0, p.Memory?.WorkingSetBytes ?? 0);
                    priv += Math.Max(0, p.Memory?.PrivateBytes ?? 0);
                    cpu += Math.Max(0, p.Memory?.CpuPercent ?? 0);
                    if (gpuAvailable && gpuMem!.ProcessDedicated.TryGetValue(p.Pid, out var g))
                    {
                        gpu += Math.Max(0, g);
                        anyGpu = true;
                    }
                }
                output.Add(new ShadowObservation
                {
                    Kind = "app",
                    Target = rule.Target,
                    Domain = ResourceDomain.ThirdParty,
                    Project = null,
                    BudgetMb = rule.BudgetMb is > 0 ? rule.BudgetMb : null,
                    WorkingSetBytes = ws,
                    PrivateBytes = priv,
                    GpuBytes = anyGpu ? gpu : null,
                    CpuPercent = Math.Round(cpu, 1),
                    ProcessCount = matched.Count,
                    Priority = LeaseManager.ClampPriority(rule.Priority ?? 50)
                });
            }
        }
        return output;
    }

    private static bool RuleMatchesProcess(PolicyRule rule, ProcessInfo p)
    {
        switch (rule.TargetKind)
        {
            case PolicyTargetKinds.Path:
                return !string.IsNullOrEmpty(p.ExecutablePath)
                       && string.Equals(PolicyStore.NormalizePath(p.ExecutablePath),
                           PolicyStore.NormalizePath(rule.Target), StringComparison.OrdinalIgnoreCase);
            case PolicyTargetKinds.Directory:
                return PolicyStore.IsUnderDirectory(p.ExecutablePath, rule.Target);
            case PolicyTargetKinds.Name:
                return string.Equals(PolicyStore.NormalizeName(p.Name),
                    PolicyStore.NormalizeName(rule.Target), StringComparison.OrdinalIgnoreCase);
            case PolicyTargetKinds.App:
                return MatchesAppFamily(rule.Target, p);
            default:
                return false;
        }
    }

    /// <summary>app 规则匹配：族键或显示名（忽略大小写、.exe 后缀）。</summary>
    public static bool MatchesAppFamily(string? ruleTarget, ProcessInfo p)
    {
        var target = (ruleTarget ?? "").Trim();
        if (target.Length == 0) return false;
        if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) target = target[..^4];
        var match = AppIdentityCatalog.Resolve(p.Name, p.SignatureSubject, DateTime.UtcNow, p.SignatureVerified);
        if (match != null)
        {
            if (string.Equals(match.FamilyKey, target, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(match.DisplayName, target, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return string.Equals(PolicyStore.NormalizeName(p.Name), target, StringComparison.OrdinalIgnoreCase);
    }
}
