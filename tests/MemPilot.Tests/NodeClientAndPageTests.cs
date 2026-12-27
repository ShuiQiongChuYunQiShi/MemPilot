using System.Net;
using System.Net.Http;
using System.Text;
using MemPilot.Localization;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.81.0：算力节点 HTTP 客户端（fake handler，无真实网络）。</summary>
public class NodeApiClientTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest;
        public string? LastBody;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Response = "{}";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastRequest = request;
            if (request.Content != null) LastBody = await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(Response, Encoding.UTF8, "application/json")
            };
        }
    }

    [Fact]
    public async Task Get_SendsBearerToken_AndParsesJson()
    {
        var handler = new FakeHandler { Response = """{"ok":true,"version":"1.2.3","readOnly":false}""" };
        var api = new NodeApiClient("192.168.3.160:52718", "tok", new HttpClient(handler));
        Assert.Equal("http://192.168.3.160:52718", api.Endpoint);

        var r = await api.GetAsync("/api/node/health");
        Assert.True(r.Ok);
        Assert.Equal("http://192.168.3.160:52718/api/node/health", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("Bearer tok", handler.LastRequest.Headers.Authorization!.ToString());
        var dto = NodeApiClient.Deserialize<NodeStatusResponse>(r.Body);
        Assert.NotNull(dto);
        Assert.Equal("1.2.3", dto!.Version);
    }

    [Fact]
    public async Task Post_SendsJsonBody_AndParsesAction()
    {
        var handler = new FakeHandler { Response = """{"schemaVersion":1,"action":"freeze","group":"low","results":[]}""" };
        var api = new NodeApiClient("http://127.0.0.1:52718", "t", new HttpClient(handler));
        var r = await api.PostAsync("/api/node/freeze", """{"group":"low"}""");
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("""{"group":"low"}""", handler.LastBody);
        Assert.Equal("freeze", NodeApiClient.Deserialize<NodeActionResponse>(r.Body)!.Action);
    }

    [Fact]
    public async Task ErrorStatus_IsReturnedWithExplain()
    {
        var handler = new FakeHandler { Status = HttpStatusCode.Unauthorized, Response = """{"error":"unauthorized"}""" };
        var api = new NodeApiClient("http://127.0.0.1:1", "", new HttpClient(handler));
        var r = await api.GetAsync("/api/node/status");
        Assert.False(r.Ok);
        Assert.Equal(401, r.Status);
        Assert.Contains("Unauthorized", NodeApiClient.ExplainStatic(r));
    }

    [Fact]
    public async Task EmptyEndpoint_ReturnsStatus0_WithoutNetwork()
    {
        var api = new NodeApiClient("", null, new HttpClient(new FakeHandler()));
        var r = await api.GetAsync("/api/node/status");
        Assert.Equal(0, r.Status);
        Assert.Contains("not configured", r.Body);
    }

    [Fact]
    public void ValidateEndpoint_AllowsHttpsAnywhere_HttpOnlyLoopbackOrPrivate()
    {
        Assert.Null(NodeApiClient.ValidateEndpoint("https://example.com"));
        Assert.Null(NodeApiClient.ValidateEndpoint("http://127.0.0.1:52718"));
        Assert.Null(NodeApiClient.ValidateEndpoint("http://192.168.3.160:52718"));
        Assert.Null(NodeApiClient.ValidateEndpoint("http://10.0.0.5:1"));
        Assert.Null(NodeApiClient.ValidateEndpoint("http://172.20.1.1"));
        Assert.NotNull(NodeApiClient.ValidateEndpoint("http://example.com"));
        Assert.NotNull(NodeApiClient.ValidateEndpoint("http://8.8.8.8"));
        Assert.NotNull(NodeApiClient.ValidateEndpoint(""));
        Assert.Equal("endpoint is empty", NodeApiClient.ValidateEndpoint(null));
    }
}

/// <summary>v0.81.0：算力节点页 ViewModel（Fake INodeApi，不联网）。</summary>
[Collection("Localization")]
public class NodePageTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-page-" + Guid.NewGuid().ToString("N"));
    private readonly ConfigStore _store;
    private readonly AuditLogger _audit;
    private readonly FeedbackStore _feedback;

    public NodePageTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new ConfigStore(_dir);
        _audit = new AuditLogger(_dir);
        _feedback = new FeedbackStore(_dir);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeNodeApi : INodeApi
    {
        public string Endpoint => "http://127.0.0.1:52718";
        public bool HasToken => false;
        public string StatusJson = """{"schemaVersion":1,"version":"1.2.3","readOnly":false,"status":{"schemaVersion":1,"supported":true,"scopes":[]},"policy":{"schemaVersion":1,"autoFreeze":false,"minAvailableMb":2048,"hysteresisMb":512,"maxFrozenMinutes":10,"maxFreezePerTick":2,"groups":{}}}""";
        public string SessionsJson = """{"schemaVersion":1,"count":0,"sessions":[]}""";
        public string HistoryJson = """{"schemaVersion":1,"count":0,"snapshots":[]}""";
        public string EventsJson = """{"schemaVersion":1,"count":0,"events":[]}""";
        public string HealthJson = """{"schemaVersion":1,"ok":true,"version":"1.2.3","readOnly":false,"nodeStatus":"ok","uptimeSeconds":3600,"daemon":{"present":true,"running":true,"stale":false,"degraded":false,"processAlive":true,"pid":4321,"version":"0.95.0","intervalSeconds":5,"consecutiveErrors":0,"uncleanRestarts":1,"ageSeconds":2,"ticks":100,"staleThresholdSeconds":30}}""";
        public string JobsJson = """{"schemaVersion":1,"count":0,"jobs":[]}""";
        public int JobsStatus = 200;
        // v0.97.0：旧节点没有 /api/node/meta（404）；默认按旧节点降级（不启用远程取消，冻结/解冻按 readOnly）。
        public string MetaJson = """{"error":"not_found"}""";
        public int MetaStatus = 404;
        public List<(string Path, string Json)> Posts = new();
        public int GetCount;

        public Task<NodeApiClient.Result> GetAsync(string path, CancellationToken ct = default)
        {
            GetCount++;
            if (path.Contains("meta"))
                return Task.FromResult(new NodeApiClient.Result(MetaStatus, MetaJson));
            if (path.Contains("jobs"))
                return Task.FromResult(new NodeApiClient.Result(JobsStatus, JobsJson));
            var body = path.Contains("sessions") ? SessionsJson
                : path.Contains("history") ? HistoryJson
                : path.Contains("health") ? HealthJson
                : path.Contains("events") ? EventsJson
                : StatusJson;
            return Task.FromResult(new NodeApiClient.Result(200, body));
        }

        public Task<NodeApiClient.Result> PostAsync(string path, string json, CancellationToken ct = default)
        {
            Posts.Add((path, json));
            return Task.FromResult(new NodeApiClient.Result(200, """{"schemaVersion":1,"action":"freeze","results":[]}"""));
        }
    }

    private MainViewModel NewVm()
        => new(_store, _audit, _feedback, backgroundScan: false);

    [Fact]
    public async Task Unconfigured_DoesNotCallApi_AndShowsHint()
    {
        var vm = NewVm();
        var fake = new FakeNodeApi();
        vm.SetNodeApiForTests(fake);

        await vm.RefreshNodePageAsync(force: true);
        Assert.Equal(0, fake.GetCount);
        Assert.False(vm.NodeConfigured);
        Assert.False(string.IsNullOrWhiteSpace(vm.NodeStatusText));
    }

    [Fact]
    public async Task Refresh_WithFakeApi_PopulatesRowsTrendAndSummaries()
    {
        _store.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        var vm = NewVm();
        var fake = new FakeNodeApi
        {
            StatusJson = """
                {"schemaVersion":1,"version":"1.2.3","readOnly":false,
                 "status":{"schemaVersion":1,"supported":true,"slice":"mempilot.slice",
                   "host":{"memAvailableBytes":1073741824,"memTotalBytes":4294967296},
                   "sliceMemoryCurrentBytes":123,"sliceMemoryPeakBytes":456,
                   "scopes":[{"unit":"mempilot-low-20261222130000-111-abcd1234.scope","memoryCurrentBytes":1000,"frozen":true,"pidsCurrent":2,"group":"low","priority":2}]},
                 "policy":{"schemaVersion":1,"autoFreeze":false,"minAvailableMb":2048,"hysteresisMb":512,"maxFrozenMinutes":10,"maxFreezePerTick":2,
                   "groups":{"low":{"name":"low","priority":2,"freezable":true}}}}
                """,
            SessionsJson = """{"schemaVersion":1,"count":1,"sessions":[{"id":"s1","unit":"mempilot-low-20261222130000-111-abcd1234.scope","startUtc":"2026-12-22T05:00:00Z","endUtc":"2026-12-22T05:00:01Z","durationMs":1000,"exitCode":0,"peakMemoryBytes":800,"policyGroup":"low"}]}""",
            HistoryJson = """{"schemaVersion":1,"count":2,"snapshots":[{"t":"2026-12-22T05:00:00Z","sliceMemoryCurrentBytes":100},{"t":"2026-12-22T05:01:00Z","sliceMemoryCurrentBytes":200}]}""",
            EventsJson = """{"schemaVersion":1,"count":1,"events":[{"t":"2026-12-22T05:00:00Z","action":"freeze","unit":"u.scope","group":"low","reason":"memory pressure","result":"ok"}]}"""
        };
        vm.SetNodeApiForTests(fake);

        await vm.RefreshNodePageAsync(force: true);

        Assert.True(vm.NodeConfigured);
        var row = Assert.Single(vm.NodeScopeRows);
        Assert.Equal("low", row.Group);
        Assert.Equal("2", row.PriorityText);
        Assert.True(row.Frozen);
        Assert.False(string.IsNullOrWhiteSpace(row.ActionText));
        Assert.Single(vm.NodeSessionRows);
        Assert.Single(vm.NodeEventRows);
        Assert.True(vm.HasNodeTrend);
        Assert.Equal(2, vm.NodeTrendPoints.Count);
        Assert.True(vm.NodeTrendPoints.IsFrozen);
        Assert.False(string.IsNullOrWhiteSpace(vm.NodeSummaryText));
        Assert.False(string.IsNullOrWhiteSpace(vm.NodePolicyText));
    }

    private static string StatusWithScope(string unit, bool frozen, long memory) => $$"""
        {"schemaVersion":1,"version":"test","readOnly":false,
         "status":{"schemaVersion":1,"supported":true,"host":{},
           "scopes":[{"unit":"{{unit}}","memoryCurrentBytes":{{memory}},"frozen":{{(frozen ? "true" : "false")}},"group":"low","priority":2}]},
         "policy":{"schemaVersion":1,"autoFreeze":false,"minAvailableMb":2048,"hysteresisMb":512,
           "maxFrozenMinutes":10,"maxFreezePerTick":2,"groups":{"low":{"name":"low","priority":2,"freezable":true} } } }
        """;

    [Fact]
    public async Task Refresh_ReusesScopeRowObject_SoButtonClicksSurvive()
    {
        _store.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        var vm = NewVm();
        const string unit = "mempilot-low-20261222130000-111-abcd1234.scope";
        var fake = new FakeNodeApi { StatusJson = StatusWithScope(unit, frozen: false, memory: 1000) };
        vm.SetNodeApiForTests(fake);

        await vm.RefreshNodePageAsync(force: true);
        var first = Assert.Single(vm.NodeScopeRows);
        Assert.False(first.Frozen);

        fake.StatusJson = StatusWithScope(unit, frozen: true, memory: 2000);
        await vm.RefreshNodePageAsync(force: true);
        var second = Assert.Single(vm.NodeScopeRows);

        Assert.Same(first, second);   // 行对象身份保持（按钮 Click 不会丢）
        Assert.True(second.Frozen);
        Assert.Equal(MainViewModel.FmtBytes(2000), second.MemoryText);
    }

    [Fact]
    public async Task Actions_PostFreezeAndUnfreeze()
    {
        _store.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        var vm = NewVm();
        var fake = new FakeNodeApi();
        vm.SetNodeApiForTests(fake);

        await vm.FreezeNodeGroupAsync("low");
        Assert.Single(fake.Posts);
        Assert.Equal("/api/node/freeze", fake.Posts[0].Path);
        Assert.Contains("\"group\":\"low\"", fake.Posts[0].Json);

        await vm.UnfreezeNodeGroupAsync("low");
        Assert.Equal(2, fake.Posts.Count);
        Assert.Equal("/api/node/unfreeze", fake.Posts[1].Path);
    }

    // ---------- v0.88.0（R23-13）：1 点趋势与失败清旧行 ----------

    [Fact]
    public async Task Refresh_OneHistoryPoint_StillHasTrend()
    {
        _store.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        var vm = NewVm();
        var fake = new FakeNodeApi
        {
            HistoryJson = """{"schemaVersion":1,"count":1,"snapshots":[{"t":"2026-12-22T05:00:00Z","sliceMemoryCurrentBytes":100}]}"""
        };
        vm.SetNodeApiForTests(fake);

        await vm.RefreshNodePageAsync(force: true);

        Assert.True(vm.HasNodeTrend);
        Assert.Equal(2, vm.NodeTrendPoints.Count);   // 单点画成水平线
    }

    [Fact]
    public async Task Refresh_Failure_ClearsOldRowsAndDisablesWrites()
    {
        _store.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        var vm = NewVm();
        var fake = new FakeNodeApi
        {
            JobsJson = """{"schemaVersion":1,"count":1,"jobs":[{"id":"jobOld","unit":"mempilot-x.service","status":"running","createdUtc":"2026-12-26T04:00:00Z"}]}"""
        };
        vm.SetNodeApiForTests(fake);
        await vm.RefreshNodePageAsync(force: true);
        Assert.True(vm.NodeConfigured);
        Assert.False(string.IsNullOrWhiteSpace(vm.NodeHealthText));
        Assert.Single(vm.NodeJobRows);

        fake.StatusJson = "not-json";
        await vm.RefreshNodePageAsync(force: true);

        Assert.False(vm.NodeCanWrite);
        Assert.Empty(vm.NodeScopeRows);
        Assert.Empty(vm.NodeSessionRows);
        Assert.Empty(vm.NodeEventRows);
        Assert.Empty(vm.NodeJobRows);
        Assert.False(vm.HasNodeTrend);
        // v0.95.0：失败/过期时健康文案一并清空，不展示旧健康状态
        Assert.Equal("", vm.NodeHealthText);
        Assert.Equal("", vm.NodeHealthDetailText);
        // 测试环境未加载本地化字典（Localization 集合之外），UiStrings 回退键名——按键断言。
        Assert.Contains("Node_Stale", vm.NodeStatusText);
    }

    // ---------- v0.95.0：节点页健康状态 ----------

    private sealed class ResetResolver : IDisposable
    {
        public void Dispose() => UiStrings.ResetForTests();
    }

    /// <summary>给健康文案一个确定模板的解析器（默认测试环境无字典，F 会原样返回键名）。</summary>
    private static IDisposable UseHealthTemplates()
    {
        UiStrings.Resolver = k => k switch
        {
            "Node_HealthOk" => "ok",
            "Node_HealthDegraded" => "degraded",
            "Node_HealthDown" => "down",
            "Node_HealthUnavailable" => "unavailable",
            "Node_HealthNoDaemon" => "no-daemon",
            "Node_HealthDetail" => "pid {0} age {1} uptime {2} interval {3} errors {4} unclean {5}",
            "Node_HealthLastError" => "last={0}",
            "Node_HealthConfigError" => "config={0}",
            _ => null
        };
        return new ResetResolver();
    }

    [Fact]
    public async Task Refresh_PopulatesHealthTexts_FromHealthEndpoint()
    {
        using var _ = UseHealthTemplates();
        _store.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        var vm = NewVm();
        var fake = new FakeNodeApi();
        vm.SetNodeApiForTests(fake);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal("ok", vm.NodeHealthText);
        Assert.Contains("pid 4321", vm.NodeHealthDetailText);
        Assert.Contains("age 2", vm.NodeHealthDetailText);
        Assert.Contains("uptime 1h 0m", vm.NodeHealthDetailText);
        Assert.Contains("interval 5", vm.NodeHealthDetailText);
        Assert.Contains("errors 0", vm.NodeHealthDetailText);
        Assert.Contains("unclean 1", vm.NodeHealthDetailText);
    }

    [Fact]
    public async Task Refresh_OldNodeWithoutHealthDaemon_ShowsUnavailable_ButKeepsOtherData()
    {
        using var _ = UseHealthTemplates();
        _store.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        var vm = NewVm();
        var fake = new FakeNodeApi
        {
            HealthJson = """{"schemaVersion":1,"ok":true,"version":"1.2.3","readOnly":false}"""
        };
        vm.SetNodeApiForTests(fake);

        await vm.RefreshNodePageAsync(force: true);

        Assert.True(vm.NodeConfigured);
        Assert.Equal("unavailable", vm.NodeHealthText);
        Assert.Equal("", vm.NodeHealthDetailText);
        Assert.False(string.IsNullOrWhiteSpace(vm.NodeSummaryText));
    }

    [Fact]
    public async Task Refresh_StaleOrDegradedHealth_ShowsMatchingStatusAndErrors()
    {
        using var _ = UseHealthTemplates();
        _store.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        var vm = NewVm();
        var fake = new FakeNodeApi
        {
            HealthJson = """{"schemaVersion":1,"ok":true,"version":"1.2.3","readOnly":false,"nodeStatus":"degraded","uptimeSeconds":60,"daemon":{"present":true,"running":true,"stale":false,"degraded":true,"processAlive":true,"pid":99,"intervalSeconds":5,"consecutiveErrors":3,"uncleanRestarts":0,"ageSeconds":1,"lastError":"sample: boom","configError":"policy.json invalid"}}"""
        };
        vm.SetNodeApiForTests(fake);
        await vm.RefreshNodePageAsync(force: true);
        Assert.Equal("degraded", vm.NodeHealthText);
        Assert.Contains("last=sample: boom", vm.NodeHealthDetailText);
        Assert.Contains("config=policy.json invalid", vm.NodeHealthDetailText);

        fake.HealthJson = """{"schemaVersion":1,"ok":true,"version":"1.2.3","readOnly":false,"nodeStatus":"down","uptimeSeconds":60,"daemon":{"present":true,"running":false,"stale":true,"degraded":false,"processAlive":false,"pid":99,"intervalSeconds":5,"consecutiveErrors":0,"uncleanRestarts":2,"ageSeconds":95,"staleThresholdSeconds":30}}""";
        await vm.RefreshNodePageAsync(force: true);
        Assert.Equal("down", vm.NodeHealthText);
        Assert.Contains("pid 99", vm.NodeHealthDetailText);
        Assert.Contains("age 95", vm.NodeHealthDetailText);
    }

    [Fact]
    public void BuildNodeHealthTexts_NoDaemon_AndUptimeFormatter()
    {
        using var _ = UseHealthTemplates();
        var noHeartbeat = MainViewModel.BuildNodeHealthTexts(new NodeHealthResponse
        {
            NodeStatus = "down",
            Daemon = new NodeDaemonHealthInfo { Present = false, Running = false, Stale = true }
        });
        Assert.Equal("down", noHeartbeat.Text);
        Assert.Equal("no-daemon", noHeartbeat.Detail);

        Assert.Equal("-", MainViewModel.FormatNodeUptime(null));
        Assert.Equal("-", MainViewModel.FormatNodeUptime(-1));
        Assert.Equal("59s", MainViewModel.FormatNodeUptime(59));
        Assert.Equal("1m 0s", MainViewModel.FormatNodeUptime(60));
        Assert.Equal("2m 5s", MainViewModel.FormatNodeUptime(125));
        Assert.Equal("1h 0m", MainViewModel.FormatNodeUptime(3600));
        Assert.Equal("2h 3m", MainViewModel.FormatNodeUptime(7380));
    }

    [Fact]
    public void FmtBytes_FormatsUnitsAndNull()
    {
        Assert.Equal("-", MainViewModel.FmtBytes(null));
        Assert.Equal("512 B", MainViewModel.FmtBytes(512));
        Assert.Equal("1.0 KB", MainViewModel.FmtBytes(1024));
        Assert.Equal("1.0 MB", MainViewModel.FmtBytes(1024 * 1024));
    }

    // ---------- v0.96.0：节点页后台任务列表 ----------

    [Fact]
    public async Task Refresh_PopulatesJobRows_AndOldNodeWithoutJobsEndpoint_ShowsEmptyJobs()
    {
        _store.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        var vm = NewVm();
        var fake = new FakeNodeApi
        {
            JobsJson = """
                {"schemaVersion":1,"count":2,"jobs":[
                  {"id":"jobA","project":"demo","label":"smoke","unit":"mempilot-low-20261226120000-1-abcdef12.service","policyGroup":"low","priority":2,"status":"running","createdUtc":"2026-12-26T04:00:00Z","peakMemoryBytes":1234},
                  {"id":"jobB","project":"demo","unit":"mempilot-low-20261226120005-1-abcdef13.service","policyGroup":"low","priority":2,"status":"succeeded","createdUtc":"2026-12-26T04:00:05Z","durationMs":2000,"exitCode":0,"peakMemoryBytes":800}
                ]}
                """
        };
        vm.SetNodeApiForTests(fake);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal(2, vm.NodeJobRows.Count);
        var first = vm.NodeJobRows[0];
        Assert.Equal("jobA", first.Id);
        Assert.Equal("running", first.StatusText);
        Assert.Equal("low", first.GroupText);
        Assert.Equal("demo/smoke", first.WhoText);
        Assert.Equal("-", first.ExitText);
        Assert.Equal("-", first.DurationText);
        Assert.Equal("1.2 KB", first.PeakText);
        Assert.Equal("mempilot-low-20261226120000-1-abcdef12.service", first.Unit);
        Assert.False(string.IsNullOrWhiteSpace(first.TimeText));

        var second = vm.NodeJobRows[1];
        Assert.Equal("succeeded", second.StatusText);
        Assert.Equal("0", second.ExitText);
        Assert.Equal("2000 ms", second.DurationText);
        Assert.Equal("800 B", second.PeakText);

        // 旧节点：/api/node/jobs 返回 404 → 任务列表为空，但其它区域仍可用
        fake.JobsStatus = 404;
        fake.JobsJson = """{"error":"not_found"}""";
        await vm.RefreshNodePageAsync(force: true);
        Assert.True(vm.NodeConfigured);
        Assert.Empty(vm.NodeJobRows);
        Assert.False(string.IsNullOrWhiteSpace(vm.NodeSummaryText));
    }
}
