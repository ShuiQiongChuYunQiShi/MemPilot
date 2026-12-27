using System.Globalization;
using MemPilot.Node.Models;

namespace MemPilot.Node.Gpu;

/// <summary>
/// v0.98.0：提交时 GPU 准入（非运行时强制）。
/// 规则：显式请求 GPU 设备/显存时，观测必须可用且设备存在；请求显存超过所选设备（未指定则全部）的
/// 当前空闲显存即拒绝（fail-closed）。不提供硬 VRAM 配额（无 root/MIG 无法强制）。
/// </summary>
internal static class GpuAdmission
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
