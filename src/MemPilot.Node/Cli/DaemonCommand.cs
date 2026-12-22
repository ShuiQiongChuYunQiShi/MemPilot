using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Cli;

internal static class DaemonCommand
{
    internal sealed class Options
    {
        public int IntervalSeconds = SystemdRunArgs.DefaultDaemonIntervalSeconds;
        public bool Once;
        public bool Json;
        public bool Pretty;
        public bool Help;
    }

    internal static Options? Parse(string[] args, out string? error)
    {
        error = null;
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--interval-seconds":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ||
                        n < SystemdRunArgs.MinDaemonIntervalSeconds || n > SystemdRunArgs.MaxDaemonIntervalSeconds)
                    {
                        error = "--interval-seconds must be an integer between "
                            + SystemdRunArgs.MinDaemonIntervalSeconds + " and " + SystemdRunArgs.MaxDaemonIntervalSeconds;
                        return null;
                    }
                    o.IntervalSeconds = n;
                    break;
                case "--once": o.Once = true; break;
                case "--json": o.Json = true; break;
                case "--pretty": o.Pretty = true; break;
                case "--help" or "-h" or "/?":
                    o.Help = true;
                    return o;
                default:
                    error = "unknown option: " + args[i];
                    return null;
            }
        }
        return o;
    }

    public static int Run(string[] args)
    {
        var o = Parse(args, out var err);
        if (o == null)
        {
            Console.Error.WriteLine("mempilot daemon: " + err);
            return Program.ExitBadArgs;
        }
        if (o.Help)
        {
            PrintUsage();
            return Program.ExitOk;
        }
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("mempilot daemon: requires Linux with cgroup v2 and systemd");
            return Program.ExitFailure;
        }
        var manager = SystemdCli.ResolveManagerCgroup();
        if (manager == null)
        {
            Console.Error.WriteLine("mempilot daemon: cannot resolve the systemd user manager cgroup; run 'mempilot doctor'");
            return Program.ExitFailure;
        }
        var cgroup = new CgroupV2(CgroupV2.DefaultRoot, manager);
        var store = new SessionStore(NodePaths.ResolveDataDir());
        try
        {
            store.PruneSessions(SystemdRunArgs.SessionRetentionDays);
            store.PruneScopeHistory(SystemdRunArgs.ScopeHistoryRetentionDays);
        }
        catch { }

        if (o.Once)
        {
            var snap = DaemonRunner.SampleOnce(cgroup, store, DateTime.UtcNow, DateTime.Now);
            if (o.Json)
            {
                Console.WriteLine(snap != null
                    ? NodeJson.Serialize(snap, o.Pretty)
                    : NodeJson.Serialize(new { schemaVersion = 1, slicePresent = false }, o.Pretty));
            }
            else if (snap == null)
            {
                Console.WriteLine("slice " + CgroupV2.DefaultSlice + " not present; nothing written");
            }
            else
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "sampled {0} scope(s), slice current {1} peak {2} -> {3}",
                    snap.Scopes.Length, ByteText.Human(snap.SliceMemoryCurrentBytes),
                    ByteText.Human(snap.SliceMemoryPeakBytes), store.HistoryDir));
            }
            return Program.ExitOk;
        }

        Console.WriteLine("mempilot daemon: sampling " + CgroupV2.DefaultSlice + " every "
            + o.IntervalSeconds.ToString(CultureInfo.InvariantCulture) + "s -> " + store.HistoryDir);
        using var stop = new ManualResetEventSlim(false);
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Set(); };
        Console.CancelKeyPress += handler;
        var lastPruneDate = DateTime.Now.Date;
        try
        {
            while (!stop.IsSet)
            {
                try { DaemonRunner.SampleOnce(cgroup, store, DateTime.UtcNow, DateTime.Now); }
                catch (Exception ex) { Console.Error.WriteLine("mempilot daemon: sample error: " + ex.Message); }
                var today = DateTime.Now.Date;
                if (today != lastPruneDate)
                {
                    lastPruneDate = today;
                    try
                    {
                        store.PruneSessions(SystemdRunArgs.SessionRetentionDays);
                        store.PruneScopeHistory(SystemdRunArgs.ScopeHistoryRetentionDays);
                    }
                    catch { }
                }
                stop.Wait(TimeSpan.FromSeconds(o.IntervalSeconds));
            }
        }
        finally { Console.CancelKeyPress -= handler; }
        return Program.ExitOk;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("usage: mempilot daemon [--interval-seconds N] [--once] [--json] [--pretty]");
        Console.WriteLine();
        Console.WriteLine("  --interval-seconds N   sampling interval (1..3600, default 5)");
        Console.WriteLine("  --once                 take one sample and exit");
        Console.WriteLine("  --json                 print the --once snapshot as JSON");
        Console.WriteLine("  --pretty               indent JSON (with --json)");
        Console.WriteLine("  --help, -h             show this help");
        Console.WriteLine();
        Console.WriteLine("Long-running mode (mempilotd): appends one slice snapshot per tick to");
        Console.WriteLine("<data dir>/history/scopes-yyyyMMdd.jsonl and prunes old files daily.");
    }
}
