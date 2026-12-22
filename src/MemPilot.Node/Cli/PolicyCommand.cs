using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Cli;

internal sealed class PolicyReport
{
    public int SchemaVersion { get; set; } = 1;
    public string DataDir { get; set; } = "";
    public PolicyConfig Config { get; set; } = new();
    public PolicyGroupState[] Groups { get; set; } = Array.Empty<PolicyGroupState>();
    public string? Note { get; set; }
}

internal sealed class PolicyGroupState
{
    public string Unit { get; set; } = "";
    public string Group { get; set; } = SystemdRunArgs.DefaultGroup;
    public int? Priority { get; set; }
    public bool? Frozen { get; set; }
    public long? MemoryCurrentBytes { get; set; }
    public long? PidsCurrent { get; set; }
}

internal sealed class PolicyActionReport
{
    public int SchemaVersion { get; set; } = 1;
    public string Action { get; set; } = "";
    public string? Group { get; set; }
    public bool All { get; set; }
    public List<PolicyActionResult> Results { get; set; } = new();
}

internal sealed class PolicyActionResult
{
    public string Unit { get; set; } = "";
    public string? Group { get; set; }
    public bool? FrozenBefore { get; set; }
    public string Result { get; set; } = "";
}

/// <summary>v0.80.0：策略组查看与手动冻结/解冻。</summary>
internal static class PolicyCommand
{
    public static int Run(string[] args)
    {
        bool json = false, pretty = false, help = false;
        foreach (var a in args)
        {
            switch (a)
            {
                case "--json": json = true; break;
                case "--pretty": pretty = true; break;
                case "--help" or "-h" or "/?": help = true; break;
                default:
                    Console.Error.WriteLine("mempilot policy: unknown option: " + a);
                    return Program.ExitBadArgs;
            }
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot policy [--json] [--pretty]");
            return Program.ExitOk;
        }

        var dataDir = NodePaths.ResolveDataDir();
        var config = PolicyConfigFile.Load(dataDir);
        var report = new PolicyReport { SchemaVersion = 1, DataDir = dataDir, Config = config };

        if (OperatingSystem.IsLinux())
        {
            var manager = SystemdCli.ResolveManagerCgroup();
            if (manager != null)
            {
                var cgroup = new CgroupV2(CgroupV2.DefaultRoot, manager);
                report.Groups = cgroup.ReadScopes().Select(s =>
                {
                    var group = SystemdRunArgs.ParseGroupFromUnit(s.Unit);
                    return new PolicyGroupState
                    {
                        Unit = s.Unit,
                        Group = group,
                        Priority = config.FindGroup(group)?.Priority,
                        Frozen = s.Frozen,
                        MemoryCurrentBytes = s.MemoryCurrentBytes,
                        PidsCurrent = s.PidsCurrent
                    };
                }).ToArray();
            }
            else report.Note = "systemd user manager cgroup not found";
        }
        else report.Note = "not running on Linux";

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
        bool all = false, json = false, pretty = false, dryRun = false, help = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--group":
                    if (i + 1 >= args.Length) { Console.Error.WriteLine((freeze ? "mempilot freeze" : "mempilot unfreeze") + ": --group needs a value"); return Program.ExitBadArgs; }
                    group = args[++i].Trim().ToLowerInvariant();
                    if (!SystemdRunArgs.IsValidGroupName(group))
                    {
                        Console.Error.WriteLine((freeze ? "mempilot freeze" : "mempilot unfreeze") + ": --group must match [a-z0-9][a-z0-9_-]{0,31}");
                        return Program.ExitBadArgs;
                    }
                    break;
                case "--reason":
                    if (i + 1 >= args.Length) { Console.Error.WriteLine("--reason needs a value"); return Program.ExitBadArgs; }
                    reason = args[++i];
                    break;
                case "--all": all = true; break;
                case "--json": json = true; break;
                case "--pretty": pretty = true; break;
                case "--dry-run": dryRun = true; break;
                case "--help" or "-h" or "/?":
                    help = true;
                    break;
                default:
                    Console.Error.WriteLine((freeze ? "mempilot freeze" : "mempilot unfreeze") + ": unknown option: " + args[i]);
                    return Program.ExitBadArgs;
            }
        }
        var action = freeze ? "freeze" : "unfreeze";
        if (help)
        {
            Console.WriteLine("usage: mempilot " + action + (freeze ? " --group G" : " (--group G | --all)") + " [--reason R] [--dry-run] [--json] [--pretty]");
            return Program.ExitOk;
        }
        if (freeze && all)
        {
            Console.Error.WriteLine("mempilot freeze: --all is only supported for unfreeze");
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
        var report = new PolicyActionReport { Action = action, Group = group, All = all };
        foreach (var unit in cgroup.ListScopeUnits())
        {
            var unitGroup = SystemdRunArgs.ParseGroupFromUnit(unit);
            if (!all && !string.Equals(unitGroup, group, StringComparison.OrdinalIgnoreCase)) continue;
            if (!cgroup.TryGetScopeDir(unit, out var scopeDir)) continue;
            var stats = CgroupV2.ReadScopeStats(scopeDir, unit);
            var result = new PolicyActionResult { Unit = unit, Group = unitGroup, FrozenBefore = stats?.Frozen };
            if (freeze && stats?.Frozen == true) { result.Result = "skipped: already frozen"; report.Results.Add(result); continue; }
            if (!freeze && stats?.Frozen != true) { result.Result = "skipped: not frozen"; report.Results.Add(result); continue; }
            if (dryRun)
            {
                result.Result = "dry-run";
            }
            else if (CgroupV2.TryWriteFile(Path.Combine(scopeDir, "cgroup.freeze"), freeze ? "1" : "0", out var err))
            {
                result.Result = "ok";
                try
                {
                    store.AppendPolicyEvent(new PolicyEvent
                    {
                        T = DateTime.UtcNow,
                        Action = action,
                        Unit = unit,
                        Group = unitGroup,
                        Reason = reason ?? "manual",
                        Result = "ok"
                    });
                }
                catch { }
            }
            else
            {
                result.Result = "error: " + err;
            }
            report.Results.Add(result);
        }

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
        return report.Results.Any(r => r.Result.StartsWith("error", StringComparison.Ordinal))
            ? Program.ExitFailure
            : Program.ExitOk;
    }
}
