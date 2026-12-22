using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Cli;

internal static class SessionsCommand
{
    internal static int Run(string[] args)
    {
        bool json = false, pretty = false, help = false;
        int days = 7, limit = 50;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json": json = true; break;
                case "--pretty": pretty = true; break;
                case "--days":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out days) ||
                        days < 1 || days > 3650)
                    {
                        Console.Error.WriteLine("mempilot sessions: --days must be an integer between 1 and 3650");
                        return Program.ExitBadArgs;
                    }
                    break;
                case "--limit":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) ||
                        limit < 1 || limit > 10000)
                    {
                        Console.Error.WriteLine("mempilot sessions: --limit must be an integer between 1 and 10000");
                        return Program.ExitBadArgs;
                    }
                    break;
                case "--help" or "-h" or "/?": help = true; break;
                default:
                    Console.Error.WriteLine("mempilot sessions: unknown option: " + args[i]);
                    return Program.ExitBadArgs;
            }
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot sessions [--json] [--pretty] [--days N] [--limit N]");
            return Program.ExitOk;
        }

        var store = new SessionStore(NodePaths.ResolveDataDir());
        var list = store.ReadSessions(days, limit);
        var report = new SessionsReport { SchemaVersion = 1, Count = list.Count, Sessions = list };
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(report, pretty));
            return Program.ExitOk;
        }

        if (list.Count == 0)
        {
            Console.WriteLine("no sessions recorded in the last " + days.ToString(CultureInfo.InvariantCulture) + " day(s)");
            return Program.ExitOk;
        }
        foreach (var s in list)
        {
            var who = string.IsNullOrWhiteSpace(s.Project)
                ? (string.IsNullOrWhiteSpace(s.Label) ? "-" : s.Label)
                : (string.IsNullOrWhiteSpace(s.Label) ? s.Project : s.Project + "/" + s.Label);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0:yyyy-MM-dd HH:mm:ss}  {1}  exit {2}  {3} ms  peak {4}  max {5}  pids {6}  {7}",
                s.StartUtc.ToLocalTime(), who, s.ExitCode, s.DurationMs,
                ByteText.Human(s.PeakMemoryBytes), ByteText.Human(s.MemoryMaxBytes),
                s.PeakPids?.ToString(CultureInfo.InvariantCulture) ?? "-", s.Unit));
        }
        return Program.ExitOk;
    }
}

internal static class StatusCommand
{
    internal static int Run(string[] args)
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
                    Console.Error.WriteLine("mempilot status: unknown option: " + a);
                    return Program.ExitBadArgs;
            }
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot status [--json] [--pretty]");
            return Program.ExitOk;
        }

        var report = BuildReport();
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(report, pretty));
            return report.Supported ? Program.ExitOk : Program.ExitFailure;
        }

        if (!report.Supported)
        {
            Console.WriteLine("status: unsupported (" + (report.Note ?? "cgroup v2 / systemd user manager not available") + ")");
            return Program.ExitFailure;
        }
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "host: available {0} / total {1} (swap free {2} / total {3})",
            ByteText.Human(report.Host.MemAvailableBytes), ByteText.Human(report.Host.MemTotalBytes),
            ByteText.Human(report.Host.SwapFreeBytes), ByteText.Human(report.Host.SwapTotalBytes)));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "slice {0}: current {1} · peak {2} · scopes {3}",
            report.Slice, ByteText.Human(report.SliceMemoryCurrentBytes),
            ByteText.Human(report.SliceMemoryPeakBytes), report.Scopes.Length));
        var config = PolicyConfigFile.Load(NodePaths.ResolveDataDir());
        foreach (var s in report.Scopes)
        {
            var group = SystemdRunArgs.ParseGroupFromUnit(s.Unit);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  {0}  group {1} p{2}  frozen {3}  current {4}  peak {5}  max {6}  high {7}  pids {8}  cpu {9} ms",
                s.Unit, group, config.FindGroup(group) is { } gc ? gc.Priority.ToString(CultureInfo.InvariantCulture) : "-",
                s.Frozen?.ToString() ?? "-",
                ByteText.Human(s.MemoryCurrentBytes), ByteText.Human(s.MemoryPeakBytes),
                ByteText.Human(s.MemoryMaxBytes), ByteText.Human(s.MemoryHighBytes),
                s.PidsCurrent?.ToString(CultureInfo.InvariantCulture) ?? "-",
                s.CpuUsageUsec is long c ? (c / 1000).ToString(CultureInfo.InvariantCulture) : "-"));
        }
        return Program.ExitOk;
    }

    internal static StatusReport BuildReport(string? cgroupRoot = null, string? procRoot = null,
        Func<string?, string?>? managerResolver = null, bool? isLinux = null)
    {
        var root = cgroupRoot ?? CgroupV2.DefaultRoot;
        var proc = procRoot ?? CgroupV2.DefaultProcRoot;
        var report = new StatusReport { SchemaVersion = 1, Slice = CgroupV2.DefaultSlice };
        bool linux = isLinux ?? OperatingSystem.IsLinux();
        if (!linux)
        {
            report.Supported = false;
            report.Note = "not running on Linux";
            report.Host = CgroupV2.ReadHostMemory(Path.Combine(proc, "meminfo"));
            return report;
        }
        var resolver = managerResolver ?? (r => SystemdCli.ResolveManagerCgroup(r));
        var manager = resolver(root);
        report.Host = CgroupV2.ReadHostMemory(Path.Combine(proc, "meminfo"));
        var controllers = Path.Combine(root, "cgroup.controllers");
        report.Supported = manager != null && File.Exists(controllers);
        if (!report.Supported)
        {
            report.Note = manager == null ? "systemd user manager cgroup not found" : "cgroup v2 controllers not found";
            return report;
        }
        var cgroup = new CgroupV2(root, manager);
        if (cgroup.TryGetSliceDir(out var sliceDir))
        {
            report.SlicePath = sliceDir;
            if (Directory.Exists(sliceDir))
            {
                var (cur, peak) = cgroup.ReadSliceMemory();
                report.SliceMemoryCurrentBytes = cur;
                report.SliceMemoryPeakBytes = peak;
                report.Scopes = cgroup.ReadScopes();
            }
        }
        return report;
    }
}

internal static class DoctorCommand
{
    internal static int Run(string[] args)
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
                    Console.Error.WriteLine("mempilot doctor: unknown option: " + a);
                    return Program.ExitBadArgs;
            }
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot doctor [--json] [--pretty]");
            return Program.ExitOk;
        }

        var report = BuildReport();
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(report, pretty));
        }
        else
        {
            foreach (var c in report.Checks)
                Console.WriteLine((c.Ok ? "[ok]   " : "[fail] ") + c.Name + ": " + c.Detail);
            Console.WriteLine("doctor: " + (report.Ok ? "ok" : "failed"));
        }
        return report.Ok ? Program.ExitOk : Program.ExitFailure;
    }

    internal static DoctorReport BuildReport(string? cgroupRoot = null, string? procRoot = null,
        Func<string?, string?>? managerResolver = null, bool? isLinux = null,
        Func<string, string?>? pathFinder = null, string? dataDir = null)
    {
        var root = cgroupRoot ?? CgroupV2.DefaultRoot;
        var proc = procRoot ?? CgroupV2.DefaultProcRoot;
        var checks = new List<DoctorCheck>();
        bool linux = isLinux ?? OperatingSystem.IsLinux();
        checks.Add(new DoctorCheck
        {
            Name = "os-linux",
            Ok = linux,
            Detail = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            Critical = true
        });

        bool cgroupV2 = false;
        string cgroupDetail;
        try
        {
            var controllersPath = Path.Combine(root, "cgroup.controllers");
            var selfPath = Path.Combine(proc, "self", "cgroup");
            var mount = File.Exists(controllersPath) ? File.ReadAllText(controllersPath).Trim() : null;
            var self = File.Exists(selfPath) ? File.ReadAllText(selfPath).Trim() : null;
            cgroupV2 = mount != null && self != null && self.Contains("0::", StringComparison.Ordinal);
            cgroupDetail = cgroupV2 ? "unified cgroup2 with /proc/self/cgroup 0::" : "unified cgroup2 hierarchy not detected";
        }
        catch (Exception ex) { cgroupDetail = ex.Message; }
        checks.Add(new DoctorCheck { Name = "cgroup-v2", Ok = cgroupV2, Detail = cgroupDetail, Critical = true });

        var resolver = managerResolver ?? (r => SystemdCli.ResolveManagerCgroup(r));
        string? manager = linux ? resolver(root) : null;
        checks.Add(new DoctorCheck
        {
            Name = "user-manager",
            Ok = manager != null,
            Detail = manager ?? "cannot resolve systemd user manager cgroup",
            Critical = true
        });

        bool controllersOk = false;
        string controllersDetail = "unknown";
        string? sliceDir = null;
        if (linux && manager != null)
        {
            try
            {
                var managerDir = Path.Combine(root, manager.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                sliceDir = Path.Combine(managerDir, CgroupV2.DefaultSlice);
                var path = Path.Combine(managerDir, "cgroup.controllers");
                if (File.Exists(path))
                {
                    var text = File.ReadAllText(path).Trim();
                    var set = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .ToHashSet(StringComparer.Ordinal);
                    var missing = new[] { "memory", "cpu", "pids" }.Where(x => !set.Contains(x)).ToList();
                    controllersOk = missing.Count == 0;
                    controllersDetail = controllersOk
                        ? "memory cpu pids delegated"
                        : "missing controllers: " + string.Join(",", missing);
                }
                else controllersDetail = "cgroup.controllers not readable: " + path;
            }
            catch (Exception ex) { controllersDetail = ex.Message; }
        }
        checks.Add(new DoctorCheck { Name = "delegated-controllers", Ok = controllersOk, Detail = controllersDetail, Critical = true });

        bool freezeOk = false;
        string freezeDetail;
        if (linux && sliceDir != null)
        {
            var freezePath = Path.Combine(sliceDir, "cgroup.freeze");
            if (File.Exists(freezePath)) { freezeOk = true; freezeDetail = "cgroup.freeze present in mempilot.slice"; }
            else if (!Directory.Exists(sliceDir)) { freezeOk = true; freezeDetail = "mempilot.slice not created yet (created on first run)"; }
            else freezeDetail = "cgroup.freeze missing in " + sliceDir;
        }
        else freezeDetail = "not checked (Linux user manager unavailable)";
        checks.Add(new DoctorCheck { Name = "cgroup-freeze", Ok = freezeOk, Detail = freezeDetail, Critical = false });

        var finder = pathFinder ?? SystemdCli.FindOnPath;
        var sdRun = linux ? finder("systemd-run") : null;
        checks.Add(new DoctorCheck
        {
            Name = "systemd-run",
            Ok = sdRun != null,
            Detail = sdRun ?? "systemd-run not found on PATH",
            Critical = true
        });

        var dir = dataDir ?? NodePaths.ResolveDataDir();
        bool dataDirOk = false;
        string dataDetail;
        try
        {
            var probe = dir;
            while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe))
            {
                var parent = Path.GetDirectoryName(probe);
                if (string.IsNullOrEmpty(parent) || parent == probe) break;
                probe = parent;
            }
            dataDirOk = !string.IsNullOrEmpty(probe) && Directory.Exists(probe);
            dataDetail = dataDirOk
                ? (Directory.Exists(dir) ? dir + " (exists)" : dir + " (parent exists: " + probe + ")")
                : "no existing ancestor for " + dir;
        }
        catch (Exception ex) { dataDetail = ex.Message; }
        checks.Add(new DoctorCheck { Name = "data-dir", Ok = dataDirOk, Detail = dataDetail, Critical = false });

        bool policyOk = true;
        string policyDetail;
        var policyPath = PolicyConfigFile.PathFor(dir);
        if (!File.Exists(policyPath)) policyDetail = "not configured (defaults)";
        else
        {
            try
            {
                policyOk = NodeJson.TryDeserialize<PolicyConfig>(File.ReadAllText(policyPath)) != null;
                policyDetail = policyOk ? policyPath : "cannot parse " + policyPath + " (defaults will be used)";
            }
            catch (Exception ex) { policyOk = false; policyDetail = ex.Message; }
        }
        checks.Add(new DoctorCheck { Name = "policy-config", Ok = policyOk, Detail = policyDetail, Critical = false });

        return new DoctorReport
        {
            SchemaVersion = 1,
            Ok = checks.All(c => !c.Critical || c.Ok),
            Checks = checks.ToArray()
        };
    }
}
