using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Models;

namespace MemPilot.Node.Gpu;

/// <summary>
/// 只读 GPU 探测：
/// - v0.98.0：NVIDIA <c>nvidia-smi</c> CSV 查询；
/// - v0.101.0：AMD sysfs（<c>/sys/class/drm/cardN/device</c> 的 vendor 0x1002、
///   <c>mem_info_vram_total|used</c>）；进程列表可选调用 <c>rocm-smi --showpids</c>，
///   不可用/无进程时 <c>processes=[]</c> 并在 <see cref="GpuSnapshot.ProcessNote"/> 如实注明。
/// 探测缺失/失败/0 设备一律返回 <c>Available=false</c> + <c>Error</c>，不伪造 0；
/// 进程归属通过 cgroup.procs 映射到 <c>mempilot.slice</c> 下的托管单元（找不到则 null）。
/// runner 与 sysfs 根目录可注入，Windows 单测用固定夹具。
/// </summary>
internal static class GpuProbe
{
    public const string Tool = "nvidia-smi";
    public const string Vendor = "nvidia";
    public const string AmdTool = "amd-sysfs";
    public const string AmdVendor = "amd";
    public const string DeviceQuery =
        "index,name,uuid,memory.total,memory.used,memory.free,utilization.gpu,utilization.memory,temperature.gpu,power.draw,power.limit";
    public const string ProcessQuery = "pid,gpu_uuid,used_memory";
    private const string AmdVendorId = "0x1002";

    private static readonly Regex CardDirRegex = new(@"^card(\d+)$", RegexOptions.Compiled);
    private static readonly Regex GpuIndexRegex = new(@"GPU\[(\d+)\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex PidLabelRegex = new(@"\bPID\b\s*[:=]?\s*(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex GpuLabelRegex = new(@"\bGPU\b\s*[:=]?\s*(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex MemRegex = new(@"(\d+(?:\.\d+)?)\s*(GiB|GB|MiB|MB|KiB|KB|B)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static GpuSnapshot Collect(
        Func<string, IReadOnlyList<string>, (int ExitCode, string StdOut, string StdErr)>? runner = null,
        CgroupV2? cgroup = null,
        Func<DateTime>? utcNow = null,
        string? amdSysfsRoot = null)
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
        string? nvidiaError = null;
        try
        {
            r = run(Tool, new[] { "--query-gpu=" + DeviceQuery, "--format=csv,noheader,nounits" });
        }
        catch (Exception ex)
        {
            nvidiaError = "nvidia-smi failed: " + ex.Message;
            r = (1, "", nvidiaError);
        }
        if (nvidiaError == null && r.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(r.StdErr) ? r.StdOut : r.StdErr;
            nvidiaError = string.IsNullOrWhiteSpace(detail)
                ? "nvidia-smi exited with code " + r.ExitCode.ToString(CultureInfo.InvariantCulture)
                : detail.Trim();
        }
        if (nvidiaError == null)
        {
            var devices = ParseDevices(r.StdOut ?? "");
            if (devices.Count == 0)
            {
                nvidiaError = "nvidia-smi reported no GPU devices";
            }
            else
            {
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
        }

        // v0.101.0：NVIDIA 不可用/无设备时尝试 AMD sysfs；两者都不可用仍返回明确的不可用原因。
        var amd = TryCollectAmd(run, cgroup, now, amdSysfsRoot ?? "/sys/class/drm");
        if (amd.Snapshot != null) return amd.Snapshot;

        snapshot.Tool = Tool;
        snapshot.Vendor = Vendor;
        snapshot.Error = nvidiaError;
        return snapshot;
    }

    /// <summary>AMD sysfs 探测（只读）；找不到 AMD 卡或 VRAM 信息不可读时返回 null 与原因。</summary>
    internal static (GpuSnapshot? Snapshot, string? Error) TryCollectAmd(
        Func<string, IReadOnlyList<string>, (int ExitCode, string StdOut, string StdErr)> runner,
        CgroupV2? cgroup, DateTime now, string sysfsRoot)
    {
        if (string.IsNullOrWhiteSpace(sysfsRoot) || !Directory.Exists(sysfsRoot))
            return (null, "amd sysfs not found");
        var cards = new List<(int Number, string Dir)>();
        try
        {
            foreach (var dir in Directory.GetDirectories(sysfsRoot))
            {
                var m = CardDirRegex.Match(Path.GetFileName(dir));
                if (!m.Success) continue;
                if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
                    continue;
                cards.Add((num, dir));
            }
        }
        catch (Exception ex)
        {
            return (null, "amd sysfs scan failed: " + ex.Message);
        }
        cards.Sort((a, b) => a.Number.CompareTo(b.Number));

        var devices = new List<GpuDevice>();
        bool sawAmd = false;
        foreach (var (cardNumber, dir) in cards)
        {
            var devDir = Path.Combine(dir, "device");
            var vendor = TryReadTrimmed(Path.Combine(devDir, "vendor"));
            if (!string.Equals(vendor, AmdVendorId, StringComparison.OrdinalIgnoreCase)) continue;
            sawAmd = true;
            var total = TryReadLong(Path.Combine(devDir, "mem_info_vram_total"));
            var used = TryReadLong(Path.Combine(devDir, "mem_info_vram_used"));
            if (total is not > 0 || used is null || used < 0) continue;

            int? tempC = null;
            double? powerW = null, powerLimitW = null;
            var hwmonDir = FirstSubdirectory(Path.Combine(devDir, "hwmon"), "hwmon*");
            if (hwmonDir != null)
            {
                var tempMilli = TryReadLong(Path.Combine(hwmonDir, "temp1_input"));
                if (tempMilli is long t) tempC = (int)Math.Round(t / 1000.0);
                var powerMicro = TryReadLong(Path.Combine(hwmonDir, "power1_average"));
                if (powerMicro is long p) powerW = Math.Round(p / 1_000_000.0, 1);
                var capMicro = TryReadLong(Path.Combine(hwmonDir, "power1_cap"));
                if (capMicro is long c) powerLimitW = Math.Round(c / 1_000_000.0, 1);
            }
            int? busy = null;
            var busyLong = TryReadLong(Path.Combine(devDir, "gpu_busy_percent"));
            if (busyLong is long bl && bl >= 0 && bl <= 100) busy = (int)bl;

            devices.Add(new GpuDevice
            {
                Index = devices.Count,
                CardNumber = cardNumber,
                Name = ReadAmdName(devDir),
                Uuid = TryReadTrimmed(Path.Combine(devDir, "unique_id")),
                MemoryTotalBytes = total.Value,
                MemoryUsedBytes = used.Value,
                MemoryFreeBytes = Math.Max(0, total.Value - used.Value),
                UtilizationGpuPercent = busy,
                UtilizationMemoryPercent = null,
                TemperatureC = tempC,
                PowerDrawW = powerW,
                PowerLimitW = powerLimitW
            });
        }
        if (devices.Count == 0)
        {
            return (null, sawAmd ? "amd sysfs vram info unavailable" : "no AMD GPU found in sysfs");
        }

        var snapshot = new GpuSnapshot
        {
            SchemaVersion = 1,
            Available = true,
            Tool = AmdTool,
            Vendor = AmdVendor,
            T = now,
            Devices = devices.ToArray(),
            Processes = Array.Empty<GpuProcess>()
        };
        try
        {
            var r = runner("rocm-smi", new[] { "--showpids" });
            if (r.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(r.StdErr) ? r.StdOut : r.StdErr;
                snapshot.ProcessNote = "rocm-smi --showpids unavailable"
                    + (string.IsNullOrWhiteSpace(detail) ? "" : ": " + detail.Trim());
            }
            else
            {
                var parsed = ParseRocmSmiProcesses(r.StdOut ?? "", snapshot.Devices);
                if (parsed.Count > 0)
                {
                    if (cgroup != null) AttachUnits(parsed, cgroup);
                    snapshot.Processes = parsed.ToArray();
                    snapshot.ProcessNote = "rocm-smi --showpids";
                }
                else
                {
                    snapshot.ProcessNote = (r.StdOut ?? "").Contains("No KFD", StringComparison.OrdinalIgnoreCase)
                        ? "rocm-smi --showpids: no KFD processes"
                        : "rocm-smi --showpids reported no parseable processes";
                }
            }
        }
        catch (Exception ex)
        {
            snapshot.ProcessNote = "rocm-smi --showpids unavailable: " + ex.Message;
        }
        return (snapshot, null);
    }

    private static string ReadAmdName(string devDir)
    {
        var product = TryReadTrimmed(Path.Combine(devDir, "product_name"));
        if (!string.IsNullOrWhiteSpace(product)) return product!;
        var uevent = TryReadText(Path.Combine(devDir, "uevent"));
        if (!string.IsNullOrWhiteSpace(uevent))
        {
            foreach (var line in uevent!.Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("PCI_SLOT_NAME=", StringComparison.Ordinal))
                    return "AMD GPU (" + t["PCI_SLOT_NAME=".Length..].Trim() + ")";
            }
        }
        return "AMD GPU";
    }

    private static string? FirstSubdirectory(string dir, string pattern)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            var matches = Directory.GetDirectories(dir, pattern).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            return matches.Length > 0 ? matches[0] : null;
        }
        catch { return null; }
    }

    private static string? TryReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    private static string? TryReadTrimmed(string path)
    {
        var t = TryReadText(path);
        return string.IsNullOrWhiteSpace(t) ? null : t.Trim();
    }

    private static long? TryReadLong(string path)
    {
        var t = TryReadTrimmed(path);
        if (t == null) return null;
        return long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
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

    /// <summary>
    /// 解析 <c>rocm-smi --showpids</c> 输出（尽力而为；支持 JSON 数组/对象或常见文本行：
    /// 含 <c>PID: 1234</c> / <c>GPU[0]</c> / 显存单位）。无法解析返回空表，调用方在 ProcessNote 注明。
    /// </summary>
    public static List<GpuProcess> ParseRocmSmiProcesses(string output, IReadOnlyList<GpuDevice> devices)
    {
        var result = new List<GpuProcess>();
        var text = (output ?? "").Trim();
        if (text.Length == 0 || text.Contains("No KFD PIDs", StringComparison.OrdinalIgnoreCase)) return result;

        if (text.StartsWith("{", StringComparison.Ordinal) || text.StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                CollectJsonProcesses(doc.RootElement, result, devices);
                return result;
            }
            catch { /* fall through to text parsing */ }
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("=") || line.StartsWith("---", StringComparison.Ordinal)) continue;
            if (line.Contains("ROCm System Management Interface", StringComparison.OrdinalIgnoreCase)
                || line.Contains("End of ROCm SMI Log", StringComparison.OrdinalIgnoreCase)
                || line.Contains("KFD Processes", StringComparison.OrdinalIgnoreCase)) continue;

            int? pid = null;
            var mp = PidLabelRegex.Match(line);
            if (mp.Success && int.TryParse(mp.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var labelPid))
                pid = labelPid;
            if (pid == null)
            {
                // 常见表格行：可选 GPU[0] 前缀 + PID + 进程名/显存
                var stripped = GpuIndexRegex.Replace(line, "").Trim().TrimStart(':').Trim();
                var first = stripped.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
                // v0.106.0（D33）：纯统计/表头行（"4096 MiB used" / "1234 2048 MiB" / "PID GPU Memory"）
                // 的第二列通常是数字或内存单位——不是进程名，不能被当成 PID。
                if (first.Length >= 2 && int.TryParse(first[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rowPid)
                    && rowPid > 0 && !string.Equals(first[0], first[1], StringComparison.Ordinal)
                    && !IsNumericOrUnitToken(first[1]))
                    pid = rowPid;
            }
            if (pid is not > 0) continue;

            int? gpuIndex = null;
            var mg = GpuIndexRegex.Match(line);
            if (!mg.Success) mg = GpuLabelRegex.Match(line);
            if (mg.Success && int.TryParse(mg.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var gi))
            {
                if (devices.Count == 0 || devices.Any(d => d.Index == gi)) gpuIndex = gi;
            }
            long? usedBytes = null;
            var mm = MemRegex.Match(line);
            if (mm.Success && double.TryParse(mm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                usedBytes = ToBytes(val, mm.Groups[2].Value);
            var existing = result.FirstOrDefault(x => x.Pid == pid.Value);
            if (existing == null)
            {
                result.Add(new GpuProcess
                {
                    Pid = pid.Value,
                    GpuIndex = gpuIndex,
                    UsedMemoryBytes = usedBytes
                });
            }
            else
            {
                existing.GpuIndex ??= gpuIndex;
                existing.UsedMemoryBytes ??= usedBytes;
            }
        }
        return result;
    }

    private static void CollectJsonProcesses(JsonElement el, List<GpuProcess> result, IReadOnlyList<GpuDevice> devices)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray()) CollectJsonProcesses(item, result, devices);
            return;
        }
        if (el.ValueKind != JsonValueKind.Object) return;
        int? pid = null, gpu = null;
        long? used = null;
        foreach (var prop in el.EnumerateObject())
        {
            var name = prop.Name.Replace("_", "").Replace("-", "").ToLowerInvariant();
            var v = prop.Value;
            if (name is "pid" or "processid" && TryJsonInt(v, out var p)) pid = p;
            else if (name is "gpu" or "gpuindex" or "device" or "deviceindex" && TryJsonInt(v, out var g)) gpu = g;
            else if ((name.Contains("used") || name.Contains("vram") || name.Contains("memory") || name.Contains("mem"))
                     && TryJsonNumber(v, out var num))
            {
                if (name.Contains("mb")) used = (long)Math.Round(num * 1024d * 1024d);
                else if (name.Contains("kb")) used = (long)Math.Round(num * 1024d);
                else if (name.Contains("gb")) used = (long)Math.Round(num * 1024d * 1024d * 1024d);
                else used = (long)Math.Round(num);
            }
            else if (v.ValueKind == JsonValueKind.Object || v.ValueKind == JsonValueKind.Array)
            {
                CollectJsonProcesses(v, result, devices);
            }
        }
        if (pid is > 0)
        {
            if (gpu is int g && devices.Count > 0 && !devices.Any(d => d.Index == g)) gpu = null;
            result.Add(new GpuProcess { Pid = pid.Value, GpuIndex = gpu, UsedMemoryBytes = used });
        }
    }

    private static bool IsNumericOrUnitToken(string token)
    {
        var t = (token ?? "").Trim().Trim(',', ';', '|');
        if (t.Length == 0) return true;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return true;
        return t.ToUpperInvariant() is "B" or "KB" or "KIB" or "MB" or "MIB" or "GB" or "GIB" or "TB" or "TIB"
            or "USED" or "VRAM" or "GPU" or "PID" or "%";
    }

    private static bool TryJsonInt(JsonElement v, out int value)
    {
        value = 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) { value = n; return true; }
        if (v.ValueKind == JsonValueKind.String)
        {
            var s = (v.GetString() ?? "").Trim();
            var m = Regex.Match(s, @"(\d+)");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n2)) { value = n2; return true; }
        }
        return false;
    }

    private static bool TryJsonNumber(JsonElement v, out double value)
    {
        value = 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) { value = d; return true; }
        if (v.ValueKind == JsonValueKind.String
            && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d2))
        { value = d2; return true; }
        return false;
    }

    private static long? ToBytes(double value, string unit)
    {
        if (value < 0) return null;
        double mult = unit.ToUpperInvariant() switch
        {
            "GB" or "GIB" => 1024d * 1024d * 1024d,
            "MB" or "MIB" => 1024d * 1024d,
            "KB" or "KIB" => 1024d,
            _ => 1d
        };
        return (long)Math.Round(value * mult);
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
