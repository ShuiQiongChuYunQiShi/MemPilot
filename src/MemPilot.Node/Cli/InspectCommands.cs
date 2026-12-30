using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Config;
using MemPilot.Node.Gpu;
using MemPilot.Node.Health;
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
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            switch (args[i])
            {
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
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            Console.Error.WriteLine("mempilot status: unknown option: " + args[i]);
            return Program.ExitBadArgs;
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
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            Console.Error.WriteLine("mempilot doctor: unknown option: " + args[i]);
            return Program.ExitBadArgs;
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
        Func<string, string?>? pathFinder = null, string? dataDir = null,
        Func<string, IReadOnlyList<string>, (int, string, string)>? commandRunner = null,
        Func<DateTime>? utcNow = null, string? userHome = null, string? userName = null)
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
        // v0.106.0（D32）：autoFreeze 开启但无可冻结组（如单组配置）→ 显式提示，不改变总 Ok 口径。
        var autoFreezeWarnings = PolicyConfigFile.AutoFreezeWarnings(PolicyConfigFile.Load(dir));
        checks.Add(new DoctorCheck
        {
            Name = "policy-autofreeze",
            Ok = autoFreezeWarnings.Length == 0,
            Detail = autoFreezeWarnings.Length == 0 ? "ok" : string.Join("; ", autoFreezeWarnings),
            Critical = false
        });

        // ---------- v0.95.0：单机可靠增强检查（均非 critical，不改变 doctor 总 Ok 口径） ----------
        var (_, nodeSource) = NodeConfigFile.LoadWithStatus(dir);
        checks.Add(new DoctorCheck
        {
            Name = "node-config",
            Ok = nodeSource != "invalid",
            Detail = nodeSource == "file" ? NodeConfigFile.PathFor(dir)
                : nodeSource == "default" ? "not configured (defaults)"
                : "cannot parse " + NodeConfigFile.PathFor(dir) + " (defaults will be used)",
            Critical = false
        });

        bool writableOk;
        string writableDetail;
        try
        {
            if (!Directory.Exists(dir))
            {
                writableOk = true;
                writableDetail = "not created yet";
            }
            else
            {
                var probe = Path.Combine(dir, ".doctor-write-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                writableOk = true;
                writableDetail = dir + " (writable)";
            }
        }
        catch (Exception ex)
        {
            writableOk = false;
            writableDetail = "not writable: " + ex.Message;
        }
        checks.Add(new DoctorCheck { Name = "data-dir-writable", Ok = writableOk, Detail = writableDetail, Critical = false });

        bool diskOk = true;
        string diskDetail;
        try
        {
            var fsRoot = Path.GetPathRoot(Path.GetFullPath(dir));
            if (string.IsNullOrEmpty(fsRoot))
            {
                diskDetail = "unknown filesystem";
            }
            else
            {
                var free = new DriveInfo(fsRoot).AvailableFreeSpace;
                diskOk = free >= 100L * 1024 * 1024;
                diskDetail = ByteText.Human(free) + " free on " + fsRoot + (diskOk ? "" : " (< 100 MB)");
            }
        }
        catch (Exception ex)
        {
            diskDetail = "cannot read free space: " + ex.Message;
        }
        checks.Add(new DoctorCheck { Name = "disk-space", Ok = diskOk, Detail = diskDetail, Critical = false });

        var nowUtc = (utcNow ?? (() => DateTime.UtcNow))();
        var snapshot = HealthHeartbeatFile.Read(dir);
        var view = NodeHealthEvaluator.Evaluate(snapshot, nowUtc);
        var heartbeatOk = view.Running && !view.Stale && !view.Degraded && string.IsNullOrEmpty(view.ConfigError);
        string heartbeatDetail;
        if (snapshot == null) heartbeatDetail = "no heartbeat (daemon not running)";
        else if (!snapshot.Running)
            heartbeatDetail = "daemon stopped (last tick " + (view.AgeSeconds ?? 0).ToString(CultureInfo.InvariantCulture) + "s ago"
                + ((view.UncleanRestarts ?? 0) > 0 ? ", unclean exits " + view.UncleanRestarts : "") + ")";
        else if (view.Stale)
            heartbeatDetail = "stale: last tick " + (view.AgeSeconds ?? 0).ToString(CultureInfo.InvariantCulture) + "s ago (threshold "
                + (view.StaleThresholdSeconds ?? 0).ToString(CultureInfo.InvariantCulture) + "s"
                + (view.ProcessAlive ? "" : ", pid not alive") + ")";
        else if (view.Degraded)
            heartbeatDetail = "running pid " + (view.Pid?.ToString(CultureInfo.InvariantCulture) ?? "-") + " with "
                + (view.ConsecutiveErrors ?? 0).ToString(CultureInfo.InvariantCulture) + " consecutive errors: "
                + (snapshot.LastError ?? snapshot.ConfigError ?? "-");
        else
            heartbeatDetail = "running pid " + (view.Pid?.ToString(CultureInfo.InvariantCulture) ?? "-")
                + ", last tick " + (view.AgeSeconds ?? 0).ToString(CultureInfo.InvariantCulture) + "s ago, ticks "
                + (view.Ticks ?? 0).ToString(CultureInfo.InvariantCulture)
                + ((view.UncleanRestarts ?? 0) > 0 ? ", unclean exits " + view.UncleanRestarts : "");
        checks.Add(new DoctorCheck { Name = "daemon-heartbeat", Ok = heartbeatOk, Detail = heartbeatDetail, Critical = false });

        var runner = commandRunner ?? ((f, a) => SystemdCli.Run(f, a));
        if (!linux)
        {
            checks.Add(new DoctorCheck { Name = "systemd-units", Ok = true, Detail = "not checked (not Linux)", Critical = false });
            checks.Add(new DoctorCheck { Name = "linger", Ok = true, Detail = "not checked (not Linux)", Critical = false });
        }
        else
        {
            var unitDir = ResolveSystemdUserUnitDir(userHome);
            var units = new[] { "mempilotd.service", "mempilot-web.service" };
            var present = units.Where(u => File.Exists(Path.Combine(unitDir, u))).ToList();
            if (present.Count == 0)
            {
                checks.Add(new DoctorCheck
                {
                    Name = "systemd-units", Ok = false, Critical = false,
                    Detail = "not installed (run tools/install-linux-node.sh)"
                });
            }
            else
            {
                var states = new List<string>();
                var allActive = true;
                foreach (var u in present)
                {
                    var r = runner("systemctl", new[] { "--user", "is-active", u });
                    var active = r.Item1 == 0;
                    if (!active) allActive = false;
                    var state = active ? "active" : (string.IsNullOrWhiteSpace(r.Item2) ? "inactive" : r.Item2.Trim().Split('\n')[0].Trim());
                    states.Add(u + "=" + state);
                }
                checks.Add(new DoctorCheck
                {
                    Name = "systemd-units", Ok = allActive, Critical = false,
                    Detail = string.Join(", ", states)
                });
            }

            var user = userName ?? Environment.UserName;
            var lr = runner("loginctl", new[] { "show-user", user, "-p", "Linger", "--value" });
            var lingerOut = lr.Item2.Trim();
            var lingerOk = lr.Item1 == 0 && string.Equals(lingerOut, "yes", StringComparison.OrdinalIgnoreCase);
            checks.Add(new DoctorCheck
            {
                Name = "linger",
                Ok = lingerOk,
                Critical = false,
                Detail = lr.Item1 == 0
                    ? (lingerOk ? "Linger=yes" : "Linger=" + (lingerOut.Length > 0 ? lingerOut : "no")
                        + " (enable with: loginctl enable-linger " + user + ")")
                    : "loginctl failed: " + (string.IsNullOrWhiteSpace(lr.Item3) ? "exit " + lr.Item1 : lr.Item3.Trim())
            });
        }

        // ---------- v0.98.0：GPU 探测（非 critical，不影响 doctor 总 Ok 口径） ----------
        GpuSnapshot gpuSnapshot;
        try { gpuSnapshot = GpuProbe.Collect(commandRunner, null, utcNow); }
        catch (Exception ex) { gpuSnapshot = new GpuSnapshot { SchemaVersion = 1, Available = false, Error = ex.Message }; }
        checks.Add(new DoctorCheck
        {
            Name = "gpu",
            Ok = gpuSnapshot.Available,
            Critical = false,
            Detail = gpuSnapshot.Available
                ? gpuSnapshot.Devices.Length.ToString(CultureInfo.InvariantCulture) + " device(s) via " + (gpuSnapshot.Tool ?? "nvidia-smi")
                : "unavailable: " + (string.IsNullOrWhiteSpace(gpuSnapshot.Error) ? "nvidia-smi not available" : gpuSnapshot.Error.Trim())
        });

        return new DoctorReport
        {
            SchemaVersion = 1,
            Ok = checks.All(c => !c.Critical || c.Ok),
            Checks = checks.ToArray()
        };
    }

    /// <summary>systemd 用户单元目录：给定 home 时用 ~/.config/systemd/user；否则尊重绝对 XDG_CONFIG_HOME。</summary>
    internal static string ResolveSystemdUserUnitDir(string? userHome)
    {
        if (!string.IsNullOrWhiteSpace(userHome))
            return Path.Combine(userHome, ".config", "systemd", "user");
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg.Trim()))
            return Path.Combine(xdg.Trim(), "systemd", "user");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config", "systemd", "user");
    }
}
