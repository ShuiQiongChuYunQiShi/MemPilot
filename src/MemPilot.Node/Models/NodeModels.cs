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
    public long? PeakMemoryBytes { get; set; }
    public long? AvgMemoryBytes { get; set; }
    public long? PeakPids { get; set; }
    public long? CpuUsageUsec { get; set; }
    public int SampleCount { get; set; }
}

/// <summary>一个 cgroup v2 scope 的瞬时统计；缺失/不可读字段为 null，不写 0。</summary>
internal sealed class ScopeStats
{
    public string Unit { get; set; } = "";
    public long? MemoryCurrentBytes { get; set; }
    public long? MemoryPeakBytes { get; set; }
    public long? MemoryMaxBytes { get; set; }
    public long? PidsCurrent { get; set; }
    public long? PidsPeak { get; set; }
    public long? CpuUsageUsec { get; set; }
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
