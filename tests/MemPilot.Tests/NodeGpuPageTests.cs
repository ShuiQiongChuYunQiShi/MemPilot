using System.Text.Json;
using MemPilot.Localization;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.98.0：节点页 GPU 卡片（当前快照、进程归属、不可用/旧节点降级、失败清空）。</summary>
[Collection("Localization")]
public class NodeGpuPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-gpu-page-" + Guid.NewGuid().ToString("N"));
    private readonly ConfigStore _store;
    private readonly AuditLogger _audit;
    private readonly FeedbackStore _feedback;

    public NodeGpuPageTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new ConfigStore(_dir);
        _audit = new AuditLogger(_dir);
        _feedback = new FeedbackStore(_dir);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeNodeApi : INodeApi
    {
        public string Endpoint => "http://127.0.0.1:52811";
        public bool HasToken => false;
        public Dictionary<string, (int Status, string Body)> Routes = new();
        public List<string> Gets = new();
        public int GetCount => Gets.Count;

        public void Set(string path, string body, int status = 200) => Routes[path] = (status, body);

        public Task<NodeApiClient.Result> GetAsync(string path, CancellationToken ct = default)
        {
            Gets.Add(path);
            var key = path.Split('?')[0];
            if (Routes.TryGetValue(key, out var r))
                return Task.FromResult(new NodeApiClient.Result(r.Status, r.Body));
            return Task.FromResult(new NodeApiClient.Result(404, "{\"error\":\"not_found\"}"));
        }

        public Task<NodeApiClient.Result> PostAsync(string path, string json, CancellationToken ct = default)
            => Task.FromResult(new NodeApiClient.Result(404, "{\"error\":\"not_found\"}"));
    }

    private sealed class GpuTemplates : IDisposable
    {
        public GpuTemplates()
        {
            UiStrings.Resolver = k => k switch
            {
                "Node_GpuSummary" => "S:{0}|{1}|{2}|{3}|{4}|{5}",
                "Node_GpuDeviceLine" => "D:{0}|{1}|{2}|{3}|{4}|{5}|{6}",
                "Node_GpuPower" => "P:{0}/{1}W",
                "Node_GpuProcesses" => "PR:{0}",
                "Node_GpuProcessItem" => "I:{0}|{1}|{2}|{3}",
                "Node_GpuNoProcesses" => "NOPROC",
                "Node_GpuUnavailable" => "U:{0}",
                "Node_GpuLegacy" => "LEGACY",
                "Node_GpuRequestFailed" => "BADRESP",
                "Node_GpuNoDevices" => "NODEV",
                "Node_GpuLeasesTitle" => "GL",
                "Node_GpuLeasesSummary" => "GLS:{0}",
                "Node_GpuLeasesEmpty" => "GLEMPTY",
                "Node_GpuLeasesLegacy" => "GLLEGACY",
                "Node_GpuLeasesUnavailable" => "GLU:{0}",
                "Node_GpuLeaseLine" => "GLL:{0}|{1}|{2}|{3}|{4}",
                _ => null
            };
        }
        public void Dispose() => UiStrings.ResetForTests();
    }

    private const string NodeId = "n-aaaaaaaaaaaaaaaa";

    private static string MetaJson(bool gpu = true) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        protocolVersion = 2,
        nodeId = NodeId,
        name = "node-a",
        version = "0.98.0",
        readOnly = false,
        capabilities = gpu
            ? new[] { "health", "status", "sessions", "jobs", "job-logs", "history", "policy", "policy-events", "gpu", "gpu-leases" }
            : new[] { "health", "status", "sessions", "jobs", "job-logs", "history", "policy", "policy-events" },
        writeCapabilities = new[] { "freeze", "unfreeze" },
        controllers = new[] { "cpu", "memory", "pids" },
        startedUtc = "2026-12-27T09:00:00Z",
        nowUtc = "2026-12-27T10:00:00Z"
    });

    private const string StatusJson =
        """{"schemaVersion":1,"version":"0.98.0","readOnly":false,"status":{"schemaVersion":1,"supported":true,"host":{},"scopes":[]},"policy":{"schemaVersion":1,"autoFreeze":false,"minAvailableMb":2048,"hysteresisMb":512,"maxFrozenMinutes":10,"maxFreezePerTick":2,"groups":{}}}""";

    private const string HealthJson =
        """{"schemaVersion":1,"ok":true,"version":"0.98.0","readOnly":false,"nodeStatus":"ok","uptimeSeconds":3600,"daemon":{"present":true,"running":true,"stale":false,"degraded":false,"processAlive":true,"pid":1,"intervalSeconds":5,"consecutiveErrors":0,"uncleanRestarts":0,"ageSeconds":2}}""";

    private const string GpuJson = """
        {"schemaVersion":1,"available":true,"tool":"nvidia-smi","vendor":"nvidia","t":"2026-12-27T10:00:00Z",
         "devices":[
           {"index":0,"name":"RTX 4090","uuid":"GPU-a","memoryTotalBytes":10485760,"memoryUsedBytes":4194304,"memoryFreeBytes":6291456,"utilizationGpuPercent":70,"utilizationMemoryPercent":30,"temperatureC":60,"powerDrawW":123.5,"powerLimitW":450},
           {"index":1,"name":"RTX 3060","uuid":"GPU-b","memoryTotalBytes":6291456,"memoryUsedBytes":2097152,"memoryFreeBytes":4194304,"utilizationGpuPercent":20,"temperatureC":45,"powerDrawW":50.0}
         ],
         "processes":[{"pid":1234,"gpuIndex":0,"gpuUuid":"GPU-a","usedMemoryBytes":2097152,"unit":"mempilot-low-20261227120000-1-aaaaaaaa.scope"}]}
        """;

    private (MainViewModel Vm, FakeNodeApi Fake) NewVm(bool gpuCapability = true)
    {
        var fake = new FakeNodeApi();
        fake.Set("/api/node/meta", MetaJson(gpuCapability));
        fake.Set("/api/node/status", StatusJson);
        fake.Set("/api/node/health", HealthJson);
        fake.Set("/api/node/sessions", """{"schemaVersion":1,"count":0,"sessions":[]}""");
        fake.Set("/api/node/history", """{"schemaVersion":1,"count":0,"snapshots":[]}""");
        fake.Set("/api/node/policy/events", """{"schemaVersion":1,"count":0,"events":[]}""");
        fake.Set("/api/node/jobs", """{"schemaVersion":1,"count":0,"jobs":[]}""");
        fake.Set("/api/node/gpu/leases", """{"schemaVersion":1,"count":0,"leases":[]}""");
        NodeRegistry.Upsert(_store.Config, new NodeApiNode
        {
            Id = "a", Name = "node-a", Endpoint = fake.Endpoint, Token = "",
            Enabled = true, AllowWrites = true, ExpectedNodeId = NodeId
        });
        var vm = new MainViewModel(_store, _audit, _feedback, backgroundScan: false);
        vm.SetNodeApiFactoryForTests(_ => fake);
        return (vm, fake);
    }

    [Fact]
    public async Task Refresh_WithGpuCapability_PopulatesGpuCard_FromGpuEndpoint()
    {
        using var _ = new GpuTemplates();
        var (vm, fake) = NewVm(gpuCapability: true);
        fake.Set("/api/node/gpu", GpuJson);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Contains("/api/node/gpu", fake.Gets);
        Assert.Equal("S:2|6.0 MB|16.0 MB|70|60|123.5 W", vm.NodeGpuSummaryText);
        Assert.Equal(2, vm.NodeGpuRows.Count);
        Assert.Equal("D:0|RTX 4090|4.0 MB|10.0 MB|70|60|P:123.5/450W", vm.NodeGpuRows[0].LineText);
        Assert.Equal("D:1|RTX 3060|2.0 MB|6.0 MB|20|45|50 W", vm.NodeGpuRows[1].LineText);
        Assert.Equal("PR:I:1234|0|2.0 MB|mempilot-low-20261227120000-1-aaaaaaaa.scope", vm.NodeGpuProcessText);
    }

    [Fact]
    public async Task Refresh_GpuAvailableFalse_ShowsUnavailable()
    {
        using var _ = new GpuTemplates();
        var (vm, fake) = NewVm(gpuCapability: true);
        fake.Set("/api/node/gpu", """{"schemaVersion":1,"available":false,"error":"nvidia-smi missing","devices":[],"processes":[]}""");

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal("U:nvidia-smi missing", vm.NodeGpuSummaryText);
        Assert.Empty(vm.NodeGpuRows);
        Assert.Equal("", vm.NodeGpuProcessText);
    }

    [Fact]
    public async Task Refresh_GpuRequestFailure_ShowsBadResponse_WithoutCrashing()
    {
        using var _ = new GpuTemplates();
        var (vm, fake) = NewVm(gpuCapability: true);
        fake.Set("/api/node/gpu", "boom", 500);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal("U:BADRESP", vm.NodeGpuSummaryText);
        Assert.Empty(vm.NodeGpuRows);
        Assert.True(vm.NodeConfigured);
    }

    [Fact]
    public async Task Refresh_LegacyNodeWithoutGpuCapability_ShowsLegacyAndSkipsGpuRequest()
    {
        using var _ = new GpuTemplates();
        var (vm, fake) = NewVm(gpuCapability: false);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal("LEGACY", vm.NodeGpuSummaryText);
        Assert.Empty(vm.NodeGpuRows);
        Assert.Equal("", vm.NodeGpuProcessText);
        Assert.DoesNotContain("/api/node/gpu", fake.Gets);
    }

    [Fact]
    public async Task Refresh_GpuNoComputeProcesses_ShowsNoProcesses()
    {
        using var _ = new GpuTemplates();
        var (vm, fake) = NewVm(gpuCapability: true);
        fake.Set("/api/node/gpu", """{"schemaVersion":1,"available":true,"tool":"nvidia-smi","vendor":"nvidia","devices":[{"index":0,"name":"RTX","memoryTotalBytes":2097152,"memoryUsedBytes":1048576,"utilizationGpuPercent":5,"temperatureC":40,"powerDrawW":30.0,"powerLimitW":100}],"processes":[]}""");

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal("NOPROC", vm.NodeGpuProcessText);
        Assert.Single(vm.NodeGpuRows);
        Assert.Equal("D:0|RTX|1.0 MB|2.0 MB|5|40|P:30/100W", vm.NodeGpuRows[0].LineText);
    }

    [Fact]
    public async Task Refresh_SelectedNodeFailure_ClearsGpuCard()
    {
        using var _ = new GpuTemplates();
        var (vm, fake) = NewVm(gpuCapability: true);
        fake.Set("/api/node/gpu", GpuJson);
        await vm.RefreshNodePageAsync(force: true);
        Assert.Equal(2, vm.NodeGpuRows.Count);
        Assert.NotEqual("", vm.NodeGpuSummaryText);

        fake.Set("/api/node/status", "boom", 0);
        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal("", vm.NodeGpuSummaryText);
        Assert.Empty(vm.NodeGpuRows);
        Assert.Equal("", vm.NodeGpuProcessText);
        Assert.Contains("Node_Stale", vm.NodeStatusText);
    }

    /// <summary>v0.104.0（D24）：只读 GPU 租约卡片从 /api/node/gpu/leases 取数并按行展示。</summary>
    [Fact]
    public async Task Refresh_WithGpuLeasesCapability_PopulatesGpuLeasesCard()
    {
        using var _ = new GpuTemplates();
        var (vm, fake) = NewVm(gpuCapability: true);
        fake.Set("/api/node/gpu/leases", """
            {"schemaVersion":1,"count":2,"leases":[
              {"schemaVersion":1,"id":"gl-1","project":"zhishiku","mode":"shared","gpuIndex":0,"memoryMb":8192,"ownerKind":"run","ownerId":"j1","ownerPid":4321,"status":"active","startUtc":"2026-12-27T09:00:00Z","expiresUtc":"2026-12-27T10:00:00Z"},
              {"schemaVersion":1,"id":"gl-2","project":null,"mode":"exclusive","gpuIndex":1,"memoryMb":4096,"ownerKind":"jobs","ownerId":"j2","ownerPid":0,"status":"active","startUtc":"2026-12-27T09:30:00Z","expiresUtc":"2026-12-27T10:30:00Z"}
            ]}
            """);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Contains("/api/node/gpu/leases", fake.Gets);
        Assert.Equal("GLS:2", vm.NodeGpuLeasesSummaryText);
        Assert.Equal(2, vm.NodeGpuLeaseRows.Count);
        Assert.StartsWith("GLL:zhishiku|0|8192|run pid 4321|", vm.NodeGpuLeaseRows[0].LineText);
        Assert.StartsWith("GLL:—|1|4096|jobs|", vm.NodeGpuLeaseRows[1].LineText);
    }

    [Fact]
    public async Task Refresh_GpuLeasesEmpty_ShowsEmptySummary()
    {
        using var _ = new GpuTemplates();
        var (vm, _) = NewVm(gpuCapability: true);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal("GLEMPTY", vm.NodeGpuLeasesSummaryText);
        Assert.Empty(vm.NodeGpuLeaseRows);
    }

    [Fact]
    public async Task Refresh_LegacyNodeWithoutGpuLeasesCapability_SkipsGpuLeasesRequest()
    {
        using var _ = new GpuTemplates();
        var (vm, fake) = NewVm(gpuCapability: false);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal("GLLEGACY", vm.NodeGpuLeasesSummaryText);
        Assert.DoesNotContain("/api/node/gpu/leases", fake.Gets);
    }
}
