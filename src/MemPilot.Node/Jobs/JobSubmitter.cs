using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Cli;
using MemPilot.Node.Gpu;
using MemPilot.Node.Config;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Jobs;

/// <summary>v0.96.0：<c>jobs submit</c> 解析后的提交参数。</summary>
internal sealed class JobSubmitOptions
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
    public int? TimeoutSeconds;
    public int? SampleMs;
    public bool Json;
    public bool Pretty;
    public bool Help;
    public List<string> Command = new();
}

internal sealed class JobSubmitResult
{
    public bool Ok;
    public string? Error;
    public JobRecord? Job;
}

/// <summary>
/// v0.96.0：后台作业提交。先写 queued 记录，再用 <c>systemd-run --user --unit=... --collect</c>
/// 启动 transient service，主进程为 <c>mempilot jobs exec --job-id ... --data-dir ...</c>。
/// systemd-run 失败时写 failed 终态并返回错误。
/// </summary>
internal static class JobSubmitter
{
    public static JobRecord BuildRecord(JobSubmitOptions o, RunCommand.RunPolicy policy, NodeConfig nodeConfig,
        string id, string unit, DateTime utcNow, string? cwd = null)
    {
        return new JobRecord
        {
            SchemaVersion = 1,
            Id = id,
            Project = string.IsNullOrWhiteSpace(o.Project) ? null : o.Project.Trim(),
            Label = string.IsNullOrWhiteSpace(o.Label) ? null : o.Label.Trim(),
            Argv = o.Command.ToArray(),
            Cwd = string.IsNullOrWhiteSpace(cwd) ? Environment.CurrentDirectory : cwd,
            Unit = unit,
            PolicyGroup = policy.Group,
            Priority = policy.Priority,
            Status = JobStatus.Queued,
            CreatedUtc = utcNow,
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
            TimeoutSeconds = o.TimeoutSeconds ?? nodeConfig.Jobs.DefaultTimeoutSeconds,
            SampleIntervalMs = o.SampleMs ?? nodeConfig.Jobs.SampleIntervalMs
        };
    }

    /// <summary>构造 systemd-run 启动 worker 的参数（纯函数，便于测试）。</summary>
    public static List<string> BuildSubmitArgs(JobRecord job, string workerExe, string dataDir)
        => SystemdRunArgs.BuildServiceArgs(job.Unit, CgroupV2.DefaultSlice, workerExe,
            new[] { "jobs", "exec", "--job-id", job.Id, "--data-dir", dataDir },
            job.MemoryMaxBytes, job.MemoryHighBytes, job.SwapMaxBytes,
            SystemdRunArgs.PriorityToCpuWeight(job.Priority), job.CpuQuotaPercent, job.PidsMax,
            job.MemoryMinBytes, job.Cpus, job.IoWeight, job.GpuDevices);

    public static JobSubmitResult Submit(JobSubmitOptions o, string dataDir, NodeConfig nodeConfig,
        PolicyConfig policyConfig, string workerExe, string systemdRunPath,
        Func<string, IReadOnlyList<string>, (int ExitCode, string StdOut, string StdErr)> runner,
        Func<DateTime>? utcNow = null, Func<int>? pidProvider = null, Func<DateTime>? localNow = null,
        Func<GpuSnapshot>? gpuProbe = null)
    {
        var now = (utcNow ?? (() => DateTime.UtcNow))();
        var pid = (pidProvider ?? (() => Environment.ProcessId))();
        var policy = RunCommand.ResolvePolicy(new RunCommand.Options
        {
            Project = o.Project,
            Label = o.Label,
            Group = o.Group,
            Priority = o.Priority,
            MemoryMb = o.MemoryMb,
            MemoryHighMb = o.MemoryHighMb,
            SwapMaxMb = o.SwapMaxMb,
            CpuPercent = o.CpuPercent,
            PidsMax = o.PidsMax,
            MemoryMinMb = o.MemoryMinMb,
            Cpus = o.Cpus,
            IoWeight = o.IoWeight,
            GpuDevices = o.GpuDevices,
            GpuMemoryMb = o.GpuMemoryMb
        }, policyConfig);

        // v0.98.0：显式 GPU 请求先做提交前准入；拒绝时不写 job、不调用 systemd-run。
        if (policy.GpuDevices != null || policy.GpuMemoryMb != null)
        {
            GpuSnapshot snapshot;
            try { snapshot = (gpuProbe ?? (() => GpuProbe.Collect()))(); }
            catch (Exception ex) { return new JobSubmitResult { Ok = false, Error = "GPU admission rejected: " + ex.Message }; }
            var admission = GpuAdmission.Check(snapshot, policy.GpuDevices, policy.GpuMemoryMb);
            if (!admission.Ok) return new JobSubmitResult { Ok = false, Error = admission.Error };
        }

        var id = Guid.NewGuid().ToString("N")[..12];
        var unit = SystemdRunArgs.MakeServiceUnitName(now, pid, suffix: id[..8], group: policy.Group);
        var job = BuildRecord(o, policy, nodeConfig, id, unit, now);
        var store = new SessionStore(dataDir, NodeConfigFile.ToJsonlRotation(nodeConfig));
        try
        {
            if (!store.TryAppendJob(job, (localNow ?? (() => DateTime.Now))()))
                return new JobSubmitResult { Ok = false, Error = "failed to record job", Job = job };
        }
        catch (Exception ex)
        {
            return new JobSubmitResult { Ok = false, Error = "failed to record job: " + ex.Message, Job = job };
        }

        List<string> args;
        try
        {
            args = BuildSubmitArgs(job, workerExe, dataDir);
        }
        catch (Exception ex)
        {
            return Fail(store, job, "cannot build systemd-run args: " + ex.Message, 1, localNow);
        }

        (int ExitCode, string StdOut, string StdErr) r;
        try
        {
            r = runner(systemdRunPath, args);
        }
        catch (Exception ex)
        {
            return Fail(store, job, "cannot start systemd-run: " + ex.Message, 1, localNow);
        }
        if (r.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(r.StdErr) ? r.StdOut : r.StdErr;
            if (!string.IsNullOrWhiteSpace(detail)) detail = detail.Trim();
            else detail = "systemd-run exited with code " + r.ExitCode.ToString(CultureInfo.InvariantCulture);
            return Fail(store, job, detail, r.ExitCode, localNow);
        }
        return new JobSubmitResult { Ok = true, Job = job };
    }

    private static JobSubmitResult Fail(SessionStore store, JobRecord job, string error, int exitCode, Func<DateTime>? localNow)
    {
        job.Status = JobStatus.Failed;
        job.ExitCode = exitCode;
        job.EndedUtc = DateTime.UtcNow;
        job.DurationMs = 0;
        job.Error = error;
        try { store.TryAppendJob(job, (localNow ?? (() => DateTime.Now))()); } catch { }
        return new JobSubmitResult { Ok = false, Error = error, Job = job };
    }
}
