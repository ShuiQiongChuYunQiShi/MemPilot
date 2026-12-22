using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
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
        public bool AutoFreeze;
        public bool NoPolicy;
        public bool PolicyDryRun;
        public bool RestoreOrphans;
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
                case "--auto-freeze": o.AutoFreeze = true; break;
                case "--no-policy": o.NoPolicy = true; break;
                case "--policy-dry-run": o.PolicyDryRun = true; break;
                case "--restore-orphans": o.RestoreOrphans = true; break;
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
            store.PrunePolicyHistory(SystemdRunArgs.ScopeHistoryRetentionDays);
        }
        catch { }

        var config = PolicyConfigFile.Load(store.DataDir);
        if (o.AutoFreeze) config.AutoFreeze = true;
        var policyRunner = new PolicyRunner(cgroup, store);
        var selfUnit = PolicyRunner.SelfScopeFromProc();

        if (o.Once)
        {
            var utcNow = DateTime.UtcNow;
            var localNow = DateTime.Now;
            var snap = DaemonRunner.SampleOnce(cgroup, store, utcNow, localNow);
            var events = o.NoPolicy
                ? new List<PolicyEvent>()
                : policyRunner.Tick(config, o.PolicyDryRun, utcNow, localNow,
                    CgroupV2.ReadHostMemory().MemAvailableBytes, selfUnit);
            if (o.Json)
            {
                Console.WriteLine(snap != null
                    ? NodeJson.Serialize(snap, o.Pretty)
                    : NodeJson.Serialize(new { schemaVersion = 1, slicePresent = false }, o.Pretty));
                foreach (var ev in events) Console.Error.WriteLine(NodeJson.Serialize(ev));
            }
            else if (snap == null)
            {
                Console.WriteLine("slice " + CgroupV2.DefaultSlice + " not present; nothing written");
                PrintPolicyEvents(events);
            }
            else
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "sampled {0} scope(s), slice current {1} peak {2} -> {3}",
                    snap.Scopes.Length, ByteText.Human(snap.SliceMemoryCurrentBytes),
                    ByteText.Human(snap.SliceMemoryPeakBytes), store.HistoryDir));
                PrintPolicyEvents(events);
            }
            return Program.ExitOk;
        }

        // 长跑模式：单实例锁，防止两个 daemon 同时冻结/解冻同一批组。
        FileStream lockStream;
        try
        {
            Directory.CreateDirectory(store.DataDir);
            lockStream = new FileStream(Path.Combine(store.DataDir, "mempilotd.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("mempilot daemon: another instance is already running (" + ex.Message + ")");
            return Program.ExitFailure;
        }

        using (lockStream)
        {
            if (!o.NoPolicy)
            {
                try
                {
                    var restored = policyRunner.RestoreFromLedger(config, o.PolicyDryRun, o.RestoreOrphans,
                        DateTime.UtcNow, DateTime.Now, CgroupV2.ReadHostMemory().MemAvailableBytes);
                    foreach (var ev in restored)
                        Console.WriteLine("restore: " + ev.Unit + " " + (ev.Result ?? "") + " (" + ev.Reason + ")");
                }
                catch (Exception ex) { Console.Error.WriteLine("mempilot daemon: restore error: " + ex.Message); }
            }

            Console.WriteLine("mempilot daemon: sampling " + CgroupV2.DefaultSlice + " every "
                + o.IntervalSeconds.ToString(CultureInfo.InvariantCulture) + "s -> " + store.HistoryDir
                + " (policy " + (o.NoPolicy ? "off" : (config.AutoFreeze ? (o.PolicyDryRun ? "auto-freeze dry-run" : "auto-freeze") : "observe-only")) + ")");
            using var stop = new ManualResetEventSlim(false);
            ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Set(); };
            Console.CancelKeyPress += handler;
            using var sigterm = OperatingSystem.IsLinux()
                ? System.Runtime.InteropServices.PosixSignalRegistration.Create(
                    System.Runtime.InteropServices.PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; stop.Set(); })
                : null;
            var lastPruneDate = DateTime.Now.Date;
            try
            {
                while (!stop.IsSet)
                {
                    var utcNow = DateTime.UtcNow;
                    var localNow = DateTime.Now;
                    try { DaemonRunner.SampleOnce(cgroup, store, utcNow, localNow); }
                    catch (Exception ex) { Console.Error.WriteLine("mempilot daemon: sample error: " + ex.Message); }

                    if (!o.NoPolicy)
                    {
                        try
                        {
                            var events = policyRunner.Tick(config, o.PolicyDryRun, utcNow, localNow,
                                CgroupV2.ReadHostMemory().MemAvailableBytes, selfUnit);
                            PrintPolicyEvents(events);
                        }
                        catch (Exception ex) { Console.Error.WriteLine("mempilot daemon: policy error: " + ex.Message); }
                    }

                    var today = localNow.Date;
                    if (today != lastPruneDate)
                    {
                        lastPruneDate = today;
                        try
                        {
                            store.PruneSessions(SystemdRunArgs.SessionRetentionDays);
                            store.PruneScopeHistory(SystemdRunArgs.ScopeHistoryRetentionDays);
                            store.PrunePolicyHistory(SystemdRunArgs.ScopeHistoryRetentionDays);
                        }
                        catch { }
                    }
                    stop.Wait(TimeSpan.FromSeconds(o.IntervalSeconds));
                }
            }
            finally
            {
                Console.CancelKeyPress -= handler;
                if (!o.NoPolicy && !o.PolicyDryRun)
                {
                    var n = policyRunner.UnfreezeAll(DateTime.UtcNow, DateTime.Now);
                    if (n > 0) Console.WriteLine("mempilot daemon: unfroze " + n.ToString(CultureInfo.InvariantCulture) + " group(s) on exit");
                }
            }
        }
        return Program.ExitOk;
    }

    private static void PrintPolicyEvents(IEnumerable<PolicyEvent> events)
    {
        foreach (var ev in events)
        {
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "policy: {0} {1} group {2} p{3} ({4}) {5}",
                ev.Action, ev.Unit, ev.Group ?? "-", ev.Priority?.ToString(CultureInfo.InvariantCulture) ?? "-",
                ev.Reason ?? "-", ev.Result ?? ""));
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("usage: mempilot daemon [--interval-seconds N] [--once] [--json] [--pretty] [policy options]");
        Console.WriteLine();
        Console.WriteLine("  --interval-seconds N   sampling interval (1..3600, default 5)");
        Console.WriteLine("  --once                 take one sample and exit");
        Console.WriteLine("  --json                 print the --once snapshot as JSON (policy events go to stderr)");
        Console.WriteLine("  --pretty               indent JSON (with --json)");
        Console.WriteLine("  --auto-freeze          enable automatic freezing of low-priority groups (default off)");
        Console.WriteLine("  --no-policy            disable policy evaluation entirely");
        Console.WriteLine("  --policy-dry-run       evaluate the policy and print decisions without writing cgroups");
        Console.WriteLine("  --restore-orphans      on start, also unfreeze scopes that are not in this tool's ledger");
        Console.WriteLine("  --help, -h             show this help");
        Console.WriteLine();
        Console.WriteLine("Long-running mode (mempilotd): appends one slice snapshot per tick to");
        Console.WriteLine("<data dir>/history/scopes-yyyyMMdd.jsonl, applies policy actions (recorded in");
        Console.WriteLine("history/policy-yyyyMMdd.jsonl) and prunes old files daily.");
    }
}
