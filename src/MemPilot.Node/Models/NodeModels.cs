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
    public int? CpuQuotaPercent { get; set; }
    public int? PidsMax { get; set; }
    /// <summary>v0.98.0：深层隔离与 GPU 请求（CLI &gt; policy 组 &gt; 默认）。</summary>
    public long? MemoryMinBytes { get; set; }
    public string? Cpus { get; set; }
    public int? IoWeight { get; set; }
    public int[]? GpuDevices { get; set; }
    public int? GpuMemoryMb { get; set; }
    /// <summary>v0.101.0：节点本地 GPU 租约字段（shared/exclusive、目标索引、租约 id）。</summary>
    public string? GpuMode { get; set; }
    public int? GpuIndex { get; set; }
    public string? GpuLeaseId { get; set; }
    public long? PeakMemoryBytes { get; set; }
    public long? AvgMemoryBytes { get; set; }
    public long? PeakPids { get; set; }
    public long? CpuUsageUsec { get; set; }
    public int SampleCount { get; set; }
    /// <summary>v0.98.0：观测到的 cpu.stat throttled_usec / memory.events oom_kill &amp; max（最大观测值）。</summary>
    public long? CpuThrottledUsec { get; set; }
    public long? OomKills { get; set; }
    public long? MemoryMaxEvents { get; set; }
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
    /// <summary>v0.98.0：更深 controller 读取（缺文件/不可读为 null）。</summary>
    public long? MemoryMinBytes { get; set; }
    public string? Cpus { get; set; }
    public long? IoWeight { get; set; }
    public long? CpuThrottledUsec { get; set; }
    public long? CpuThrottledCount { get; set; }
    public long? MemoryMaxEvents { get; set; }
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
    /// <summary>v0.96.0：组默认 CPU 限额（systemd CPUQuota 百分比，1..100000）。</summary>
    public int? CpuQuotaPercent { get; set; }
    /// <summary>v0.96.0：组默认 pids 上限（systemd TasksMax，1..4194304）。</summary>
    public int? PidsMax { get; set; }
    /// <summary>v0.98.0：组默认深层隔离/GPU 限额（CLI &gt; 组 &gt; 默认）。</summary>
    public int? MemoryMinMb { get; set; }
    public string? Cpus { get; set; }
    public int? IoWeight { get; set; }
    public int[]? GpuDevices { get; set; }
    public int? GpuMemoryMb { get; set; }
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

/// <summary>v0.96.0：后台作业状态常量与终态判定（终态不可被后续记录覆盖）。</summary>
internal static class JobStatus
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Canceled = "canceled";
    public const string TimedOut = "timed_out";
    public const string Lost = "lost";

    private static readonly string[] All =
        { Queued, Running, Succeeded, Failed, Canceled, TimedOut, Lost };

    public static bool IsKnown(string? status)
        => !string.IsNullOrWhiteSpace(status) && All.Contains(status.Trim(), StringComparer.Ordinal);

    public static bool IsTerminal(string? status)
        => status is Succeeded or Failed or Canceled or TimedOut or Lost;
}

/// <summary>
/// v0.96.0：后台作业记录（&lt;data&gt;/jobs-yyyyMMdd.jsonl，schemaVersion 1）。
/// 状态变更以追加行记录（同一 id 读最后一行）；进入终态后追加写入被拒绝（终态不可覆盖）。
/// </summary>
internal sealed class JobRecord
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string? Project { get; set; }
    public string? Label { get; set; }
    public string[] Argv { get; set; } = Array.Empty<string>();
    public string? Cwd { get; set; }
    public string Unit { get; set; } = "";
    public string PolicyGroup { get; set; } = "default";
    public int Priority { get; set; } = 5;
    public string Status { get; set; } = JobStatus.Queued;
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public long? DurationMs { get; set; }
    public int? ExitCode { get; set; }
    public int? WorkerPid { get; set; }
    public long? MemoryMaxBytes { get; set; }
    public long? MemoryHighBytes { get; set; }
    public long? SwapMaxBytes { get; set; }
    public int? CpuQuotaPercent { get; set; }
    public int? PidsMax { get; set; }
    public long? MemoryMinBytes { get; set; }
    public string? Cpus { get; set; }
    public int? IoWeight { get; set; }
    public int[]? GpuDevices { get; set; }
    public int? GpuMemoryMb { get; set; }
    /// <summary>v0.101.0：节点本地 GPU 租约字段（shared/exclusive、目标索引、租约 id）。</summary>
    public string? GpuMode { get; set; }
    public int? GpuIndex { get; set; }
    public string? GpuLeaseId { get; set; }
    public int? TimeoutSeconds { get; set; }
    public int? SampleIntervalMs { get; set; }
    public long? PeakMemoryBytes { get; set; }
    public long? AvgMemoryBytes { get; set; }
    public long? PeakPids { get; set; }
    public long? CpuUsageUsec { get; set; }
    public int? SampleCount { get; set; }
    public long? CpuThrottledUsec { get; set; }
    public long? OomKills { get; set; }
    public long? MemoryMaxEvents { get; set; }
    public string? Error { get; set; }
}

/// <summary>v0.98.0：GPU 设备快照（nvidia-smi 查询；不可用字段为 null）。</summary>
internal sealed class GpuDevice
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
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

/// <summary>v0.98.0：GPU 计算进程（Unit 为归属的托管 cgroup 单元，不在托管单元为 null）。</summary>
internal sealed class GpuProcess
{
    public int Pid { get; set; }
    public int? GpuIndex { get; set; }
    public string? GpuUuid { get; set; }
    public long? UsedMemoryBytes { get; set; }
    public string? Unit { get; set; }
}

/// <summary>v0.98.0：GPU 快照（/api/node/gpu 与 mempilot gpu 的 JSON 契约）。</summary>
internal sealed class GpuSnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public bool Available { get; set; }
    public string? Tool { get; set; }
    public string? Vendor { get; set; }
    public DateTime T { get; set; }
    public GpuDevice[] Devices { get; set; } = Array.Empty<GpuDevice>();
    public GpuProcess[] Processes { get; set; } = Array.Empty<GpuProcess>();
    /// <summary>v0.101.0：进程列表来源/缺失原因（如 AMD 无 rocm-smi 或 No KFD PIDs）；无备注为 null。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProcessNote { get; set; }
    public string? Error { get; set; }
}

/// <summary>v0.101.0：节点本地 GPU 租约状态常量。</summary>
internal static class GpuLeaseStatus
{
    public const string Active = "active";
    public const string Released = "released";
    public const string Expired = "expired";
}

/// <summary>v0.101.0：节点本地 GPU 租约记录（&lt;data&gt;/gpu-leases.jsonl，追加行、同 id 取最后一行）。</summary>
internal sealed class GpuLeaseRecord
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string? Project { get; set; }
    public string Mode { get; set; } = "shared";
    public int GpuIndex { get; set; }
    public int MemoryMb { get; set; }
    public string OwnerKind { get; set; } = "run";
    public string? OwnerId { get; set; }
    public int OwnerPid { get; set; }
    public string? Unit { get; set; }
    public string Status { get; set; } = GpuLeaseStatus.Active;
    public DateTime StartUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public string? EndReason { get; set; }
}

/// <summary>v0.96.0：run/jobs 采样时间线（&lt;data&gt;/timelines-yyyyMMdd.jsonl）；不可用字段为 null。</summary>
internal sealed class TimelineSample
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    /// <summary><c>job</c> 或 <c>session</c>。</summary>
    public string Kind { get; set; } = "job";
    public DateTime T { get; set; }
    public long? MemoryBytes { get; set; }
    public long? Pids { get; set; }
    public long? CpuUsageUsec { get; set; }
}
