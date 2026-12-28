using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Config;
using MemPilot.Node.Helpers;
using MemPilot.Node.Jobs;
using MemPilot.Node.Logging;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Cli;

/// <summary>
/// v0.96.0：<c>mempilot jobs</c> —— 后台作业提交/查询/日志/取消/回放与内部 worker。
/// </summary>
internal static class JobCommands
{
    internal sealed class ReplaySummary
    {
        public string? Status { get; set; }
        public int? ExitCode { get; set; }
        public long? DurationMs { get; set; }
        public long? PeakMemoryBytes { get; set; }
        public long? AvgMemoryBytes { get; set; }
        public long? PeakPids { get; set; }
        public long? CpuUsageUsec { get; set; }
        public int? SampleCount { get; set; }
    }

    public static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage(Console.Error);
            return Program.ExitBadArgs;
        }
        switch (args[0].ToLowerInvariant())
        {
            case "submit": return Submit(args[1..]);
            case "list": return List(args[1..]);
            case "show": return Show(args[1..]);
            case "logs": return Logs(args[1..]);
            case "cancel": return Cancel(args[1..]);
            case "replay": return Replay(args[1..]);
            case "exec": return JobWorker.Run(args[1..]);
            case "help":
            case "--help":
            case "-h":
            case "/?":
                PrintUsage(Console.Out);
                return Program.ExitOk;
            default:
                Console.Error.WriteLine("mempilot jobs: unknown subcommand: " + args[0]);
                PrintUsage(Console.Error);
                return Program.ExitBadArgs;
        }
    }

    // ---------------------------------------------------------------- submit

    public static JobSubmitOptions? ParseSubmit(string[] args, out string? error)
    {
        error = null;
        var o = new JobSubmitOptions();
        int i = 0;
        for (; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--") { i++; break; }
            if (!a.StartsWith("-", StringComparison.Ordinal)) break;
            if (CliCommon.TryConsume(args, ref i, ref o.Json, ref o.Pretty, ref o.Help))
            {
                if (o.Help) return o;
                continue;
            }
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
                case "--group":
                    if (i + 1 >= args.Length) { error = "--group needs a value"; return null; }
                    var group = args[++i].Trim().ToLowerInvariant();
                    if (!SystemdRunArgs.IsValidGroupName(group))
                    {
                        error = "--group must match [a-z0-9][a-z0-9_-]{0,31}";
                        return null;
                    }
                    o.Group = group;
                    break;
                case "--priority":
                    if (!TryInt(args, ref i, "--priority", SystemdRunArgs.MinPriority, SystemdRunArgs.MaxPriority, out var pri, ref error))
                        return null;
                    o.Priority = pri;
                    break;
                case "--memory-mb":
                    if (!TryInt(args, ref i, "--memory-mb", 1, SystemdRunArgs.MaxMemoryMb, out var mb, ref error))
                        return null;
                    o.MemoryMb = mb;
                    break;
                case "--memory-high-mb":
                    if (!TryInt(args, ref i, "--memory-high-mb", 1, SystemdRunArgs.MaxMemoryMb, out var mh, ref error))
                        return null;
                    o.MemoryHighMb = mh;
                    break;
                case "--swap-max-mb":
                    if (!TryInt(args, ref i, "--swap-max-mb", 0, SystemdRunArgs.MaxMemoryMb, out var sw, ref error))
                        return null;
                    o.SwapMaxMb = sw;
                    break;
                case "--cpu-percent":
                    if (!TryInt(args, ref i, "--cpu-percent", SystemdRunArgs.MinCpuQuotaPercent,
                            SystemdRunArgs.MaxCpuQuotaPercent, out var cq, ref error))
                        return null;
                    o.CpuPercent = cq;
                    break;
                case "--pids-max":
                    if (!TryInt(args, ref i, "--pids-max", SystemdRunArgs.MinPidsMax,
                            SystemdRunArgs.MaxPidsMax, out var pm, ref error))
                        return null;
                    o.PidsMax = pm;
                    break;
                case "--memory-min-mb":
                    if (!TryInt(args, ref i, "--memory-min-mb", 1, SystemdRunArgs.MaxMemoryMb, out var mm, ref error))
                        return null;
                    o.MemoryMinMb = mm;
                    break;
                case "--cpus":
                    if (i + 1 >= args.Length) { error = "--cpus needs a value"; return null; }
                    if (!ResourceLimits.TryNormalizeCpus(args[++i], out var cpusNorm))
                    {
                        error = "--cpus must be a CPU list like 0-3,8";
                        return null;
                    }
                    o.Cpus = cpusNorm;
                    break;
                case "--io-weight":
                    if (!TryInt(args, ref i, "--io-weight", ResourceLimits.MinIoWeight,
                            ResourceLimits.MaxIoWeight, out var iow, ref error))
                        return null;
                    o.IoWeight = iow;
                    break;
                case "--gpu-devices":
                    if (i + 1 >= args.Length) { error = "--gpu-devices needs a value"; return null; }
                    if (!ResourceLimits.TryParseGpuDevices(args[++i], out var gpuDevs))
                    {
                        error = "--gpu-devices must be a comma list of GPU indices like 0,1";
                        return null;
                    }
                    o.GpuDevices = gpuDevs;
                    break;
                case "--gpu-memory-mb":
                    if (!TryInt(args, ref i, "--gpu-memory-mb", 1, SystemdRunArgs.MaxMemoryMb, out var gpuMem, ref error))
                        return null;
                    o.GpuMemoryMb = gpuMem;
                    break;
                case "--gpu-mode":
                    if (i + 1 >= args.Length) { error = "--gpu-mode needs a value"; return null; }
                    var gm = args[++i].Trim().ToLowerInvariant();
                    if (!MemPilot.Node.Gpu.GpuLeaseStore.IsValidMode(gm))
                    {
                        error = "--gpu-mode must be shared or exclusive";
                        return null;
                    }
                    o.GpuMode = gm;
                    break;
                case "--gpu-index":
                    if (!TryInt(args, ref i, "--gpu-index", 0, 63, out var gidx, ref error))
                        return null;
                    o.GpuIndex = gidx;
                    break;
                case "--sample-ms":
                    if (!TryInt(args, ref i, "--sample-ms", SystemdRunArgs.MinSampleMs,
                            SystemdRunArgs.MaxSampleMs, out var ms, ref error))
                        return null;
                    o.SampleMs = ms;
                    break;
                case "--timeout-seconds":
                    if (!TryInt(args, ref i, "--timeout-seconds", 0, NodeConfigFile.MaxJobTimeoutSeconds, out var tmo, ref error))
                        return null;
                    o.TimeoutSeconds = tmo;
                    break;
                default:
                    error = "unknown option: " + a;
                    return null;
            }
        }
        for (; i < args.Length; i++) o.Command.Add(args[i]);
        if (o.Command.Count == 0)
        {
            error = "missing command (use: mempilot jobs submit [options] -- <command> [args...])";
            return null;
        }
        return o;
    }

    private static bool TryInt(string[] args, ref int i, string name, int min, int max, out int value, ref string? error)
    {
        value = 0;
        if (i + 1 >= args.Length) { error = name + " needs a value"; return false; }
        if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ||
            value < min || value > max)
        {
            error = name + " must be an integer between " + min.ToString(CultureInfo.InvariantCulture)
                + " and " + max.ToString(CultureInfo.InvariantCulture);
            return false;
        }
        return true;
    }

    public static int Submit(string[] args)
    {
        var o = ParseSubmit(args, out var err);
        if (o == null)
        {
            Console.Error.WriteLine("mempilot jobs submit: " + err);
            PrintSubmitUsage(Console.Error);
            return Program.ExitBadArgs;
        }
        if (o.Help)
        {
            PrintSubmitUsage(Console.Out);
            return Program.ExitOk;
        }
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("mempilot jobs submit: requires Linux with cgroup v2 and systemd-run");
            return Program.ExitFailure;
        }
        var dataDir = NodePaths.ResolveDataDir();
        var nodeConfig = NodeConfigFile.Load(dataDir);
        if (o.TimeoutSeconds is int ts && ts > nodeConfig.Jobs.MaxTimeoutSeconds)
        {
            Console.Error.WriteLine("mempilot jobs submit: --timeout-seconds exceeds node.json jobs.maxTimeoutSeconds ("
                + nodeConfig.Jobs.MaxTimeoutSeconds.ToString(CultureInfo.InvariantCulture) + ")");
            return Program.ExitBadArgs;
        }
        var policyConfig = PolicyConfigFile.Load(dataDir);
        var systemdRun = SystemdCli.FindOnPath("systemd-run") ?? "systemd-run";
        var workerExe = Environment.ProcessPath ?? "mempilot";
        var result = JobSubmitter.Submit(o, dataDir, nodeConfig, policyConfig, workerExe, systemdRun,
            (f, a) => SystemdCli.Run(f, a, 15000));
        if (!result.Ok)
        {
            Console.Error.WriteLine("mempilot jobs submit: " + (result.Error ?? "failed"));
            return Program.ExitFailure;
        }
        var rec = result.Job!;
        if (o.Json) Console.WriteLine(NodeJson.Serialize(rec, o.Pretty));
        else Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "job {0} queued group {1} p{2} unit {3}", rec.Id, rec.PolicyGroup, rec.Priority, rec.Unit));
        return Program.ExitOk;
    }

    // ---------------------------------------------------------------- list

    public static int List(string[] args)
    {
        bool json = false, pretty = false, help = false;
        int days = 7, limit = 50;
        string? status = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            switch (args[i])
            {
                case "--days":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out days) ||
                        days < 1 || days > 3650)
                    {
                        Console.Error.WriteLine("mempilot jobs list: --days must be an integer between 1 and 3650");
                        return Program.ExitBadArgs;
                    }
                    break;
                case "--limit":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) ||
                        limit < 1 || limit > 10000)
                    {
                        Console.Error.WriteLine("mempilot jobs list: --limit must be an integer between 1 and 10000");
                        return Program.ExitBadArgs;
                    }
                    break;
                case "--status":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("mempilot jobs list: --status needs a value");
                        return Program.ExitBadArgs;
                    }
                    status = args[++i].Trim().ToLowerInvariant();
                    if (!JobStatus.IsKnown(status))
                    {
                        Console.Error.WriteLine("mempilot jobs list: unknown status: " + status);
                        return Program.ExitBadArgs;
                    }
                    break;
                default:
                    Console.Error.WriteLine("mempilot jobs list: unknown option: " + args[i]);
                    return Program.ExitBadArgs;
            }
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot jobs list [--days N] [--limit N] [--status S] [--json] [--pretty]");
            return Program.ExitOk;
        }

        var store = new SessionStore(NodePaths.ResolveDataDir());
        var list = store.ReadJobs(days, limit, null, status);
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(new
            {
                schemaVersion = 1,
                count = list.Count,
                jobs = list
            }, pretty));
            return Program.ExitOk;
        }
        if (list.Count == 0)
        {
            Console.WriteLine("no jobs in the last " + days.ToString(CultureInfo.InvariantCulture) + " day(s)");
            return Program.ExitOk;
        }
        foreach (var j in list)
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0:yyyy-MM-dd HH:mm:ss}  {1,-9}  {2}  {3} p{4}  {5}  exit {6}  {7} ms  peak {8}  {9}",
                AsUtc(j.CreatedUtc).ToLocalTime(), j.Status, j.Id, j.PolicyGroup ?? "-", j.Priority, JobWho(j),
                j.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "-",
                j.DurationMs?.ToString(CultureInfo.InvariantCulture) ?? "-",
                ByteText.Human(j.PeakMemoryBytes), j.Unit));
        return Program.ExitOk;
    }

    // ---------------------------------------------------------------- show

    public static int Show(string[] args)
    {
        bool json = false, pretty = false, help = false;
        var pos = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            if (args[i].StartsWith("-", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("mempilot jobs show: unknown option: " + args[i]);
                return Program.ExitBadArgs;
            }
            pos.Add(args[i]);
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot jobs show <id> [--json] [--pretty]");
            return Program.ExitOk;
        }
        if (pos.Count != 1)
        {
            Console.Error.WriteLine("mempilot jobs show: exactly one job id is required");
            return Program.ExitBadArgs;
        }
        var store = new SessionStore(NodePaths.ResolveDataDir());
        var job = store.FindJob(pos[0]);
        if (job == null)
        {
            Console.Error.WriteLine("mempilot jobs show: job not found: " + pos[0]);
            return Program.ExitFailure;
        }
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(new { schemaVersion = 1, job }, pretty));
            return Program.ExitOk;
        }
        Console.WriteLine("job " + job.Id);
        Console.WriteLine("  status      " + job.Status);
        Console.WriteLine("  unit        " + job.Unit);
        Console.WriteLine("  group       " + (job.PolicyGroup ?? "-") + " (p" + job.Priority.ToString(CultureInfo.InvariantCulture) + ")");
        Console.WriteLine("  project     " + JobWho(job));
        Console.WriteLine("  command     " + string.Join(" ", job.Argv ?? Array.Empty<string>()));
        Console.WriteLine("  cwd         " + (job.Cwd ?? "-"));
        Console.WriteLine("  created     " + FmtUtc(job.CreatedUtc));
        Console.WriteLine("  started     " + FmtUtc(job.StartedUtc));
        Console.WriteLine("  ended       " + FmtUtc(job.EndedUtc));
        Console.WriteLine("  duration    " + (job.DurationMs?.ToString(CultureInfo.InvariantCulture) ?? "-") + " ms");
        Console.WriteLine("  exit        " + (job.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "-"));
        Console.WriteLine("  limits      memory.max " + ByteText.Human(job.MemoryMaxBytes)
            + " · memory.high " + ByteText.Human(job.MemoryHighBytes)
            + " · swap.max " + ByteText.Human(job.SwapMaxBytes)
            + " · cpu.percent " + (job.CpuQuotaPercent?.ToString(CultureInfo.InvariantCulture) ?? "-")
            + " · pids.max " + (job.PidsMax?.ToString(CultureInfo.InvariantCulture) ?? "-")
            + " · timeout " + (job.TimeoutSeconds?.ToString(CultureInfo.InvariantCulture) ?? "0") + "s");
        Console.WriteLine("  usage       peak " + ByteText.Human(job.PeakMemoryBytes)
            + " · avg " + ByteText.Human(job.AvgMemoryBytes)
            + " · pids " + (job.PeakPids?.ToString(CultureInfo.InvariantCulture) ?? "-")
            + " · cpu " + (job.CpuUsageUsec is long cpu ? (cpu / 1000).ToString(CultureInfo.InvariantCulture) + " ms" : "-")
            + " · samples " + (job.SampleCount?.ToString(CultureInfo.InvariantCulture) ?? "-"));
        if (!string.IsNullOrEmpty(job.Error)) Console.WriteLine("  error       " + job.Error);
        return Program.ExitOk;
    }

    // ---------------------------------------------------------------- logs

    public static int Logs(string[] args)
    {
        bool json = false, pretty = false, help = false;
        int tail = 200;
        var pos = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            switch (args[i])
            {
                case "--tail":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out tail) ||
                        tail < 1 || tail > 5000)
                    {
                        Console.Error.WriteLine("mempilot jobs logs: --tail must be an integer between 1 and 5000");
                        return Program.ExitBadArgs;
                    }
                    break;
                default:
                    if (args[i].StartsWith("-", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine("mempilot jobs logs: unknown option: " + args[i]);
                        return Program.ExitBadArgs;
                    }
                    pos.Add(args[i]);
                    break;
            }
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot jobs logs <id> [--tail N] [--json] [--pretty]");
            return Program.ExitOk;
        }
        if (pos.Count != 1)
        {
            Console.Error.WriteLine("mempilot jobs logs: exactly one job id is required");
            return Program.ExitBadArgs;
        }
        var dataDir = NodePaths.ResolveDataDir();
        var store = new SessionStore(dataDir);
        var job = store.FindJob(pos[0]);
        if (job == null)
        {
            Console.Error.WriteLine("mempilot jobs logs: job not found: " + pos[0]);
            return Program.ExitFailure;
        }
        var lines = NodeLog.ReadTail(SessionStore.JobLogPathFor(dataDir, job.Id), tail);
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(new
            {
                schemaVersion = 1,
                id = job.Id,
                count = lines.Count,
                lines
            }, pretty));
            return Program.ExitOk;
        }
        if (lines.Count == 0)
        {
            Console.WriteLine("no log recorded for job " + job.Id);
            return Program.ExitOk;
        }
        foreach (var line in lines) Console.WriteLine(line);
        return Program.ExitOk;
    }

    // ---------------------------------------------------------------- cancel

    public static int Cancel(string[] args)
    {
        bool json = false, pretty = false, help = false;
        var pos = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            if (args[i].StartsWith("-", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("mempilot jobs cancel: unknown option: " + args[i]);
                return Program.ExitBadArgs;
            }
            pos.Add(args[i]);
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot jobs cancel <id> [--json] [--pretty]");
            return Program.ExitOk;
        }
        if (pos.Count != 1)
        {
            Console.Error.WriteLine("mempilot jobs cancel: exactly one job id is required");
            return Program.ExitBadArgs;
        }
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("mempilot jobs cancel: requires Linux with systemd (systemctl --user)");
            return Program.ExitFailure;
        }
        var store = new SessionStore(NodePaths.ResolveDataDir());
        var result = CancelCore(store, pos[0], (f, a) => SystemdCli.Run(f, a, 15000), DateTime.UtcNow);
        if (!result.Ok)
        {
            Console.Error.WriteLine("mempilot jobs cancel: " + (result.Error ?? "failed"));
            return Program.ExitFailure;
        }
        var rec = result.Job!;
        if (json) Console.WriteLine(NodeJson.Serialize(rec, pretty));
        else Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "job {0} {1} unit {2}", rec.Id, rec.Status, rec.Unit));
        return Program.ExitOk;
    }

    /// <summary>可注入 runner 的取消核心（Windows 单测覆盖）：stop unit → 落 canceled 终态（终态不可覆盖）。</summary>
    internal static (bool Ok, string? Error, JobRecord? Job) CancelCore(SessionStore store, string id,
        Func<string, IReadOnlyList<string>, (int ExitCode, string StdOut, string StdErr)> runner, DateTime utcNow)
    {
        var job = store.FindJob(id);
        if (job == null) return (false, "job not found: " + id, null);
        if (JobStatus.IsTerminal(job.Status))
            return (false, "job " + id + " is already " + job.Status, job);

        var r = runner("systemctl", new[] { "--user", "stop", job.Unit });
        if (r.ExitCode != 0)
        {
            var latest = store.FindJob(id);
            if (latest != null && JobStatus.IsTerminal(latest.Status))
                return (false, "job " + id + " is already " + latest.Status, latest);
            var detail = string.IsNullOrWhiteSpace(r.StdErr) ? r.StdOut : r.StdErr;
            return (false, "systemctl --user stop " + job.Unit + " failed: " + (detail ?? "").Trim(), latest ?? job);
        }

        var now = utcNow.Kind == DateTimeKind.Utc ? utcNow : utcNow.ToUniversalTime();
        job.Status = JobStatus.Canceled;
        job.EndedUtc = now;
        job.ExitCode = JobWorker.CanceledExitCode;
        var start = job.StartedUtc is DateTime s ? AsUtc(s) : AsUtc(job.CreatedUtc);
        job.DurationMs = (long)Math.Max(0, (now - start).TotalMilliseconds);
        var written = store.TryAppendJob(job, now.ToLocalTime());
        var final = store.FindJob(id) ?? job;
        if (!written && !string.Equals(final.Status, JobStatus.Canceled, StringComparison.Ordinal))
            return (false, "job " + id + " is already " + final.Status, final);
        return (true, null, final);
    }

    // ---------------------------------------------------------------- replay

    public static int Replay(string[] args)
    {
        bool json = false, pretty = false, help = false;
        int limit = 1000;
        var pos = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            switch (args[i])
            {
                case "--limit":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) ||
                        limit < 1 || limit > 100000)
                    {
                        Console.Error.WriteLine("mempilot jobs replay: --limit must be an integer between 1 and 100000");
                        return Program.ExitBadArgs;
                    }
                    break;
                default:
                    if (args[i].StartsWith("-", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine("mempilot jobs replay: unknown option: " + args[i]);
                        return Program.ExitBadArgs;
                    }
                    pos.Add(args[i]);
                    break;
            }
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot jobs replay <id> [--limit N] [--json] [--pretty]");
            Console.WriteLine();
            Console.WriteLine("Replays the sampled timeline of a job (or a run session id) from <data>/timelines-*.jsonl.");
            return Program.ExitOk;
        }
        if (pos.Count != 1)
        {
            Console.Error.WriteLine("mempilot jobs replay: exactly one job or session id is required");
            return Program.ExitBadArgs;
        }

        var store = new SessionStore(NodePaths.ResolveDataDir());
        var id = pos[0];
        var job = store.FindJob(id);
        var session = job == null ? store.FindSessionById(id) : null;
        if (job == null && session == null)
        {
            Console.Error.WriteLine("mempilot jobs replay: job or session not found: " + id);
            return Program.ExitFailure;
        }

        string kind;
        DateTime fromLocal, toLocal;
        ReplaySummary summary;
        if (job != null)
        {
            kind = "job";
            fromLocal = AsUtc(job.CreatedUtc).ToLocalTime().Date;
            toLocal = AsUtc(job.EndedUtc ?? DateTime.UtcNow).ToLocalTime().Date;
            summary = new ReplaySummary
            {
                Status = job.Status,
                ExitCode = job.ExitCode,
                DurationMs = job.DurationMs,
                PeakMemoryBytes = job.PeakMemoryBytes,
                AvgMemoryBytes = job.AvgMemoryBytes,
                PeakPids = job.PeakPids,
                CpuUsageUsec = job.CpuUsageUsec,
                SampleCount = job.SampleCount
            };
        }
        else
        {
            kind = "session";
            fromLocal = AsUtc(session!.StartUtc).ToLocalTime().Date;
            toLocal = AsUtc(session.EndUtc).ToLocalTime().Date;
            summary = new ReplaySummary
            {
                ExitCode = session.ExitCode,
                DurationMs = session.DurationMs,
                PeakMemoryBytes = session.PeakMemoryBytes,
                AvgMemoryBytes = session.AvgMemoryBytes,
                PeakPids = session.PeakPids,
                CpuUsageUsec = session.CpuUsageUsec,
                SampleCount = session.SampleCount
            };
        }

        var all = store.ReadTimeline(id, fromLocal.AddDays(-1), toLocal.AddDays(1), limit: 0);
        var truncated = all.Count > limit;
        var samples = truncated ? all.Skip(all.Count - limit).ToList() : all;

        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(new
            {
                schemaVersion = 1,
                id,
                kind,
                count = samples.Count,
                truncated,
                timeline = samples,
                summary
            }, pretty));
            return Program.ExitOk;
        }

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "replay {0} ({1}{2}, {3} sample(s){4})",
            id, kind, summary.Status != null ? ", " + summary.Status : "",
            samples.Count, truncated ? ", truncated to last " + limit.ToString(CultureInfo.InvariantCulture) : ""));
        if (samples.Count == 0)
        {
            Console.WriteLine("no timeline samples recorded for " + id);
            return Program.ExitOk;
        }
        var baseT = AsUtc(samples[0].T);
        foreach (var s in samples)
        {
            var dt = (AsUtc(s.T) - baseT).TotalSeconds;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  +{0:0.000}s  mem={1}  pids={2}  cpu={3}",
                dt, ByteText.Human(s.MemoryBytes),
                s.Pids?.ToString(CultureInfo.InvariantCulture) ?? "-",
                s.CpuUsageUsec is long cpu ? (cpu / 1000).ToString(CultureInfo.InvariantCulture) + " ms" : "-"));
        }
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "summary: exit {0} · duration {1} ms · peak {2} · avg {3} · pids {4} · cpu {5}",
            summary.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "-",
            summary.DurationMs?.ToString(CultureInfo.InvariantCulture) ?? "-",
            ByteText.Human(summary.PeakMemoryBytes), ByteText.Human(summary.AvgMemoryBytes),
            summary.PeakPids?.ToString(CultureInfo.InvariantCulture) ?? "-",
            summary.CpuUsageUsec is long c ? (c / 1000).ToString(CultureInfo.InvariantCulture) + " ms" : "-"));
        return Program.ExitOk;
    }

    // ---------------------------------------------------------------- helpers

    private static DateTime AsUtc(DateTime value)
        => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();

    private static string FmtUtc(DateTime? value)
        => value is DateTime d ? AsUtc(d).ToString("o", CultureInfo.InvariantCulture) : "-";

    private static string JobWho(JobRecord j)
    {
        if (string.IsNullOrWhiteSpace(j.Project))
            return string.IsNullOrWhiteSpace(j.Label) ? "-" : j.Label!;
        return string.IsNullOrWhiteSpace(j.Label) ? j.Project! : j.Project + "/" + j.Label;
    }

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("usage: mempilot jobs <subcommand> [options]");
        w.WriteLine();
        w.WriteLine("  submit [options] -- <command> [args...]   submit a background job (transient service under mempilot.slice)");
        w.WriteLine("  list [--days N] [--limit N] [--status S]  list recorded jobs");
        w.WriteLine("  show <id> [--json]                        show one job record");
        w.WriteLine("  logs <id> [--tail N] [--json]             show the job's merged stdout/stderr log tail");
        w.WriteLine("  cancel <id> [--json]                      stop the job's systemd unit and mark it canceled");
        w.WriteLine("  replay <id> [--limit N] [--json]          replay the sampled resource timeline of a job or session");
        w.WriteLine("  exec --job-id <id> --data-dir <dir>       internal worker (started by systemd-run)");
        w.WriteLine();
        w.WriteLine("All times are UTC in JSON; the text view uses local time. Linux only for submit/cancel.");
    }

    private static void PrintSubmitUsage(TextWriter w)
    {
        w.WriteLine("usage: mempilot jobs submit [options] -- <command> [args...]");
        w.WriteLine();
        w.WriteLine("  --project <name>      project tag recorded with the job");
        w.WriteLine("  --label <name>        label recorded with the job");
        w.WriteLine("  --group <name>        policy group (default " + SystemdRunArgs.DefaultGroup + "; see policy.json)");
        w.WriteLine("  --priority <N>        priority 1.." + SystemdRunArgs.MaxPriority + " (overrides the group priority)");
        w.WriteLine("  --memory-mb <N>       optional cgroup memory.max cap (1.." + SystemdRunArgs.MaxMemoryMb + ")");
        w.WriteLine("  --memory-high-mb <N>  optional cgroup memory.high throttle threshold");
        w.WriteLine("  --swap-max-mb <N>     optional cgroup memory.swap.max (0 disables swap)");
        w.WriteLine("  --cpu-percent <N>     optional CPU quota in percent (1.." + SystemdRunArgs.MaxCpuQuotaPercent + ")");
        w.WriteLine("  --pids-max <N>        optional task limit (TasksMax / pids.max, 1.." + SystemdRunArgs.MaxPidsMax + ")");
        w.WriteLine("  --memory-min-mb <N>   optional cgroup memory.min protection (1.." + SystemdRunArgs.MaxMemoryMb + ")");
        w.WriteLine("  --cpus <list>         optional CPU list like 0-3,8 (systemd AllowedCPUs / cpuset.cpus)");
        w.WriteLine("  --io-weight <N>       optional IO weight 1.." + ResourceLimits.MaxIoWeight + " (systemd IOWeight / io.weight)");
        w.WriteLine("  --gpu-devices <list>  optional GPU indices like 0,1 (CUDA_VISIBLE_DEVICES; soft isolation)");
        w.WriteLine("  --gpu-memory-mb <N>   optional GPU lease memory (1.." + SystemdRunArgs.MaxMemoryMb + "); node-local shared/exclusive admission");
        w.WriteLine("  --gpu-mode <mode>     GPU lease mode: shared (default) or exclusive (cross-project mutex)");
        w.WriteLine("  --gpu-index <N>       target GPU index (required on multi-GPU hosts; auto on single GPU)");
        w.WriteLine("  --timeout-seconds <N> optional wall-clock timeout (0 = none; see node.json jobs.maxTimeoutSeconds)");
        w.WriteLine("  --sample-ms <N>       sampling interval in ms (" + SystemdRunArgs.MinSampleMs + ".." + SystemdRunArgs.MaxSampleMs + ")");
        w.WriteLine("  --json                print the queued job record as JSON");
        w.WriteLine("  --pretty              indent JSON (with --json)");
        w.WriteLine("  --help, -h            show this help");
        w.WriteLine();
        w.WriteLine("The command runs inside a transient service (systemd-run --user --collect) under mempilot.slice;");
        w.WriteLine("stdout/stderr go to <data>/logs/jobs/<id>.log. Linux only.");
    }
}
