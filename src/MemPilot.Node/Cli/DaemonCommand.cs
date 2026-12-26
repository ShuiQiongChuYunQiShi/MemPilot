using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Config;
using MemPilot.Node.Health;
using MemPilot.Node.Helpers;
using MemPilot.Node.Jobs;
using MemPilot.Node.Logging;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Cli;

internal static class DaemonCommand
{
    internal sealed class Options
    {
        public int IntervalSeconds = SystemdRunArgs.DefaultDaemonIntervalSeconds;
        /// <summary>是否显式传了 --interval-seconds（显式 CLI 优先于 node.json）。</summary>
        public bool IntervalSet;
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
            if (CliCommon.TryConsume(args, ref i, ref o.Json, ref o.Pretty, ref o.Help))
            {
                if (o.Help) return o;
                continue;
            }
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
                    o.IntervalSet = true;
                    break;
                case "--once": o.Once = true; break;
                case "--auto-freeze": o.AutoFreeze = true; break;
                case "--no-policy": o.NoPolicy = true; break;
                case "--policy-dry-run": o.PolicyDryRun = true; break;
                case "--restore-orphans": o.RestoreOrphans = true; break;
                default:
                    error = "unknown option: " + args[i];
                    return null;
            }
        }
        return o;
    }

    /// <summary>v0.95.0：显式 CLI 优先于 node.json，node.json 优先于内置默认。</summary>
    internal static int ResolveInterval(Options o, NodeConfig config)
        => o.IntervalSet ? o.IntervalSeconds : config.Daemon.IntervalSeconds;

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
        var dataDir = NodePaths.ResolveDataDir();
        var nodeWatcher = new NodeConfigWatcher(dataDir);
        var nodeConfig = nodeWatcher.Config;
        var policyWatcher = new PolicyConfigWatcher(dataDir);
        var config = policyWatcher.Config;
        if (o.AutoFreeze) config.AutoFreeze = true;
        var interval = ResolveInterval(o, nodeConfig);

        var cgroup = new CgroupV2(CgroupV2.DefaultRoot, manager);
        var store = new SessionStore(dataDir, NodeConfigFile.ToJsonlRotation(nodeConfig));
        try
        {
            store.PruneSessions(nodeConfig.Retention.SessionsDays);
            store.PruneScopeHistory(nodeConfig.Retention.HistoryDays);
            store.PrunePolicyHistory(nodeConfig.Retention.HistoryDays);
            store.PruneJobs(nodeConfig.Jobs.RetentionDays);
            store.PruneTimelines(nodeConfig.Jobs.RetentionDays);
            store.PruneJobLogs(nodeConfig.Jobs.RetentionDays);
        }
        catch { }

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
            var log = NodeLog.ForDataDir(dataDir, nodeConfig, "mempilotd");
            var policyMode = PolicyModeText(o, config);
            var heartbeat = new DaemonHeartbeat(dataDir, Program.Version, Environment.ProcessId,
                DateTime.UtcNow, interval, policyMode, manager);
            heartbeat.SetConfigError(policyWatcher.Error ?? nodeWatcher.Error);
            heartbeat.Write();
            log.Info("started pid " + Environment.ProcessId + " version " + Program.Version
                + " interval " + interval.ToString(CultureInfo.InvariantCulture) + "s policy " + policyMode
                + " data " + dataDir);

            if (!o.NoPolicy)
            {
                try
                {
                    var restored = policyRunner.RestoreFromLedger(config, o.PolicyDryRun, o.RestoreOrphans,
                        DateTime.UtcNow, DateTime.Now, CgroupV2.ReadHostMemory().MemAvailableBytes);
                    foreach (var ev in restored)
                        Console.WriteLine("restore: " + ev.Unit + " " + (ev.Result ?? "") + " (" + ev.Reason + ")");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("mempilot daemon: restore error: " + ex.Message);
                    log.Error("restore error: " + ex.Message);
                }
            }

            Console.WriteLine("mempilot daemon: sampling " + CgroupV2.DefaultSlice + " every "
                + interval.ToString(CultureInfo.InvariantCulture) + "s -> " + store.HistoryDir
                + " (policy " + policyMode + ")");
            using var stop = new ManualResetEventSlim(false);
            ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Set(); };
            Console.CancelKeyPress += handler;
            using var sigterm = OperatingSystem.IsLinux()
                ? System.Runtime.InteropServices.PosixSignalRegistration.Create(
                    System.Runtime.InteropServices.PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; stop.Set(); })
                : null;
            var lastPruneDate = DateTime.Now.Date;
            var ticksSinceManagerRefresh = 0;
            string? lastNodeConfigWarn = null;
            string? lastPolicyConfigWarn = null;
            const int ManagerRefreshEveryTicks = 12;
            try
            {
                while (!stop.IsSet)
                {
                    var utcNow = DateTime.UtcNow;
                    var localNow = DateTime.Now;
                    var tickSw = System.Diagnostics.Stopwatch.StartNew();
                    string? tickError = null;

                    // v0.95.0 配置热重载：坏文件保留上次有效配置，不静默回退默认。
                    if (nodeWatcher.ReloadIfChanged())
                    {
                        nodeConfig = nodeWatcher.Config;
                        store.Rotation = NodeConfigFile.ToJsonlRotation(nodeConfig);
                        log.UpdateRotation(nodeConfig.Logging.MaxBytes, nodeConfig.Logging.MaxFiles);
                        if (!o.IntervalSet) interval = nodeConfig.Daemon.IntervalSeconds;
                        lastNodeConfigWarn = null;
                        log.Info("node.json reloaded interval=" + interval.ToString(CultureInfo.InvariantCulture));
                        Console.WriteLine("mempilot daemon: reloaded node.json (interval "
                            + interval.ToString(CultureInfo.InvariantCulture) + "s)");
                    }
                    else if (nodeWatcher.Error != null && nodeWatcher.Error != lastNodeConfigWarn)
                    {
                        lastNodeConfigWarn = nodeWatcher.Error;
                        log.Warn(nodeWatcher.Error + "; keeping the last valid configuration");
                    }

                    if (policyWatcher.ReloadIfChanged())
                    {
                        config = policyWatcher.Config;
                        if (o.AutoFreeze) config.AutoFreeze = true;
                        lastPolicyConfigWarn = null;
                        log.Info("policy.json reloaded (autoFreeze=" + config.AutoFreeze.ToString().ToLowerInvariant() + ")");
                        Console.WriteLine("mempilot daemon: reloaded policy.json");
                    }
                    else if (policyWatcher.Error != null && policyWatcher.Error != lastPolicyConfigWarn)
                    {
                        lastPolicyConfigWarn = policyWatcher.Error;
                        log.Warn(policyWatcher.Error + "; keeping the last valid configuration");
                    }
                    heartbeat.SetConfigError(policyWatcher.Error ?? nodeWatcher.Error);
                    heartbeat.Configure(interval, PolicyModeText(o, config), cgroup.ManagerCgroup);

                    // v0.95.0 自恢复：周期性重解析 systemd user manager cgroup（重启后路径可能变化），
                    // 连续错误时立即重试；更新失败保留旧路径。
                    ticksSinceManagerRefresh++;
                    if (ticksSinceManagerRefresh >= ManagerRefreshEveryTicks || heartbeat.Snapshot.ConsecutiveErrors > 0)
                    {
                        ticksSinceManagerRefresh = 0;
                        try
                        {
                            var freshManager = SystemdCli.ResolveManagerCgroup();
                            if (freshManager != null && freshManager != cgroup.ManagerCgroup)
                            {
                                var old = cgroup.ManagerCgroup;
                                if (cgroup.UpdateManagerCgroup(freshManager))
                                {
                                    heartbeat.UpdateManager(cgroup.ManagerCgroup);
                                    log.Info("manager cgroup changed " + (old ?? "-") + " -> " + freshManager);
                                    Console.WriteLine("mempilot daemon: manager cgroup updated to " + freshManager);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            tickError ??= "manager refresh: " + ex.Message;
                        }
                    }

                    try { DaemonRunner.SampleOnce(cgroup, store, utcNow, localNow); }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("mempilot daemon: sample error: " + ex.Message);
                        tickError ??= "sample: " + ex.Message;
                    }

                    if (!o.NoPolicy)
                    {
                        try
                        {
                            var events = policyRunner.Tick(config, o.PolicyDryRun, utcNow, localNow,
                                CgroupV2.ReadHostMemory().MemAvailableBytes, selfUnit);
                            PrintPolicyEvents(events);
                        }
                        catch (Exception ex)
                        {
                            Console.Error.WriteLine("mempilot daemon: policy error: " + ex.Message);
                            tickError ??= "policy: " + ex.Message;
                        }
                    }

                    // v0.96.0：后台作业对账——unit 已消失（--collect 卸载）但仍非终态的作业标 lost。
                    try
                    {
                        var lost = JobReconciler.ReconcileLost(store, cgroup.ListUnits(), utcNow,
                            nodeConfig.Jobs.ReconcileGraceSeconds);
                        foreach (var j in lost)
                        {
                            log.Warn("job " + j.Id + " marked lost (unit " + j.Unit + " disappeared)");
                            Console.WriteLine("mempilot daemon: job " + j.Id + " marked lost");
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("mempilot daemon: jobs reconcile error: " + ex.Message);
                        tickError ??= "jobs reconcile: " + ex.Message;
                    }

                    tickSw.Stop();
                    heartbeat.Tick(utcNow, tickSw.ElapsedMilliseconds, tickError);
                    if (tickError != null)
                    {
                        log.Error("tick error: " + tickError);
                        if (heartbeat.Snapshot.ConsecutiveErrors == NodeHealthEvaluator.ErrorDegradedThreshold)
                            log.Error("daemon degraded after " + heartbeat.Snapshot.ConsecutiveErrors
                                + " consecutive errors");
                    }

                    var today = localNow.Date;
                    if (today != lastPruneDate)
                    {
                        lastPruneDate = today;
                        try
                        {
                            store.PruneSessions(nodeConfig.Retention.SessionsDays);
                            store.PruneScopeHistory(nodeConfig.Retention.HistoryDays);
                            store.PrunePolicyHistory(nodeConfig.Retention.HistoryDays);
                            store.PruneJobs(nodeConfig.Jobs.RetentionDays);
                            store.PruneTimelines(nodeConfig.Jobs.RetentionDays);
                            store.PruneJobLogs(nodeConfig.Jobs.RetentionDays);
                        }
                        catch { }
                    }
                    stop.Wait(TimeSpan.FromSeconds(interval));
                }
            }
            finally
            {
                Console.CancelKeyPress -= handler;
                if (!o.NoPolicy && !o.PolicyDryRun)
                {
                    var n = policyRunner.UnfreezeAll(DateTime.UtcNow, DateTime.Now);
                    if (n > 0) Console.WriteLine("mempilot daemon: unfroze " + n.ToString(CultureInfo.InvariantCulture) + " group(s) on exit");
                    if (n > 0) log.Info("unfroze " + n.ToString(CultureInfo.InvariantCulture) + " group(s) on exit");
                }
                heartbeat.Stop(DateTime.UtcNow);
                log.Info("stopped");
            }
        }
        return Program.ExitOk;
    }

    private static string PolicyModeText(Options o, PolicyConfig config)
        => o.NoPolicy ? "off"
            : config.AutoFreeze ? (o.PolicyDryRun ? "auto-freeze dry-run" : "auto-freeze")
            : "observe-only";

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
        Console.WriteLine("  --interval-seconds N   sampling interval (1..3600; default from node.json or 5)");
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
        Console.WriteLine("history/policy-yyyyMMdd.jsonl), prunes old files daily, hot-reloads node.json and");
        Console.WriteLine("policy.json, and writes a heartbeat to <data dir>/health.json every tick.");
        Console.WriteLine("Run logs go to <data dir>/logs/mempilotd.log (size-rotated).");
    }
}
