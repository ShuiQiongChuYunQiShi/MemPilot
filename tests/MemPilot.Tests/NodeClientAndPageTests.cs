using System.Net;
using System.Net.Http;
using System.Text;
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
        public List<(string Path, string Json)> Posts = new();
        public int GetCount;

        public Task<NodeApiClient.Result> GetAsync(string path, CancellationToken ct = default)
        {
            GetCount++;
            var body = path.Contains("sessions") ? SessionsJson
                : path.Contains("history") ? HistoryJson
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
        var fake = new FakeNodeApi();
        vm.SetNodeApiForTests(fake);
        await vm.RefreshNodePageAsync(force: true);
        Assert.True(vm.NodeConfigured);

        fake.StatusJson = "not-json";
        await vm.RefreshNodePageAsync(force: true);

        Assert.False(vm.NodeCanWrite);
        Assert.Empty(vm.NodeScopeRows);
        Assert.Empty(vm.NodeSessionRows);
        Assert.Empty(vm.NodeEventRows);
        Assert.False(vm.HasNodeTrend);
        // 测试环境未加载本地化字典（Localization 集合之外），UiStrings 回退键名——按键断言。
        Assert.Contains("Node_Stale", vm.NodeStatusText);
    }

    [Fact]
    public void FmtBytes_FormatsUnitsAndNull()
    {
        Assert.Equal("-", MainViewModel.FmtBytes(null));
        Assert.Equal("512 B", MainViewModel.FmtBytes(512));
        Assert.Equal("1.0 KB", MainViewModel.FmtBytes(1024));
        Assert.Equal("1.0 MB", MainViewModel.FmtBytes(1024 * 1024));
    }
}
