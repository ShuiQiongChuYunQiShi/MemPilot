using System.Globalization;
using MemPilot.Node.Models;

namespace MemPilot.Node.Cgroup;

/// <summary>
/// cgroup v2 读写器。路径根可注入，便于在 Windows 单测里用临时目录构造假 cgroup 树；
/// 生产默认 /sys/fs/cgroup + /proc。所有读取失败返回 null、写入失败返回 false + 原因，
/// 不抛异常、不把不可用写成 0。
/// </summary>
internal sealed class CgroupV2
{
    public const string DefaultRoot = "/sys/fs/cgroup";
    public const string DefaultProcRoot = "/proc";
    public const string DefaultSlice = "mempilot.slice";

    public string Root { get; }
    public string ProcRoot { get; }
    public string SliceName { get; }
    /// <summary>v0.95.0：可在运行中更新（systemd user manager 重启后 cgroup 路径可能变化）。</summary>
    public string? ManagerCgroup { get; private set; }

    public CgroupV2(string root = DefaultRoot, string? managerCgroup = null,
        string sliceName = DefaultSlice, string procRoot = DefaultProcRoot)
    {
        Root = root;
        ManagerCgroup = NormalizeManagerCgroup(managerCgroup);
        SliceName = sliceName;
        ProcRoot = procRoot;
    }

    /// <summary>更新 user manager cgroup 路径；归一化失败返回 false 并保留旧值。</summary>
    public bool UpdateManagerCgroup(string? value)
    {
        var normalized = NormalizeManagerCgroup(value);
        if (normalized == null) return false;
        ManagerCgroup = normalized;
        return true;
    }

    public static string? NormalizeManagerCgroup(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim().Replace('\\', '/');
        if (!s.StartsWith('/')) s = "/" + s;
        s = s.TrimEnd('/');
        if (s.Length == 0 || s == "/" || s.Contains("..", StringComparison.Ordinal)) return null;
        return s;
    }

    /// <summary>解析 <c>systemctl --user show -p ControlGroup --value</c> 或带 ControlGroup= 前缀的输出。</summary>
    public static string? ParseManagerCgroupOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("ControlGroup=", StringComparison.Ordinal))
                line = line["ControlGroup=".Length..].Trim();
            if (line.StartsWith('/') && !line.Any(char.IsWhiteSpace))
                return NormalizeManagerCgroup(line);
        }
        return null;
    }

    public bool TryGetSliceDir(out string sliceDir)
    {
        sliceDir = "";
        if (ManagerCgroup is null) return false;
        sliceDir = CombineUnderRoot(Root, ManagerCgroup, SliceName);
        return true;
    }

    public bool TryGetScopeDir(string unit, out string scopeDir)
    {
        scopeDir = "";
        if (ManagerCgroup is null || string.IsNullOrWhiteSpace(unit)) return false;
        scopeDir = CombineUnderRoot(Root, ManagerCgroup, SliceName, unit);
        return true;
    }

    private static string CombineUnderRoot(string root, params string[] parts)
    {
        var result = root;
        foreach (var part in parts)
        {
            var p = part.Replace('\\', '/').Trim('/');
            if (p.Length == 0) continue;
            result = Path.Combine(result, p.Replace('/', Path.DirectorySeparatorChar));
        }
        return result;
    }

    public static long? ReadLongFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path).Trim();
            if (text.Length == 0 || text == "max") return null;
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
        }
        catch { return null; }
    }

    /// <summary>写 cgroup 伪文件；失败返回 false 并给出原因，不抛异常。</summary>
    public static bool TryWriteFile(string path, string content, out string? error)
    {
        error = null;
        try
        {
            File.WriteAllText(path, content);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>写数值属性；null 写字面量 <c>max</c>（解除限制）。</summary>
    public static bool TryWriteLong(string path, long? value, out string? error)
        => TryWriteFile(path, value is long v ? v.ToString(CultureInfo.InvariantCulture) : "max", out error);

    /// <summary>解析 cgroup.events 的 populated/frozen；缺失字段为 null。</summary>
    public static (bool? Populated, bool? Frozen) ReadCgroupEvents(string path)
    {
        bool? populated = null, frozen = null;
        try
        {
            if (!File.Exists(path)) return (null, null);
            foreach (var raw in File.ReadLines(path))
            {
                var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                if (parts[0] == "populated") populated = parts[1] == "1";
                else if (parts[0] == "frozen") frozen = parts[1] == "1";
            }
        }
        catch { }
        return (populated, frozen);
    }

    /// <summary>解析 memory.events 的 high/oom/oom_kill 计数；缺失为 null。</summary>
    public static (long? High, long? Oom, long? OomKill) ReadMemoryEvents(string path)
    {
        long? high = null, oom = null, oomKill = null;
        try
        {
            if (!File.Exists(path)) return (null, null, null);
            foreach (var raw in File.ReadLines(path))
            {
                var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 ||
                    !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                    continue;
                switch (parts[0])
                {
                    case "high": high = v; break;
                    case "oom": oom = v; break;
                    case "oom_kill": oomKill = v; break;
                }
            }
        }
        catch { }
        return (high, oom, oomKill);
    }

    public static long? ReadCpuUsageUsec(string cpuStatPath) => ReadCpuStat(cpuStatPath).UsageUsec;

    /// <summary>v0.98.0：读 cpu.stat 的 usage_usec / throttled_usec / nr_throttled（缺失为 null）。</summary>
    public static (long? UsageUsec, long? ThrottledUsec, long? ThrottledCount) ReadCpuStat(string cpuStatPath)
    {
        long? usage = null, throttled = null, nrThrottled = null;
        try
        {
            if (!File.Exists(cpuStatPath)) return (null, null, null);
            foreach (var raw in File.ReadLines(cpuStatPath))
            {
                var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 ||
                    !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                    continue;
                switch (parts[0])
                {
                    case "usage_usec": usage = v; break;
                    case "throttled_usec": throttled = v; break;
                    case "nr_throttled": nrThrottled = v; break;
                }
            }
        }
        catch { }
        return (usage, throttled, nrThrottled);
    }

    /// <summary>v0.98.0：读单值伪文件（如 cpuset.cpus）；缺失/空白返回 null。</summary>
    public static string? ReadTextFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var t = File.ReadAllText(path).Trim();
            return t.Length == 0 ? null : t;
        }
        catch { return null; }
    }

    /// <summary>v0.98.0：读 key value 文件中的单个键（如 memory.events 的 max）；缺失为 null。</summary>
    public static long? ReadKeyValueFile(string path, string key)
    {
        try
        {
            if (!File.Exists(path)) return null;
            foreach (var raw in File.ReadLines(path))
            {
                var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0] == key &&
                    long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                    return v;
            }
        }
        catch { }
        return null;
    }

    /// <summary>v0.98.0：读 io.weight（格式 "default N"，也兼容裸数字）；缺失为 null。</summary>
    public static long? ReadIoWeight(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            foreach (var raw in File.ReadLines(path))
            {
                var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0] == "default" &&
                    long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                    return v;
                if (parts.Length == 1 &&
                    long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var single))
                    return single;
            }
        }
        catch { }
        return null;
    }

    /// <summary>v0.98.0：读单元 cgroup.procs 的 PID 列表（供 GPU 进程归属映射）；失败返回空。</summary>
    public static List<int> ReadPids(string unitDir)
    {
        var pids = new List<int>();
        try
        {
            var path = Path.Combine(unitDir, "cgroup.procs");
            if (!File.Exists(path)) return pids;
            foreach (var raw in File.ReadLines(path))
            {
                if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid))
                    pids.Add(pid);
            }
        }
        catch { }
        return pids;
    }

    public List<int> ReadPidsForUnit(string unit)
        => TryGetScopeDir(unit, out var dir) ? ReadPids(dir) : new List<int>();

    /// <summary>v0.98.0：读根 cgroup.controllers（排序去重）；缺失返回空数组。</summary>
    public static string[] ReadControllers(string? root = null)
    {
        try
        {
            var path = Path.Combine(root ?? DefaultRoot, "cgroup.controllers");
            if (!File.Exists(path)) return Array.Empty<string>();
            return File.ReadAllText(path)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    public static ScopeStats? ReadScopeStats(string scopeDir, string unit)
    {
        try { if (!Directory.Exists(scopeDir)) return null; }
        catch { return null; }
        var events = ReadCgroupEvents(Path.Combine(scopeDir, "cgroup.events"));
        var memEventsPath = Path.Combine(scopeDir, "memory.events");
        var memEvents = ReadMemoryEvents(memEventsPath);
        var cpuStat = ReadCpuStat(Path.Combine(scopeDir, "cpu.stat"));
        return new ScopeStats
        {
            Unit = unit,
            MemoryCurrentBytes = ReadLongFile(Path.Combine(scopeDir, "memory.current")),
            MemoryPeakBytes = ReadLongFile(Path.Combine(scopeDir, "memory.peak")),
            MemoryMaxBytes = ReadLongFile(Path.Combine(scopeDir, "memory.max")),
            MemoryHighBytes = ReadLongFile(Path.Combine(scopeDir, "memory.high")),
            MemoryMinBytes = ReadLongFile(Path.Combine(scopeDir, "memory.min")),
            SwapMaxBytes = ReadLongFile(Path.Combine(scopeDir, "memory.swap.max")),
            CpuWeight = ReadLongFile(Path.Combine(scopeDir, "cpu.weight")),
            Cpus = ReadTextFile(Path.Combine(scopeDir, "cpuset.cpus")),
            IoWeight = ReadIoWeight(Path.Combine(scopeDir, "io.weight")),
            PidsCurrent = ReadLongFile(Path.Combine(scopeDir, "pids.current")),
            PidsPeak = ReadLongFile(Path.Combine(scopeDir, "pids.peak")),
            CpuUsageUsec = cpuStat.UsageUsec,
            CpuThrottledUsec = cpuStat.ThrottledUsec,
            CpuThrottledCount = cpuStat.ThrottledCount,
            Frozen = events.Frozen,
            Populated = events.Populated,
            OomKills = memEvents.OomKill,
            MemoryMaxEvents = ReadKeyValueFile(memEventsPath, "max")
        };
    }

    public ScopeStats? ReadScope(string unit)
        => TryGetScopeDir(unit, out var dir) ? ReadScopeStats(dir, unit) : null;

    /// <summary>
    /// v0.96.0：单元泛化——列出 <c>mempilot.slice</c> 下的 <c>.scope</c> 与 <c>.service</c> 目录。
    /// 后台作业是 transient service，与前台 scope 同属一个 slice，策略/观测/运行器共用一套读取逻辑。
    /// </summary>
    public string[] ListUnits()
    {
        if (!TryGetSliceDir(out var sliceDir)) return Array.Empty<string>();
        try
        {
            if (!Directory.Exists(sliceDir)) return Array.Empty<string>();
            var names = new List<string>();
            foreach (var d in Directory.GetDirectories(sliceDir))
            {
                var n = Path.GetFileName(d);
                if (!string.IsNullOrEmpty(n) &&
                    (n.EndsWith(".scope", StringComparison.Ordinal) || n.EndsWith(".service", StringComparison.Ordinal)))
                    names.Add(n);
            }
            names.Sort(StringComparer.Ordinal);
            return names.ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>兼容旧名：现在返回 scope 与 service 两类单元（v0.96.0 起）。</summary>
    public string[] ListScopeUnits() => ListUnits();

    public ScopeStats[] ReadScopes()
    {
        if (!TryGetSliceDir(out var sliceDir)) return Array.Empty<ScopeStats>();
        var list = new List<ScopeStats>();
        foreach (var unit in ListUnits())
        {
            var s = ReadScopeStats(Path.Combine(sliceDir, unit), unit);
            if (s != null) list.Add(s);
        }
        return list.ToArray();
    }

    public (long? Current, long? Peak) ReadSliceMemory()
    {
        if (!TryGetSliceDir(out var sliceDir) || !Directory.Exists(sliceDir)) return (null, null);
        return (ReadLongFile(Path.Combine(sliceDir, "memory.current")),
                ReadLongFile(Path.Combine(sliceDir, "memory.peak")));
    }

    public static HostMemoryInfo ReadHostMemory(string? procMeminfoPath = null)
    {
        var path = procMeminfoPath ?? "/proc/meminfo";
        var info = new HostMemoryInfo();
        try
        {
            if (!File.Exists(path)) return info;
            foreach (var raw in File.ReadLines(path))
            {
                var idx = raw.IndexOf(':');
                if (idx <= 0) continue;
                var key = raw[..idx].Trim();
                var rest = raw[(idx + 1)..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (rest.Length == 0 || !long.TryParse(rest[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb))
                    continue;
                long bytes = rest.Length > 1 && rest[1].Equals("kB", StringComparison.OrdinalIgnoreCase) ? kb * 1024L : kb;
                switch (key)
                {
                    case "MemTotal": info.MemTotalBytes = bytes; break;
                    case "MemAvailable": info.MemAvailableBytes = bytes; break;
                    case "SwapTotal": info.SwapTotalBytes = bytes; break;
                    case "SwapFree": info.SwapFreeBytes = bytes; break;
                }
            }
        }
        catch { }
        return info;
    }

    public static string? FindManagerCgroupByScan(string cgroupRoot)
    {
        try
        {
            var userSlice = Path.Combine(cgroupRoot, "user.slice");
            if (!Directory.Exists(userSlice)) return null;
            foreach (var userDir in Directory.GetDirectories(userSlice).OrderBy(x => x, StringComparer.Ordinal))
            {
                foreach (var svc in Directory.GetDirectories(userDir, "user@*.service").OrderBy(x => x, StringComparer.Ordinal))
                    return "/" + Path.GetRelativePath(cgroupRoot, svc).Replace('\\', '/').TrimEnd('/');
            }
        }
        catch { }
        return null;
    }
}
