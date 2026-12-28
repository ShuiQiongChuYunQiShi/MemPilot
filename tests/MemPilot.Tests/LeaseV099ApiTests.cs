using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.99.0：租约 API 层——/api/plan 资源准入、/api/lease 校验与服务租约、CPU/GPU 准入 409、
/// /api/shadows（503/200）、优先级解析（显式优先）、证据/账本/事件字段与 capabilities。
/// </summary>
public class LeaseV099ApiTests : IDisposable
{
    private const string Token = "test-token-0123456789abcdef";
    private readonly string _dir;
    private readonly LeaseEventStore _events;
    private readonly LeaseLedgerStore _ledger;
    private readonly LeaseManager _manager;
    private readonly LeaseApiService _api;
    private readonly int _port;
    private readonly List<LeaseApiService> _extra = new();

    public LeaseV099ApiTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-v099-api-" + Guid.NewGuid().ToString("N"));
        _events = new LeaseEventStore(_dir) { NodeId = "test-node" };
        _ledger = new LeaseLedgerStore(_dir);
        _manager = new LeaseManager { Ledger = _ledger, Events = _events };
        _manager.RestoreHook = Restore;
        _api = new LeaseApiService(
            Mem(), Relief, _manager, () => Token, () => 0, Plan,
            null, p => LeaseManager.NormalizeProject(p), ResolveBudget, null, null);
        Assert.True(_api.Start(), "随机端口应能监听");
        _port = _api.BoundPort;
    }

    public void Dispose()
    {
        try { _api.Dispose(); } catch { }
        foreach (var a in _extra) { try { a.Dispose(); } catch { } }
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static Func<SystemMemoryInfo> Mem() => () => new SystemMemoryInfo
    {
        AvailablePhysicalBytes = (long)(6.4 * 1024 * 1024 * 1024),
        TotalPhysicalBytes = (long)(31.7 * 1024 * 1024 * 1024),
        TotalCommitLimitBytes = (long)(55.4 * 1024 * 1024 * 1024),
        TotalCommittedBytes = (long)(38.0 * 1024 * 1024 * 1024)
    };

    private static (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended) Relief(
        LeaseRequest req, LeasePolicy policy)
        => (new LeaseReliefResult(2, 8.5, "fake relief", Action: "full"), new List<LeaseSuspendedProcess>());

    private static (int restored, int failed) Restore(LeaseInfo lease) => (lease.Suspended.Count, 0);

    private static LeasePlan Plan(LeaseRequest req, LeasePolicy policy) => new()
    {
        TargetAvailableGb = req.TargetAvailableGb,
        CurrentAvailableGb = 6.4,
        ProjectedAvailableGb = 9,
        ShortfallGb = Math.Max(0, req.TargetAvailableGb - 9),
        Feasible = req.TargetAvailableGb <= 10,
        Policy = policy == LeasePolicy.Hard ? "hard" : "soft",
        ProjectionBasis = "current-only",
        WouldSuspend = new List<LeasePlanSuspend>(),
        Excluded = new LeasePlanExcluded { Total = 0, ByReason = new Dictionary<string, int>() }
    };

    private static IReadOnlyList<LeaseBudgetScope> ResolveBudget(LeaseRequest req)
    {
        if (string.Equals(req.Project, "budgeted", StringComparison.OrdinalIgnoreCase))
            return new[] { new LeaseBudgetScope { Kind = "project", Target = "budgeted", BudgetMb = 8192, Source = "policy" } };
        return Array.Empty<LeaseBudgetScope>();
    }

    private LeaseApiService StartCustom(LeaseManager manager, Func<LeaseRequest, int?>? priority = null,
        Func<IReadOnlyList<ShadowLease>>? shadows = null)
    {
        var api = new LeaseApiService(Mem(), Relief, manager, () => Token, () => 0, Plan,
            null, p => LeaseManager.NormalizeProject(p), ResolveBudget, priority, shadows);
        Assert.True(api.Start(), "随机端口应能监听");
        _extra.Add(api);
        return api;
    }

    private async Task<(int status, string body)> CallPort(int port, string method, string path,
        string? body = null, int timeoutSeconds = 20)
    {
        using var client = new TcpClient("127.0.0.1", port);
        using var stream = client.GetStream();
        var sb = new StringBuilder();
        sb.Append($"{method} {path} HTTP/1.1\r\nHost: 127.0.0.1\r\n");
        sb.Append($"Authorization: Bearer {Token}\r\n");
        if (body != null)
        {
            sb.Append("Content-Type: application/json\r\n");
            sb.Append($"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n");
        }
        sb.Append("\r\n");
        if (body != null) sb.Append(body);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(sb.ToString()));

        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            int n;
            while ((n = await stream.ReadAsync(buf, cts.Token)) > 0) ms.Write(buf, 0, n);
        }
        catch (OperationCanceledException) { return (-1, "client timeout"); }
        var raw = Encoding.UTF8.GetString(ms.ToArray());
        var line1 = raw.Split("\r\n")[0];
        int status = int.TryParse(line1.Split(' ').ElementAtOrDefault(1), out var s) ? s : -1;
        var bodyStart = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return (status, bodyStart < 0 ? "" : raw[(bodyStart + 4)..]);
    }

    private Task<(int status, string body)> Call(string method, string path, string? body = null)
        => CallPort(_port, method, path, body);

    private static JsonElement Json(string body) => JsonDocument.Parse(body).RootElement.Clone();

    private static LeaseGpuDevice Device(long totalMb, long? usedMb, int index = 0)
        => new(index, "RTX Test", totalMb * 1024L * 1024L, usedMb is { } u ? u * 1024L * 1024L : null);

    [Fact]
    public async Task Plan_ExposesAdmission_AndRejectsCpuOverCommit()
    {
        var (s1, b1) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":4,"requester":"a","cpuPercent":70}""");
        Assert.Equal(200, s1);
        var lease = Json(b1);
        Assert.Equal(70, lease.GetProperty("cpuPercent").GetInt32());
        Assert.Equal("project", lease.GetProperty("domain").GetString());

        var (s2, b2) = await Call("POST", "/api/plan",
            """{"targetAvailableGb":4,"requester":"b","cpuPercent":40}""");
        Assert.Equal(200, s2);
        var plan = Json(b2);
        Assert.False(plan.GetProperty("feasible").GetBoolean());
        Assert.True(plan.GetProperty("memoryFeasible").GetBoolean());
        var admission = plan.GetProperty("admission");
        Assert.False(admission.GetProperty("ok").GetBoolean());
        Assert.Equal("cpu_exceeded", admission.GetProperty("code").GetString());
        var cpu = admission.GetProperty("cpu");
        Assert.Equal(70, cpu.GetProperty("committedBeforePercent").GetInt32());
        Assert.Equal(40, cpu.GetProperty("requestedPercent").GetInt32());
        Assert.Equal(110, cpu.GetProperty("committedAfterPercent").GetInt32());
        Assert.True(cpu.GetProperty("exceeded").GetBoolean());

        var (s3, b3) = await Call("POST", "/api/plan",
            """{"targetAvailableGb":4,"requester":"b","cpuPercent":30}""");
        Assert.Equal(200, s3);
        var okPlan = Json(b3);
        Assert.True(okPlan.GetProperty("feasible").GetBoolean());
        Assert.True(okPlan.GetProperty("admission").GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Lease_ValidatesFields_AndRejectsCpuOverLimit_WithAdmission()
    {
        var (s0, b0) = await Call("POST", "/api/lease", """{"targetAvailableGb":1,"cpuPercent":0}""");
        Assert.Equal(400, s0);
        Assert.Equal("invalid_cpu_percent", Json(b0).GetProperty("error").GetString());

        var (sd, bd) = await Call("POST", "/api/lease", """{"targetAvailableGb":1,"domain":"bogus"}""");
        Assert.Equal(400, sd);
        Assert.Equal("invalid_domain", Json(bd).GetProperty("error").GetString());

        var (sm, bm) = await Call("POST", "/api/lease", """{"targetAvailableGb":1,"gpuMode":"exclusive"}""");
        Assert.Equal(400, sm);
        Assert.Equal("gpu_vram_mb_required", Json(bm).GetProperty("error").GetString());

        var (s1, b1) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":1,"requester":"a","cpuPercent":80}""");
        Assert.Equal(200, s1);
        var id = Json(b1).GetProperty("id").GetString()!;

        var (s2, b2) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":1,"requester":"b","cpuPercent":30}""");
        Assert.Equal(409, s2);
        Assert.Equal("cpu_exceeded", Json(b2).GetProperty("error").GetString());
        Assert.Equal("cpu_exceeded",
            Json(b2).GetProperty("admission").GetProperty("code").GetString());

        var (s3, _) = await Call("DELETE", "/api/lease/" + id);
        Assert.Equal(200, s3);
        var (s4, _) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":1,"requester":"b","cpuPercent":30}""");
        Assert.Equal(200, s4);
    }

    [Fact]
    public async Task Gpu_SharedSameProjectMax_Exclusive_AndFailClosed()
    {
        var devices = new List<LeaseGpuDevice> { Device(16384, 0) };
        _manager.GpuDevicesProvider = () => devices;

        var (s1, b1) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":1,"requester":"a","project":"videoai","gpuVramMb":4096}""");
        Assert.Equal(200, s1);
        var l1 = Json(b1);
        Assert.Equal(0, l1.GetProperty("gpuIndex").GetInt32());
        Assert.Equal("shared", l1.GetProperty("gpuMode").GetString());
        Assert.Equal(4096, l1.GetProperty("gpuVramMb").GetInt32());

        // Same project: committed by project max (4096), not sum.
        var (s2, _) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":1,"requester":"a","project":"videoai","gpuVramMb":4096}""");
        Assert.Equal(200, s2);

        // Plan sees GPU admission rejection too.
        var (sp, bp) = await Call("POST", "/api/plan",
            """{"targetAvailableGb":1,"requester":"x","project":"other","gpuVramMb":12000}""");
        Assert.Equal(200, sp);
        var plan = Json(bp);
        Assert.False(plan.GetProperty("feasible").GetBoolean());
        Assert.Equal("gpu_exceeded", plan.GetProperty("admission").GetProperty("code").GetString());

        var (s3, b3) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":1,"requester":"x","project":"other","gpuVramMb":12000}""");
        Assert.Equal(409, s3);
        Assert.Equal("gpu_exceeded", Json(b3).GetProperty("error").GetString());

        var (s4, _) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":1,"requester":"x","project":"other","gpuVramMb":4096}""");
        Assert.Equal(200, s4);

        // Exclusive cross-project conflicts with existing shared leases of other projects.
        var (s5, b5) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":1,"requester":"z","project":"third","gpuVramMb":1024,"gpuMode":"exclusive"}""");
        Assert.Equal(409, s5);
        Assert.Equal("gpu_exclusive_conflict", Json(b5).GetProperty("error").GetString());

        // Fail-closed when probe unavailable / usage unknown / multi-GPU without index.
        var m2 = new LeaseManager();
        var api2 = StartCustom(m2);
        m2.RestoreHook = Restore;
        int port2 = api2.BoundPort;
        var (f0, fb0) = await CallPort(port2, "POST", "/api/lease",
            """{"targetAvailableGb":1,"gpuVramMb":1024}""");
        Assert.Equal(409, f0);
        Assert.Equal("gpu_unavailable", Json(fb0).GetProperty("error").GetString());

        m2.GpuDevicesProvider = () => new List<LeaseGpuDevice> { Device(8192, null) };
        var (f1, fb1) = await CallPort(port2, "POST", "/api/lease",
            """{"targetAvailableGb":1,"gpuVramMb":1024}""");
        Assert.Equal(409, f1);
        Assert.Equal("gpu_usage_unavailable", Json(fb1).GetProperty("error").GetString());

        m2.GpuDevicesProvider = () => new List<LeaseGpuDevice> { Device(8192, 0, 0), Device(8192, 0, 1) };
        var (f2, fb2) = await CallPort(port2, "POST", "/api/lease",
            """{"targetAvailableGb":1,"gpuVramMb":1024}""");
        Assert.Equal(409, f2);
        Assert.Equal("gpu_index_required", Json(fb2).GetProperty("error").GetString());
    }

    [Fact]
    public async Task ServiceLease_ObserveOnly_NotBudgeted_RequiresPid()
    {
        var (s0, b0) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":1,"project":"budgeted","service":true}""");
        Assert.Equal(400, s0);
        Assert.Equal("service_requires_pid", Json(b0).GetProperty("error").GetString());

        var (s1, b1) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":8,"requester":"svc","project":"budgeted","service":true,"requesterPid":4242,"cpuPercent":20}""");
        Assert.Equal(200, s1);
        var svc = Json(b1);
        Assert.Equal("active", svc.GetProperty("state").GetString());
        Assert.True(svc.GetProperty("service").GetBoolean());
        Assert.True(svc.GetProperty("autoRenew").GetBoolean());
        Assert.Equal("observe-only", svc.GetProperty("relief").GetProperty("action").GetString());
        Assert.Equal("service-attach", svc.GetProperty("relief").GetProperty("observeReason").GetString());
        Assert.Equal("project", svc.GetProperty("domain").GetString());

        // Service lease does not count against the 8 GB project budget.
        var (s2, b2) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":8,"requester":"job","project":"budgeted"}""");
        Assert.Equal(200, s2);
        Assert.Equal("budgeted", Json(b2).GetProperty("project").GetString());

        var (ss, sb) = await Call("GET", "/api/status");
        Assert.Equal(200, ss);
        var caps = Json(sb).GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()).ToList();
        foreach (var cap in new[] { "lease.domains", "lease.resources", "lease.service" })
            Assert.Contains(cap, caps);
    }

    [Fact]
    public async Task ShadowsEndpoint_503WithoutProvider_And200WithProvider()
    {
        var (s0, b0) = await Call("GET", "/api/shadows");
        Assert.Equal(503, s0);
        Assert.Equal("shadows_unavailable", Json(b0).GetProperty("error").GetString());
        var (st0, sb0) = await Call("GET", "/api/status");
        Assert.Equal(200, st0);
        Assert.DoesNotContain("lease.shadows",
            Json(sb0).GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()));

        var m2 = new LeaseManager();
        var shadow = new ShadowLease
        {
            Id = "shadow-project-demo", Kind = "project", Target = "demo", Domain = ResourceDomain.Project,
            Project = "demo", BudgetMb = 1024, WorkingSetBytes = 512L * 1048576L, Priority = 55,
            Advice = "watch", Ratio = 0.5
        };
        var api2 = StartCustom(m2, shadows: () => new List<ShadowLease> { shadow });
        var (s1, b1) = await CallPort(api2.BoundPort, "GET", "/api/shadows");
        Assert.Equal(200, s1);
        var body = Json(b1);
        Assert.Equal(1, body.GetProperty("count").GetInt32());
        Assert.Equal("shadow-project-demo", body.GetProperty("shadows")[0].GetProperty("id").GetString());
        Assert.Equal(55, body.GetProperty("shadows")[0].GetProperty("priority").GetInt32());
        Assert.True(body.TryGetProperty("yieldSuggestions", out _));

        var (_, sb1) = await CallPort(api2.BoundPort, "GET", "/api/status");
        Assert.Contains("lease.shadows",
            Json(sb1).GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task PriorityResolver_AppliesOnlyWhenMissing_ExplicitWins()
    {
        var m2 = new LeaseManager();
        var api2 = StartCustom(m2, priority: req => req.Project == "demo" ? 77 : null);
        m2.RestoreHook = Restore;
        int port = api2.BoundPort;

        var (s1, b1) = await CallPort(port, "POST", "/api/lease",
            """{"targetAvailableGb":2,"requester":"a","project":"demo"}""");
        Assert.Equal(200, s1);
        Assert.Equal(77, Json(b1).GetProperty("priority").GetInt32());

        var (s2, b2) = await CallPort(port, "POST", "/api/lease",
            """{"targetAvailableGb":2,"requester":"b","project":"demo","priority":50}""");
        Assert.Equal(200, s2);
        Assert.Equal(50, Json(b2).GetProperty("priority").GetInt32());
    }

    [Fact]
    public async Task EvidenceLedgerEvents_ExposeDomainAndResourceFields()
    {
        var (s1, b1) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":2,"requester":"evt","domain":"third_party","cpuPercent":30,"maxMemoryMb":512,"autoRenew":true}""");
        Assert.Equal(200, s1);
        var id = Json(b1).GetProperty("id").GetString()!;

        var (se, be) = await Call("GET", $"/api/lease/{id}/evidence");
        Assert.Equal(200, se);
        var live = Json(be);
        Assert.Equal("third_party", live.GetProperty("domain").GetString());
        Assert.Equal(30, live.GetProperty("cpuPercent").GetInt32());
        Assert.Equal(512, live.GetProperty("maxMemoryMb").GetInt32());
        Assert.True(live.GetProperty("autoRenew").GetBoolean());
        Assert.False(live.GetProperty("service").GetBoolean());

        var (sr, _) = await Call("DELETE", "/api/lease/" + id);
        Assert.Equal(200, sr);

        var (sl, bl) = await Call("GET", "/api/leases/ledger?limit=5");
        Assert.Equal(200, sl);
        var entry = Json(bl).GetProperty("entries")[0];
        Assert.Equal("third_party", entry.GetProperty("domain").GetString());
        Assert.Equal(30, entry.GetProperty("cpuPercent").GetInt32());
        Assert.Equal(512, entry.GetProperty("maxMemoryMb").GetInt32());
        Assert.True(entry.GetProperty("autoRenew").GetBoolean());

        var (sv, bv) = await Call("GET", "/api/events?types=lease.started");
        Assert.Equal(200, sv);
        var ev = Json(bv).GetProperty("events")[0];
        Assert.Equal("third_party", ev.GetProperty("domain").GetString());
        Assert.Equal(30, ev.GetProperty("cpuPercent").GetInt32());
        Assert.Equal(512, ev.GetProperty("maxMemoryMb").GetInt32());
        Assert.True(ev.GetProperty("autoRenew").GetBoolean());
    }
}
