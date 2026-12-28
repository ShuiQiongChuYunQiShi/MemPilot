using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>三域汇总里的一个对象（项目 / 应用族 / 系统；v0.100.0，只读纯数据）。</summary>
public sealed class ResourceGovernanceObject
{
    /// <summary>project:&lt;id&gt; / app:&lt;family&gt; / system:system。</summary>
    public string Key { get; set; } = "";
    /// <summary>project / app / system。</summary>
    public string Kind { get; set; } = "app";
    public string DisplayName { get; set; } = "";
    /// <summary>system / third_party / project。</summary>
    public string Domain { get; set; } = ResourceDomain.ThirdParty;
    public int ProcessCount { get; set; }
    public long WorkingSetBytes { get; set; }
    public long PrivateBytes { get; set; }
    /// <summary>不可用为 null（不伪造 0）。</summary>
    public long? GpuBytes { get; set; }
    public double? CpuPercent { get; set; }
    /// <summary>有效优先级（0–100；系统域建议 100，默认 50）。</summary>
    public int Priority { get; set; } = LeasePriorityPolicy.Default;
    public int ActiveLeaseCount { get; set; }
    public bool OverBudget { get; set; }
}

/// <summary>一个资源域（system / third_party / project）的汇总（v0.100.0）。</summary>
public sealed class ResourceDomainSummary
{
    public string Domain { get; set; } = ResourceDomain.Project;
    public int ProcessCount { get; set; }
    public long WorkingSetBytes { get; set; }
    public long PrivateBytes { get; set; }
    /// <summary>逐进程显存不可用时为 null（不伪造 0）。</summary>
    public long? GpuBytes { get; set; }
    public double? CpuPercent { get; set; }
    /// <summary>占快照总工作集的百分比（0–100，保留 1 位）。</summary>
    public double WorkingSetPercent { get; set; }
    public int ActiveLeaseCount { get; set; }
    public int ObjectCount { get; set; }
    public int OverBudgetObjects { get; set; }
}

/// <summary>
/// 三域资源治理快照（v0.100.0）：`GET /api/resources` 与 CLI/预检的公共结构。
/// 域划分：project（外部项目清单归属）→ system（系统/服务/驱动/安全/反作弊/容器）→ third_party（其余，含应用族）。
/// 不可用一律 null，不写 0 冒充；只读，不执行任何处置。
/// </summary>
public sealed class ResourceGovernanceSnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public string Method { get; set; } = "three-domain-v1";
    public string NodeId { get; set; } = "";
    public DateTime CapturedUtc { get; set; }
    public double TotalPhysicalGb { get; set; }
    public double AvailablePhysicalGb { get; set; }
    public double? CommitFreePct { get; set; }
    public int ProcessCount { get; set; }
    public long TotalWorkingSetBytes { get; set; }
    public long TotalPrivateBytes { get; set; }
    public long? TotalGpuBytes { get; set; }
    public double? TotalCpuPercent { get; set; }
    public int ActiveLeaseCount { get; set; }
    public int ShadowCount { get; set; }
    public List<ResourceDomainSummary> Domains { get; set; } = new();
    public List<ResourceGovernanceObject> TopObjects { get; set; } = new();
}

/// <summary>
/// 三域资源治理（v0.100.0，纯函数、无 IO、不处置）。
/// 汇总 system / third_party / project 三域的内存、显存、CPU、进程与活跃租约；
/// 项目按 ExternalProjectLedger 归属（unit → path → cmdline → port → tree），
/// 应用族按 AppIdentityCatalog（MultiProcessApps + download-guard 目录）识别，其余不猜。
/// </summary>
public static class ResourceGovernance
{
    private const double Gb = 1024.0 * 1024.0 * 1024.0;
    private const double Mb = 1024.0 * 1024.0;
    private const long MbBytes = 1024L * 1024L;

    /// <summary>系统域判定：系统进程/服务/系统类/安全/反作弊/容器与驱动。</summary>
    public static bool IsSystemDomain(ProcessInfo p)
    {
        if (p == null) return false;
        if (p.IsSystemProcess || p.IsService) return true;
        return p.Category is ProcessCategory.SystemCritical or ProcessCategory.SystemService
            or ProcessCategory.Driver or ProcessCategory.SecuritySoftware
            or ProcessCategory.AntiCheat or ProcessCategory.ContainerVm;
    }

    public static string DomainOf(ProcessInfo p, string? projectId)
    {
        if (!string.IsNullOrWhiteSpace(projectId)) return ResourceDomain.Project;
        return IsSystemDomain(p) ? ResourceDomain.System : ResourceDomain.ThirdParty;
    }

    public static ResourceGovernanceSnapshot Build(
        IReadOnlyList<ProcessInfo>? procs,
        IReadOnlyList<ExternalProjectSpec>? specs = null,
        IReadOnlyList<PolicyRule>? rules = null,
        IReadOnlyDictionary<string, int>? projectBudgetOverrides = null,
        GpuMemorySnapshot? gpu = null,
        IReadOnlyDictionary<int, HashSet<int>>? listeningPorts = null,
        SystemMemoryInfo? mem = null,
        IReadOnlyList<LeaseInfo>? leases = null,
        IReadOnlyList<ShadowLease>? shadows = null,
        DateTime? nowUtc = null,
        string? nodeId = null)
    {
        var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
        var list = procs ?? Array.Empty<ProcessInfo>();
        var specList = specs ?? Array.Empty<ExternalProjectSpec>();
        var leaseList = leases ?? Array.Empty<LeaseInfo>();
        var snap = new ResourceGovernanceSnapshot
        {
            NodeId = nodeId ?? Environment.MachineName,
            CapturedUtc = now,
            ProcessCount = list.Count,
            ShadowCount = shadows?.Count ?? 0
        };

        if (mem != null)
        {
            snap.TotalPhysicalGb = Math.Round(mem.TotalPhysicalBytes / Gb, 2);
            snap.AvailablePhysicalGb = Math.Round(mem.AvailablePhysicalBytes / Gb, 2);
            snap.CommitFreePct = mem.TotalCommitLimitBytes > 0
                ? Math.Round((mem.TotalCommitLimitBytes - mem.TotalCommittedBytes) * 100.0 / mem.TotalCommitLimitBytes, 1)
                : null;
        }

        // 1) 外部项目归属（与占用账本同口径）
        var projectByPid = new Dictionary<int, string>();
        var projectObjects = new Dictionary<string, ResourceGovernanceObject>(StringComparer.OrdinalIgnoreCase);
        if (specList.Count > 0 && list.Count > 0)
        {
            var observations = ExternalProjectLedger.Observe(list, specList, gpu, listeningPorts,
                cpuMeasured: true, memoryBudgetOverrides: projectBudgetOverrides);
            foreach (var o in observations)
            {
                foreach (var pid in o.Pids) projectByPid[pid] = o.Id;
                if (!o.Running && o.ProcessCount == 0) continue;
                var spec = ExternalProjectSource.FindById(specList, o.Id);
                var rule = PolicyMatcher.MatchProject(rules, o.Id);
                double? budgetMb = projectBudgetOverrides != null
                                   && projectBudgetOverrides.TryGetValue(o.Id, out var ov) && ov > 0
                    ? ov
                    : rule?.BudgetMb is > 0 ? rule!.BudgetMb
                    : o.MemoryBudgetMb is > 0 ? o.MemoryBudgetMb
                    : null;
                long ws = o.WorkingSetBytes ?? 0;
                bool over = budgetMb is > 0 && ws > (long)(budgetMb.Value * MbBytes);
                int priority = rule?.Priority is { } rp ? Math.Clamp(rp, 0, 100)
                    : spec?.Priority is { } sp ? Math.Clamp(sp, 0, 100)
                    : LeasePriorityPolicy.Default;
                var obj = new ResourceGovernanceObject
                {
                    Key = "project:" + o.Id,
                    Kind = "project",
                    DisplayName = string.IsNullOrWhiteSpace(o.Name) ? o.Id : o.Name,
                    Domain = ResourceDomain.Project,
                    ProcessCount = o.ProcessCount,
                    WorkingSetBytes = ws,
                    PrivateBytes = o.PrivateBytes ?? 0,
                    GpuBytes = o.GpuBytes,
                    CpuPercent = o.CpuPercent,
                    Priority = priority,
                    OverBudget = over
                };
                foreach (var lease in leaseList)
                {
                    if (lease.State is not ("active" or "reserving")) continue;
                    if (string.Equals((lease.Project ?? "").Trim(), o.Id, StringComparison.OrdinalIgnoreCase))
                        obj.ActiveLeaseCount++;
                }
                projectObjects[o.Id] = obj;
            }
        }

        // 2) 应用族（未归属项目的进程，非系统域）
        var appBuckets = new Dictionary<string, (string Display, List<ProcessInfo> Procs)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in list)
        {
            if (p == null || p.Pid <= 0) continue;
            if (projectByPid.ContainsKey(p.Pid)) continue;
            if (IsSystemDomain(p)) continue;
            var match = AppIdentityCatalog.Resolve(p.Name, p.SignatureSubject, now, p.SignatureVerified);
            if (match == null) continue;
            if (!appBuckets.TryGetValue(match.FamilyKey, out var bucket))
                appBuckets[match.FamilyKey] = bucket = (match.DisplayName, new List<ProcessInfo>());
            bucket.Procs.Add(p);
        }

        var objects = new List<ResourceGovernanceObject>(projectObjects.Values);
        foreach (var (family, bucket) in appBuckets)
        {
            long ws = 0, priv = 0;
            long? gpuSum = null;
            double cpuSum = 0;
            foreach (var ap in bucket.Procs)
            {
                ws += Math.Max(0, ap.Memory.WorkingSetBytes);
                priv += Math.Max(0, ap.Memory.PrivateBytes);
                if (gpu is { ProcessDedicatedAvailable: true } && gpu.ProcessDedicated.TryGetValue(ap.Pid, out var gv))
                    gpuSum = (gpuSum ?? 0) + Math.Max(0, gv);
                cpuSum += Math.Max(0, ap.Memory.CpuPercent);
            }
            var rep = bucket.Procs.OrderByDescending(x => x.Memory.WorkingSetBytes).ThenBy(x => x.Pid).First();
            var rule = PolicyMatcher.MatchApp(rules, rep.Name, rep.ExecutablePath);
            bool over = rule?.BudgetMb is > 0 && ws > (long)(rule.BudgetMb.Value * MbBytes);
            objects.Add(new ResourceGovernanceObject
            {
                Key = "app:" + family,
                Kind = "app",
                DisplayName = bucket.Display,
                Domain = ResourceDomain.ThirdParty,
                ProcessCount = bucket.Procs.Count,
                WorkingSetBytes = ws,
                PrivateBytes = priv,
                GpuBytes = gpuSum,
                CpuPercent = Math.Round(cpuSum, 1),
                Priority = rule?.Priority is { } p ? Math.Clamp(p, 0, 100) : LeasePriorityPolicy.Default,
                OverBudget = over
            });
        }

        // 3) 三域汇总（按全部进程，不遗漏未识别/系统进程）
        var byDomain = new Dictionary<string, ResourceDomainSummary>(StringComparer.OrdinalIgnoreCase)
        {
            [ResourceDomain.System] = new() { Domain = ResourceDomain.System },
            [ResourceDomain.ThirdParty] = new() { Domain = ResourceDomain.ThirdParty },
            [ResourceDomain.Project] = new() { Domain = ResourceDomain.Project },
        };
        long totalWs = 0, totalPriv = 0;
        long totalGpu = 0;
        bool gpuAny = false;
        double totalCpu = 0;
        foreach (var p in list)
        {
            if (p == null) continue;
            projectByPid.TryGetValue(p.Pid, out var proj);
            var domain = DomainOf(p, proj);
            if (!byDomain.TryGetValue(domain, out var sum)) continue;
            long ws = Math.Max(0, p.Memory.WorkingSetBytes);
            long priv = Math.Max(0, p.Memory.PrivateBytes);
            sum.ProcessCount++;
            sum.WorkingSetBytes += ws;
            sum.PrivateBytes += priv;
            sum.CpuPercent = (sum.CpuPercent ?? 0) + Math.Max(0, p.Memory.CpuPercent);
            totalWs += ws;
            totalPriv += priv;
            totalCpu += Math.Max(0, p.Memory.CpuPercent);
            if (gpu is { ProcessDedicatedAvailable: true } && gpu.ProcessDedicated.TryGetValue(p.Pid, out var gv))
            {
                gpuAny = true;
                long g = Math.Max(0, gv);
                sum.GpuBytes = (sum.GpuBytes ?? 0) + g;
                totalGpu += g;
            }
        }
        foreach (var sum in byDomain.Values)
        {
            sum.WorkingSetPercent = totalWs > 0 ? Math.Round(sum.WorkingSetBytes * 100.0 / totalWs, 1) : 0;
            sum.CpuPercent = sum.CpuPercent is { } c ? Math.Round(c, 1) : 0;
            sum.ObjectCount = objects.Count(o => string.Equals(o.Domain, sum.Domain, StringComparison.OrdinalIgnoreCase));
            sum.OverBudgetObjects = objects.Count(o => string.Equals(o.Domain, sum.Domain, StringComparison.OrdinalIgnoreCase) && o.OverBudget);
            foreach (var lease in leaseList)
            {
                if (lease.State is not ("active" or "reserving")) continue;
                var ld = string.IsNullOrWhiteSpace(lease.Domain) ? ResourceDomain.Project : lease.Domain;
                if (string.Equals(ld, sum.Domain, StringComparison.OrdinalIgnoreCase)) sum.ActiveLeaseCount++;
            }
        }
        snap.Domains = new List<ResourceDomainSummary>
        {
            byDomain[ResourceDomain.System], byDomain[ResourceDomain.ThirdParty], byDomain[ResourceDomain.Project]
        };
        snap.TotalWorkingSetBytes = totalWs;
        snap.TotalPrivateBytes = totalPriv;
        snap.TotalGpuBytes = gpuAny ? totalGpu : null;
        snap.TotalCpuPercent = Math.Round(totalCpu, 1);
        snap.ActiveLeaseCount = leaseList.Count(l => l.State is "active" or "reserving");

        // 4) 系统域对象（作为顶层的单个聚合对象，便于 TopObjects 完整）
        var sysSum = byDomain[ResourceDomain.System];
        if (sysSum.ProcessCount > 0)
            objects.Add(new ResourceGovernanceObject
            {
                Key = "system:system",
                Kind = "system",
                DisplayName = "System",
                Domain = ResourceDomain.System,
                ProcessCount = sysSum.ProcessCount,
                WorkingSetBytes = sysSum.WorkingSetBytes,
                PrivateBytes = sysSum.PrivateBytes,
                GpuBytes = sysSum.GpuBytes,
                CpuPercent = sysSum.CpuPercent,
                Priority = 100
            });
        snap.TopObjects = objects
            .OrderByDescending(o => o.WorkingSetBytes)
            .ThenBy(o => o.Key, StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();
        return snap;
    }
}
