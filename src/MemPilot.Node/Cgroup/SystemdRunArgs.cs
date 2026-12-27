using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MemPilot.Node.Cgroup;

internal static class SystemdRunArgs
{
    public const int MinSampleMs = 50;
    public const int MaxSampleMs = 60000;
    public const int DefaultSampleMs = 250;
    public const int MaxMemoryMb = 1048576;
    public const int DefaultDaemonIntervalSeconds = 5;
    public const int MinDaemonIntervalSeconds = 1;
    public const int MaxDaemonIntervalSeconds = 3600;
    public const int SessionRetentionDays = 30;
    public const int ScopeHistoryRetentionDays = 14;
    public const string DefaultGroup = "default";
    public const int MinPriority = 1;
    public const int MaxPriority = 10;
    public const int DefaultPriority = 5;
    public const int MinCpuQuotaPercent = 1;
    public const int MaxCpuQuotaPercent = 100000;
    public const int MinPidsMax = 1;
    public const int MaxPidsMax = 4194304;

    private static readonly Regex UnitPattern = new(@"^[A-Za-z0-9][A-Za-z0-9:_.@\-]*\.(scope|service)$", RegexOptions.CultureInvariant);
    private static readonly Regex GroupPattern = new(@"^[a-z0-9][a-z0-9_\-]{0,31}$", RegexOptions.CultureInvariant);

    public static bool IsValidUnitName(string? unit)
        => !string.IsNullOrWhiteSpace(unit) && unit.Length <= 200 && UnitPattern.IsMatch(unit);

    /// <summary>策略组名：小写字母/数字开头，最多 32 字符，允许 <c>_</c> 与 <c>-</c>。</summary>
    public static bool IsValidGroupName(string? group)
        => !string.IsNullOrWhiteSpace(group) && group.Length <= 32 && GroupPattern.IsMatch(group);

    public static int ClampPriority(int priority)
        => Math.Clamp(priority, MinPriority, MaxPriority);

    /// <summary>优先级映射到 cgroup v2 <c>cpu.weight</c>（1..10000，默认 100）。</summary>
    public static long PriorityToCpuWeight(int priority)
        => Math.Clamp((long)ClampPriority(priority) * 100L, 1L, 10000L);

    /// <summary>生成 <c>mempilot-[group-]&lt;ts&gt;-&lt;pid&gt;-&lt;rand&gt;.scope</c>；group 为空时保持 L1 旧格式。</summary>
    public static string MakeUnitName(DateTime utcNow, int pid, string? suffix = null, string? group = null)
        => MakeUnitNameCore(utcNow, pid, suffix, group, ".scope");

    /// <summary>v0.96.0：生成后台作业的 transient service 名（与 scope 同样的命名规则，便于按组解析）。</summary>
    public static string MakeServiceUnitName(DateTime utcNow, int pid, string? suffix = null, string? group = null)
        => MakeUnitNameCore(utcNow, pid, suffix, group, ".service");

    private static string MakeUnitNameCore(DateTime utcNow, int pid, string? suffix, string? group, string unitSuffix)
    {
        var s = string.IsNullOrWhiteSpace(suffix) ? Guid.NewGuid().ToString("N")[..8] : suffix;
        var g = string.IsNullOrWhiteSpace(group) ? "" : group.Trim().ToLowerInvariant() + "-";
        return "mempilot-" + g + utcNow.ToUniversalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
            + "-" + pid.ToString(CultureInfo.InvariantCulture) + "-" + s + unitSuffix;
    }

    /// <summary>从 unit 名（<c>.scope</c> 或 <c>.service</c>）解析策略组；L1 旧格式或无组名时返回 <c>default</c>。</summary>
    public static string ParseGroupFromUnit(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit)) return DefaultGroup;
        var name = unit.Trim();
        // v0.96.0：单元泛化 scope|service——后台作业是 transient service，与 scope 同一套命名规则。
        if (name.EndsWith(".scope", StringComparison.Ordinal)) name = name[..^".scope".Length];
        else if (name.EndsWith(".service", StringComparison.Ordinal)) name = name[..^".service".Length];
        else return DefaultGroup;
        const string prefix = "mempilot-";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return DefaultGroup;
        var parts = name[prefix.Length..].Split('-');
        if (parts.Length < 3) return DefaultGroup;
        var ts = parts[^3];
        var pid = parts[^2];
        var rand = parts[^1];
        if (ts.Length != 14 || !ts.All(char.IsAsciiDigit)) return DefaultGroup;
        if (pid.Length == 0 || !pid.All(char.IsAsciiDigit)) return DefaultGroup;
        if (rand.Length == 0) return DefaultGroup;
        var group = string.Join("-", parts[..^3]);
        return IsValidGroupName(group) ? group : DefaultGroup;
    }

    public static long? MemoryMbToBytes(int? memoryMb)
        => memoryMb is null ? null : (long)memoryMb.Value * 1024L * 1024L;

    public static List<string> BuildArgs(string unit, string slice, string command,
        IReadOnlyList<string> commandArgs, long? memoryMaxBytes,
        long? memoryHighBytes = null, long? swapMaxBytes = null, long? cpuWeight = null,
        int? cpuQuotaPercent = null, int? pidsMax = null,
        long? memoryMinBytes = null, string? cpus = null, int? ioWeight = null, int[]? gpuDevices = null)
    {
        if (!IsValidUnitName(unit)) throw new ArgumentException("invalid unit name", nameof(unit));
        if (string.IsNullOrWhiteSpace(command)) throw new ArgumentException("command required", nameof(command));
        var args = new List<string>
        {
            "--user", "--scope", "--quiet", "--same-dir", "--expand-environment=no",
            "--unit=" + unit, "--slice=" + slice
        };
        AddLimitProperties(args, memoryMaxBytes, memoryHighBytes, swapMaxBytes, cpuWeight, cpuQuotaPercent, pidsMax,
            memoryMinBytes, cpus, ioWeight, gpuDevices);
        args.Add("--");
        args.Add(command);
        if (commandArgs != null) args.AddRange(commandArgs);
        return args;
    }

    /// <summary>
    /// v0.96.0：后台作业的 transient service 参数（独立存活，不受调用者退出影响）。
    /// 主进程是 <c>mempilot jobs exec</c> worker，它负责启动命令、采样、写日志与终态。
    /// <c>--collect</c> 让 unit 结束后自动卸载（daemon 凭 unit 是否存在判定 lost）。
    /// </summary>
    public static List<string> BuildServiceArgs(string unit, string slice, string command,
        IReadOnlyList<string> commandArgs, long? memoryMaxBytes,
        long? memoryHighBytes = null, long? swapMaxBytes = null, long? cpuWeight = null,
        int? cpuQuotaPercent = null, int? pidsMax = null,
        long? memoryMinBytes = null, string? cpus = null, int? ioWeight = null, int[]? gpuDevices = null)
    {
        if (!IsValidUnitName(unit)) throw new ArgumentException("invalid unit name", nameof(unit));
        if (!unit.EndsWith(".service", StringComparison.Ordinal))
            throw new ArgumentException("service unit name must end with .service", nameof(unit));
        if (string.IsNullOrWhiteSpace(command)) throw new ArgumentException("command required", nameof(command));
        var args = new List<string>
        {
            "--user", "--quiet", "--collect",
            "--unit=" + unit, "--slice=" + slice
        };
        AddLimitProperties(args, memoryMaxBytes, memoryHighBytes, swapMaxBytes, cpuWeight, cpuQuotaPercent, pidsMax,
            memoryMinBytes, cpus, ioWeight, gpuDevices);
        args.Add("--");
        args.Add(command);
        if (commandArgs != null) args.AddRange(commandArgs);
        return args;
    }

    private static void AddLimitProperties(List<string> args, long? memoryMaxBytes, long? memoryHighBytes,
        long? swapMaxBytes, long? cpuWeight, int? cpuQuotaPercent, int? pidsMax,
        long? memoryMinBytes = null, string? cpus = null, int? ioWeight = null, int[]? gpuDevices = null)
    {
        if (memoryMaxBytes is > 0)
            args.Add("--property=MemoryMax=" + memoryMaxBytes.Value.ToString(CultureInfo.InvariantCulture));
        if (memoryHighBytes is > 0)
            args.Add("--property=MemoryHigh=" + memoryHighBytes.Value.ToString(CultureInfo.InvariantCulture));
        if (swapMaxBytes is long swap)
            args.Add("--property=MemorySwapMax=" + swap.ToString(CultureInfo.InvariantCulture));
        if (cpuWeight is > 0)
            args.Add("--property=CPUWeight=" + cpuWeight.Value.ToString(CultureInfo.InvariantCulture));
        if (cpuQuotaPercent is int quota)
            args.Add("--property=CPUQuota=" + quota.ToString(CultureInfo.InvariantCulture) + "%");
        if (pidsMax is int pids)
            args.Add("--property=TasksMax=" + pids.ToString(CultureInfo.InvariantCulture));
        // v0.98.0：更深 controller 隔离 + GPU 设备可见性（CUDA_VISIBLE_DEVICES 为软隔离）。
        if (memoryMinBytes is > 0)
            args.Add("--property=MemoryMin=" + memoryMinBytes.Value.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(cpus))
            args.Add("--property=AllowedCPUs=" + cpus.Trim());
        if (ioWeight is int io && io >= ResourceLimits.MinIoWeight && io <= ResourceLimits.MaxIoWeight)
            args.Add("--property=IOWeight=" + io.ToString(CultureInfo.InvariantCulture));
        if (gpuDevices is { Length: > 0 })
            args.Add("--setenv=CUDA_VISIBLE_DEVICES=" + ResourceLimits.FormatGpuDevices(gpuDevices));
    }
}

internal static class SystemdCli
{
    public static (int ExitCode, string StdOut, string StdErr) Run(string fileName, IReadOnlyList<string> args, int timeoutMs = 5000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", "failed to start " + fileName);
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return (-1, "", "timeout after " + timeoutMs + " ms");
            }
            return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    public static string? ResolveManagerCgroup(string? cgroupRoot = null,
        Func<string, IReadOnlyList<string>, (int, string, string)>? runner = null)
    {
        var run = runner ?? ((f, a) => Run(f, a));
        var r = run("systemctl", new[] { "--user", "show", "-p", "ControlGroup", "--value" });
        if (r.Item1 == 0)
        {
            var parsed = CgroupV2.ParseManagerCgroupOutput(r.Item2);
            if (parsed != null) return parsed;
        }
        return CgroupV2.FindManagerCgroupByScan(cgroupRoot ?? CgroupV2.DefaultRoot);
    }

    public static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }
}
