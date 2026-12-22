namespace MemPilot.Models;

/// <summary>
/// v0.81.0：算力节点 HTTP API（Linux `mempilot web`）的 DTO 子集。
/// 契约见 docs/LINUX-NODE.md：camelCase、schemaVersion 1、UTC ISO-8601、不可用字段为 null。
/// 只声明界面需要的字段；服务端新增字段不影响反序列化。
/// </summary>
public sealed class NodeStatusResponse
{
    public int SchemaVersion { get; set; }
    public string? Version { get; set; }
    public bool ReadOnly { get; set; }
    public DateTime? TimeUtc { get; set; }
    public NodeStatusDetail? Status { get; set; }
    public NodePolicyConfig? Policy { get; set; }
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
