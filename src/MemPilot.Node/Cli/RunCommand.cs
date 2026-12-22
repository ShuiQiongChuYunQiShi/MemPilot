using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Cli;

internal static class RunCommand
{
    internal sealed class Options
    {
        public string? Project;
        public string? Label;
        public int? MemoryMb;
        public int SampleMs = SystemdRunArgs.DefaultSampleMs;
        public bool Json;
        public bool Pretty;
        public bool Help;
        public List<string> Command = new();
    }

    internal static Options? Parse(string[] args, out string? error)
    {
        error = null;
        var o = new Options();
        int i = 0;
        for (; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--") { i++; break; }
            if (!a.StartsWith("-", StringComparison.Ordinal)) break;
            switch (a)
            {
                case "--project":
                    if (i + 1 >= args.Length) { error = "--project needs a value"; return null; }
                    o.Project = args[++i];
                    break;
                case "--label":
                    if (i + 1 >= args.Length) { error = "--label needs a value"; return null; }
                    o.Label = args[++i];
                    break;
                case "--memory-mb":
                    if (i + 1 >= args.Length) { error = "--memory-mb needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mb) ||
                        mb < 1 || mb > SystemdRunArgs.MaxMemoryMb)
                    {
                        error = "--memory-mb must be an integer between 1 and " + SystemdRunArgs.MaxMemoryMb;
                        return null;
                    }
                    o.MemoryMb = mb;
                    break;
                case "--sample-ms":
                    if (i + 1 >= args.Length) { error = "--sample-ms needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) ||
                        ms < SystemdRunArgs.MinSampleMs || ms > SystemdRunArgs.MaxSampleMs)
                    {
                        error = "--sample-ms must be an integer between " + SystemdRunArgs.MinSampleMs + " and " + SystemdRunArgs.MaxSampleMs;
                        return null;
                    }
                    o.SampleMs = ms;
                    break;
                case "--json": o.Json = true; break;
                case "--pretty": o.Pretty = true; break;
                case "--help" or "-h" or "/?":
                    o.Help = true;
                    return o;
                default:
                    error = "unknown option: " + a;
                    return null;
            }
        }
        for (; i < args.Length; i++) o.Command.Add(args[i]);
        if (o.Command.Count == 0)
        {
            error = "missing command (use: mempilot run [options] -- <command> [args...])";
            return null;
        }
        return o;
    }

    public static int Run(string[] args)
    {
        var o = Parse(args, out var err);
        if (o == null)
        {
            Console.Error.WriteLine("mempilot run: " + err);
            PrintUsage(Console.Error);
            return Program.ExitBadArgs;
        }
        if (o.Help)
        {
            PrintUsage(Console.Out);
            return Program.ExitOk;
        }
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("mempilot run: requires Linux with cgroup v2 and systemd-run");
            return Program.ExitFailure;
        }

        var manager = SystemdCli.ResolveManagerCgroup();
        if (manager == null)
        {
            Console.Error.WriteLine("mempilot run: cannot resolve the systemd user manager cgroup; run 'mempilot doctor'");
            return Program.ExitFailure;
        }
        var cgroup = new CgroupV2(CgroupV2.DefaultRoot, manager);
        var systemdRun = SystemdCli.FindOnPath("systemd-run") ?? "systemd-run";
        var unit = SystemdRunArgs.MakeUnitName(DateTime.UtcNow, Environment.ProcessId);
        long? maxBytes = SystemdRunArgs.MemoryMbToBytes(o.MemoryMb);

        List<string> sdArgs;
        try
        {
            sdArgs = SystemdRunArgs.BuildArgs(unit, CgroupV2.DefaultSlice, o.Command[0],
                o.Command.Skip(1).ToArray(), maxBytes);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("mempilot run: " + ex.Message);
            return Program.ExitBadArgs;
        }

        var scopeDir = cgroup.TryGetScopeDir(unit, out var sd) ? sd : "";
        var psi = new ProcessStartInfo
        {
            FileName = systemdRun,
            UseShellExecute = false,
            WorkingDirectory = Environment.CurrentDirectory
        };
        foreach (var a in sdArgs) psi.ArgumentList.Add(a);

        var startUtc = DateTime.UtcNow;
        var sw = Stopwatch.StartNew();
        Process? child;
        try { child = Process.Start(psi); }
        catch (Exception ex)
        {
            Console.Error.WriteLine("mempilot run: cannot start systemd-run: " + ex.Message);
            return Program.ExitFailure;
        }
        if (child == null)
        {
            Console.Error.WriteLine("mempilot run: systemd-run did not start");
            return Program.ExitFailure;
        }

        var agg = new SessionAggregator();
        int exitCode;
        ConsoleCancelEventHandler cancelHandler = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += cancelHandler;
        try
        {
            using (child)
            {
                while (!child.HasExited)
                {
                    agg.Observe(CgroupV2.ReadScopeStats(scopeDir, unit));
                    child.WaitForExit(o.SampleMs);
                }
                child.WaitForExit();
                exitCode = child.ExitCode;
                agg.Observe(CgroupV2.ReadScopeStats(scopeDir, unit));
            }
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
        sw.Stop();

        var record = new SessionRecord
        {
            SchemaVersion = 1,
            Id = Guid.NewGuid().ToString("N")[..12],
            Project = string.IsNullOrWhiteSpace(o.Project) ? null : o.Project.Trim(),
            Label = string.IsNullOrWhiteSpace(o.Label) ? null : o.Label.Trim(),
            Argv = o.Command.ToArray(),
            Cwd = Environment.CurrentDirectory,
            Unit = unit,
            StartUtc = startUtc,
            EndUtc = DateTime.UtcNow,
            DurationMs = sw.ElapsedMilliseconds,
            ExitCode = exitCode,
            MemoryMaxBytes = maxBytes,
            PeakMemoryBytes = agg.PeakMemoryBytes,
            AvgMemoryBytes = agg.AvgMemoryBytes,
            PeakPids = agg.PeakPids,
            CpuUsageUsec = agg.CpuUsageUsec,
            SampleCount = agg.SampleCount
        };

        var store = new SessionStore(NodePaths.ResolveDataDir());
        try { store.AppendSession(record); }
        catch (Exception ex) { Console.Error.WriteLine("mempilot run: warning: failed to record session: " + ex.Message); }

        if (o.Json) Console.WriteLine(NodeJson.Serialize(record, o.Pretty));
        else PrintSummary(record);
        return exitCode;
    }

    private static void PrintSummary(SessionRecord r)
    {
        var who = string.IsNullOrWhiteSpace(r.Project)
            ? (string.IsNullOrWhiteSpace(r.Label) ? "-" : r.Label)
            : (string.IsNullOrWhiteSpace(r.Label) ? r.Project : r.Project + "/" + r.Label);
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "session {0} ({1}) exit {2} · {3} ms · peak {4} · avg {5} · pids {6} · max {7}",
            r.Id, who, r.ExitCode, r.DurationMs, ByteText.Human(r.PeakMemoryBytes),
            ByteText.Human(r.AvgMemoryBytes), r.PeakPids?.ToString(CultureInfo.InvariantCulture) ?? "-",
            ByteText.Human(r.MemoryMaxBytes)));
    }

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("usage: mempilot run [options] -- <command> [args...]");
        w.WriteLine();
        w.WriteLine("  --project <name>    project tag recorded with the session");
        w.WriteLine("  --label <name>      label recorded with the session");
        w.WriteLine("  --memory-mb <N>     optional cgroup memory.max cap (1.." + SystemdRunArgs.MaxMemoryMb + ")");
        w.WriteLine("  --sample-ms <N>     sampling interval in ms (" + SystemdRunArgs.MinSampleMs + ".." + SystemdRunArgs.MaxSampleMs + ", default " + SystemdRunArgs.DefaultSampleMs + ")");
        w.WriteLine("  --json              print the session record as JSON instead of the summary line");
        w.WriteLine("  --pretty            indent JSON (with --json)");
        w.WriteLine("  --help, -h          show this help");
        w.WriteLine();
        w.WriteLine("The command runs inside a transient cgroup v2 scope under mempilot.slice via systemd-run --user.");
        w.WriteLine("The child exit code is passed through. Linux only.");
    }
}
