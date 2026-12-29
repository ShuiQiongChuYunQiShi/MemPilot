using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Config;
using MemPilot.Node.Gpu;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Jobs;

/// <summary>
/// v0.96.0：<c>mempilot jobs exec</c> —— transient service 的主进程（worker）。
/// 它读取提交时写入的 job 记录，启动用户命令（子进程继承 service cgroup），
/// 合并 stdout/stderr 到 <c>&lt;data&gt;/logs/jobs/&lt;id&gt;.log</c>（按大小轮转），
/// 按间隔采样 cgroup 写时间线，支持 <c>--timeout-seconds</c> 与 SIGTERM 取消，最后写终态。
/// 终态写入统一走 <see cref="SessionStore.TryAppendJob"/>（终态不可覆盖）。
/// </summary>
internal static class JobWorker
{
    public const int TimeoutExitCode = 124;
    public const int CanceledExitCode = 143;
    public const int LaunchFailedExitCode = 127;

    internal sealed class ExecOptions
    {
        public string JobId = "";
        public string DataDir = "";
        public bool Help;
    }

    public static ExecOptions? Parse(string[] args, out string? error)
    {
        error = null;
        var o = new ExecOptions();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--help" or "-h" or "/?":
                    o.Help = true;
                    break;
                case "--job-id":
                    if (i + 1 >= args.Length) { error = "--job-id needs a value"; return null; }
                    o.JobId = args[++i];
                    break;
                case "--data-dir":
                    if (i + 1 >= args.Length) { error = "--data-dir needs a value"; return null; }
                    o.DataDir = args[++i];
                    break;
                default:
                    error = "unknown option: " + args[i];
                    return null;
            }
        }
        if (o.Help) return o;
        if (string.IsNullOrWhiteSpace(o.JobId)) { error = "--job-id is required"; return null; }
        if (string.IsNullOrWhiteSpace(o.DataDir)) { error = "--data-dir is required"; return null; }
        return o;
    }

    public static int Run(string[] args)
    {
        var o = Parse(args, out var err);
        if (o == null)
        {
            Console.Error.WriteLine("mempilot jobs exec: " + err);
            return Program.ExitBadArgs;
        }
        if (o.Help)
        {
            Console.WriteLine("usage: mempilot jobs exec --job-id <id> --data-dir <dir>");
            Console.WriteLine();
            Console.WriteLine("Internal job worker started by 'mempilot jobs submit' via systemd-run (transient service).");
            return Program.ExitOk;
        }
        return RunJob(o.JobId, o.DataDir);
    }

    public static int RunJob(string jobId, string dataDir)
    {
        var nodeConfig = NodeConfigFile.Load(dataDir);
        var store = new SessionStore(dataDir, NodeConfigFile.ToJsonlRotation(nodeConfig));
        var job = store.FindJob(jobId);
        if (job == null)
        {
            Console.Error.WriteLine("mempilot jobs exec: job not found: " + jobId);
            return Program.ExitFailure;
        }
        if (JobStatus.IsTerminal(job.Status)) return Program.ExitOk;
        try
        {
        if (job.Argv == null || job.Argv.Length == 0)
            return WriteTerminal(store, job, JobStatus.Failed, LaunchFailedExitCode, 0, 0, null, null, "job has no command");

        var startUtc = DateTime.UtcNow;
        job.Status = JobStatus.Running;
        job.StartedUtc = startUtc;
        job.WorkerPid = Environment.ProcessId;
        if (!store.TryAppendJob(job, DateTime.Now)) return Program.ExitOk;

        var sampleMs = Math.Clamp(job.SampleIntervalMs ?? nodeConfig.Jobs.SampleIntervalMs,
            SystemdRunArgs.MinSampleMs, SystemdRunArgs.MaxSampleMs);
        var rotation = new JsonlRotation(nodeConfig.Jobs.LogMaxBytes, nodeConfig.Jobs.LogMaxFiles);
        var logPath = SessionStore.JobLogPathFor(dataDir, job.Id);
        var sink = new JobLogSink(logPath, rotation);

        var agg = new SessionAggregator();
        CgroupV2? cgroup = null;
        string? unitDir = null;
        if (OperatingSystem.IsLinux())
        {
            try
            {
                var manager = SystemdCli.ResolveManagerCgroup();
                if (manager != null)
                {
                    cgroup = new CgroupV2(CgroupV2.DefaultRoot, manager);
                    if (cgroup.TryGetScopeDir(job.Unit, out var dir)) unitDir = dir;
                }
            }
            catch { }
        }

        var lastLeaseRenewUtc = DateTime.UtcNow;
        var leaseLostWarned = false;
        void Sample()
        {
            if (!string.IsNullOrWhiteSpace(job.GpuLeaseId))
            {
                var now = DateTime.UtcNow;
                if ((now - lastLeaseRenewUtc).TotalSeconds >= 30)
                {
                    lastLeaseRenewUtc = now;
                    if (!GpuLeaseStore.RenewIfNeeded(dataDir, job.GpuLeaseId, now) && !leaseLostWarned)
                    {
                        // v0.103.0：续期失败提示一次（不静默继续跑无保护任务）。
                        leaseLostWarned = true;
                        try
                        {
                            Console.Error.WriteLine("mempilot jobs: warning: GPU lease " + job.GpuLeaseId +
                                " is no longer active; continuing without GPU lease protection");
                        }
                        catch { }
                    }
                }
            }
            if (cgroup == null || unitDir == null) return;
            var stats = CgroupV2.ReadScopeStats(unitDir, job.Unit);
            agg.Observe(stats);
            TimelineRecorder.TryAppend(store, job.Id, "job", stats);
        }

        var psi = new ProcessStartInfo
        {
            FileName = job.Argv[0],
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = string.IsNullOrWhiteSpace(job.Cwd) ? Environment.CurrentDirectory : job.Cwd
        };
        foreach (var a in job.Argv.Skip(1)) psi.ArgumentList.Add(a);
        // v0.98.0：GPU 设备可见性（软隔离）；service 已由 systemd-run --setenv 注入，这里再设一次保证直跑也生效。
        if (job.GpuDevices is { Length: > 0 })
            psi.Environment["CUDA_VISIBLE_DEVICES"] = ResourceLimits.FormatGpuDevices(job.GpuDevices);

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Exception ex)
        {
            return WriteTerminal(store, job, JobStatus.Failed, LaunchFailedExitCode, 0, agg.SampleCount,
                agg.PeakMemoryBytes, agg.PeakPids, "cannot start command: " + ex.Message);
        }
        if (process == null)
        {
            return WriteTerminal(store, job, JobStatus.Failed, LaunchFailedExitCode, 0, agg.SampleCount,
                agg.PeakMemoryBytes, agg.PeakPids, "cannot start command");
        }

        using var cancel = new CancellationTokenSource();
        using var sigterm = OperatingSystem.IsLinux()
            ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
            {
                ctx.Cancel = true;
                try { cancel.Cancel(); } catch { }
            })
            : null;

        var sw = Stopwatch.StartNew();
        var timeoutMs = (job.TimeoutSeconds ?? 0) > 0 ? (long)job.TimeoutSeconds!.Value * 1000L : long.MaxValue;
        var timedOut = false;
        var canceled = false;
        Task outPump = Task.CompletedTask, errPump = Task.CompletedTask;
        try
        {
            outPump = PumpAsync(process.StandardOutput.BaseStream, sink);
            errPump = PumpAsync(process.StandardError.BaseStream, sink);

            Sample();
            while (!process.HasExited)
            {
                if (cancel.IsCancellationRequested)
                {
                    canceled = true;
                    KillTree(process);
                    break;
                }
                if (timeoutMs != long.MaxValue && sw.ElapsedMilliseconds >= timeoutMs)
                {
                    timedOut = true;
                    KillTree(process);
                    break;
                }
                var waitMs = sampleMs;
                if (timeoutMs != long.MaxValue)
                {
                    var remain = timeoutMs - sw.ElapsedMilliseconds;
                    if (remain <= 0) continue;
                    waitMs = (int)Math.Min(waitMs, Math.Max(1, remain));
                }
                process.WaitForExit(waitMs);
                Sample();
            }

            if (timedOut || canceled)
            {
                // 给进程树一点退出时间；仍在则再杀一次，避免 worker 卡死。
                if (!process.WaitForExit(3000)) KillTree(process);
                process.WaitForExit(1000);
            }
            else
            {
                process.WaitForExit(1000);
            }
            sw.Stop();
            Sample();

            try { Task.WaitAll(new[] { outPump, errPump }, 3000); } catch { }

            int childExit = process.HasExited ? process.ExitCode : -1;
            string status;
            int exitCode;
            if (timedOut)
            {
                status = JobStatus.TimedOut;
                exitCode = TimeoutExitCode;
            }
            else if (canceled)
            {
                status = JobStatus.Canceled;
                exitCode = CanceledExitCode;
            }
            else if (childExit == 0)
            {
                status = JobStatus.Succeeded;
                exitCode = 0;
            }
            else
            {
                status = JobStatus.Failed;
                exitCode = childExit;
            }

            job.Status = status;
            job.EndedUtc = DateTime.UtcNow;
            job.DurationMs = sw.ElapsedMilliseconds;
            job.ExitCode = exitCode;
            job.PeakMemoryBytes = agg.PeakMemoryBytes;
            job.AvgMemoryBytes = agg.AvgMemoryBytes;
            job.PeakPids = agg.PeakPids;
            job.CpuUsageUsec = agg.CpuUsageUsec;
            job.SampleCount = agg.SampleCount;
            job.CpuThrottledUsec = agg.CpuThrottledUsec;
            job.OomKills = agg.OomKills;
            job.MemoryMaxEvents = agg.MemoryMaxEvents;
            if (timedOut) job.Error = "timeout after " + job.TimeoutSeconds!.Value.ToString(CultureInfo.InvariantCulture) + "s";
            store.TryAppendJob(job, DateTime.Now);
            return Program.ExitOk;
        }
        catch (Exception ex)
        {
            try { KillTree(process); } catch { }
            return WriteTerminal(store, job, JobStatus.Failed, LaunchFailedExitCode, sw.ElapsedMilliseconds,
                agg.SampleCount, agg.PeakMemoryBytes, agg.PeakPids, "worker error: " + ex.Message);
        }
        finally
        {
            try { process.Dispose(); } catch { }
        }
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(job.GpuLeaseId))
                GpuLeaseStore.Release(dataDir, job.GpuLeaseId, DateTime.UtcNow,
                    "job-" + (JobStatus.IsTerminal(job.Status) ? job.Status : "aborted"));
        }
    }

    /// <summary>写终态（成功由 TryAppendJob 决定是否落盘；已有终态则保留原状态）。</summary>
    private static int WriteTerminal(SessionStore store, JobRecord job, string status, int exitCode,
        long durationMs, int sampleCount, long? peakMemory, long? peakPids, string? error)
    {
        job.Status = status;
        job.EndedUtc = DateTime.UtcNow;
        job.DurationMs = durationMs;
        job.ExitCode = exitCode;
        job.SampleCount = sampleCount;
        job.PeakMemoryBytes = peakMemory;
        job.PeakPids = peakPids;
        job.Error = error;
        store.TryAppendJob(job, DateTime.Now);
        return Program.ExitFailure;
    }

    private static void KillTree(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { }
    }

    private static async Task PumpAsync(Stream stream, JobLogSink sink)
    {
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                if (n <= 0) break;
                sink.Append(buffer, n);
            }
        }
        catch { }
    }
}

/// <summary>作业日志的线程安全追加器：合并 stdout/stderr，按大小轮转，写失败吞掉。</summary>
internal sealed class JobLogSink
{
    private readonly string _path;
    private readonly JsonlRotation _rotation;
    private readonly object _gate = new();

    public JobLogSink(string path, JsonlRotation rotation)
    {
        _path = path;
        _rotation = rotation;
    }

    public string Path => _path;

    public void Append(byte[] buffer, int count)
    {
        if (count <= 0) return;
        lock (_gate)
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                FileRotation.RotateIfNeeded(_path, count, _rotation);
                using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(fs.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                    catch { }
                }
                fs.Write(buffer, 0, count);
            }
            catch { }
        }
    }
}
