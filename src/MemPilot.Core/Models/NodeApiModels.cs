namespace MemPilot.Models;

/// <summary>
/// v0.81.0：算力节点 HTTP API（Linux `mempilot web`）的 DTO 子集。
/// 契约见 docs/LINUX-NODE.md：camelCase、schemaVersion 1、UTC ISO-8601、不可用字段为 null。
/// 只声明界面需要的字段；服务端新增字段不影响反序列化。
/// </summary>
/// <summary>v0.97.0：<c>/api/node/meta</c> 的响应——节点身份、协议版本与能力声明。</summary>
public sealed class NodeMetaResponse
{
    public int SchemaVersion { get; set; }
    public int ProtocolVersion { get; set; }
    public string? NodeId { get; set; }
    public string? Name { get; set; }
    public string? Version { get; set; }
    public bool ReadOnly { get; set; }
    public List<string> Capabilities { get; set; } = new();
    public List<string> WriteCapabilities { get; set; } = new();
    /// <summary>v0.98.0：节点可用的 cgroup controllers（排序去重；为控制面预留）。</summary>
    public List<string> Controllers { get; set; } = new();
    public DateTime? StartedUtc { get; set; }
    public DateTime? NowUtc { get; set; }
}

/// <summary>v0.98.0：<c>/api/node/gpu</c> 的响应（探测不可用时 available=false + error）。</summary>
public sealed class NodeGpuResponse
{
    public int SchemaVersion { get; set; }
    public bool Available { get; set; }
    public string? Tool { get; set; }
    public string? Vendor { get; set; }
    public DateTime? T { get; set; }
    public List<NodeGpuDeviceInfo> Devices { get; set; } = new();
    public List<NodeGpuProcessInfo> Processes { get; set; } = new();
    public string? Error { get; set; }
}

public sealed class NodeGpuDeviceInfo
{
    public int Index { get; set; }
    public string? Name { get; set; }
    public string? Uuid { get; set; }
    public long? MemoryTotalBytes { get; set; }
    public long? MemoryUsedBytes { get; set; }
    public long? MemoryFreeBytes { get; set; }
    public int? UtilizationGpuPercent { get; set; }
    public int? UtilizationMemoryPercent { get; set; }
    public int? TemperatureC { get; set; }
    public double? PowerDrawW { get; set; }
    public double? PowerLimitW { get; set; }
}

public sealed class NodeGpuProcessInfo
{
    public int Pid { get; set; }
    public int? GpuIndex { get; set; }
    public string? GpuUuid { get; set; }
    public long? UsedMemoryBytes { get; set; }
    public string? Unit { get; set; }
}

/// <summary>v0.104.0：<c>/api/node/gpu/leases</c> 的响应（只读活动 GPU 租约）。</summary>
public sealed class NodeGpuLeasesResponse
{
    public int SchemaVersion { get; set; }
    public int Count { get; set; }
    public List<NodeGpuLeaseInfo> Leases { get; set; } = new();
}

public sealed class NodeGpuLeaseInfo
{
    public int SchemaVersion { get; set; }
    public string Id { get; set; } = "";
    public string? Project { get; set; }
    public string Mode { get; set; } = "shared";
    public int GpuIndex { get; set; }
    public int MemoryMb { get; set; }
    public string OwnerKind { get; set; } = "run";
    public string? OwnerId { get; set; }
    public int OwnerPid { get; set; }
    public string? Unit { get; set; }
    public string Status { get; set; } = "active";
    public DateTime StartUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public string? EndReason { get; set; }
}

/// <summary>v0.97.0：<c>POST /api/node/jobs/cancel</c> 的响应。</summary>
public sealed class NodeJobCancelResponse
{
    public int SchemaVersion { get; set; }
    public string? Id { get; set; }
    public string? Status { get; set; }
    public NodeJobInfo? Job { get; set; }
}

public sealed class NodeStatusResponse
{
    public int SchemaVersion { get; set; }
    public string? Version { get; set; }
    public bool ReadOnly { get; set; }
    public DateTime? TimeUtc { get; set; }
    public NodeStatusDetail? Status { get; set; }
    public NodePolicyConfig? Policy { get; set; }
}

/// <summary>v0.95.0：<c>/api/node/health</c> 的响应（旧节点无 daemon/nodeStatus 字段时为 null）。</summary>
public sealed class NodeHealthResponse
{
    public int SchemaVersion { get; set; }
    public bool Ok { get; set; }
    public string? Version { get; set; }
    public bool ReadOnly { get; set; }
    public string? NodeStatus { get; set; }
    public DateTime? NowUtc { get; set; }
    public long? UptimeSeconds { get; set; }
    public NodeDaemonHealthInfo? Daemon { get; set; }
}

public sealed class NodeDaemonHealthInfo
{
    public bool Present { get; set; }
    public bool Running { get; set; }
    public bool Stale { get; set; }
    public bool Degraded { get; set; }
    public bool ProcessAlive { get; set; }
    public int? Pid { get; set; }
    public string? Version { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? LastTickUtc { get; set; }
    public long? Ticks { get; set; }
    public int? IntervalSeconds { get; set; }
    public long? LastTickDurationMs { get; set; }
    public int? ConsecutiveErrors { get; set; }
    public string? LastError { get; set; }
    public string? ConfigError { get; set; }
    public string? ManagerCgroup { get; set; }
    public string? PolicyMode { get; set; }
    public int? UncleanRestarts { get; set; }
    public long? AgeSeconds { get; set; }
    public int? StaleThresholdSeconds { get; set; }
}

public sealed class NodeStatusDetail
{
    public int SchemaVersion { get; set; }
    public bool Supported { get; set; }
    public string? Slice { get; set; }
    public NodeHostMemory? Host { get; set; }
    public long? SliceMemoryCurrentBytes { get; set; }
    public long? SliceMemoryPeakBytes { get; set; }
    public NodeScopeInfo[] Scopes { get; set; } = Array.Empty<NodeScopeInfo>();
    public string? Note { get; set; }
}

public sealed class NodeHostMemory
{
    public long? MemTotalBytes { get; set; }
    public long? MemAvailableBytes { get; set; }
    public long? SwapTotalBytes { get; set; }
    public long? SwapFreeBytes { get; set; }
}

public sealed class NodeScopeInfo
{
    public string Unit { get; set; } = "";
    public long? MemoryCurrentBytes { get; set; }
    public long? MemoryPeakBytes { get; set; }
    public long? MemoryMaxBytes { get; set; }
    public long? MemoryHighBytes { get; set; }
    public long? PidsCurrent { get; set; }
    public long? CpuUsageUsec { get; set; }
    public bool? Frozen { get; set; }
    public bool? Populated { get; set; }
    /// <summary>策略组（服务端从 unit 名解析）。</summary>
    public string? Group { get; set; }
    /// <summary>组优先级（服务端按 policy.json 给出）。</summary>
    public int? Priority { get; set; }
}

public sealed class NodePolicyConfig
{
    public int SchemaVersion { get; set; }
    public bool AutoFreeze { get; set; }
    public int MinAvailableMb { get; set; }
    public int HysteresisMb { get; set; }
    public int MaxFrozenMinutes { get; set; }
    public int MaxFreezePerTick { get; set; }
    public Dictionary<string, NodePolicyGroup> Groups { get; set; } = new();
}

public sealed class NodePolicyGroup
{
    public string? Name { get; set; }
    public int Priority { get; set; }
    public bool Freezable { get; set; }
}

public sealed class NodeSessionsResponse
{
    public int SchemaVersion { get; set; }
    public int Count { get; set; }
    public List<NodeSessionInfo> Sessions { get; set; } = new();
}

public sealed class NodeSessionInfo
{
    public string Id { get; set; } = "";
    public string? Project { get; set; }
    public string? Label { get; set; }
    public string Unit { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public long DurationMs { get; set; }
    public int ExitCode { get; set; }
    public long? MemoryMaxBytes { get; set; }
    public long? PeakMemoryBytes { get; set; }
    public long? AvgMemoryBytes { get; set; }
    public string? PolicyGroup { get; set; }
    public int? Priority { get; set; }
}

/// <summary>v0.96.0：<c>/api/node/jobs</c> 的响应（旧节点 404 时由调用方按空处理）。</summary>
public sealed class NodeJobsResponse
{
    public int SchemaVersion { get; set; }
    public int Count { get; set; }
    public List<NodeJobInfo> Jobs { get; set; } = new();
}

public sealed class NodeJobInfo
{
    public string Id { get; set; } = "";
    public string? Project { get; set; }
    public string? Label { get; set; }
    public string Unit { get; set; } = "";
    public string? PolicyGroup { get; set; }
    public int Priority { get; set; }
    public string? Status { get; set; }
    public DateTime? CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public long? DurationMs { get; set; }
    public int? ExitCode { get; set; }
    public long? PeakMemoryBytes { get; set; }
    public int? PidsMax { get; set; }
    public int? CpuQuotaPercent { get; set; }
}

public sealed class NodeHistoryResponse
{
    public int SchemaVersion { get; set; }
    public int Count { get; set; }
    public List<NodeHistoryPoint> Snapshots { get; set; } = new();
}

public sealed class NodeHistoryPoint
{
    public DateTime T { get; set; }
    public long? SliceMemoryCurrentBytes { get; set; }
    public long? SliceMemoryPeakBytes { get; set; }
}

public sealed class NodePolicyEventsResponse
{
    public int SchemaVersion { get; set; }
    public int Count { get; set; }
    public List<NodePolicyEventInfo> Events { get; set; } = new();
}

public sealed class NodePolicyEventInfo
{
    public DateTime T { get; set; }
    public string? Action { get; set; }
    public string? Unit { get; set; }
    public string? Group { get; set; }
    public int? Priority { get; set; }
    public string? Reason { get; set; }
    public string? Result { get; set; }
}

public sealed class NodeActionResponse
{
    public int SchemaVersion { get; set; }
    public string? Action { get; set; }
    public string? Group { get; set; }
    public bool All { get; set; }
    public List<NodeActionResult> Results { get; set; } = new();
}

public sealed class NodeActionResult
{
    public string Unit { get; set; } = "";
    public string? Group { get; set; }
    public bool? FrozenBefore { get; set; }
    public string? Result { get; set; }
}
