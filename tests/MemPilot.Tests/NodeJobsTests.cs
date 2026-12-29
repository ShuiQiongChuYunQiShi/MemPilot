using System.Globalization;
using System.Text.Json;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Cli;
using MemPilot.Node.Config;
using MemPilot.Node.Helpers;
using MemPilot.Node.Jobs;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;
using MemPilot.Node.Web;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.96.0：后台作业存储、终态不可覆盖、时间线与清理。</summary>
public class NodeJobsStorageTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-jobs-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Today = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Local);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static JobRecord JobRec(string id, string status, DateTime createdUtc, string? unit = null, long? peak = null)
        => new()
        {
            Id = id, Project = "demo", Label = "smoke", Argv = new[] { "/bin/sleep", "1" },
            Cwd = "/tmp", Unit = unit ?? "mempilot-" + id + ".service", PolicyGroup = "low", Priority = 3,
            Status = status, CreatedUtc = createdUtc, PeakMemoryBytes = peak
        };

    [Fact]
    public void JobStatus_KnowsAndClassifiesTerminalStatuses()
    {
        foreach (var s in new[] { JobStatus.Queued, JobStatus.Running })
        {
            Assert.True(JobStatus.IsKnown(s));
            Assert.False(JobStatus.IsTerminal(s));
        }
        foreach (var s in new[] { JobStatus.Succeeded, JobStatus.Failed, JobStatus.Canceled, JobStatus.TimedOut, JobStatus.Lost })
        {
            Assert.True(JobStatus.IsKnown(s));
            Assert.True(JobStatus.IsTerminal(s));
        }
        Assert.False(JobStatus.IsKnown("bogus"));
        Assert.False(JobStatus.IsKnown(null));
    }

    [Fact]
    public void TryAppendJob_AppendsStatusEvents_AndReadJobsDedupesById()
    {
        var store = new SessionStore(_dir);
        var created = Today.ToUniversalTime();
        Assert.True(store.TryAppendJob(JobRec("job1", JobStatus.Queued, created), Today));
        Assert.True(store.TryAppendJob(JobRec("job1", JobStatus.Running, created), Today));
        Assert.True(store.TryAppendJob(JobRec("job1", JobStatus.Succeeded, created, peak: 4096), Today));
        Assert.True(store.TryAppendJob(JobRec("job2", JobStatus.Queued, created.AddMinutes(1)), Today));

        var jobs = store.ReadJobs(days: 1, limit: 10, localToday: Today);
        Assert.Equal(2, jobs.Count);
        Assert.Equal("job2", jobs[0].Id);   // 新创建的在前
        Assert.Equal(JobStatus.Succeeded, jobs[1].Status);
        Assert.Equal(4096, jobs[1].PeakMemoryBytes);

        // 3 条状态都在文件里（追加账本，不是覆盖改写）
        var lines = File.ReadAllLines(SessionStore.JobPathFor(_dir, Today));
        Assert.Equal(4, lines.Length);
    }

    [Fact]
    public void TryAppendJob_TerminalRecord_CannotBeOverwritten()
    {
        var store = new SessionStore(_dir);
        var created = Today.ToUniversalTime();
        var job = JobRec("term1", JobStatus.Queued, created);
        Assert.True(store.TryAppendJob(job, Today));
        job.Status = JobStatus.Succeeded;
        job.ExitCode = 0;
        Assert.True(store.TryAppendJob(job, Today));

        // 终态后任何新状态（failed/canceled/running/queued）都不得覆盖已落盘的终态。
        foreach (var status in new[] { JobStatus.Failed, JobStatus.Canceled, JobStatus.Running, JobStatus.Queued, JobStatus.TimedOut, JobStatus.Lost })
        {
            job.Status = status;
            job.ExitCode = 9;
            Assert.False(store.TryAppendJob(job, Today), "terminal record must not be overwritten by " + status);
        }
        var loaded = store.FindJob("term1");
        Assert.NotNull(loaded);
        Assert.Equal(JobStatus.Succeeded, loaded!.Status);
        Assert.Equal(0, loaded.ExitCode);
    }

    [Fact]
    public void ReadJobs_FiltersByStatus_Days_AndLimit()
    {
        var store = new SessionStore(_dir);
        var nowUtc = Today.ToUniversalTime();
        store.AppendJob(JobRec("old", JobStatus.Succeeded, nowUtc.AddDays(-5)), Today.AddDays(-5));
        store.AppendJob(JobRec("a", JobStatus.Running, nowUtc.AddMinutes(-2)), Today);
        store.AppendJob(JobRec("b", JobStatus.Succeeded, nowUtc.AddMinutes(-1)), Today);
        store.AppendJob(JobRec("c", JobStatus.Failed, nowUtc), Today);

        var recent = store.ReadJobs(days: 1, limit: 10, localToday: Today);
        Assert.Equal(new[] { "c", "b", "a" }, recent.Select(j => j.Id).ToArray());

        var succeeded = store.ReadJobs(days: 2, limit: 10, localToday: Today, status: JobStatus.Succeeded);
        Assert.Equal(new[] { "b" }, succeeded.Select(j => j.Id).ToArray());

        var limited = store.ReadJobs(days: 1, limit: 1, localToday: Today);
        Assert.Single(limited);
        Assert.Equal("c", limited[0].Id);

        var sixDays = store.ReadJobs(days: 6, limit: 10, localToday: Today);
        Assert.Contains(sixDays, j => j.Id == "old");
        Assert.DoesNotContain(store.ReadJobs(days: 5, limit: 10, localToday: Today), j => j.Id == "old");
    }

    [Fact]
    public void FindJob_ScansRotatedAndCrossDayFiles()
    {
        var store = new SessionStore(_dir, new JsonlRotation(16 * 1024, 3));
        var created = Today.ToUniversalTime();
        var job = JobRec("cross", JobStatus.Queued, created);
        store.AppendJob(job, Today.AddDays(-1));
        job.Status = JobStatus.Running;
        store.AppendJob(job, Today);
        job.Status = JobStatus.Succeeded;
        store.AppendJob(job, Today);

        var found = store.FindJob("cross");
        Assert.NotNull(found);
        Assert.Equal(JobStatus.Succeeded, found!.Status);
        Assert.Null(store.FindJob("missing"));
        Assert.Null(store.FindJob("../evil"));
        Assert.Null(store.FindJob("bad/id"));

        // 旧一天的轮转文件仍能读到
        var path = SessionStore.JobPathFor(_dir, Today.AddDays(-1));
        FileRotation.RotateNow(path, 3);
        File.WriteAllText(path, NodeJson.Serialize(JobRec("rot", JobStatus.Queued, created)) + "\n");
        Assert.NotNull(store.FindJob("rot"));
    }

    [Fact]
    public void IsValidJobId_RejectsPathTraversalAndBadChars()
    {
        Assert.True(SessionStore.IsValidJobId("abc123"));
        Assert.True(SessionStore.IsValidJobId("Job_1-a"));
        Assert.False(SessionStore.IsValidJobId(""));
        Assert.False(SessionStore.IsValidJobId("../x"));
        Assert.False(SessionStore.IsValidJobId("a/b"));
        Assert.False(SessionStore.IsValidJobId("a.b"));
        Assert.False(SessionStore.IsValidJobId("-abc"));
        Assert.False(SessionStore.IsValidJobId(new string('a', 65)));
    }

    [Fact]
    public void Timeline_AppendAndRead_FiltersByIdOrdersByTimeAndRespectsLimit()
    {
        var store = new SessionStore(_dir);
        var baseT = Today.ToUniversalTime();
        store.AppendTimeline(new TimelineSample { Id = "j1", Kind = "job", T = baseT.AddSeconds(2), MemoryBytes = 300, Pids = 3, CpuUsageUsec = 2000 }, Today);
        store.AppendTimeline(new TimelineSample { Id = "j1", Kind = "job", T = baseT, MemoryBytes = 100, Pids = 1, CpuUsageUsec = 1000 }, Today);
        store.AppendTimeline(new TimelineSample { Id = "j2", Kind = "job", T = baseT.AddSeconds(1), MemoryBytes = 999 }, Today);
        store.AppendTimeline(new TimelineSample { Id = "j1", Kind = "job", T = baseT.AddSeconds(3), MemoryBytes = 400 }, Today.AddDays(1));

        var all = store.ReadTimeline("j1", Today.AddDays(-1), Today.AddDays(2), limit: 0);
        Assert.Equal(3, all.Count);
        Assert.Equal(new[] { 100L, 300L, 400L }, all.Select(s => s.MemoryBytes!.Value).ToArray());
        Assert.Equal(1, all[0].Pids);
        Assert.Equal(3, all[1].Pids);

        var lastTwo = store.ReadTimeline("j1", Today.AddDays(-1), Today.AddDays(2), limit: 2);
        Assert.Equal(new[] { 300L, 400L }, lastTwo.Select(s => s.MemoryBytes!.Value).ToArray());

        Assert.Empty(store.ReadTimeline("j1", Today.AddDays(10), Today.AddDays(11), limit: 0));
    }

    [Fact]
    public void FindSessionById_FindsRecord_AndReturnsNullWhenMissing()
    {
        var store = new SessionStore(_dir);
        store.AppendSession(new SessionRecord { Id = "sess1", Unit = "u.scope", StartUtc = Today.ToUniversalTime() }, Today);
        Assert.Equal("u.scope", store.FindSessionById("sess1")!.Unit);
        Assert.Null(store.FindSessionById("missing"));
    }

    [Fact]
    public void PruneJobsTimelinesAndLogs_DeleteOnlyOlderThanRetention()
    {
        Directory.CreateDirectory(_dir);
        var store = new SessionStore(_dir);
        File.WriteAllText(SessionStore.JobPathFor(_dir, Today.AddDays(-15)), "{}\n");
        File.WriteAllText(SessionStore.JobPathFor(_dir, Today.AddDays(-14)), "{}\n");
        File.WriteAllText(SessionStore.TimelinePathFor(_dir, Today.AddDays(-15)), "{}\n");
        File.WriteAllText(SessionStore.TimelinePathFor(_dir, Today.AddDays(-14)), "{}\n");

        Assert.Equal(1, store.PruneJobs(14, Today));
        Assert.False(File.Exists(SessionStore.JobPathFor(_dir, Today.AddDays(-15))));
        Assert.True(File.Exists(SessionStore.JobPathFor(_dir, Today.AddDays(-14))));
        Assert.Equal(1, store.PruneTimelines(14, Today));
        Assert.False(File.Exists(SessionStore.TimelinePathFor(_dir, Today.AddDays(-15))));
        Assert.True(File.Exists(SessionStore.TimelinePathFor(_dir, Today.AddDays(-14))));

        var logPath = SessionStore.JobLogPathFor(_dir, "job1");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        File.WriteAllText(logPath, "old\n");
        File.SetLastWriteTimeUtc(logPath, Today.AddDays(-15).ToUniversalTime());
        var fresh = SessionStore.JobLogPathFor(_dir, "job2");
        File.WriteAllText(fresh, "new\n");
        File.SetLastWriteTimeUtc(fresh, Today.ToUniversalTime());
        Assert.Equal(1, store.PruneJobLogs(14, Today));
        Assert.False(File.Exists(logPath));
        Assert.True(File.Exists(fresh));
    }
}

/// <summary>v0.96.0：单元泛化、CPU/pids 限额、policy 组默认与 node.json jobs 配置。</summary>
public class NodeJobsLimitTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-jobs-limit-" + Guid.NewGuid().ToString("N"));
    private const string Manager = "/user.slice/user-1000.slice/user@1000.service";

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string SliceDir => Path.Combine(_dir, "user.slice", "user-1000.slice", "user@1000.service", "mempilot.slice");

    [Fact]
    public void ServiceUnits_AreValidAndParseGroup()
    {
        var t = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        var unit = SystemdRunArgs.MakeServiceUnitName(t, 1234, "abcd1234", "low");
        Assert.Equal("mempilot-low-20261226120000-1234-abcd1234.service", unit);
        Assert.True(SystemdRunArgs.IsValidUnitName(unit));
        Assert.True(SystemdRunArgs.IsValidUnitName("mempilot-a.scope"));
        Assert.False(SystemdRunArgs.IsValidUnitName("mempilot-a.timer"));
        Assert.Equal("low", SystemdRunArgs.ParseGroupFromUnit(unit));
        Assert.Equal("low", SystemdRunArgs.ParseGroupFromUnit("mempilot-low-20261226120000-1234-abcd1234.scope"));
        Assert.Equal("default", SystemdRunArgs.ParseGroupFromUnit("mempilotd.service"));
    }

    [Fact]
    public void CgroupV2_ListUnits_IncludesScopesAndServices()
    {
        Directory.CreateDirectory(Path.Combine(SliceDir, "mempilot-a.scope"));
        Directory.CreateDirectory(Path.Combine(SliceDir, "mempilot-b.service"));
        Directory.CreateDirectory(Path.Combine(SliceDir, "not-a-unit"));
        File.WriteAllText(Path.Combine(SliceDir, "mempilot-a.scope", "memory.current"), "100");
        File.WriteAllText(Path.Combine(SliceDir, "mempilot-b.service", "memory.current"), "200");

        var cg = new CgroupV2(_dir, Manager);
        Assert.Equal(new[] { "mempilot-a.scope", "mempilot-b.service" }, cg.ListUnits());
        Assert.Equal(new[] { "mempilot-a.scope", "mempilot-b.service" }, cg.ListScopeUnits());
        var scopes = cg.ReadScopes();
        Assert.Equal(2, scopes.Length);
        Assert.Contains(scopes, s => s.Unit == "mempilot-b.service" && s.MemoryCurrentBytes == 200);
    }

    [Fact]
    public void BuildArgs_AddsCpuQuotaAndTasksMax_OnScopeAndService()
    {
        var scopeArgs = SystemdRunArgs.BuildArgs("mempilot-a.scope", "mempilot.slice", "/bin/true",
            Array.Empty<string>(), 128L * 1024 * 1024, 64L * 1024 * 1024, 0L, 500L, 25, 64);
        Assert.Contains("--scope", scopeArgs);
        Assert.Contains("--property=MemoryMax=134217728", scopeArgs);
        Assert.Contains("--property=MemoryHigh=67108864", scopeArgs);
        Assert.Contains("--property=MemorySwapMax=0", scopeArgs);
        Assert.Contains("--property=CPUWeight=500", scopeArgs);
        Assert.Contains("--property=CPUQuota=25%", scopeArgs);
        Assert.Contains("--property=TasksMax=64", scopeArgs);

        // 不传 cpu/pids 时不产生对应属性（向后兼容）
        var plain = SystemdRunArgs.BuildArgs("mempilot-a.scope", "mempilot.slice", "/bin/true",
            Array.Empty<string>(), null);
        Assert.DoesNotContain(plain, a => a.StartsWith("--property=CPUQuota=", StringComparison.Ordinal));
        Assert.DoesNotContain(plain, a => a.StartsWith("--property=TasksMax=", StringComparison.Ordinal));

        var serviceArgs = SystemdRunArgs.BuildServiceArgs("mempilot-job-a.service", "mempilot.slice",
            "/usr/bin/mempilot", new[] { "jobs", "exec", "--job-id", "abc", "--data-dir", "/data" },
            536870912L, null, null, 300L, 50, 16);
        Assert.Contains("--collect", serviceArgs);
        Assert.DoesNotContain("--scope", serviceArgs);
        Assert.DoesNotContain("--same-dir", serviceArgs);
        Assert.Contains("--unit=mempilot-job-a.service", serviceArgs);
        Assert.Contains("--slice=mempilot.slice", serviceArgs);
        Assert.Contains("--property=CPUQuota=50%", serviceArgs);
        Assert.Contains("--property=TasksMax=16", serviceArgs);
        Assert.Contains("--property=CPUWeight=300", serviceArgs);
        var sep = serviceArgs.IndexOf("--");
        Assert.True(sep > 0);
        Assert.Equal(new[] { "/usr/bin/mempilot", "jobs", "exec", "--job-id", "abc", "--data-dir", "/data" },
            serviceArgs.Skip(sep + 1).ToArray());

        // scope 单元名不能用于 service 启动；service 单元名不能用于 scope 启动。
        Assert.Throws<ArgumentException>(() => SystemdRunArgs.BuildServiceArgs("mempilot-a.scope", "s.slice", "/bin/true", Array.Empty<string>(), null));
    }

    [Fact]
    public void PolicyGroup_CpuQuotaAndPids_DefaultAndClamp_AndResolvePrecedence()
    {
        var config = PolicyConfigFile.Parse(
            """{"groups":{"low":{"priority":2,"freezable":true,"cpuQuotaPercent":25,"pidsMax":64},"big":{"cpuQuotaPercent":0,"pidsMax":999999999}}}""");
        var low = config.FindGroup("low")!;
        Assert.Equal(25, low.CpuQuotaPercent);
        Assert.Equal(64, low.PidsMax);
        var big = config.FindGroup("big")!;
        Assert.Equal(SystemdRunArgs.MinCpuQuotaPercent, big.CpuQuotaPercent);
        Assert.Equal(SystemdRunArgs.MaxPidsMax, big.PidsMax);

        var fromGroup = RunCommand.ResolvePolicy(RunCommand.Parse(new[] { "--group", "low", "--", "true" }, out _)!, config);
        Assert.Equal(25, fromGroup.CpuQuotaPercent);
        Assert.Equal(64, fromGroup.PidsMax);

        var cliWins = RunCommand.ResolvePolicy(
            RunCommand.Parse(new[] { "--group", "low", "--cpu-percent", "75", "--pids-max", "128", "--", "true" }, out _)!, config);
        Assert.Equal(75, cliWins.CpuQuotaPercent);
        Assert.Equal(128, cliWins.PidsMax);

        var defaults = RunCommand.ResolvePolicy(RunCommand.Parse(new[] { "true" }, out _)!, null);
        Assert.Null(defaults.CpuQuotaPercent);
        Assert.Null(defaults.PidsMax);
    }

    [Fact]
    public void RunCommand_Parse_CpuPercentAndPidsMax_RejectsOutOfRange()
    {
        var ok = RunCommand.Parse(new[] { "--cpu-percent", "50", "--pids-max", "100", "--", "true" }, out var err);
        Assert.Null(err);
        Assert.Equal(50, ok!.CpuPercent);
        Assert.Equal(100, ok.PidsMax);

        Assert.Null(RunCommand.Parse(new[] { "--cpu-percent", "0", "--", "true" }, out var e1));
        Assert.Contains("--cpu-percent", e1);
        Assert.Null(RunCommand.Parse(new[] { "--cpu-percent", "100001", "--", "true" }, out var e2));
        Assert.Contains("--cpu-percent", e2);
        Assert.Null(RunCommand.Parse(new[] { "--pids-max", "0", "--", "true" }, out var e3));
        Assert.Contains("--pids-max", e3);
        Assert.Null(RunCommand.Parse(new[] { "--pids-max", "5000000", "--", "true" }, out var e4));
        Assert.Contains("--pids-max", e4);
    }

    [Fact]
    public void NodeConfig_JobsDefaults_AndNormalizeClamps()
    {
        var defaults = NodeConfigFile.Defaults();
        Assert.Equal(NodeConfigFile.DefaultJobsRetentionDays, defaults.Jobs.RetentionDays);
        Assert.Equal(0, defaults.Jobs.DefaultTimeoutSeconds);
        Assert.Equal(NodeConfigFile.DefaultMaxTimeoutSeconds, defaults.Jobs.MaxTimeoutSeconds);
        Assert.Equal(NodeConfigFile.DefaultJobSampleIntervalMs, defaults.Jobs.SampleIntervalMs);
        Assert.Equal(NodeConfigFile.DefaultJobLogMaxBytes, defaults.Jobs.LogMaxBytes);
        Assert.Equal(FileRotation.DefaultLogMaxFiles, defaults.Jobs.LogMaxFiles);
        Assert.Equal(NodeConfigFile.DefaultJobReconcileGraceSeconds, defaults.Jobs.ReconcileGraceSeconds);

        Directory.CreateDirectory(_dir);
        File.WriteAllText(NodeConfigFile.PathFor(_dir),
            """{"jobs":{"retentionDays":0,"defaultTimeoutSeconds":999999,"maxTimeoutSeconds":-5,"sampleIntervalMs":1,"logMaxBytes":1,"logMaxFiles":99,"reconcileGraceSeconds":-1}}""");
        var (cfg, source) = NodeConfigFile.LoadWithStatus(_dir);
        Assert.Equal("file", source);
        Assert.Equal(1, cfg.Jobs.RetentionDays);
        Assert.Equal(1, cfg.Jobs.MaxTimeoutSeconds);
        Assert.Equal(1, cfg.Jobs.DefaultTimeoutSeconds);   // clamp 到 maxTimeoutSeconds 之后
        Assert.Equal(SystemdRunArgs.MinSampleMs, cfg.Jobs.SampleIntervalMs);
        Assert.Equal(FileRotation.MinBytes, cfg.Jobs.LogMaxBytes);
        Assert.Equal(FileRotation.MaxFiles, cfg.Jobs.LogMaxFiles);
        Assert.Equal(0, cfg.Jobs.ReconcileGraceSeconds);

        File.WriteAllText(NodeConfigFile.PathFor(_dir), "{bad json");
        var (fallback, badSource) = NodeConfigFile.LoadWithStatus(_dir);
        Assert.Equal("invalid", badSource);
        Assert.Equal(NodeConfigFile.DefaultJobsRetentionDays, fallback.Jobs.RetentionDays);
    }
}

/// <summary>v0.96.0：jobs submit 记录与参数、cancel 核心、reconcile lost。</summary>
public class NodeJobsSubmitCancelTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-jobs-submit-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime NowUtc = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static JobSubmitOptions SubmitOpts(params string[] command) => new()
    {
        Project = "demo", Label = "smoke", Group = "low", Priority = 7,
        MemoryMb = 256, MemoryHighMb = 128, SwapMaxMb = 0, CpuPercent = 25, PidsMax = 64,
        TimeoutSeconds = 120, SampleMs = 500, Command = command.ToList()
    };

    [Fact]
    public void Submit_RecordsQueuedJob_AndPassesLimitsAndWorkerArgsToSystemdRun()
    {
        var nodeConfig = NodeConfigFile.Defaults();
        var policyConfig = PolicyConfigFile.Parse("""{"groups":{"low":{"priority":2,"cpuQuotaPercent":10}}}""");
        string? capturedExe = null;
        var capturedArgs = new List<string>();
        var result = JobSubmitter.Submit(SubmitOpts("sleep", "5"), _dir, nodeConfig, policyConfig,
            "/opt/mempilot", "/usr/bin/systemd-run",
            (exe, args) => { capturedExe = exe; capturedArgs.AddRange(args); return (0, "", ""); },
            () => NowUtc, () => 4242, () => NowUtc);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        var job = result.Job!;
        Assert.Equal("/usr/bin/systemd-run", capturedExe);
        Assert.StartsWith("mempilot-low-20261226100000-4242-", job.Unit);
        Assert.EndsWith(".service", job.Unit);
        Assert.Equal(job.Unit, $"mempilot-low-20261226100000-4242-{job.Id[..8]}.service");
        Assert.Contains("--collect", capturedArgs);
        Assert.Contains("--unit=" + job.Unit, capturedArgs);
        Assert.Contains("--slice=mempilot.slice", capturedArgs);
        Assert.Contains("--property=MemoryMax=268435456", capturedArgs);
        Assert.Contains("--property=MemoryHigh=134217728", capturedArgs);
        Assert.Contains("--property=MemorySwapMax=0", capturedArgs);
        Assert.Contains("--property=CPUWeight=700", capturedArgs);
        Assert.Contains("--property=CPUQuota=25%", capturedArgs);   // CLI 覆盖组默认 10
        Assert.Contains("--property=TasksMax=64", capturedArgs);
        var sep = capturedArgs.IndexOf("--");
        Assert.True(sep > 0);
        Assert.Equal(new[] { "/opt/mempilot", "jobs", "exec", "--job-id", job.Id, "--data-dir", _dir },
            capturedArgs.Skip(sep + 1).ToArray());

        var stored = new SessionStore(_dir).FindJob(job.Id);
        Assert.NotNull(stored);
        Assert.Equal(JobStatus.Queued, stored!.Status);
        Assert.Equal("demo", stored.Project);
        Assert.Equal("smoke", stored.Label);
        Assert.Equal(25, stored.CpuQuotaPercent);
        Assert.Equal(64, stored.PidsMax);
        Assert.Equal(120, stored.TimeoutSeconds);
        Assert.Equal(500, stored.SampleIntervalMs);
        Assert.Equal(268435456, stored.MemoryMaxBytes);
        Assert.Equal(JobStatus.Queued, stored.Status);
    }

    [Fact]
    public void Submit_GroupDefaultsApply_WhenCliOmitsLimits()
    {
        var policyConfig = PolicyConfigFile.Parse("""{"groups":{"low":{"priority":2,"cpuQuotaPercent":10,"pidsMax":32}}}""");
        var opts = new JobSubmitOptions { Group = "low", Command = new List<string> { "true" } };
        var result = JobSubmitter.Submit(opts, _dir, NodeConfigFile.Defaults(), policyConfig,
            "/bin/mempilot", "systemd-run", (_, _) => (0, "", ""), () => NowUtc, () => 1, () => NowUtc);
        Assert.True(result.Ok);
        Assert.Equal(10, result.Job!.CpuQuotaPercent);
        Assert.Equal(32, result.Job.PidsMax);
        Assert.Equal(2, result.Job.Priority);
    }

    [Fact]
    public void Submit_SystemdRunFailure_MarksFailedTerminal_AndReportsError()
    {
        var opts = new JobSubmitOptions { Command = new List<string> { "false" } };
        var result = JobSubmitter.Submit(opts, _dir, NodeConfigFile.Defaults(), PolicyConfigFile.Defaults(),
            "/bin/mempilot", "systemd-run", (_, _) => (1, "", "Failed to connect to bus"));
        Assert.False(result.Ok);
        Assert.Contains("Failed to connect to bus", result.Error ?? "");
        var stored = new SessionStore(_dir).FindJob(result.Job!.Id)!;
        Assert.Equal(JobStatus.Failed, stored.Status);
        Assert.Equal(1, stored.ExitCode);
        Assert.Equal("Failed to connect to bus", stored.Error);

        // 失败已是终态：worker/其它写入不能覆盖
        stored.Status = JobStatus.Running;
        Assert.False(new SessionStore(_dir).TryAppendJob(stored, NowUtc));
    }

    [Fact]
    public void CancelCore_StopsUnitAndMarksCanceled()
    {
        var store = new SessionStore(_dir);
        var job = new JobRecord
        {
            Id = "cancel1", Unit = "mempilot-low-20261226100000-1-abcdef12.service",
            Status = JobStatus.Running, CreatedUtc = NowUtc.AddSeconds(-10), StartedUtc = NowUtc.AddSeconds(-9)
        };
        Assert.True(store.TryAppendJob(job, NowUtc));

        string? exe = null;
        var args = new List<string>();
        var r = JobCommands.CancelCore(store, "cancel1",
            (e, a) => { exe = e; args.AddRange(a); return (0, "", ""); }, NowUtc);

        Assert.True(r.Ok);
        Assert.Null(r.Error);
        Assert.Equal("systemctl", exe);
        Assert.Equal(new[] { "--user", "stop", job.Unit }, args);
        var loaded = store.FindJob("cancel1")!;
        Assert.Equal(JobStatus.Canceled, loaded.Status);
        Assert.Equal(JobWorker.CanceledExitCode, loaded.ExitCode);
        Assert.Equal(9000, loaded.DurationMs);
        Assert.Equal(NowUtc, loaded.EndedUtc);

        // 取消后终态不可覆盖：worker 再写 failed 被拒。
        loaded.Status = JobStatus.Failed;
        Assert.False(store.TryAppendJob(loaded, NowUtc));
        Assert.Equal(JobStatus.Canceled, store.FindJob("cancel1")!.Status);
    }

    [Fact]
    public void CancelCore_AlreadyTerminal_OrMissing_DoesNotCallRunner()
    {
        var store = new SessionStore(_dir);
        var job = new JobRecord { Id = "done1", Unit = "u.service", Status = JobStatus.Succeeded, CreatedUtc = NowUtc };
        store.TryAppendJob(job, NowUtc);
        var called = false;
        var r1 = JobCommands.CancelCore(store, "done1", (_, _) => { called = true; return (0, "", ""); }, NowUtc);
        Assert.False(r1.Ok);
        Assert.Contains("already succeeded", r1.Error);
        Assert.False(called);

        var r2 = JobCommands.CancelCore(store, "missing", (_, _) => { called = true; return (0, "", ""); }, NowUtc);
        Assert.False(r2.Ok);
        Assert.Contains("not found", r2.Error);
        Assert.False(called);
    }

    [Fact]
    public void CancelCore_StopFailure_KeepsStatus_UnlessWorkerAlreadyTerminal()
    {
        var store = new SessionStore(_dir);
        var job = new JobRecord
        {
            Id = "fail1", Unit = "mempilot-x.service", Status = JobStatus.Running,
            CreatedUtc = NowUtc, StartedUtc = NowUtc
        };
        store.TryAppendJob(job, NowUtc);
        var r = JobCommands.CancelCore(store, "fail1", (_, _) => (1, "", "Failed to connect to bus"), NowUtc);
        Assert.False(r.Ok);
        Assert.Contains("Failed to connect to bus", r.Error);
        Assert.Equal(JobStatus.Running, store.FindJob("fail1")!.Status);

        // stop 失败但 worker 刚好写完终态 → 报 already <status>，不覆写。
        var store2 = new SessionStore(Path.Combine(_dir, "second"));
        var raceJob = new JobRecord
        {
            Id = "race1", Unit = "mempilot-y.service", Status = JobStatus.Running,
            CreatedUtc = NowUtc, StartedUtc = NowUtc
        };
        store2.TryAppendJob(raceJob, NowUtc);
        var r2 = JobCommands.CancelCore(store2, "race1", (_, _) =>
        {
            raceJob.Status = JobStatus.Succeeded;
            raceJob.ExitCode = 0;
            store2.TryAppendJob(raceJob, NowUtc);
            return (1, "", "Unit mempilot-y.service not loaded.");
        }, NowUtc);
        Assert.False(r2.Ok);
        Assert.Contains("already succeeded", r2.Error);
        Assert.Equal(JobStatus.Succeeded, store2.FindJob("race1")!.Status);
    }

    [Fact]
    public void ReconcileLost_MarksMissingUnitsAfterGrace_AndKeepsTerminalPresentRecent()
    {
        var store = new SessionStore(_dir);
        var now = DateTime.UtcNow;
        var old = now.AddSeconds(-60);
        JobRecord J(string id, string status, DateTime created, string unit) => new()
        {
            Id = id, Unit = unit, Status = status, CreatedUtc = created, StartedUtc = created.AddSeconds(1)
        };
        store.TryAppendJob(J("present", JobStatus.Running, old, "mempilot-present.scope"), now);
        store.TryAppendJob(J("missing", JobStatus.Running, old, "mempilot-missing.service"), now);
        store.TryAppendJob(J("queuedgone", JobStatus.Queued, old, "mempilot-gone.service"), now);
        store.TryAppendJob(J("recent", JobStatus.Queued, now.AddSeconds(-2), "mempilot-recent.service"), now);
        var done = J("done", JobStatus.Running, old, "mempilot-done.service");
        store.TryAppendJob(done, now);
        done.Status = JobStatus.Succeeded;
        done.ExitCode = 0;
        store.TryAppendJob(done, now);

        var lost = JobReconciler.ReconcileLost(store, new[] { "mempilot-present.scope" }, now, 15);
        Assert.Equal(new[] { "missing", "queuedgone" }, lost.Select(j => j.Id).OrderBy(x => x).ToArray());
        Assert.Equal(JobStatus.Lost, store.FindJob("missing")!.Status);
        Assert.NotNull(store.FindJob("missing")!.EndedUtc);
        Assert.Equal(59000, store.FindJob("missing")!.DurationMs);
        Assert.Contains("disappeared", store.FindJob("missing")!.Error);
        Assert.Equal(JobStatus.Running, store.FindJob("present")!.Status);
        Assert.Equal(JobStatus.Queued, store.FindJob("recent")!.Status);
        Assert.Equal(JobStatus.Succeeded, store.FindJob("done")!.Status);

        // 标 lost 后是终态：不会重复上报，也不会被覆盖（present 仍在场，保持 running）
        Assert.Empty(JobReconciler.ReconcileLost(store, new[] { "mempilot-present.scope" }, now, 15));
        Assert.False(store.TryAppendJob(store.FindJob("missing")!, now));
    }
}

/// <summary>v0.96.0：jobs exec worker（真实子进程，跨平台命令；不依赖 cgroup）。</summary>
public class NodeJobsWorkerTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-jobs-worker-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private JobRecord Seed(string id, string[] argv, int? timeoutSeconds = null, int? sampleMs = 100)
    {
        var job = new JobRecord
        {
            Id = id, Argv = argv, Cwd = _dir,
            Unit = "mempilot-" + id + ".service", PolicyGroup = "default", Priority = 5,
            Status = JobStatus.Queued, CreatedUtc = DateTime.UtcNow,
            TimeoutSeconds = timeoutSeconds ?? 0, SampleIntervalMs = sampleMs
        };
        Assert.True(new SessionStore(_dir).TryAppendJob(job));
        return job;
    }

    private static string[] EchoCommand(string text) => OperatingSystem.IsWindows()
        ? new[] { "cmd.exe", "/c", "echo " + text }
        : new[] { "/bin/sh", "-c", "echo " + text };

    private static string[] ExitCommand(int code) => OperatingSystem.IsWindows()
        ? new[] { "cmd.exe", "/c", "exit " + code.ToString(CultureInfo.InvariantCulture) }
        : new[] { "/bin/sh", "-c", "exit " + code.ToString(CultureInfo.InvariantCulture) };

    private static string[] SlowCommand() => OperatingSystem.IsWindows()
        ? new[] { "cmd.exe", "/c", "ping -n 8 127.0.0.1" }
        : new[] { "/bin/sh", "-c", "sleep 8" };

    [Fact]
    public void Worker_RunsCommand_RecordsSucceeded_AndCapturesLogOutput()
    {
        var job = Seed("ok1", EchoCommand("hello-job-log"));
        var code = JobWorker.RunJob("ok1", _dir);
        Assert.Equal(0, code);

        var store = new SessionStore(_dir);
        var loaded = store.FindJob("ok1")!;
        Assert.Equal(JobStatus.Succeeded, loaded.Status);
        Assert.Equal(0, loaded.ExitCode);
        Assert.NotNull(loaded.StartedUtc);
        Assert.NotNull(loaded.EndedUtc);
        Assert.NotNull(loaded.WorkerPid);
        Assert.True(loaded.DurationMs >= 0);
        Assert.NotNull(loaded.SampleCount);

        var log = File.ReadAllText(SessionStore.JobLogPathFor(_dir, "ok1"));
        Assert.Contains("hello-job-log", log);
    }

    [Fact]
    public void Worker_NonZeroExit_RecordsFailed()
    {
        Seed("bad1", ExitCommand(3));
        var code = JobWorker.RunJob("bad1", _dir);
        Assert.Equal(0, code);   // worker 自身完成记账，退出码看 job 记录

        var loaded = new SessionStore(_dir).FindJob("bad1")!;
        Assert.Equal(JobStatus.Failed, loaded.Status);
        Assert.Equal(3, loaded.ExitCode);
    }

    [Fact]
    public void Worker_LaunchFailure_RecordsFailedWithError()
    {
        Seed("nocmd", new[] { "definitely-not-a-real-executable-96-" + Guid.NewGuid().ToString("N") });
        JobWorker.RunJob("nocmd", _dir);
        var loaded = new SessionStore(_dir).FindJob("nocmd")!;
        Assert.Equal(JobStatus.Failed, loaded.Status);
        Assert.Equal(JobWorker.LaunchFailedExitCode, loaded.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(loaded.Error));
    }

    [Fact]
    public void Worker_TerminalJob_IsNotRerunOrOverwritten()
    {
        var job = Seed("done1", EchoCommand("never"));
        job.Status = JobStatus.Succeeded;
        job.ExitCode = 0;
        Assert.True(new SessionStore(_dir).TryAppendJob(job));
        JobWorker.RunJob("done1", _dir);
        Assert.Equal(JobStatus.Succeeded, new SessionStore(_dir).FindJob("done1")!.Status);
    }

    [Fact]
    public void Worker_Timeout_KillsProcessTree_AndMarksTimedOut()
    {
        Seed("slow1", SlowCommand(), timeoutSeconds: 1);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        JobWorker.RunJob("slow1", _dir);
        sw.Stop();
        var loaded = new SessionStore(_dir).FindJob("slow1")!;
        Assert.Equal(JobStatus.TimedOut, loaded.Status);
        Assert.Equal(JobWorker.TimeoutExitCode, loaded.ExitCode);
        Assert.Contains("timeout", loaded.Error ?? "");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "timeout kill took too long: " + sw.Elapsed);
    }
}

/// <summary>v0.96.0：只读 /api/node/jobs。</summary>
public class NodeJobsWebTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-jobs-web-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Local);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private NodeWebContext Ctx(string? token = null)
    {
        Directory.CreateDirectory(_dir);
        return new NodeWebContext
        {
            Store = new SessionStore(_dir),
            DataDir = _dir,
            Token = token,
            UtcNow = () => Now.ToUniversalTime(),
            LocalNow = () => Now,
            DashboardHtml = "<html></html>"
        };
    }

    private static (int Status, string Body) Call(NodeWebContext ctx, string method, string query, string? auth = null)
    {
        var r = NodeWebRoutes.Handle(ctx, method, "/api/node/jobs", query, null, auth);
        return (r.Status, r.Body);
    }

    [Fact]
    public void Jobs_Endpoint_ReturnsDedupedJobsNewestFirst_AndSupportsStatusFilter()
    {
        var ctx = Ctx();
        var created = Now.ToUniversalTime();
        ctx.Store.AppendJob(new JobRecord { Id = "j1", Status = JobStatus.Queued, CreatedUtc = created.AddMinutes(-2), Unit = "u1.service", PolicyGroup = "low" }, Now);
        ctx.Store.AppendJob(new JobRecord { Id = "j1", Status = JobStatus.Running, CreatedUtc = created.AddMinutes(-2), Unit = "u1.service", PolicyGroup = "low", PeakMemoryBytes = 5000 }, Now);
        ctx.Store.AppendJob(new JobRecord { Id = "j2", Status = JobStatus.Succeeded, CreatedUtc = created.AddMinutes(-1), Unit = "u2.service" }, Now);
        ctx.Store.AppendJob(new JobRecord { Id = "j3", Status = JobStatus.Queued, CreatedUtc = created, Unit = "u3.service" }, Now);

        var (status, body) = Call(ctx, "GET", "days=1&limit=10");
        Assert.Equal(200, status);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(3, doc.RootElement.GetProperty("count").GetInt32());
        var arr = doc.RootElement.GetProperty("jobs");
        Assert.Equal("j3", arr[0].GetProperty("id").GetString());
        Assert.Equal("j2", arr[1].GetProperty("id").GetString());
        Assert.Equal("j1", arr[2].GetProperty("id").GetString());
        Assert.Equal("running", arr[2].GetProperty("status").GetString());

        var (status2, body2) = Call(ctx, "GET", "days=1&status=running");
        Assert.Equal(200, status2);
        using var doc2 = JsonDocument.Parse(body2);
        Assert.Equal(1, doc2.RootElement.GetProperty("count").GetInt32());
        Assert.Equal("j1", doc2.RootElement.GetProperty("jobs")[0].GetProperty("id").GetString());
    }

    [Fact]
    public void Jobs_Endpoint_ValidatesQuery_AndMethod_AndRequiresToken()
    {
        var ctx = Ctx();
        Assert.Equal(200, Call(ctx, "GET", "").Status);
        Assert.Equal(400, Call(ctx, "GET", "days=abc").Status);
        Assert.Equal(400, Call(ctx, "GET", "limit=1.5").Status);
        Assert.Equal(400, Call(ctx, "GET", "status=bogus").Status);
        Assert.Equal(405, Call(ctx, "POST", "").Status);

        var secured = Ctx("secret");
        Assert.Equal(401, Call(secured, "GET", "").Status);
        Assert.Equal(200, Call(secured, "GET", "", "Bearer secret").Status);
    }

    [Fact]
    public void Dashboard_HasJobsTableAndFetchesJobsEndpoint()
    {
        var html = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.Node", "Web", "Dashboard.html"));
        Assert.Contains("id=\"jobs\"", html);
        Assert.Contains("/api/node/jobs", html);
        Assert.Contains("renderJobs", html);
    }
}

/// <summary>v0.96.0：jobs CLI（list/show/logs/replay/exec/parse）。</summary>
[Collection("node-cli-env")]
public class NodeJobsCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-jobs-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldDataDir = Environment.GetEnvironmentVariable("MEMPILOT_DATA_DIR");
    private static readonly DateTime Today = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Local);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", _oldDataDir);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static (int Code, string Out, string Err) Capture(Func<int> action)
    {
        var oldOut = Console.Out;
        var oldErr = Console.Error;
        var swOut = new StringWriter();
        var swErr = new StringWriter();
        try
        {
            Console.SetOut(swOut);
            Console.SetError(swErr);
            return (action(), swOut.ToString(), swErr.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
    }

    private (SessionStore Store, string DataDir) Seed()
    {
        var dataDir = Path.Combine(_dir, "data");
        Directory.CreateDirectory(dataDir);
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", dataDir);
        return (new SessionStore(dataDir), dataDir);
    }

    private static JobRecord Rec(string id, string status, DateTime createdUtc) => new()
    {
        Id = id, Project = "demo", Label = "smoke", Argv = new[] { "sleep", "1" },
        Unit = "mempilot-low-20261226120000-1-" + id + ".service", PolicyGroup = "low", Priority = 2,
        Status = status, CreatedUtc = createdUtc, StartedUtc = createdUtc, EndedUtc = createdUtc.AddSeconds(2),
        DurationMs = 2000, ExitCode = status == JobStatus.Succeeded ? 0 : 1,
        PeakMemoryBytes = 2048, AvgMemoryBytes = 1024, PeakPids = 3, CpuUsageUsec = 5000, SampleCount = 2
    };

    [Fact]
    public void ParseSubmit_OptionsAndErrors()
    {
        var o = JobCommands.ParseSubmit(new[]
        {
            "--project", "demo", "--label", "smoke", "--group", "low", "--priority", "7",
            "--memory-mb", "128", "--memory-high-mb", "64", "--swap-max-mb", "0",
            "--cpu-percent", "25", "--pids-max", "64", "--sample-ms", "500",
            "--timeout-seconds", "120", "--json", "--", "/bin/sh", "-c", "echo hi"
        }, out var err);
        Assert.Null(err);
        Assert.NotNull(o);
        Assert.Equal("demo", o!.Project);
        Assert.Equal("smoke", o.Label);
        Assert.Equal("low", o.Group);
        Assert.Equal(7, o.Priority);
        Assert.Equal(128, o.MemoryMb);
        Assert.Equal(64, o.MemoryHighMb);
        Assert.Equal(0, o.SwapMaxMb);
        Assert.Equal(25, o.CpuPercent);
        Assert.Equal(64, o.PidsMax);
        Assert.Equal(500, o.SampleMs);
        Assert.Equal(120, o.TimeoutSeconds);
        Assert.True(o.Json);
        Assert.Equal(new[] { "/bin/sh", "-c", "echo hi" }, o.Command.ToArray());

        Assert.Null(JobCommands.ParseSubmit(new[] { "--project", "x" }, out var e1));
        Assert.Contains("missing command", e1);
        Assert.Null(JobCommands.ParseSubmit(new[] { "--timeout-seconds", "-1", "--", "true" }, out var e2));
        Assert.Contains("--timeout-seconds", e2);
        Assert.Null(JobCommands.ParseSubmit(new[] { "--cpu-percent", "0", "--", "true" }, out var e3));
        Assert.Contains("--cpu-percent", e3);
        Assert.Null(JobCommands.ParseSubmit(new[] { "--pids-max", "0", "--", "true" }, out var e4));
        Assert.Contains("--pids-max", e4);
        Assert.Null(JobCommands.ParseSubmit(new[] { "--unknown", "x", "--", "true" }, out var e5));
        Assert.Contains("unknown option", e5);
        var help = JobCommands.ParseSubmit(new[] { "--help" }, out var e6);
        Assert.Null(e6);
        Assert.True(help!.Help);
    }

    [Fact]
    public void JobsCommand_UnknownAndHelpAndExecArgs()
    {
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "bogus" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "--help" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "exec" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "exec", "--help" })).Code);
    }

    [Fact]
    public void JobsList_JsonAndText_AndStatusValidation()
    {
        var (store, _) = Seed();
        var created = DateTime.UtcNow;
        store.AppendJob(Rec("jobA", JobStatus.Running, created.AddMinutes(-1)), DateTime.Now);
        store.AppendJob(Rec("jobB", JobStatus.Succeeded, created), DateTime.Now);

        var list = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "list", "--days", "1", "--json" }));
        Assert.Equal(0, list.Code);
        using (var doc = JsonDocument.Parse(list.Out))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(2, doc.RootElement.GetProperty("count").GetInt32());
            Assert.Equal("jobB", doc.RootElement.GetProperty("jobs")[0].GetProperty("id").GetString());
        }

        var filtered = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "list", "--status", "running", "--json" }));
        using (var doc = JsonDocument.Parse(filtered.Out))
            Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());

        var text = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "list", "--days", "1" }));
        Assert.Equal(0, text.Code);
        Assert.Contains("jobB", text.Out);
        Assert.Contains("succeeded", text.Out);

        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "list", "--status", "bogus" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "list", "--days", "0" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "list", "--help" })).Code);
    }

    [Fact]
    public void JobsShow_JsonAndText_AndMissing()
    {
        var (store, _) = Seed();
        store.AppendJob(Rec("jobA", JobStatus.Failed, DateTime.UtcNow), DateTime.Now);

        var json = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "show", "jobA", "--json" }));
        Assert.Equal(0, json.Code);
        using (var doc = JsonDocument.Parse(json.Out))
        {
            var job = doc.RootElement.GetProperty("job");
            Assert.Equal("jobA", job.GetProperty("id").GetString());
            Assert.Equal("failed", job.GetProperty("status").GetString());
            Assert.Equal("low", job.GetProperty("policyGroup").GetString());
        }

        var text = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "show", "jobA" }));
        Assert.Equal(0, text.Code);
        Assert.Contains("job jobA", text.Out);
        Assert.Contains("status      failed", text.Out);
        Assert.Contains("exit        1", text.Out);

        Assert.Equal(1, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "show", "missing" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "show" })).Code);
    }

    [Fact]
    public void JobsLogs_TailAndJson_AndMissing()
    {
        var (store, dataDir) = Seed();
        store.AppendJob(Rec("jobA", JobStatus.Succeeded, DateTime.UtcNow), DateTime.Now);
        var logPath = SessionStore.JobLogPathFor(dataDir, "jobA");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        File.WriteAllLines(logPath, new[] { "line1", "line2", "line3" });

        var json = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "logs", "jobA", "--tail", "2", "--json" }));
        Assert.Equal(0, json.Code);
        using (var doc = JsonDocument.Parse(json.Out))
        {
            Assert.Equal(2, doc.RootElement.GetProperty("count").GetInt32());
            Assert.Equal(new[] { "line2", "line3" }, doc.RootElement.GetProperty("lines").EnumerateArray().Select(e => e.GetString()).ToArray());
        }

        var text = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "logs", "jobA", "--tail", "2" }));
        Assert.Equal(0, text.Code);
        Assert.Contains("line2", text.Out);
        Assert.DoesNotContain("line1", text.Out);

        Assert.Equal(1, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "logs", "missing" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "logs", "jobA", "--tail", "0" })).Code);
    }

    [Fact]
    public void JobsReplay_JobAndSession_WithLimitAndText()
    {
        var (store, _) = Seed();
        var t0 = DateTime.UtcNow.AddHours(-1);
        store.AppendJob(Rec("jobR", JobStatus.Succeeded, t0), DateTime.Now);
        store.AppendTimeline(new TimelineSample { Id = "jobR", Kind = "job", T = t0, MemoryBytes = 1000, Pids = 1, CpuUsageUsec = 1000 }, DateTime.Now);
        store.AppendTimeline(new TimelineSample { Id = "jobR", Kind = "job", T = t0.AddSeconds(1), MemoryBytes = 2000, Pids = 2, CpuUsageUsec = 3000 }, DateTime.Now);
        store.AppendTimeline(new TimelineSample { Id = "jobR", Kind = "job", T = t0.AddSeconds(2), MemoryBytes = 3000, Pids = 3, CpuUsageUsec = 6000 }, DateTime.Now);

        var json = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "replay", "jobR", "--json" }));
        Assert.Equal(0, json.Code);
        using (var doc = JsonDocument.Parse(json.Out))
        {
            Assert.Equal("job", doc.RootElement.GetProperty("kind").GetString());
            Assert.Equal(3, doc.RootElement.GetProperty("count").GetInt32());
            Assert.False(doc.RootElement.GetProperty("truncated").GetBoolean());
            Assert.Equal(3, doc.RootElement.GetProperty("timeline").GetArrayLength());
            Assert.Equal("succeeded", doc.RootElement.GetProperty("summary").GetProperty("status").GetString());
            Assert.Equal(2048, doc.RootElement.GetProperty("summary").GetProperty("peakMemoryBytes").GetInt64());
        }

        var limited = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "replay", "jobR", "--limit", "2", "--json" }));
        using (var doc = JsonDocument.Parse(limited.Out))
        {
            Assert.Equal(2, doc.RootElement.GetProperty("count").GetInt32());
            Assert.True(doc.RootElement.GetProperty("truncated").GetBoolean());
            Assert.Equal(3000, doc.RootElement.GetProperty("timeline")[1].GetProperty("memoryBytes").GetInt64());
        }

        var text = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "replay", "jobR" }));
        Assert.Equal(0, text.Code);
        Assert.Contains("replay jobR (job, succeeded, 3 sample(s))", text.Out);
        Assert.Contains("mem=2.9 KB", text.Out);
        Assert.Contains("summary: exit 0", text.Out);

        // session id 回放（run 的记录）
        store.AppendSession(new SessionRecord
        {
            Id = "sessR", Unit = "u.scope", StartUtc = t0, EndUtc = t0.AddSeconds(5), DurationMs = 5000,
            ExitCode = 0, PeakMemoryBytes = 500, SampleCount = 1
        }, DateTime.Now);
        store.AppendTimeline(new TimelineSample { Id = "sessR", Kind = "session", T = t0.AddSeconds(1), MemoryBytes = 500 }, DateTime.Now);
        var session = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "replay", "sessR", "--json" }));
        Assert.Equal(0, session.Code);
        using (var doc = JsonDocument.Parse(session.Out))
        {
            Assert.Equal("session", doc.RootElement.GetProperty("kind").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
        }

        Assert.Equal(1, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "replay", "missing" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "replay", "jobR", "--limit", "0" })).Code);
    }

    [EnvironmentFact("windows-only")]
    public void JobsCancel_OnNonLinux_RequiresLinux()
    {
        if (!OperatingSystem.IsWindows()) TestSkip.Because("Windows-only test (Linux would call real systemctl)");
        Seed();
        var r = Capture(() => MemPilot.Node.Program.Run(new[] { "jobs", "cancel", "whatever" }));
        Assert.Equal(1, r.Code);
        Assert.Contains("requires Linux", r.Err);
    }

    [Fact]
    public void ProgramHelp_ListsJobsCommand()
    {
        var r = Capture(() => MemPilot.Node.Program.Run(new[] { "--help" }));
        Assert.Equal(0, r.Code);
        Assert.Contains("jobs submit|list|show|logs|cancel|replay", r.Out);
    }
}
