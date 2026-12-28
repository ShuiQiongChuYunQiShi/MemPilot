using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using MemPilot.App.Cli;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.99.0：lease run 新参数与硬限退出/结果行、JobObject 真实硬限（内核回读 + 真实子进程）、
/// lease check/attach CLI、priority CLI、优先级排序（TrimSelection/LeaseHardPlanner）与策略优先级。
/// </summary>
public class LeaseV099CliTests : IDisposable
{
    private readonly string _dir;

    public LeaseV099CliTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-v099-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    // ================= lease run options =================

    [Fact]
    public void RunOptions_ParseResourceAndAutoRenewFlags()
    {
        var o = LeaseRun.Options.Parse(new[]
        {
            "--gb", "8", "--cpu-percent", "40", "--gpu-vram-mb", "1024", "--gpu-mode", "exclusive",
            "--gpu-index", "1", "--max-memory-mb", "2048", "--auto-renew", "--", "python", "x.py"
        }, out var err);
        Assert.NotNull(o);
        Assert.Null(err);
        Assert.Equal(40, o!.CpuPercent);
        Assert.Equal(1024, o.GpuVramMb);
        Assert.Equal("exclusive", o.GpuMode);
        Assert.Equal(1, o.GpuIndex);
        Assert.Equal(2048, o.MaxMemoryMb);
        Assert.True(o.AutoRenew);

        // default GPU mode shared when vram requested.
        var d = LeaseRun.Options.Parse(new[] { "--gb", "8", "--gpu-vram-mb", "512", "--", "x" }, out _);
        Assert.Equal("shared", d!.GpuMode);
        Assert.Null(d.GpuIndex);
        Assert.False(d.AutoRenew);
    }

    [Theory]
    [InlineData(new[] { "--cpu-percent", "0" }, "--cpu-percent")]
    [InlineData(new[] { "--cpu-percent", "101" }, "--cpu-percent")]
    [InlineData(new[] { "--gpu-vram-mb", "0" }, "--gpu-vram-mb")]
    [InlineData(new[] { "--gpu-vram-mb", "512", "--gpu-mode", "bogus" }, "--gpu-mode")]
    [InlineData(new[] { "--gpu-mode", "exclusive" }, "--gpu-vram-mb")]
    [InlineData(new[] { "--gpu-index", "0" }, "--gpu-vram-mb")]
    [InlineData(new[] { "--max-memory-mb", "0" }, "--max-memory-mb")]
    public void RunOptions_RejectInvalidResourceFlags(string[] extra, string expectedError)
    {
        var args = new[] { "--gb", "8" }.Concat(extra).Concat(new[] { "--", "x" }).ToArray();
        var o = LeaseRun.Options.Parse(args, out var err);
        Assert.Null(o);
        Assert.Contains(expectedError, err);
    }

    [Fact]
    public void HardLimitResultLine_AndExitCode7()
    {
        var line = LeaseRun.FormatResultLine(null, "ok", "ok", "verified", "E_LEASE_HARD_LIMIT");
        Assert.StartsWith("[mempilot] result: ", line);
        using var doc = JsonDocument.Parse(line["[mempilot] result: ".Length..]);
        var root = doc.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("childExit").ValueKind);
        Assert.Equal("E_LEASE_HARD_LIMIT", root.GetProperty("hardLimit").GetString());
        Assert.Equal("ok", root.GetProperty("leaseRelease").GetString());

        Assert.Equal(7, LeaseRun.ComposeExit(null, "ok", "ok", "E_LEASE_HARD_LIMIT"));
        Assert.Equal(3, LeaseRun.ComposeExit(3, "ok", "ok"));
        Assert.Equal(5, LeaseRun.ComposeExit(0, "failed", "ok"));
        Assert.Equal(6, LeaseRun.ComposeExit(0, "ok", "incomplete"));
        Assert.Equal(0, LeaseRun.ComposeExit(0, "ok", "ok"));

        // legacy line without hardLimit keeps old shape.
        var legacy = LeaseRun.FormatResultLine(0, "ok", "ok", "verified");
        using var doc2 = JsonDocument.Parse(legacy["[mempilot] result: ".Length..]);
        Assert.Equal(0, doc2.RootElement.GetProperty("childExit").GetInt32());
        Assert.False(doc2.RootElement.TryGetProperty("hardLimit", out _));

        Assert.Equal(1800, LeaseRun.AutoRenewDelay(3600).TotalSeconds);
        Assert.Equal(15, LeaseRun.AutoRenewDelay(10).TotalSeconds);   // floor 30s TTL => 15s half
    }

    [Fact]
    public void RunChild_RedirectedOutput_ForwardsChildStdoutAndStderr()
    {
        var opt = LeaseRun.Options.Parse(new[] { "--gb", "1", "--", "cmd.exe", "/c", "echo child-out & echo child-err 1>&2" }, out var err);
        Assert.NotNull(opt);
        Assert.Null(err);
        using var outMs = new MemoryStream();
        using var errMs = new MemoryStream();
        var r = LeaseRun.RunChild(opt!, null, null, outMs, errMs);
        Assert.Equal(0, r.ExitCode);
        Assert.False(r.HardLimitFailure);
        var stdout = System.Text.Encoding.UTF8.GetString(outMs.ToArray());
        var stderr = System.Text.Encoding.UTF8.GetString(errMs.ToArray());
        Assert.Contains("child-out", stdout);
        Assert.Contains("child-err", stderr);
    }

    // ================= JobObject =================

    [Fact]
    public void JobObject_AppliesMemoryAndCpuRateLimits_InKernel()
    {
        using var job = new JobObject(jobMemoryLimitBytes: 64L * 1024 * 1024, cpuRatePercent: 25);
        Assert.True(job.IsValid, job.LastError);
        Assert.True(job.MemoryLimitApplied);
        Assert.True(job.CpuRateApplied);
        Assert.Equal(25, job.CpuRatePercent);
        var q = job.QueryAppliedLimitsForTests();
        Assert.Equal(64L * 1024 * 1024, q.JobMemoryLimit);
        Assert.True((q.LimitFlags & 0x200) != 0, "JOB_OBJECT_LIMIT_JOB_MEMORY must be set");
        Assert.True((q.LimitFlags & 0x2000) != 0, "KILL_ON_JOB_CLOSE must remain set");
        Assert.True(q.CpuRateRead);
        Assert.Equal(2500u, q.CpuRate);
        Assert.True((q.CpuControlFlags & 0x1) != 0, "CPU rate control ENABLE");
        Assert.True((q.CpuControlFlags & 0x4) != 0, "CPU rate control HARD_CAP");
    }

    [Fact]
    public void JobObject_Default_HasKillOnCloseOnly()
    {
        using var job = new JobObject();
        Assert.True(job.IsValid);
        Assert.False(job.MemoryLimitApplied);
        Assert.False(job.CpuRateApplied);
        var q = job.QueryAppliedLimitsForTests();
        Assert.Null(q.JobMemoryLimit);
        Assert.True((q.LimitFlags & 0x2000) != 0);
    }

    [Theory]
    [InlineData(0L, null)]
    [InlineData(-1L, null)]
    [InlineData(null, 0)]
    [InlineData(null, 101)]
    public void JobObject_InvalidLimits_FailClosed(long? memory, int? cpu)
    {
        using var job = new JobObject(memory, cpu);
        Assert.False(job.IsValid);
        Assert.NotEqual("", job.LastError);
    }

    [Fact]
    public void JobObject_RealChild_BindsAndKillsOnDispose()
    {
        var job = new JobObject(jobMemoryLimitBytes: 128L * 1024 * 1024, cpuRatePercent: 50);
        Process? proc = null;
        try
        {
            Assert.True(job.IsValid, job.LastError);
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("ping");
            psi.ArgumentList.Add("-n");
            psi.ArgumentList.Add("30");
            psi.ArgumentList.Add("127.0.0.1");
            proc = Process.Start(psi);
            Assert.NotNull(proc);
            bool assigned = false;
            for (int i = 0; i < 50 && !assigned && !proc!.HasExited; i++)
            {
                assigned = job.Assign(proc);
                if (!assigned) Thread.Sleep(20);
            }
            Assert.True(assigned, "child should be assigned to the job object");
            job.Dispose();
            Assert.True(proc!.WaitForExit(5000), "closing the job must terminate the child tree");
        }
        finally
        {
            try { job.Dispose(); } catch { }
            try { if (proc != null && !proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        }
    }

    // ================= lease check / attach =================

    private sealed class FakeApi : ILeaseApi
    {
        public bool HasToken => true;
        public List<(string Method, string Path, string? Body)> Calls { get; } = new();
        public Func<string, string, string?, LeaseHttp.Result> Handler { get; set; } =
            (_, _, _) => new LeaseHttp.Result(200, "{}");
        public Task<LeaseHttp.Result> CallAsync(HttpMethod method, string path, string? json = null,
            CancellationToken ct = default, TimeSpan? timeout = null)
        {
            Calls.Add((method.Method, path, json));
            return Task.FromResult(Handler(method.Method, path, json));
        }
        public string Explain(LeaseHttp.Result r) => $"explained:{r.Status}";
    }

    private static (int code, string stdout, string stderr, FakeApi api) RunClient(string sub, string[] args,
        Func<string, string, string?, LeaseHttp.Result>? handler = null)
    {
        var api = new FakeApi();
        if (handler != null) api.Handler = handler;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = LeaseClient.RunWithIO(sub, args, stdout, stderr, api);
        return (code, stdout.ToString(), stderr.ToString(), api);
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void Check_Feasible_Exit0_AndForwardsResourceFlags()
    {
        const string plan = """
        {"planId":"p1","feasible":true,"memoryFeasible":true,"projectedAvailableGb":9,"shortfallGb":0,
         "admission":{"ok":true}}
        """;
        var args = new[]
        {
            "--gb", "8", "--cpu-percent", "40", "--gpu-vram-mb", "1024", "--gpu-mode", "shared",
            "--gpu-index", "0", "--max-memory-mb", "2048", "--auto-renew", "--json"
        };
        var (code, stdout, _, api) = RunClient("check", args, (_, _, _) => new LeaseHttp.Result(200, plan));
        Assert.Equal(0, code);
        Assert.Equal("POST /api/plan", api.Calls.Single().Method + " " + api.Calls.Single().Path);
        var sent = Json(api.Calls.Single().Body!);
        Assert.Equal(40, sent.GetProperty("cpuPercent").GetInt32());
        Assert.Equal(1024, sent.GetProperty("gpuVramMb").GetInt32());
        Assert.Equal("shared", sent.GetProperty("gpuMode").GetString());
        Assert.Equal(0, sent.GetProperty("gpuIndex").GetInt32());
        Assert.Equal(2048, sent.GetProperty("maxMemoryMb").GetInt32());
        Assert.True(sent.GetProperty("autoRenew").GetBoolean());
        Assert.True(Json(stdout).GetProperty("feasible").GetBoolean());
    }

    [Fact]
    public void Check_RejectedAdmission_Exit4_AndUnavailableOrBadArgs()
    {
        const string rejected = """
        {"planId":"p1","feasible":false,"memoryFeasible":true,"projectedAvailableGb":9,"shortfallGb":0,
         "admission":{"ok":false,"code":"cpu_exceeded","detail":"x"}}
        """;
        var (code, stdout, _, _) = RunClient("check", new[] { "--gb", "8", "--cpu-percent", "90" },
            (_, _, _) => new LeaseHttp.Result(200, rejected));
        Assert.Equal(4, code);
        Assert.Contains("rejected", stdout);
        Assert.Contains("cpu_exceeded", stdout);

        // memory shortfall (no admission) also exit 4
        const string shortfall = """{"feasible":false,"memoryFeasible":false,"projectedAvailableGb":4,"shortfallGb":4}""";
        var (c2, out2, _, _) = RunClient("check", new[] { "--gb", "8" },
            (_, _, _) => new LeaseHttp.Result(200, shortfall));
        Assert.Equal(4, c2);
        Assert.Contains("memoryFeasible False", out2);

        var (c3, _, _, _) = RunClient("check", new[] { "--gb", "8" },
            (_, _, _) => new LeaseHttp.Result(0, "down"));
        Assert.Equal(3, c3);

        var (c4, _, _, _) = RunClient("check", new[] { "--gb", "8" },
            (_, _, _) => new LeaseHttp.Result(400, """{"error":"invalid_cpu_percent"}"""));
        Assert.Equal(2, c4);

        var (c5, _, _, api5) = RunClient("check", Array.Empty<string>());
        Assert.Equal(2, c5);
        Assert.Empty(api5.Calls);
    }

    [Fact]
    public void Attach_BuildsServiceRequest_AndReportsLease()
    {
        const string resp = """{"id":"L9","state":"active","expiresUtc":"2026-12-28T12:00:00Z"}""";
        var args = new[]
        {
            "--project", "demo", "--pid", "4321", "--gb", "2", "--cpu-percent", "25",
            "--gpu-vram-mb", "1024", "--gpu-mode", "exclusive", "--gpu-index", "0",
            "--max-memory-mb", "512", "--priority", "70", "--ttl", "900", "--requester", "custom-svc"
        };
        var (code, stdout, _, api) = RunClient("attach", args, (_, _, _) => new LeaseHttp.Result(200, resp));
        Assert.Equal(0, code);
        Assert.Equal("POST /api/lease", api.Calls.Single().Method + " " + api.Calls.Single().Path);
        var sent = Json(api.Calls.Single().Body!);
        Assert.True(sent.GetProperty("service").GetBoolean());
        Assert.True(sent.GetProperty("autoRenew").GetBoolean());
        Assert.Equal(4321, sent.GetProperty("requesterPid").GetInt32());
        Assert.Equal("demo", sent.GetProperty("project").GetString());
        Assert.Equal("custom-svc", sent.GetProperty("requester").GetString());
        Assert.Equal(2, sent.GetProperty("targetAvailableGb").GetDouble());
        Assert.Equal(70, sent.GetProperty("priority").GetInt32());
        Assert.Equal(900, sent.GetProperty("ttlSeconds").GetInt32());
        Assert.Equal(25, sent.GetProperty("cpuPercent").GetInt32());
        Assert.Equal(1024, sent.GetProperty("gpuVramMb").GetInt32());
        Assert.Equal("exclusive", sent.GetProperty("gpuMode").GetString());
        Assert.Equal(0, sent.GetProperty("gpuIndex").GetInt32());
        Assert.Equal(512, sent.GetProperty("maxMemoryMb").GetInt32());
        Assert.Contains("attached service lease L9", stdout);

        // default requester is service:<project>
        var (c2, _, _, api2) = RunClient("attach", new[] { "--project", "demo", "--pid", "42", "--gb", "1" },
            (_, _, _) => new LeaseHttp.Result(200, resp));
        Assert.Equal(0, c2);
        Assert.Equal("service:demo", Json(api2.Calls.Single().Body!).GetProperty("requester").GetString());
    }

    [Fact]
    public void Attach_ErrorExitCodes_AndUsage()
    {
        var (c409, _, _, _) = RunClient("attach", new[] { "--project", "demo", "--pid", "1", "--gb", "1" },
            (_, _, _) => new LeaseHttp.Result(409, """{"error":"gpu_exceeded"}"""));
        Assert.Equal(4, c409);
        var (c400, _, _, _) = RunClient("attach", new[] { "--project", "demo", "--pid", "1", "--gb", "1" },
            (_, _, _) => new LeaseHttp.Result(400, """{"error":"bad"}"""));
        Assert.Equal(2, c400);
        var (cNoProj, _, _, _) = RunClient("attach", new[] { "--pid", "1", "--gb", "1" });
        Assert.Equal(2, cNoProj);
        var (cNoPid, _, _, _) = RunClient("attach", new[] { "--project", "demo", "--gb", "1" });
        Assert.Equal(2, cNoPid);
        var (cNoGb, _, _, _) = RunClient("attach", new[] { "--project", "demo", "--pid", "1" },
            (_, _, _) => new LeaseHttp.Result(200, """{"id":"x"}"""));
        // no --gb and no external manifest in the test data dir -> usage error
        Assert.Equal(2, cNoGb);
    }

    [Fact]
    public void Attach_ByPort_ResolvesListeningPid()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port;
        try
        {
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var (code, _, stderr, api) = RunClient("attach",
                new[] { "--project", "demo", "--port", port.ToString(), "--gb", "1" },
                (_, _, _) => new LeaseHttp.Result(200, """{"id":"L1","state":"active"}"""));
            Assert.Equal(0, code);
            var sent = Json(api.Calls.Single().Body!);
            Assert.Equal(Environment.ProcessId, sent.GetProperty("requesterPid").GetInt32());
        }
        finally { listener.Stop(); }
    }

    // ================= priority CLI / policy store =================

    [Fact]
    public void PriorityCli_SetAndList_AtomicPoliciesJson()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = PriorityCommand.RunWithIO(
            new[] { "priority", "set", "project", "VideoAI", "high", "--data-dir", _dir }, stdout, stderr);
        Assert.Equal(0, code);
        Assert.Contains("project VideoAI -> 80 (high)", stdout.ToString());
        Assert.True(File.Exists(Path.Combine(_dir, "policies.json")));
        Assert.False(File.Exists(Path.Combine(_dir, "policies.json.tmp")));
        var reloaded = new PolicyStore(_dir).Rules();
        var rule = Assert.Single(reloaded);
        Assert.Equal(PolicyTargetKinds.Project, rule.TargetKind);
        Assert.Equal("VideoAI", rule.Target);
        Assert.Equal(80, rule.Priority);
        Assert.Equal(PolicyModes.Inherit, rule.Mode);

        stdout.GetStringBuilder().Clear();
        stderr.GetStringBuilder().Clear();
        Assert.Equal(0, PriorityCommand.RunWithIO(
            new[] { "priority", "set", "app", "chrome", "20", "--data-dir", _dir }, stdout, stderr));
        reloaded = new PolicyStore(_dir).Rules();
        Assert.Equal(2, reloaded.Count);
        var app = reloaded.Single(r => r.TargetKind == PolicyTargetKinds.App);
        Assert.Equal("chrome", app.Target);
        Assert.Equal(20, app.Priority);
        Assert.Equal(PolicyModes.Inherit, app.Mode);

        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, PriorityCommand.RunWithIO(
            new[] { "priority", "list", "--json", "--data-dir", _dir }, stdout, stderr));
        var list = Json(stdout.ToString());
        Assert.Equal(2, list.GetArrayLength());
        var projectRow = list.EnumerateArray().Single(e => e.GetProperty("targetKind").GetString() == "project");
        Assert.Equal(80, projectRow.GetProperty("effectivePriority").GetInt32());
        Assert.Equal("high", projectRow.GetProperty("level").GetString());

        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, PriorityCommand.RunWithIO(
            new[] { "priority", "list", "--data-dir", _dir }, stdout, stderr));
        Assert.Contains("VideoAI", stdout.ToString());
    }

    [Fact]
    public void PriorityCli_PreservesExistingModeBudgetNote_AndRejectsBadArgs()
    {
        var store = new PolicyStore(_dir);
        var existing = store.AddOrUpdate(PolicyTargetKinds.Project, "videoai", PolicyModes.Allow, 4096, "keep me");
        Assert.NotNull(existing);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(0, PriorityCommand.RunWithIO(
            new[] { "priority", "set", "project", "VIDEOAI", "low", "--data-dir", _dir }, stdout, stderr));
        var updated = new PolicyStore(_dir).Rules().Single(r => r.TargetKind == PolicyTargetKinds.Project);
        Assert.Equal(existing!.Id, updated.Id);
        Assert.Equal(PolicyModes.Allow, updated.Mode);
        Assert.Equal(4096, updated.BudgetMb);
        Assert.Equal("keep me", updated.Note);
        Assert.Equal(20, updated.Priority);

        stderr.GetStringBuilder().Clear();
        Assert.Equal(2, PriorityCommand.RunWithIO(
            new[] { "priority", "set", "project", "x", "101", "--data-dir", _dir }, stdout, stderr));
        Assert.Equal(2, PriorityCommand.RunWithIO(
            new[] { "priority", "set", "bogus", "x", "high", "--data-dir", _dir }, stdout, stderr));
        Assert.Equal(2, PriorityCommand.RunWithIO(
            new[] { "priority", "set", "project", "x", "--data-dir", _dir }, stdout, stderr));
        Assert.Equal(2, PriorityCommand.RunWithIO(
            new[] { "priority", "nope", "--data-dir", _dir }, stdout, stderr));
        Assert.Contains("needs", stderr.ToString().ToLowerInvariant());
    }

    [Fact]
    public void PolicyStore_PriorityRoundTrip_AndPreservedOnModeUpdate()
    {
        var store = new PolicyStore(_dir);
        var r = store.AddOrUpdate(PolicyTargetKinds.Project, "demo", PolicyModes.Allow, 1024, "", null, 65);
        Assert.NotNull(r);
        Assert.Equal(65, r!.Priority);
        var loaded = new PolicyStore(_dir).Rules().Single();
        Assert.Equal(65, loaded.Priority);

        // Updating mode/budget without priority keeps existing priority.
        var updated = store.AddOrUpdate(PolicyTargetKinds.Project, "demo", PolicyModes.Trim, 2048, "note");
        Assert.Equal(65, updated!.Priority);
        Assert.Equal(PolicyModes.Trim, updated.Mode);
        Assert.Equal(2048, updated.BudgetMb);

        // Out-of-range priority clamps on normalize; explicit out-of-range in raw file is clamped.
        File.WriteAllText(Path.Combine(_dir, "policies.json"),
            """{"SchemaVersion":1,"Rules":[{"TargetKind":"project","Target":"raw","Mode":"inherit","Priority":999}]}""");
        var raw = new PolicyStore(_dir).Rules().Single();
        Assert.Equal(100, raw.Priority);
    }

    [Fact]
    public void PolicyMatcher_AppRule_MatchesCatalogFamily()
    {
        var rules = new[]
        {
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "chrome", Mode = PolicyModes.Inherit, Priority = 40 }
        };
        var hit = PolicyMatcher.MatchApp(rules, "chrome_proxy", @"C:\Program Files\Google\Chrome\chrome_proxy.exe");
        Assert.NotNull(hit);
        Assert.Equal(40, hit!.Priority);
        Assert.Null(PolicyMatcher.MatchApp(rules, "notepad", @"C:\Windows\notepad.exe"));
    }

    [Fact]
    public void LeasePriorityPolicy_ParsesLevels_AndResolvesPrecedence()
    {
        Assert.True(LeasePriorityPolicy.TryParseLevel("low", out var low));
        Assert.Equal(20, low);
        Assert.True(LeasePriorityPolicy.TryParseLevel("normal", out var normal));
        Assert.Equal(50, normal);
        Assert.True(LeasePriorityPolicy.TryParseLevel("high", out var high));
        Assert.Equal(80, high);
        Assert.True(LeasePriorityPolicy.TryParseLevel("0", out var zero));
        Assert.Equal(0, zero);
        Assert.True(LeasePriorityPolicy.TryParseLevel("100", out var hundred));
        Assert.Equal(100, hundred);
        Assert.False(LeasePriorityPolicy.TryParseLevel("101", out _));
        Assert.False(LeasePriorityPolicy.TryParseLevel("bogus", out _));
        Assert.Equal("low", LeasePriorityPolicy.LevelName(20));
        Assert.Equal("normal", LeasePriorityPolicy.LevelName(50));
        Assert.Equal("high", LeasePriorityPolicy.LevelName(80));

        var rules = new[]
        {
            new PolicyRule { TargetKind = PolicyTargetKinds.Project, Target = "demo", Mode = PolicyModes.Inherit, Priority = 80 },
            new PolicyRule { TargetKind = PolicyTargetKinds.Name, Target = "jobexe", Mode = PolicyModes.Inherit, Priority = 30 }
        };
        var explicitReq = new LeaseRequest { Project = "demo", Priority = 50 };
        Assert.Null(LeasePriorityPolicy.ResolveRequestPriority(explicitReq, rules, 60, "jobexe.exe", null));

        var implicitReq = new LeaseRequest { Project = "demo" };
        Assert.Equal(80, LeasePriorityPolicy.ResolveRequestPriority(implicitReq, rules, 60, "jobexe.exe", null));

        var externalOnly = new LeaseRequest { Project = "other" };
        Assert.Equal(60, LeasePriorityPolicy.ResolveRequestPriority(externalOnly, rules, 60, "jobexe.exe", null));

        var appOnly = new LeaseRequest { Project = "other" };
        Assert.Equal(30, LeasePriorityPolicy.ResolveRequestPriority(appOnly, rules, null, "jobexe.exe", null));

        var none = new LeaseRequest { Project = "other" };
        Assert.Null(LeasePriorityPolicy.ResolveRequestPriority(none, rules, null, "other.exe", null));

        var procs = new[]
        {
            new ProcessInfo { Pid = 1, Name = "jobexe", ExecutablePath = "" },
            new ProcessInfo { Pid = 2, Name = "other", ExecutablePath = "" }
        };
        var byPid = new Dictionary<int, string> { [1] = "demo" };
        Assert.Equal(80, LeasePriorityPolicy.ResolveProcessPriority(procs[0], rules, byPid));
        Assert.Equal(50, LeasePriorityPolicy.ResolveProcessPriority(procs[1], rules, byPid));
        Assert.Equal(30, LeasePriorityPolicy.ResolveProcessPriority(
            new ProcessInfo { Pid = 3, Name = "jobexe" }, rules, null));
    }

    // ================= priority ordering =================

    private static ProcessInfo Proc(int pid, string name, long wsMb, long privMb)
        => new()
        {
            Pid = pid,
            Name = name,
            Category = ProcessCategory.ThirdPartyApp,
            Workload = WorkloadKind.Other,
            HasVisibleWindow = false,
            StartTime = DateTime.Now.AddMinutes(-60),
            IdleMinutes = 0,
            Memory = new MemoryMetrics
            {
                CpuPercent = 0,
                IoReadRateBytesPerSec = 0,
                IoWriteRateBytesPerSec = 0,
                WorkingSetBytes = wsMb * 1048576L,
                PrivateWorkingSetBytes = wsMb * 1048576L,
                PrivateBytes = privMb * 1048576L
            }
        };

    [Fact]
    public void TrimSelection_OrdersByEffectivePriorityAscending_ThenReclaimableDescending()
    {
        var procs = new List<ProcessInfo>
        {
            Proc(1, "high.exe", wsMb: 900, privMb: 900),
            Proc(2, "low-small.exe", wsMb: 100, privMb: 100),
            Proc(3, "mid.exe", wsMb: 400, privMb: 400),
            Proc(4, "low-large.exe", wsMb: 300, privMb: 300)
        };
        int Prio(ProcessInfo p) => p.Name switch
        {
            "high.exe" => 90,
            "mid.exe" => 50,
            _ => 10
        };
        var ordered = TrimSelection.BuildSafeTrimSet(procs, 0, new HashSet<int>(), priorityOf: Prio);
        Assert.Equal(new[] { "low-large.exe", "low-small.exe", "mid.exe", "high.exe" },
            ordered.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Ui_ShowsPriorityColumnsAndQuickButtons()
    {
        var xaml = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "MainWindow.xaml"));
        Assert.Contains("Header=\"{DynamicResource Leases_ColPriority}\" Binding=\"{Binding PriorityText}\"", xaml);
        Assert.Contains("Header=\"{DynamicResource Leases_ColDomain}\" Binding=\"{Binding DomainText}\"", xaml);
        Assert.Contains("Header=\"{DynamicResource Leases_ColResources}\" Binding=\"{Binding ResourceText}\"", xaml);
        Assert.Contains("Click=\"ProjectPriorityLow_Click\"", xaml);
        Assert.Contains("Click=\"ProjectPriorityNormal_Click\"", xaml);
        Assert.Contains("Click=\"ProjectPriorityHigh_Click\"", xaml);
        Assert.Contains("Click=\"PolicyPriorityLow_Click\"", xaml);
        Assert.Contains("Click=\"PolicyAppPriorityHigh_Click\"", xaml);
        var policiesCs = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "MainWindow.PoliciesPage.cs"));
        Assert.Contains("SetSelectedPolicyRulePriority", policiesCs);
        Assert.Contains("SetSelectedPolicyAppPriority", policiesCs);
        var projectsCs = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "MainWindow.ProjectsPage.cs"));
        Assert.Contains("SetProjectPriority", projectsCs);
        var vmCs = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "ViewModels", "MainViewModel.Projects.cs"));
        Assert.Contains("public bool SetProjectPriority", vmCs);
    }

    [Fact]
    public void LeaseHardPlanner_OrdersByEffectivePriorityAscending_ThenPrivateBytesDescending()
    {
        var procs = new List<ProcessInfo>
        {
            Proc(1, "high.exe", wsMb: 900, privMb: 900),
            Proc(2, "low-small.exe", wsMb: 100, privMb: 100),
            Proc(3, "mid.exe", wsMb: 400, privMb: 400),
            Proc(4, "low-large.exe", wsMb: 300, privMb: 300)
        };
        int Prio(ProcessInfo p) => p.Name switch
        {
            "high.exe" => 90,
            "mid.exe" => 50,
            _ => 10
        };
        var ordered = LeaseHardPlanner.PickSuspendCandidates(procs, 0, new HashSet<int>(), DateTime.Now,
            priorityOf: Prio);
        Assert.Equal(new[] { "low-large.exe", "low-small.exe", "mid.exe", "high.exe" },
            ordered.Select(p => p.Name).ToArray());
    }
}
