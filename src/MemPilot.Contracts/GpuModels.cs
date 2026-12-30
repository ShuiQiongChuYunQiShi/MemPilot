using System.Globalization;
using System.Text.Json.Serialization;

namespace MemPilot.Contracts;

/// <summary>v0.98.0：GPU 设备快照（nvidia-smi/AMD sysfs 查询；不可用字段为 null）。共享契约（v0.106.0）。</summary>
public class GpuDevice
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    /// <summary>v0.106.0（D33）：AMD sysfs 的 cardN 编号（NVIDIA 为空）；用于诊断 Index 与 cardN 的映射。</summary>
    public int? CardNumber { get; set; }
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

/// <summary>v0.98.0：GPU 计算进程（Unit 为归属的托管 cgroup 单元，不在托管单元为 null）。共享契约（v0.106.0）。</summary>
public class GpuProcess
{
    public int Pid { get; set; }
    public int? GpuIndex { get; set; }
    public string? GpuUuid { get; set; }
    public long? UsedMemoryBytes { get; set; }
    public string? Unit { get; set; }
}

/// <summary>v0.98.0：GPU 快照（/api/node/gpu 与 mempilot gpu 的 JSON 契约）。共享契约（v0.106.0）。</summary>
public class GpuSnapshot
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

/// <summary>v0.101.0：节点本地 GPU 租约记录（&lt;data&gt;/gpu-leases.jsonl，追加行、同 id 取最后一行）。共享契约（v0.106.0）。</summary>
public class GpuLeaseRecord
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
    public string Status { get; set; } = "active";
    public DateTime StartUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public string? EndReason { get; set; }
}

/// <summary>
/// v0.98.0：提交时 GPU 准入（非运行时强制）。共享逻辑（v0.106.0 抽到 Contracts）。
/// 规则：显式请求 GPU 设备/显存时，观测必须可用且设备存在；请求显存超过所选设备（未指定则全部）的
/// 当前空闲显存即拒绝（fail-closed）。不提供硬 VRAM 配额（无 root/MIG 无法强制）。
/// </summary>
public static class GpuAdmission
{
    public static (bool Ok, string? Error) Check(GpuSnapshot? snapshot, int[]? devices, int? requestedMb)
    {
        if (devices == null && requestedMb == null) return (true, null);
        if (snapshot == null || !snapshot.Available || snapshot.Devices == null || snapshot.Devices.Length == 0)
        {
            var why = !string.IsNullOrWhiteSpace(snapshot?.Error) ? snapshot!.Error! : "GPU observation unavailable";
            return (false, "GPU admission rejected: " + why);
        }
        var available = snapshot.Devices;
        List<GpuDevice> targets;
        if (devices != null && devices.Length > 0)
        {
            targets = new List<GpuDevice>();
            foreach (var idx in devices)
            {
                GpuDevice? found = null;
                foreach (var d in available)
                {
                    if (d.Index == idx) { found = d; break; }
                }
                if (found == null)
                    return (false, "GPU admission rejected: gpu device " + idx.ToString(CultureInfo.InvariantCulture)
                        + " not found (" + available.Length.ToString(CultureInfo.InvariantCulture) + " device(s) available)");
                targets.Add(found);
            }
        }
        else targets = available.ToList();

        if (requestedMb is int mb && mb > 0)
        {
            long requestedBytes = (long)mb * 1024L * 1024L;
            long free = 0;
            foreach (var d in targets)
            {
                if (d.MemoryFreeBytes is not long f || f < 0)
                    return (false, "GPU admission rejected: free memory unknown for gpu "
                        + d.Index.ToString(CultureInfo.InvariantCulture));
                free += f;
            }
            if (free < requestedBytes)
                return (false, "GPU admission rejected: gpu memory insufficient (requested "
                    + mb.ToString(CultureInfo.InvariantCulture) + " MB, free "
                    + (free / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture) + " MB)");
        }
        return (true, null);
    }
}
