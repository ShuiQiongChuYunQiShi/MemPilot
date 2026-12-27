using System.Globalization;
using MemPilot.Node.Config;
using MemPilot.Node.Health;
using MemPilot.Node.Helpers;
using MemPilot.Node.Logging;
using MemPilot.Node.Policy;

namespace MemPilot.Node.Cli;

/// <summary>v0.95.0：`mempilot config` —— 只读展示 node.json / policy.json 的生效配置与来源。</summary>
internal static class ConfigCommand
{
    public static int Run(string[] args)
    {
        bool json = false, pretty = false, help = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            Console.Error.WriteLine("mempilot config: unknown option: " + args[i]);
            return Program.ExitBadArgs;
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot config [--json] [--pretty]");
            Console.WriteLine();
            Console.WriteLine("Shows the effective node.json (runtime) and policy.json (policy) configuration with sources.");
            return Program.ExitOk;
        }

        var dataDir = NodePaths.ResolveDataDir();
        var (node, nodeSource) = NodeConfigFile.LoadWithStatus(dataDir);
        var (policy, policySource) = PolicyConfigFile.LoadWithStatus(dataDir);
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(new
            {
                schemaVersion = 1,
                dataDir,
                nodeConfigPath = NodeConfigFile.PathFor(dataDir),
                nodeConfigSource = nodeSource,
                node,
                policyPath = PolicyConfigFile.PathFor(dataDir),
                policySource,
                policy
            }, pretty));
            return Program.ExitOk;
        }

        Console.WriteLine("data dir: " + dataDir);
        Console.WriteLine("node config: " + NodeConfigFile.PathFor(dataDir) + " (" + nodeSource + ")");
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "  node: name {0} (id {1})", NodeConfigFile.EffectiveNodeName(node),
            NodeIdStore.ReadExisting(dataDir) ?? "not-created"));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "  daemon: interval {0}s", node.Daemon.IntervalSeconds));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "  retention: sessions {0}d, history {1}d, jsonl {2} x {3}",
            node.Retention.SessionsDays, node.Retention.HistoryDays,
            ByteText.Human(node.Retention.MaxJsonlBytes), node.Retention.MaxJsonlFiles));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "  logging: {0} x {1}", ByteText.Human(node.Logging.MaxBytes), node.Logging.MaxFiles));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "  web: {0}:{1} readOnly {2} allowRemoteCancel {3}", node.Web.Host, node.Web.Port,
            node.Web.ReadOnly.ToString().ToLowerInvariant(),
            node.Web.AllowRemoteCancel.ToString().ToLowerInvariant()));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "  jobs: retention {0}d, timeout default {1}s max {2}s, sample {3} ms, log {4} x {5}, reconcile grace {6}s",
            node.Jobs.RetentionDays, node.Jobs.DefaultTimeoutSeconds, node.Jobs.MaxTimeoutSeconds,
            node.Jobs.SampleIntervalMs, ByteText.Human(node.Jobs.LogMaxBytes), node.Jobs.LogMaxFiles,
            node.Jobs.ReconcileGraceSeconds));
        Console.WriteLine("policy config: " + PolicyConfigFile.PathFor(dataDir) + " (" + policySource + ")");
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "  autoFreeze {0}, minAvailable {1} MB, hysteresis {2} MB, maxFrozen {3} min, maxPerTick {4}, groups {5}",
            policy.AutoFreeze.ToString().ToLowerInvariant(), policy.MinAvailableMb, policy.HysteresisMb,
            policy.MaxFrozenMinutes, policy.MaxFreezePerTick, policy.Groups.Count));
        foreach (var (name, g) in policy.Groups.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  group {0}: priority {1}, cpus {2}, memoryMin {3} MB, ioWeight {4}, gpuDevices {5}, gpuMemory {6} MB",
                name, g.Priority, string.IsNullOrWhiteSpace(g.Cpus) ? "-" : g.Cpus,
                g.MemoryMinMb?.ToString(CultureInfo.InvariantCulture) ?? "-",
                g.IoWeight?.ToString(CultureInfo.InvariantCulture) ?? "-",
                g.GpuDevices is { Length: > 0 } d ? string.Join(",", d) : "-",
                g.GpuMemoryMb?.ToString(CultureInfo.InvariantCulture) ?? "-"));
        }
        return Program.ExitOk;
    }
}

/// <summary>v0.95.0：`mempilot health` —— 聚合 doctor 检查与 daemon 心跳；仅 ok 时退出 0。</summary>
internal static class HealthCommand
{
    public static int Run(string[] args)
    {
        bool json = false, pretty = false, help = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            Console.Error.WriteLine("mempilot health: unknown option: " + args[i]);
            return Program.ExitBadArgs;
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot health [--json] [--pretty]");
            Console.WriteLine();
            Console.WriteLine("Aggregates doctor checks and the daemon heartbeat (<data>/health.json).");
            Console.WriteLine("Exit code: 0 when status=ok, 1 when degraded or down, 2 for bad arguments.");
            return Program.ExitOk;
        }

        var dataDir = NodePaths.ResolveDataDir();
        var doctor = DoctorCommand.BuildReport(dataDir: dataDir);
        var report = NodeHealthReport.Build(dataDir, doctor, DateTime.UtcNow);
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(report, pretty));
        }
        else
        {
            Console.WriteLine("health: " + report.Status);
            var d = report.Daemon;
            if (!d.Present)
                Console.WriteLine("  daemon: no heartbeat (health.json missing)");
            else if (d.Running)
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  daemon: pid {0} v{1}, last tick {2}s ago, ticks {3}, errors {4}{5}",
                    d.Pid, d.Version, d.AgeSeconds, d.Ticks, d.ConsecutiveErrors,
                    (d.UncleanRestarts ?? 0) > 0 ? ", unclean exits " + d.UncleanRestarts : ""));
            else if (d.Stale)
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  daemon: stale (pid {0}, last tick {1}s ago, threshold {2}s{3})",
                    d.Pid, d.AgeSeconds, d.StaleThresholdSeconds, d.ProcessAlive ? "" : ", pid not alive"));
            else
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  daemon: stopped (last tick {0}s ago{1})",
                    d.AgeSeconds, (d.UncleanRestarts ?? 0) > 0 ? ", unclean exits " + d.UncleanRestarts : ""));
            if (!string.IsNullOrEmpty(d.ConfigError)) Console.WriteLine("  config error: " + d.ConfigError);
            if (!string.IsNullOrEmpty(d.LastError)) Console.WriteLine("  last error: " + d.LastError);
            foreach (var c in report.Checks.Where(c => !c.Ok))
                Console.WriteLine("  [" + (c.Critical ? "critical" : "warn") + "] " + c.Name + ": " + c.Detail);
        }
        return report.Ok ? Program.ExitOk : Program.ExitFailure;
    }
}

/// <summary>v0.95.0：`mempilot logs` —— 只读查看 daemon / web 运行日志尾部（合并轮转文件）。</summary>
internal static class LogsCommand
{
    public static int Run(string[] args)
    {
        bool json = false, pretty = false, help = false;
        int tail = 50;
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            switch (args[i])
            {
                case "--tail":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out tail) ||
                        tail < 1 || tail > 2000)
                    {
                        Console.Error.WriteLine("mempilot logs: --tail must be an integer between 1 and 2000");
                        return Program.ExitBadArgs;
                    }
                    break;
                default:
                    Console.Error.WriteLine("mempilot logs: unknown option: " + args[i]);
                    return Program.ExitBadArgs;
            }
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot logs [--tail N] [--json] [--pretty]");
            Console.WriteLine();
            Console.WriteLine("Reads the tail of <data>/logs/mempilotd.log and <data>/logs/web.log (rotated files included).");
            return Program.ExitOk;
        }

        var dataDir = NodePaths.ResolveDataDir();
        var daemon = NodeLog.ReadTail(NodeLog.LogPathFor(dataDir, "mempilotd"), tail);
        var web = NodeLog.ReadTail(NodeLog.LogPathFor(dataDir, "web"), tail);
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(new
            {
                schemaVersion = 1,
                count = daemon.Count + web.Count,
                daemon,
                web
            }, pretty));
            return Program.ExitOk;
        }
        if (daemon.Count == 0 && web.Count == 0)
        {
            Console.WriteLine("no logs recorded (looked in " + Path.Combine(dataDir, "logs") + ")");
            return Program.ExitOk;
        }
        foreach (var line in daemon) Console.WriteLine("daemon: " + line);
        foreach (var line in web) Console.WriteLine("web: " + line);
        return Program.ExitOk;
    }
}
