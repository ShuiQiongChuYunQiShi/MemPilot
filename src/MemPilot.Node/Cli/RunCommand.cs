using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Config;
using MemPilot.Node.Gpu;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Cli;

internal static class RunCommand
{
    internal sealed class Options
    {
        public string? Project;
        public string? Label;
        public string? Group;
        public int? Priority;
        public int? MemoryMb;
        public int? MemoryHighMb;
        public int? SwapMaxMb;
        public int? CpuPercent;
        public int? PidsMax;
        public int? MemoryMinMb;
        public string? Cpus;
        public int? IoWeight;
        public int[]? GpuDevices;
        public int? GpuMemoryMb;
        /// <summary>v0.101.0：节点本地 GPU 租约模式（shared/exclusive）与目标 GPU 索引。</summary>
        public string? GpuMode;
        public int? GpuIndex;
        public int SampleMs = SystemdRunArgs.DefaultSampleMs;
        public bool Json;
        public bool Pretty;
        public bool Help;
        public List<string> Command = new();
    }

    /// <summary>run 解析后的策略参数（组→优先级/限额，CLI 覆盖组配置）。</summary>
    internal sealed class RunPolicy
    {
        public string Group = SystemdRunArgs.DefaultGroup;
        public int Priority = SystemdRunArgs.DefaultPriority;
        public long? MemoryMaxBytes;
        public long? MemoryHighBytes;
        public long? SwapMaxBytes;
        public long? CpuWeight;
        /// <summary>v0.96.0：CPU 限额（systemd CPUQuota 百分比）；null 表示不限制。</summary>
        public int? CpuQuotaPercent;
        /// <summary>v0.96.0：pids 上限（systemd TasksMax）；null 表示不限制。</summary>
        public int? PidsMax;
        /// <summary>v0.98.0：深层隔离与 GPU 请求（CLI &gt; 组 &gt; 默认）。</summary>
        public long? MemoryMinBytes;
        public string? Cpus;
        public int? IoWeight;
        public int[]? GpuDevices;
        public int? GpuMemoryMb;
        /// <summary>v0.101.0：节点本地 GPU 租约模式/目标索引（未设 memory 时为 null）。</summary>
        public string? GpuMode;
        public int? GpuIndex;
    }

    /// <summary>纯函数：CLI 参数优先于 policy.json 的组配置，组配置优先于默认值。</summary>
    internal static RunPolicy ResolvePolicy(Options o, PolicyConfig? config)
    {
        config ??= PolicyConfigFile.Defaults();
        var group = string.IsNullOrWhiteSpace(o.Group) ? SystemdRunArgs.DefaultGroup : o.Group.Trim().ToLowerInvariant();
        var groupConfig = config.FindGroup(group);
        var priority = SystemdRunArgs.ClampPriority(o.Priority ?? groupConfig?.Priority ?? SystemdRunArgs.DefaultPriority);

        long? maxMb = o.MemoryMb ?? groupConfig?.MemoryMaxMb;
        long? highMb = o.MemoryHighMb ?? groupConfig?.MemoryHighMb;
        long? swapMb = o.SwapMaxMb ?? groupConfig?.SwapMaxMb;
        int? cpuQuotaPercent = o.CpuPercent ?? groupConfig?.CpuQuotaPercent;
        int? pidsMax = o.PidsMax ?? groupConfig?.PidsMax;
        int? memoryMinMb = o.MemoryMinMb ?? groupConfig?.MemoryMinMb;
        string? cpus = o.Cpus ?? groupConfig?.Cpus;
        int? ioWeight = o.IoWeight ?? groupConfig?.IoWeight;
        int[]? gpuDevices = o.GpuDevices ?? groupConfig?.GpuDevices;
        int? gpuMemoryMb = o.GpuMemoryMb ?? groupConfig?.GpuMemoryMb;
        int? gpuIndex = o.GpuIndex;
        if (gpuIndex is int idx && gpuDevices == null) gpuDevices = new[] { idx };
        string? gpuMode = o.GpuMode != null
            ? GpuLeaseStore.NormalizeMode(o.GpuMode)
            : (gpuMemoryMb != null ? GpuLeaseStore.ModeShared : null);
        return new RunPolicy
        {
            Group = group,
            Priority = priority,
            MemoryMaxBytes = SystemdRunArgs.MemoryMbToBytes(maxMb is null ? null : (int)maxMb.Value),
            MemoryHighBytes = SystemdRunArgs.MemoryMbToBytes(highMb is null ? null : (int)highMb.Value),
            SwapMaxBytes = SystemdRunArgs.MemoryMbToBytes(swapMb is null ? null : (int)swapMb.Value),
            CpuWeight = SystemdRunArgs.PriorityToCpuWeight(priority),
            CpuQuotaPercent = cpuQuotaPercent,
            PidsMax = pidsMax,
            MemoryMinBytes = SystemdRunArgs.MemoryMbToBytes(memoryMinMb is null ? null : (int)memoryMinMb.Value),
            Cpus = cpus,
            IoWeight = ioWeight,
            GpuDevices = gpuDevices,
            GpuMemoryMb = gpuMemoryMb,
            GpuMode = gpuMode,
            GpuIndex = gpuIndex
        };
    }

    /// <summary>v0.101.0：GPU 租约参数校验；合法返回 null。</summary>
    internal static string? ValidateGpuOptions(RunPolicy p)
    {
        if (p.GpuMemoryMb is null)
        {
            if (p.GpuMode != null || p.GpuIndex != null)
                return "--gpu-mode/--gpu-index require --gpu-memory-mb";
            return null;
        }
        if (p.GpuMode != null && !GpuLeaseStore.IsValidMode(p.GpuMode))
            return "--gpu-mode must be shared or exclusive";
        if (p.GpuIndex is int idx)
        {
            if (idx < 0 || idx > 63) return "--gpu-index must be an integer between 0 and 63";
            if (p.GpuDevices is { Length: > 0 } && !p.GpuDevices.Contains(idx))
                return "--gpu-index must be one of --gpu-devices";
        }
        return null;
    }

    internal static int? RequestedGpuIndex(RunPolicy p, GpuSnapshot snapshot)
    {
        if (p.GpuIndex is int idx) return idx;
        if (snapshot.Devices is { Length: 1 } one) return one[0].Index;
        return null;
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
                    if (i + 1 >= args.Length) { error = "--priority needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pri) ||
                        pri < SystemdRunArgs.MinPriority || pri > SystemdRunArgs.MaxPriority)
                    {
                        error = "--priority must be an integer between " + SystemdRunArgs.MinPriority + " and " + SystemdRunArgs.MaxPriority;
                        return null;
                    }
                    o.Priority = pri;
                    break;
                case "--memory-high-mb":
                    if (i + 1 >= args.Length) { error = "--memory-high-mb needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mh) ||
                        mh < 1 || mh > SystemdRunArgs.MaxMemoryMb)
                    {
                        error = "--memory-high-mb must be an integer between 1 and " + SystemdRunArgs.MaxMemoryMb;
                        return null;
                    }
                    o.MemoryHighMb = mh;
                    break;
                case "--swap-max-mb":
                    if (i + 1 >= args.Length) { error = "--swap-max-mb needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sm) ||
                        sm < 0 || sm > SystemdRunArgs.MaxMemoryMb)
                    {
                        error = "--swap-max-mb must be an integer between 0 and " + SystemdRunArgs.MaxMemoryMb;
                        return null;
                    }
                    o.SwapMaxMb = sm;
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
                case "--cpu-percent":
                    if (i + 1 >= args.Length) { error = "--cpu-percent needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cq) ||
                        cq < SystemdRunArgs.MinCpuQuotaPercent || cq > SystemdRunArgs.MaxCpuQuotaPercent)
                    {
                        error = "--cpu-percent must be an integer between " + SystemdRunArgs.MinCpuQuotaPercent + " and " + SystemdRunArgs.MaxCpuQuotaPercent;
                        return null;
                    }
                    o.CpuPercent = cq;
                    break;
                case "--pids-max":
                    if (i + 1 >= args.Length) { error = "--pids-max needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pm) ||
                        pm < SystemdRunArgs.MinPidsMax || pm > SystemdRunArgs.MaxPidsMax)
                    {
                        error = "--pids-max must be an integer between " + SystemdRunArgs.MinPidsMax + " and " + SystemdRunArgs.MaxPidsMax;
                        return null;
                    }
                    o.PidsMax = pm;
                    break;
                case "--memory-min-mb":
                    if (i + 1 >= args.Length) { error = "--memory-min-mb needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mm) ||
                        mm < 1 || mm > SystemdRunArgs.MaxMemoryMb)
                    {
                        error = "--memory-min-mb must be an integer between 1 and " + SystemdRunArgs.MaxMemoryMb;
                        return null;
                    }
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
                    if (i + 1 >= args.Length) { error = "--io-weight needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var iow) ||
                        iow < ResourceLimits.MinIoWeight || iow > ResourceLimits.MaxIoWeight)
                    {
                        error = "--io-weight must be an integer between " + ResourceLimits.MinIoWeight + " and " + ResourceLimits.MaxIoWeight;
                        return null;
                    }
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
                    if (i + 1 >= args.Length) { error = "--gpu-memory-mb needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var gpuMb) ||
                        gpuMb < 1 || gpuMb > SystemdRunArgs.MaxMemoryMb)
                    {
                        error = "--gpu-memory-mb must be an integer between 1 and " + SystemdRunArgs.MaxMemoryMb;
                        return null;
                    }
                    o.GpuMemoryMb = gpuMb;
                    break;
                case "--gpu-mode":
                    if (i + 1 >= args.Length) { error = "--gpu-mode needs a value"; return null; }
                    var gm = args[++i].Trim().ToLowerInvariant();
                    if (!GpuLeaseStore.IsValidMode(gm))
                    {
                        error = "--gpu-mode must be shared or exclusive";
                        return null;
                    }
                    o.GpuMode = gm;
                    break;
                case "--gpu-index":
                    if (i + 1 >= args.Length) { error = "--gpu-index needs a value"; return null; }
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var gidx)
                        || gidx < 0 || gidx > 63)
                    {
                        error = "--gpu-index must be an integer between 0 and 63";
                        return null;
                    }
                    o.GpuIndex = gidx;
                    break;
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
        var dataDir = NodePaths.ResolveDataDir();
        var policy = ResolvePolicy(o, PolicyConfigFile.Load(dataDir));
        var gpuErr = ValidateGpuOptions(policy);
        if (gpuErr != null)
        {
            Console.Error.WriteLine("mempilot run: " + gpuErr);
            return Program.ExitBadArgs;
        }
        var unit = SystemdRunArgs.MakeUnitName(DateTime.UtcNow, Environment.ProcessId, group: policy.Group);
        var store = new SessionStore(dataDir, NodeConfigFile.ToJsonlRotation(NodeConfigFile.Load(dataDir)));
        var sessionId = Guid.NewGuid().ToString("N")[..12];

        // v0.101.0：显式请求显存时先获取节点本地 GPU 租约（探测不可用/多卡未指定索引/
        // 显存不足/exclusive 跨项目冲突均 fail-closed），进程结束时 finally 释放。
        GpuLeaseRecord? lease = null;
        if (policy.GpuMemoryMb is int gpuMb)
        {
            GpuSnapshot snapshot;
            try { snapshot = GpuProbe.Collect(); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("mempilot run: GPU admission rejected: " + ex.Message);
                return Program.ExitFailure;
            }
            var acquired = GpuLeaseStore.Acquire(dataDir, new GpuLeaseRequest
            {
                Project = o.Project,
                Mode = policy.GpuMode ?? GpuLeaseStore.ModeShared,
                GpuIndex = RequestedGpuIndex(policy, snapshot),
                MemoryMb = gpuMb,
                OwnerKind = "run",
                OwnerId = sessionId,
                OwnerPid = Environment.ProcessId,
                Unit = unit
            }, snapshot, DateTime.UtcNow);
            if (!acquired.Ok)
            {
                Console.Error.WriteLine("mempilot run: " + (acquired.Error ?? "GPU admission rejected"));
                return Program.ExitFailure;
            }
            lease = acquired.Lease;
        }

        try
        {
        List<string> sdArgs;
        try
        {
            sdArgs = SystemdRunArgs.BuildArgs(unit, CgroupV2.DefaultSlice, o.Command[0],
                o.Command.Skip(1).ToArray(), policy.MemoryMaxBytes,
                policy.MemoryHighBytes, policy.SwapMaxBytes, policy.CpuWeight,
                policy.CpuQuotaPercent, policy.PidsMax,
                policy.MemoryMinBytes, policy.Cpus, policy.IoWeight, policy.GpuDevices);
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
        // 与 systemd-run --setenv 双保险：不依赖 systemd-run 也把设备可见性传给子进程（软隔离）。
        if (policy.GpuDevices is { Length: > 0 })
            psi.Environment["CUDA_VISIBLE_DEVICES"] = ResourceLimits.FormatGpuDevices(policy.GpuDevices);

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
        var lastLeaseRenewUtc = DateTime.UtcNow;
        var leaseLostWarned = false;
        void MaybeRenewLease()
        {
            if (lease == null) return;
            var now = DateTime.UtcNow;
            if ((now - lastLeaseRenewUtc).TotalSeconds < 30) return;
            lastLeaseRenewUtc = now;
            if (!GpuLeaseStore.RenewIfNeeded(dataDir, lease.Id, now) && !leaseLostWarned)
            {
                // v0.103.0：续期失败（租约被回收/过期）不再静默——每进程只提示一次，不打断任务。
                leaseLostWarned = true;
                Console.Error.WriteLine("mempilot run: warning: GPU lease " + lease.Id +
                    " is no longer active; continuing without GPU lease protection");
            }
        }
        void ObserveOnce()
        {
            var stats = CgroupV2.ReadScopeStats(scopeDir, unit);
            agg.Observe(stats);
            TimelineRecorder.TryAppend(store, sessionId, "session", stats);
            MaybeRenewLease();
        }
        int exitCode;
        ConsoleCancelEventHandler cancelHandler = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += cancelHandler;
        try
        {
            using (child)
            {
                while (!child.HasExited)
                {
                    ObserveOnce();
                    child.WaitForExit(o.SampleMs);
                }
                child.WaitForExit();
                exitCode = child.ExitCode;
                ObserveOnce();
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
            Id = sessionId,
            Project = string.IsNullOrWhiteSpace(o.Project) ? null : o.Project.Trim(),
            Label = string.IsNullOrWhiteSpace(o.Label) ? null : o.Label.Trim(),
            Argv = o.Command.ToArray(),
            Cwd = Environment.CurrentDirectory,
            Unit = unit,
            StartUtc = startUtc,
            EndUtc = DateTime.UtcNow,
            DurationMs = sw.ElapsedMilliseconds,
            ExitCode = exitCode,
            MemoryMaxBytes = policy.MemoryMaxBytes,
            MemoryHighBytes = policy.MemoryHighBytes,
            SwapMaxBytes = policy.SwapMaxBytes,
            CpuQuotaPercent = policy.CpuQuotaPercent,
            PidsMax = policy.PidsMax,
            MemoryMinBytes = policy.MemoryMinBytes,
            Cpus = policy.Cpus,
            IoWeight = policy.IoWeight,
            GpuDevices = policy.GpuDevices,
            GpuMemoryMb = policy.GpuMemoryMb,
            GpuMode = policy.GpuMode,
            GpuIndex = lease?.GpuIndex ?? policy.GpuIndex,
            GpuLeaseId = lease?.Id,
            PolicyGroup = policy.Group,
            Priority = policy.Priority,
            PeakMemoryBytes = agg.PeakMemoryBytes,
            AvgMemoryBytes = agg.AvgMemoryBytes,
            PeakPids = agg.PeakPids,
            CpuUsageUsec = agg.CpuUsageUsec,
            SampleCount = agg.SampleCount,
            CpuThrottledUsec = agg.CpuThrottledUsec,
            OomKills = agg.OomKills,
            MemoryMaxEvents = agg.MemoryMaxEvents
        };

        try { store.AppendSession(record); }
        catch (Exception ex) { Console.Error.WriteLine("mempilot run: warning: failed to record session: " + ex.Message); }

        if (o.Json) Console.WriteLine(NodeJson.Serialize(record, o.Pretty));
        else PrintSummary(record);
        return exitCode;
        }
        finally
        {
            if (lease != null) GpuLeaseStore.Release(dataDir, lease.Id, DateTime.UtcNow, "released");
        }
    }

    private static void PrintSummary(SessionRecord r)
    {
        var who = string.IsNullOrWhiteSpace(r.Project)
            ? (string.IsNullOrWhiteSpace(r.Label) ? "-" : r.Label)
            : (string.IsNullOrWhiteSpace(r.Label) ? r.Project : r.Project + "/" + r.Label);
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "session {0} ({1}) group {2} p{3} exit {4} · {5} ms · peak {6} · avg {7} · pids {8} · max {9}",
            r.Id, who, r.PolicyGroup ?? "-", r.Priority?.ToString(CultureInfo.InvariantCulture) ?? "-",
            r.ExitCode, r.DurationMs, ByteText.Human(r.PeakMemoryBytes),
            ByteText.Human(r.AvgMemoryBytes), r.PeakPids?.ToString(CultureInfo.InvariantCulture) ?? "-",
            ByteText.Human(r.MemoryMaxBytes)));
    }

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("usage: mempilot run [options] -- <command> [args...]");
        w.WriteLine();
        w.WriteLine("  --project <name>    project tag recorded with the session");
        w.WriteLine("  --label <name>      label recorded with the session");
        w.WriteLine("  --group <name>      policy group (default " + SystemdRunArgs.DefaultGroup + "; see policy.json)");
        w.WriteLine("  --priority <N>      priority 1.." + SystemdRunArgs.MaxPriority + " (overrides the group priority)");
        w.WriteLine("  --memory-mb <N>     optional cgroup memory.max cap (1.." + SystemdRunArgs.MaxMemoryMb + ")");
        w.WriteLine("  --memory-high-mb <N> optional cgroup memory.high throttle threshold");
        w.WriteLine("  --swap-max-mb <N>   optional cgroup memory.swap.max (0 disables swap)");
        w.WriteLine("  --cpu-percent <N>   optional CPU quota in percent, e.g. 50 = half a core (1.." + SystemdRunArgs.MaxCpuQuotaPercent + ")");
        w.WriteLine("  --pids-max <N>      optional task limit (TasksMax / pids.max, 1.." + SystemdRunArgs.MaxPidsMax + ")");
        w.WriteLine("  --memory-min-mb <N> optional cgroup memory.min protection (1.." + SystemdRunArgs.MaxMemoryMb + ")");
        w.WriteLine("  --cpus <list>       optional CPU list like 0-3,8 (systemd AllowedCPUs / cpuset.cpus)");
        w.WriteLine("  --io-weight <N>     optional IO weight 1.." + ResourceLimits.MaxIoWeight + " (systemd IOWeight / io.weight)");
        w.WriteLine("  --gpu-devices <list> optional GPU indices like 0,1 (CUDA_VISIBLE_DEVICES; soft isolation)");
        w.WriteLine("  --gpu-memory-mb <N> optional GPU lease memory (1.." + SystemdRunArgs.MaxMemoryMb + "); node-local shared/exclusive admission");
        w.WriteLine("  --gpu-mode <mode>   GPU lease mode: shared (default) or exclusive (cross-project mutex)");
        w.WriteLine("  --gpu-index <N>     target GPU index (required on multi-GPU hosts; auto on single GPU)");
        w.WriteLine("  --sample-ms <N>     sampling interval in ms (" + SystemdRunArgs.MinSampleMs + ".." + SystemdRunArgs.MaxSampleMs + ", default " + SystemdRunArgs.DefaultSampleMs + ")");
        w.WriteLine("  --json              print the session record as JSON instead of the summary line");
        w.WriteLine("  --pretty            indent JSON (with --json)");
        w.WriteLine("  --help, -h          show this help");
        w.WriteLine();
        w.WriteLine("The command runs inside a transient cgroup v2 scope under mempilot.slice via systemd-run --user.");
        w.WriteLine("The child exit code is passed through. Linux only.");
    }
}
