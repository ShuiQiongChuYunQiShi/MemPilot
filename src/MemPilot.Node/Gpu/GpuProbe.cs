using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Models;

namespace MemPilot.Node.Gpu;

/// <summary>
/// v0.98.0：只读 GPU 探测（当前仅 NVIDIA <c>nvidia-smi</c> CSV 查询）。
/// 探测缺失/失败/0 设备一律返回 <c>Available=false</c> + <c>Error</c>，不伪造 0；
/// 进程归属通过 cgroup.procs 映射到 <c>mempilot.slice</c> 下的托管单元（找不到则 null）。
/// runner 可注入，Windows 单测用固定 CSV 夹具。
/// </summary>
internal static class GpuProbe
{
    public const string Tool = "nvidia-smi";
    public const string Vendor = "nvidia";
    public const string DeviceQuery =
        "index,name,uuid,memory.total,memory.used,memory.free,utilization.gpu,utilization.memory,temperature.gpu,power.draw,power.limit";
    public const string ProcessQuery = "pid,gpu_uuid,used_memory";

    public static GpuSnapshot Collect(
        Func<string, IReadOnlyList<string>, (int ExitCode, string StdOut, string StdErr)>? runner = null,
        CgroupV2? cgroup = null,
        Func<DateTime>? utcNow = null)
    {
        var run = runner ?? ((f, a) => SystemdCli.Run(f, a, 5000));
        var now = (utcNow ?? (() => DateTime.UtcNow))().ToUniversalTime();
        var snapshot = new GpuSnapshot
        {
            SchemaVersion = 1,
            Available = false,
            Tool = Tool,
            Vendor = Vendor,
            T = now,
            Devices = Array.Empty<GpuDevice>(),
            Processes = Array.Empty<GpuProcess>()
        };
        (int ExitCode, string StdOut, string StdErr) r;
        try
        {
            r = run(Tool, new[] { "--query-gpu=" + DeviceQuery, "--format=csv,noheader,nounits" });
        }
        catch (Exception ex)
        {
            snapshot.Error = "nvidia-smi failed: " + ex.Message;
            return snapshot;
        }
        if (r.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(r.StdErr) ? r.StdOut : r.StdErr;
            snapshot.Error = string.IsNullOrWhiteSpace(detail)
                ? "nvidia-smi exited with code " + r.ExitCode.ToString(CultureInfo.InvariantCulture)
                : detail.Trim();
            return snapshot;
        }
        var devices = ParseDevices(r.StdOut ?? "");
        if (devices.Count == 0)
        {
            snapshot.Error = "nvidia-smi reported no GPU devices";
            return snapshot;
        }
        snapshot.Devices = devices.ToArray();
        snapshot.Available = true;

        // 计算进程列表是附加信息：查询失败/驱动不支持不影响已探测到的设备。
        try
        {
            var pr = run(Tool, new[] { "--query-compute-apps=" + ProcessQuery, "--format=csv,noheader,nounits" });
            if (pr.ExitCode == 0)
            {
                var processes = ParseProcesses(pr.StdOut ?? "", snapshot.Devices);
                if (cgroup != null) AttachUnits(processes, cgroup);
                snapshot.Processes = processes.ToArray();
            }
        }
        catch { }
        return snapshot;
    }

    /// <summary>解析 nvidia-smi --query-gpu CSV（11 列，MiB → bytes；[N/A]/[Not Supported] → null）。</summary>
    public static List<GpuDevice> ParseDevices(string csv)
    {
        var devices = new List<GpuDevice>();
        foreach (var rawLine in (csv ?? "").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            var cols = line.Split(',');
            if (cols.Length < 11) continue;
            if (!int.TryParse(cols[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                continue;
            devices.Add(new GpuDevice
            {
                Index = index,
                Name = cols[1].Trim(),
                Uuid = ParseText(cols[2]),
                MemoryTotalBytes = ParseMibToBytes(cols[3]),
                MemoryUsedBytes = ParseMibToBytes(cols[4]),
                MemoryFreeBytes = ParseMibToBytes(cols[5]),
                UtilizationGpuPercent = ParseInt(cols[6]),
                UtilizationMemoryPercent = ParseInt(cols[7]),
                TemperatureC = ParseInt(cols[8]),
                PowerDrawW = ParseDouble(cols[9]),
                PowerLimitW = ParseDouble(cols[10])
            });
        }
        return devices;
    }

    /// <summary>解析 nvidia-smi --query-compute-apps CSV（pid, gpu_uuid, used_memory MiB）。</summary>
    public static List<GpuProcess> ParseProcesses(string csv, IReadOnlyList<GpuDevice> devices)
    {
        var processes = new List<GpuProcess>();
        foreach (var rawLine in (csv ?? "").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            var cols = line.Split(',');
            if (cols.Length < 3) continue;
            if (!int.TryParse(cols[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                continue;
            var uuid = ParseText(cols[1]);
            int? gpuIndex = null;
            if (uuid != null)
            {
                foreach (var d in devices)
                {
                    if (string.Equals(d.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
                    {
                        gpuIndex = d.Index;
                        break;
                    }
                }
            }
            processes.Add(new GpuProcess
            {
                Pid = pid,
                GpuUuid = uuid,
                GpuIndex = gpuIndex,
                UsedMemoryBytes = ParseMibToBytes(cols[2])
            });
        }
        return processes;
    }

    /// <summary>把 GPU 进程 PID 映射到托管单元（遍历各 unit 的 cgroup.procs）；不抛异常。</summary>
    public static void AttachUnits(List<GpuProcess> processes, CgroupV2 cgroup)
    {
        if (processes.Count == 0) return;
        var pidToUnit = new Dictionary<int, string>();
        foreach (var unit in cgroup.ListUnits())
        {
            foreach (var pid in cgroup.ReadPidsForUnit(unit))
                pidToUnit[pid] = unit;
        }
        foreach (var p in processes)
        {
            if (pidToUnit.TryGetValue(p.Pid, out var unit)) p.Unit = unit;
        }
    }

    internal static long? ParseMibToBytes(string? value)
    {
        var v = ParseDouble(value);
        if (v is not double d || d < 0) return null;
        return (long)Math.Round(d * 1024d * 1024d);
    }

    internal static int? ParseInt(string? value)
    {
        var v = ParseDouble(value);
        if (v is not double d) return null;
        if (d > int.MaxValue || d < int.MinValue) return null;
        return (int)Math.Round(d);
    }

    internal static double? ParseDouble(string? value)
    {
        var t = (value ?? "").Trim();
        if (t.Length == 0 || t.StartsWith("[", StringComparison.Ordinal)) return null;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static string? ParseText(string? value)
    {
        var t = (value ?? "").Trim();
        if (t.Length == 0 || (t.StartsWith("[", StringComparison.Ordinal) && t.EndsWith("]", StringComparison.Ordinal)))
            return null;
        return t;
    }
}
