using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>统一资源视图（v0.94.0，`kind=resource`）：本机内存水位 + 版本 + 节点标识。</summary>
public sealed class UnifiedResource
{
    public int SchemaVersion { get; set; } = 1;
    public string Kind { get; set; } = "resource";
    public string NodeId { get; set; } = "";
    public string HostName { get; set; } = "";
    public string? Version { get; set; }
    public DateTime CapturedUtc { get; set; }
    public double TotalGb { get; set; }
    public double AvailableGb { get; set; }
    public double? CommitFreePct { get; set; }
    public int LeasesActive { get; set; }
    public int QueueLength { get; set; }
}

/// <summary>统一租约视图（v0.94.0，`kind=lease`）：租约 API 的规范投影（跨机聚合的公共字段）。</summary>
public sealed class UnifiedLease
{
    public int SchemaVersion { get; set; } = 1;
    public string Kind { get; set; } = "lease";
    public string Id { get; set; } = "";
    public string? TaskId { get; set; }
    public string Requester { get; set; } = "";
    public string? Project { get; set; }
    /// <summary>资源域（v0.99.0）：system / third_party / project。</summary>
    public string Domain { get; set; } = ResourceDomain.Project;
    public int? CpuPercent { get; set; }
    public int? GpuVramMb { get; set; }
    public string? GpuMode { get; set; }
    public int? GpuIndex { get; set; }
    public int? MaxMemoryMb { get; set; }
    public bool AutoRenew { get; set; }
    public bool Service { get; set; }
    public string NodeId { get; set; } = "";
    public string State { get; set; } = "";
    public string Verdict { get; set; } = "";
    public string Policy { get; set; } = "soft";
    public int Priority { get; set; } = 50;
    public bool Preemptible { get; set; } = true;
    public double TargetAvailableGb { get; set; }
    public double AchievedAvailableGb { get; set; }
    public double ShortfallGb { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public string? PlanId { get; set; }
    public LeaseRestoreSummary Restore { get; set; } = new();
}

/// <summary>统一任务视图（v0.94.0，`kind=task`）：任务 = 一次申请租约的工作负载（taskId 可选，缺省用 leaseId）。</summary>
public sealed class UnifiedTask
{
    public int SchemaVersion { get; set; } = 1;
    public string Kind { get; set; } = "task";
    public string TaskId { get; set; } = "";
    public string Requester { get; set; } = "";
    public string? Project { get; set; }
    public string? LeaseId { get; set; }
    public string State { get; set; } = "";
    public string? Verdict { get; set; }
    public int Priority { get; set; } = 50;
    public string NodeId { get; set; } = "";
}

/// <summary>
/// 统一 Lease / Task / Resource schema（v0.94.0）：为后续跨机聚合/控制面打底的公共字段约定。
/// 本机仍保持本地自治；schema 只做规范化 DTO、映射与 `/api/schema` 描述，不引入集中调度。
/// 约定：camelCase、schemaVersion=1、时间 UTC ISO-8601、内存单位 GB（1024^3 字节）。
/// </summary>
public static class UnifiedSchema
{
    public const int Version = 1;
    public const string CursorFormat = "evt-{seq:D12}";

    public static readonly string[] Kinds = { "task", "lease", "resource" };

    public static UnifiedLease FromLease(LeaseInfo lease, string nodeId = "") => new()
    {
        SchemaVersion = Version,
        Kind = "lease",
        Id = lease.Id,
        TaskId = lease.TaskId,
        Requester = lease.Requester ?? "",
        Project = lease.Project,
        Domain = string.IsNullOrWhiteSpace(lease.Domain) ? ResourceDomain.Project : lease.Domain,
        CpuPercent = lease.CpuPercent,
        GpuVramMb = lease.GpuVramMb,
        GpuMode = lease.GpuMode,
        GpuIndex = lease.GpuIndex,
        MaxMemoryMb = lease.MaxMemoryMb,
        AutoRenew = lease.AutoRenew,
        Service = lease.Service,
        NodeId = nodeId ?? "",
        State = lease.State,
        Verdict = LeaseVerification.VerdictOf(lease),
        Policy = lease.Policy,
        Priority = lease.Priority,
        Preemptible = lease.Preemptible,
        TargetAvailableGb = Math.Round(lease.TargetAvailableGb, 3),
        AchievedAvailableGb = Math.Round(lease.AchievedAvailableGb, 3),
        ShortfallGb = Math.Round(Math.Max(0, lease.ShortfallGb), 3),
        StartUtc = lease.StartUtc,
        ExpiresUtc = lease.ExpiresUtc,
        EndUtc = lease.EndUtc,
        PlanId = lease.Plan?.PlanId,
        Restore = lease.RestoreSummary
    };

    public static UnifiedTask FromLeaseToTask(LeaseInfo lease, string nodeId = "") => new()
    {
        SchemaVersion = Version,
        Kind = "task",
        TaskId = string.IsNullOrWhiteSpace(lease.TaskId) ? lease.Id : lease.TaskId!,
        Requester = lease.Requester ?? "",
        Project = lease.Project,
        LeaseId = lease.Id,
        State = lease.State,
        Verdict = LeaseVerification.VerdictOf(lease),
        Priority = lease.Priority,
        NodeId = nodeId ?? ""
    };

    public static UnifiedResource FromResource(SystemMemoryInfo mem, int leasesActive, int queueLength,
        string nodeId, string? version, DateTime nowUtc)
    {
        double? commitFreePct = mem.TotalCommitLimitBytes > 0
            ? Math.Round((mem.TotalCommitLimitBytes - mem.TotalCommittedBytes) * 100.0 / mem.TotalCommitLimitBytes, 1)
            : null;
        return new UnifiedResource
        {
            SchemaVersion = Version,
            Kind = "resource",
            NodeId = nodeId ?? "",
            HostName = Environment.MachineName,
            Version = version,
            CapturedUtc = nowUtc.ToUniversalTime(),
            TotalGb = Math.Round(mem.TotalPhysicalBytes / 1073741824.0, 2),
            AvailableGb = Math.Round(mem.AvailablePhysicalBytes / 1073741824.0, 2),
            CommitFreePct = commitFreePct,
            LeasesActive = leasesActive,
            QueueLength = queueLength
        };
    }

    /// <summary>`GET /api/schema` 的机器可读描述（agent/跨机发现用；不包含任何密钥）。</summary>
    public static object Describe(string nodeId, string? version, DateTime nowUtc) => new
    {
        schemaVersion = Version,
        generatedUtc = nowUtc.ToUniversalTime(),
        node = new
        {
            id = nodeId ?? "",
            hostName = Environment.MachineName,
            version
        },
        kinds = Kinds,
        eventTypes = LeaseEventTypes.All,
        cursorFormat = CursorFormat,
        units = new
        {
            memory = "GB (1024^3 bytes)",
            time = "UTC ISO-8601"
        },
        fields = new
        {
            task = new[]
            {
                "schemaVersion", "kind", "taskId", "requester", "project", "leaseId", "state",
                "verdict", "priority", "nodeId"
            },
            lease = new[]
            {
                "schemaVersion", "kind", "id", "taskId", "requester", "project", "nodeId", "state",
                "verdict", "policy", "priority", "preemptible", "targetAvailableGb",
                "achievedAvailableGb", "shortfallGb", "startUtc", "expiresUtc", "endUtc", "planId", "restore",
                "domain", "cpuPercent", "gpuVramMb", "gpuMode", "gpuIndex", "maxMemoryMb", "autoRenew", "service"
            },
            resource = new[]
            {
                "schemaVersion", "kind", "nodeId", "hostName", "version", "capturedUtc",
                "totalGb", "availableGb", "commitFreePct", "leasesActive", "queueLength"
            }
        },
        endpoints = new object[]
        {
            new { method = "GET", path = "/api/status", description = "resource snapshot + capabilities + limits" },
            new { method = "POST", path = "/api/plan", description = "zero-action preview (planId)" },
            new { method = "POST", path = "/api/lease", description = "acquire (queue/idempotency/planId/taskId; SSE/长轮询事件见 /api/events)" },
            new { method = "GET", path = "/api/leases", description = "active leases" },
            new { method = "GET", path = "/api/lease/{id}/evidence", description = "verification chain evidence" },
            new { method = "GET", path = "/api/leases/ledger", description = "terminal evidence ledger" },
            new { method = "GET", path = "/api/queue", description = "server-side queue snapshot" },
            new { method = "DELETE", path = "/api/queue/{id}", description = "cancel a queued request" },
            new { method = "GET", path = "/api/events", description = "cursor event stream (long-poll with after/waitSeconds/types)" },
            new { method = "GET", path = "/api/events/stream", description = "SSE event stream (Last-Event-ID supported)" },
            new { method = "GET", path = "/api/shadows", description = "shadow leases (observed external projects/policy apps; 503 when not wired)" },
            new { method = "GET", path = "/api/schema", description = "this document" },
            new { method = "GET", path = "/api/resources", description = "three-domain resource governance snapshot (system/third_party/project, v0.100)" }
        }
    };
}
