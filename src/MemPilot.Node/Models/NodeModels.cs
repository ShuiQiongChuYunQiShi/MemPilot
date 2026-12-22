using System.Text.Json.Serialization;

namespace MemPilot.Node.Models;

/// <summary>一次通过 <c>mempilot run</c> 托管执行的会话记录（JSONL，schemaVersion 1）。</summary>
internal sealed class SessionRecord
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string? Project { get; set; }
    public string? Label { get; set; }
    public string[] Argv { get; set; } = Array.Empty<string>();
    public string? Cwd { get; set; }
    public string Unit { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public long DurationMs { get; set; }
    public int ExitCode { get; set; }
    public long? MemoryMaxBytes { get; set; }
    public long? MemoryHighBytes { get; set; }
    public long? SwapMaxBytes { get; set; }
    public long? PeakMemoryBytes { get; set; }
    public long? AvgMemoryBytes { get; set; }
    public long? PeakPids { get; set; }
    public long? CpuUsageUsec { get; set; }
    public int SampleCount { get; set; }
    public string? PolicyGroup { get; set; }
    public int? Priority { get; set; }
}

/// <summary>一个 cgroup v2 scope 的瞬时统计；缺失/不可读字段为 null，不写 0。</summary>
internal sealed class ScopeStats
{
    public string Unit { get; set; } = "";
    public long? MemoryCurrentBytes { get; set; }
    public long? MemoryPeakBytes { get; set; }
    public long? MemoryMaxBytes { get; set; }
    public long? MemoryHighBytes { get; set; }
    public long? SwapMaxBytes { get; set; }
    public long? CpuWeight { get; set; }
    public long? PidsCurrent { get; set; }
    public long? PidsPeak { get; set; }
    public long? CpuUsageUsec { get; set; }
    public bool? Frozen { get; set; }
    public bool? Populated { get; set; }
    public long? OomKills { get; set; }
    /// <summary>策略组（由 Web/展示层从 unit 名解析后填写；cgroup 读取本身不填）。</summary>
    public string? Group { get; set; }
    /// <summary>组优先级（由 Web/展示层按 policy.json 填写）。</summary>
    public int? Priority { get; set; }
}

/// <summary>守护进程每个采样 tick 写入 history/scopes-*.jsonl 的一行。</summary>
internal sealed class SliceSnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime T { get; set; }
    public long? SliceMemoryCurrentBytes { get; set; }
    public long? SliceMemoryPeakBytes { get; set; }
    public ScopeStats[] Scopes { get; set; } = Array.Empty<ScopeStats>();
}

internal sealed class HostMemoryInfo
{
    public long? MemTotalBytes { get; set; }
    public long? MemAvailableBytes { get; set; }
    public long? SwapTotalBytes { get; set; }
    public long? SwapFreeBytes { get; set; }
}

internal sealed class StatusReport
{
    public int SchemaVersion { get; set; } = 1;
    public bool Supported { get; set; }
    public string Slice { get; set; } = "mempilot.slice";
    [JsonIgnore]
    public string? SlicePath { get; set; }
    public HostMemoryInfo Host { get; set; } = new();
    public long? SliceMemoryCurrentBytes { get; set; }
    public long? SliceMemoryPeakBytes { get; set; }
    public ScopeStats[] Scopes { get; set; } = Array.Empty<ScopeStats>();
    public string? Note { get; set; }
}

internal sealed class DoctorCheck
{
    public string Name { get; set; } = "";
    public bool Ok { get; set; }
    public string Detail { get; set; } = "";
    public bool Critical { get; set; } = true;
}

internal sealed class DoctorReport
{
    public int SchemaVersion { get; set; } = 1;
    public bool Ok { get; set; }
    public DoctorCheck[] Checks { get; set; } = Array.Empty<DoctorCheck>();
}

internal sealed class SessionsReport
{
    public int SchemaVersion { get; set; } = 1;
    public int Count { get; set; }
    public List<SessionRecord> Sessions { get; set; } = new();
}

/// <summary>policy.json 中的一个策略组。</summary>
internal sealed class PolicyGroup
{
    public string Name { get; set; } = "";
    public int Priority { get; set; } = 5;
    public int? MemoryMaxMb { get; set; }
    public int? MemoryHighMb { get; set; }
    public int? SwapMaxMb { get; set; }
    public bool Freezable { get; set; }
}

/// <summary><c>$DATA/policy.json</c>（schemaVersion 1）；缺失字段回退默认值。</summary>
internal sealed class PolicyConfig
{
    public int SchemaVersion { get; set; } = 1;
    public bool AutoFreeze { get; set; }
    public int MinAvailableMb { get; set; } = 2048;
    public int HysteresisMb { get; set; } = 512;
    public int MaxFrozenMinutes { get; set; } = 10;
    public int MaxFreezePerTick { get; set; } = 2;
    public Dictionary<string, PolicyGroup> Groups { get; set; } = new();

    public PolicyGroup? FindGroup(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || Groups.Count == 0) return null;
        foreach (var (key, value) in Groups)
            if (string.Equals(key, name.Trim(), StringComparison.OrdinalIgnoreCase))
                return value;
        return null;
    }
}

/// <summary>策略引擎给出的一个动作（尚未落盘）。</summary>
internal enum PolicyAction { Freeze, Unfreeze, Noop }

internal sealed class PolicyDecision
{
    public PolicyAction Action { get; set; }
    public string Unit { get; set; } = "";
    public string? Group { get; set; }
    public int? Priority { get; set; }
    public string Reason { get; set; } = "";
}

/// <summary>策略执行账本 history/policy-yyyyMMdd.jsonl 的一行。</summary>
internal sealed class PolicyEvent
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime T { get; set; }
    public string Action { get; set; } = "";
    public string Unit { get; set; } = "";
    public string? Group { get; set; }
    public int? Priority { get; set; }
    public string? Reason { get; set; }
    public long? AvailableMb { get; set; }
    public string? Result { get; set; }
}
