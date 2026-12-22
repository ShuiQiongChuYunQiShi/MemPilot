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

    private static readonly Regex UnitPattern = new(@"^[A-Za-z0-9][A-Za-z0-9:_.@\-]*\.scope$", RegexOptions.CultureInvariant);

    public static bool IsValidUnitName(string? unit)
        => !string.IsNullOrWhiteSpace(unit) && unit.Length <= 200 && UnitPattern.IsMatch(unit);

    public static string MakeUnitName(DateTime utcNow, int pid, string? suffix = null)
    {
        var s = string.IsNullOrWhiteSpace(suffix) ? Guid.NewGuid().ToString("N")[..8] : suffix;
        return "mempilot-" + utcNow.ToUniversalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
            + "-" + pid.ToString(CultureInfo.InvariantCulture) + "-" + s + ".scope";
    }

    public static long? MemoryMbToBytes(int? memoryMb)
        => memoryMb is null ? null : (long)memoryMb.Value * 1024L * 1024L;

    public static List<string> BuildArgs(string unit, string slice, string command,
        IReadOnlyList<string> commandArgs, long? memoryMaxBytes)
    {
        if (!IsValidUnitName(unit)) throw new ArgumentException("invalid unit name", nameof(unit));
        if (string.IsNullOrWhiteSpace(command)) throw new ArgumentException("command required", nameof(command));
        var args = new List<string>
        {
            "--user", "--scope", "--quiet", "--same-dir", "--expand-environment=no",
            "--unit=" + unit, "--slice=" + slice
        };
        if (memoryMaxBytes is > 0)
            args.Add("--property=MemoryMax=" + memoryMaxBytes.Value.ToString(CultureInfo.InvariantCulture));
        args.Add("--");
        args.Add(command);
        if (commandArgs != null) args.AddRange(commandArgs);
        return args;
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
