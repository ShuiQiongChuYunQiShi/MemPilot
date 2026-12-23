using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Cli;

/// <summary>v0.80.0：策略组查看与手动冻结/解冻。CLI 层只做参数与输出，核心逻辑在 PolicyActions。</summary>
internal static class PolicyCommand
{
    public static int Run(string[] args)
    {
        bool json = false, pretty = false, help = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            Console.Error.WriteLine("mempilot policy: unknown option: " + args[i]);
            return Program.ExitBadArgs;
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot policy [--json] [--pretty]");
            return Program.ExitOk;
        }

        var dataDir = NodePaths.ResolveDataDir();
        var config = PolicyConfigFile.Load(dataDir);
        CgroupV2? cgroup = null;
        string? note = null;
        if (OperatingSystem.IsLinux())
        {
            var manager = SystemdCli.ResolveManagerCgroup();
            if (manager != null) cgroup = new CgroupV2(CgroupV2.DefaultRoot, manager);
            else note = "systemd user manager cgroup not found";
        }
        else note = "not running on Linux";

        var report = PolicyActions.BuildReport(dataDir, cgroup, config, note);
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(report, pretty));
            return Program.ExitOk;
        }

        Console.WriteLine("policy config: " + PolicyConfigFile.PathFor(dataDir)
            + (File.Exists(PolicyConfigFile.PathFor(dataDir)) ? "" : " (not present, defaults)"));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "  autoFreeze {0} · minAvailable {1} MB · hysteresis {2} MB · maxFrozen {3} min · maxFreezePerTick {4}",
            config.AutoFreeze, config.MinAvailableMb, config.HysteresisMb, config.MaxFrozenMinutes, config.MaxFreezePerTick));
        if (config.Groups.Count == 0) Console.WriteLine("  groups: (none configured; freezable defaults to false)");
        foreach (var (name, g) in config.Groups.OrderBy(x => x.Value.Priority).ThenBy(x => x.Key, StringComparer.Ordinal))
        {
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  group {0}: priority {1}{2}{3}{4} freezable {5}",
                name, g.Priority,
                g.MemoryMaxMb is int mm ? " max " + mm + "MB" : "",
                g.MemoryHighMb is int mh ? " high " + mh + "MB" : "",
                g.SwapMaxMb is int sm ? " swap " + sm + "MB" : "",
                g.Freezable));
        }
        if (report.Note != null) Console.WriteLine("  note: " + report.Note);
        if (report.Groups.Length > 0)
        {
            Console.WriteLine("live scopes:");
            foreach (var s in report.Groups)
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0}  group {1}  p{2}  frozen {3}  current {4}  pids {5}",
                    s.Unit, s.Group, s.Priority?.ToString(CultureInfo.InvariantCulture) ?? "-",
                    s.Frozen?.ToString() ?? "-", ByteText.Human(s.MemoryCurrentBytes),
                    s.PidsCurrent?.ToString(CultureInfo.InvariantCulture) ?? "-"));
        }
        return Program.ExitOk;
    }

    public static int Freeze(string[] args) => Apply(args, freeze: true);

    public static int Unfreeze(string[] args) => Apply(args, freeze: false);

    private static int Apply(string[] args, bool freeze)
    {
        string? group = null, reason = null;
        bool all = false, includeOrphans = false, json = false, pretty = false, dryRun = false, help = false;
        var verb = freeze ? "mempilot freeze" : "mempilot unfreeze";
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            switch (args[i])
            {
                case "--group":
                    if (i + 1 >= args.Length) { Console.Error.WriteLine(verb + ": --group needs a value"); return Program.ExitBadArgs; }
                    group = args[++i].Trim().ToLowerInvariant();
                    if (!SystemdRunArgs.IsValidGroupName(group))
                    {
                        Console.Error.WriteLine(verb + ": --group must match [a-z0-9][a-z0-9_-]{0,31}");
                        return Program.ExitBadArgs;
                    }
                    break;
                case "--reason":
                    if (i + 1 >= args.Length) { Console.Error.WriteLine("--reason needs a value"); return Program.ExitBadArgs; }
                    reason = args[++i];
                    break;
                case "--all": all = true; break;
                case "--include-orphans": includeOrphans = true; break;
                case "--dry-run": dryRun = true; break;
                default:
                    Console.Error.WriteLine(verb + ": unknown option: " + args[i]);
                    return Program.ExitBadArgs;
            }
        }
        var action = freeze ? "freeze" : "unfreeze";
        if (help)
        {
            Console.WriteLine("usage: mempilot " + action
                + (freeze ? " --group G" : " (--group G | --all [--include-orphans])")
                + " [--reason R] [--dry-run] [--json] [--pretty]");
            return Program.ExitOk;
        }
        if (freeze && all)
        {
            Console.Error.WriteLine("mempilot freeze: --all is only supported for unfreeze");
            return Program.ExitBadArgs;
        }
        if (includeOrphans && (freeze || !all))
        {
            Console.Error.WriteLine("mempilot " + action + ": --include-orphans is only valid with unfreeze --all");
            return Program.ExitBadArgs;
        }
        if (group == null && !all)
        {
            Console.Error.WriteLine("mempilot " + action + ": --group is required" + (freeze ? "" : " (or --all)"));
            return Program.ExitBadArgs;
        }
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("mempilot " + action + ": requires Linux with cgroup v2");
            return Program.ExitFailure;
        }
        var manager = SystemdCli.ResolveManagerCgroup();
        if (manager == null)
        {
            Console.Error.WriteLine("mempilot " + action + ": cannot resolve the systemd user manager cgroup; run 'mempilot doctor'");
            return Program.ExitFailure;
        }

        var cgroup = new CgroupV2(CgroupV2.DefaultRoot, manager);
        var store = new SessionStore(NodePaths.ResolveDataDir());
        var report = PolicyActions.Apply(cgroup, store, freeze, group, all, reason, dryRun,
            includeOrphans: includeOrphans);

        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(report, pretty));
        }
        else
        {
            if (report.Results.Count == 0) Console.WriteLine("no matching scope in " + CgroupV2.DefaultSlice);
            foreach (var r in report.Results)
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0} {1} group {2} frozen-before {3}: {4}",
                    action, r.Unit, r.Group ?? "-", r.FrozenBefore?.ToString() ?? "-", r.Result));
        }
        return PolicyActions.HasErrors(report) ? Program.ExitFailure : Program.ExitOk;
    }
}
