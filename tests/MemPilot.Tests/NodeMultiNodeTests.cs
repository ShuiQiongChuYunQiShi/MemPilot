using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using MemPilot.Node.Config;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;
using MemPilot.Node.Web;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.97.0：节点侧统一 API（meta / job logs / job cancel）路由测试（纯逻辑，无真 TCP）。</summary>
public class NodeV097WebRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-v097-web-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private NodeWebContext Ctx(bool readOnly = false, bool allowRemoteCancel = false, string? token = null,
        string? nodeName = "compute-160", string? nodeId = "n-0123456789abcdef",
        Func<string, IReadOnlyList<string>, (int ExitCode, string StdOut, string StdErr)>? runner = null)
    {
        var dataDir = Path.Combine(_dir, "data-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dataDir);
        return new NodeWebContext
        {
            Store = new SessionStore(dataDir),
            DataDir = dataDir,
            ReadOnly = readOnly,
            AllowRemoteCancel = allowRemoteCancel,
            Token = token,
            IsLinux = true,
            Version = "0.97.0",
            UtcNow = () => Now,
            LocalNow = () => Now,
            NodeName = nodeName,
            NodeId = nodeId,
            SystemctlRunner = runner,
            StartedUtc = Now.AddMinutes(-5)
        };
    }

    private static (int Status, string Body) Call(NodeWebContext ctx, string method, string path,
        string query = "", string? body = null, string? auth = null)
    {
        var r = NodeWebRoutes.Handle(ctx, method, path, query, body, auth);
        return (r.Status, r.Body);
    }

    private static JobRecord AddJob(NodeWebContext ctx, string id, string status = JobStatus.Running,
        string? unit = null)
    {
        var job = new JobRecord
        {
            Id = id,
            Unit = unit ?? "mempilot-low-20261227100000-1-" + id + ".service",
            Status = status,
            CreatedUtc = Now.AddMinutes(-1)
        };
        Assert.True(ctx.Store.TryAppendJob(job, Now));
        return job;
    }

    private static List<string> Strings(JsonElement el)
        => el.EnumerateArray().Select(x => x.GetString() ?? "").ToList();

    [Fact]
    public void Meta_ReportsIdentityAndCapabilities_AndMasksWrites()
    {
        var def = Call(Ctx(), "GET", "/api/node/meta");
        Assert.Equal(200, def.Status);
        using (var doc = JsonDocument.Parse(def.Body))
        {
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(2, root.GetProperty("protocolVersion").GetInt32());
            Assert.Equal("n-0123456789abcdef", root.GetProperty("nodeId").GetString());
            Assert.Equal("compute-160", root.GetProperty("name").GetString());
            Assert.Equal("0.97.0", root.GetProperty("version").GetString());
            Assert.False(root.GetProperty("readOnly").GetBoolean());
            var caps = Strings(root.GetProperty("capabilities"));
            Assert.Contains("health", caps);
            Assert.Contains("status", caps);
            Assert.Contains("sessions", caps);
            Assert.Contains("jobs", caps);
            Assert.Contains("job-logs", caps);
            Assert.Contains("policy-events", caps);
            Assert.Equal(new[] { "freeze", "unfreeze" }, Strings(root.GetProperty("writeCapabilities")));
            Assert.Equal(JsonValueKind.String, root.GetProperty("startedUtc").ValueKind);
            Assert.Equal(JsonValueKind.String, root.GetProperty("nowUtc").ValueKind);
        }

        // 开启远程取消：写能力多出 job-cancel
        var withCancel = Call(Ctx(allowRemoteCancel: true), "GET", "/api/node/meta");
        Assert.Equal(200, withCancel.Status);
        using (var doc = JsonDocument.Parse(withCancel.Body))
            Assert.Equal(new[] { "freeze", "unfreeze", "job-cancel" },
                Strings(doc.RootElement.GetProperty("writeCapabilities")));

        // 只读模式：即使开了远程取消，写能力也必须为空
        var readOnly = Call(Ctx(readOnly: true, allowRemoteCancel: true), "GET", "/api/node/meta");
        Assert.Equal(200, readOnly.Status);
        using (var doc = JsonDocument.Parse(readOnly.Body))
        {
            Assert.True(doc.RootElement.GetProperty("readOnly").GetBoolean());
            Assert.Empty(Strings(doc.RootElement.GetProperty("writeCapabilities")));
        }
    }

    [Fact]
    public void Meta_MissingNameAndId_FallBackToDefaults()
    {
        var r = Call(Ctx(nodeName: null, nodeId: null), "GET", "/api/node/meta");
        Assert.Equal(200, r.Status);
        using var doc = JsonDocument.Parse(r.Body);
        Assert.Equal("node", doc.RootElement.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("nodeId").ValueKind);
    }

    [Fact]
    public void Meta_RequiresToken_WhenConfigured()
    {
        var ctx = Ctx(token: "secret");
        Assert.Equal(401, Call(ctx, "GET", "/api/node/meta").Status);
        Assert.Equal(200, Call(ctx, "GET", "/api/node/meta", auth: "Bearer secret").Status);
    }

    [Fact]
    public void JobLogs_ReturnsTailLines_AndValidatesInput()
    {
        var ctx = Ctx();
        AddJob(ctx, "job1");
        var logPath = SessionStore.JobLogPathFor(ctx.DataDir, "job1");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        File.WriteAllLines(logPath, new[] { "line-1", "line-2", "line-3", "line-4", "line-5" });

        var ok = Call(ctx, "GET", "/api/node/jobs/logs", "id=job1&tail=2");
        Assert.Equal(200, ok.Status);
        using (var doc = JsonDocument.Parse(ok.Body))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("job1", doc.RootElement.GetProperty("id").GetString());
            Assert.Equal(2, doc.RootElement.GetProperty("count").GetInt32());
            Assert.Equal(new[] { "line-4", "line-5" }, Strings(doc.RootElement.GetProperty("lines")));
        }

        var all = Call(ctx, "GET", "/api/node/jobs/logs", "id=job1");
        Assert.Equal(200, all.Status);
        using (var doc = JsonDocument.Parse(all.Body))
            Assert.Equal(5, doc.RootElement.GetProperty("count").GetInt32());

        // 无日志文件：200 + 空数组（不伪造内容）
        var noLogCtx = Ctx();
        AddJob(noLogCtx, "job2");
        var empty = Call(noLogCtx, "GET", "/api/node/jobs/logs", "id=job2");
        Assert.Equal(200, empty.Status);
        using (var doc = JsonDocument.Parse(empty.Body))
            Assert.Equal(0, doc.RootElement.GetProperty("count").GetInt32());

        var missingId = Call(ctx, "GET", "/api/node/jobs/logs", "");
        Assert.Equal(400, missingId.Status);
        Assert.Contains("id_required", missingId.Body);

        // 路径遍历/非法 id 必须在碰文件前被拒
        var badId = Call(ctx, "GET", "/api/node/jobs/logs", "id=../node-token.txt");
        Assert.Equal(400, badId.Status);
        Assert.Contains("invalid_id", badId.Body);
        Assert.Equal(400, Call(ctx, "GET", "/api/node/jobs/logs", "id=a%2Fb").Status);

        var badTail = Call(ctx, "GET", "/api/node/jobs/logs", "id=job1&tail=abc");
        Assert.Equal(400, badTail.Status);
        Assert.Contains("invalid_query", badTail.Body);

        var unknown = Call(ctx, "GET", "/api/node/jobs/logs", "id=nosuch");
        Assert.Equal(404, unknown.Status);
        Assert.Contains("job_not_found", unknown.Body);
    }

    [Fact]
    public void JobCancel_RequiresFlagAndNonReadOnly()
    {
        var job = AddJob(Ctx(), "x");   // placeholder to keep pattern obvious
        Assert.Equal("x", job.Id);

        var def = Ctx();
        AddJob(def, "job1");
        var r1 = Call(def, "POST", "/api/node/jobs/cancel", "", """{"id":"job1"}""");
        Assert.Equal(403, r1.Status);
        Assert.Contains("remote_cancel_disabled", r1.Body);

        var ro = Ctx(readOnly: true, allowRemoteCancel: true);
        AddJob(ro, "job1");
        var r2 = Call(ro, "POST", "/api/node/jobs/cancel", "", """{"id":"job1"}""");
        Assert.Equal(403, r2.Status);
        Assert.Contains("read_only", r2.Body);
    }

    [Fact]
    public void JobCancel_ValidatesBodyAndJobState()
    {
        var called = false;
        var ctx = Ctx(allowRemoteCancel: true, runner: (_, _) => { called = true; return (0, "", ""); });
        AddJob(ctx, "done1", JobStatus.Succeeded);

        Assert.Equal(400, Call(ctx, "POST", "/api/node/jobs/cancel", "", "{bad").Status);
        Assert.Contains("bad_json", Call(ctx, "POST", "/api/node/jobs/cancel", "", "{bad").Body);
        var missing = Call(ctx, "POST", "/api/node/jobs/cancel", "", "{}");
        Assert.Equal(400, missing.Status);
        Assert.Contains("id_required", missing.Body);
        var invalid = Call(ctx, "POST", "/api/node/jobs/cancel", "", """{"id":"../x"}""");
        Assert.Equal(400, invalid.Status);
        Assert.Contains("invalid_id", invalid.Body);
        var unknown = Call(ctx, "POST", "/api/node/jobs/cancel", "", """{"id":"nosuch"}""");
        Assert.Equal(404, unknown.Status);
        Assert.Contains("job_not_found", unknown.Body);

        var terminal = Call(ctx, "POST", "/api/node/jobs/cancel", "", """{"id":"done1"}""");
        Assert.Equal(409, terminal.Status);
        Assert.Contains("already_terminal", terminal.Body);
        Assert.Contains("succeeded", terminal.Body);
        Assert.False(called, "terminal job must not call systemctl");
    }

    [Fact]
    public void JobCancel_Enabled_StopsOnlyThatUnit_AndMarksCanceled()
    {
        var calls = new List<(string File, IReadOnlyList<string> Args)>();
        var ctx = Ctx(allowRemoteCancel: true, runner: (f, a) =>
        {
            calls.Add((f, a.ToList()));
            return (0, "", "");
        });
        const string unit = "mempilot-low-20261227100000-1-abcdef12.service";
        AddJob(ctx, "run1", JobStatus.Running, unit);

        var r = Call(ctx, "POST", "/api/node/jobs/cancel", "", """{"id":"run1"}""");
        Assert.Equal(200, r.Status);
        using (var doc = JsonDocument.Parse(r.Body))
        {
            var root = doc.RootElement;
            Assert.Equal("run1", root.GetProperty("id").GetString());
            Assert.Equal("canceled", root.GetProperty("status").GetString());
            Assert.Equal("canceled", root.GetProperty("job").GetProperty("status").GetString());
            Assert.Equal(143, root.GetProperty("job").GetProperty("exitCode").GetInt32());
        }
        var call = Assert.Single(calls);
        Assert.Equal("systemctl", call.File);
        Assert.Equal(new[] { "--user", "stop", unit }, call.Args);

        var stored = ctx.Store.FindJob("run1");
        Assert.NotNull(stored);
        Assert.Equal("canceled", stored!.Status);
        Assert.Equal(143, stored.ExitCode);
        Assert.NotNull(stored.EndedUtc);
    }

    [Fact]
    public void JobCancel_SystemctlFailure_Returns409CancelFailed_AndKeepsJobRunning()
    {
        var ctx = Ctx(allowRemoteCancel: true, runner: (_, _) => (1, "", "systemctl boom"));
        AddJob(ctx, "run2", JobStatus.Running);

        var r = Call(ctx, "POST", "/api/node/jobs/cancel", "", """{"id":"run2"}""");
        Assert.Equal(409, r.Status);
        Assert.Contains("cancel_failed", r.Body);
        Assert.Equal("running", ctx.Store.FindJob("run2")!.Status);
    }

    [Fact]
    public void JobCancel_RequiresToken_WhenConfigured()
    {
        var ctx = Ctx(allowRemoteCancel: true, token: "secret", runner: (_, _) => (0, "", ""));
        AddJob(ctx, "run3");
        Assert.Equal(401, Call(ctx, "POST", "/api/node/jobs/cancel", "", """{"id":"run3"}""").Status);
        Assert.Equal(200, Call(ctx, "POST", "/api/node/jobs/cancel", "", """{"id":"run3"}""",
            auth: "Bearer secret").Status);
    }
}

/// <summary>v0.97.0：node-id 文件与 node.json 新字段。</summary>
public class NodeIdentityAndConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-v097-id-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void NodeIdStore_GetOrCreate_IsStableValidAndPersisted()
    {
        var id1 = NodeIdStore.GetOrCreate(_dir);
        Assert.True(NodeIdStore.IsValid(id1));
        Assert.StartsWith("n-", id1);
        Assert.Equal(18, id1.Length);
        Assert.Equal(id1, File.ReadAllText(NodeIdStore.PathFor(_dir)).Trim());

        var id2 = NodeIdStore.GetOrCreate(_dir);
        Assert.Equal(id1, id2);
        Assert.Equal(id1, NodeIdStore.ReadExisting(_dir));
    }

    [Fact]
    public void NodeIdStore_InvalidContent_IsRejectedAndRebuilt()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(NodeIdStore.PathFor(_dir), "not-a-node-id");
        Assert.Null(NodeIdStore.ReadExisting(_dir));
        var id = NodeIdStore.GetOrCreate(_dir);
        Assert.True(NodeIdStore.IsValid(id));
        Assert.NotEqual("not-a-node-id", id);
        Assert.Equal(id, File.ReadAllText(NodeIdStore.PathFor(_dir)).Trim());
    }

    [Fact]
    public void NodeIdStore_IsValid_RejectsMalformed()
    {
        Assert.True(NodeIdStore.IsValid("n-0123456789abcdef"));
        foreach (var bad in new[]
                 {
                     null, "", "n-", "n-0123456789abcde", "n-0123456789abcdef0",
                     "n-0123456789ABCDEF", "x-0123456789abcdef", "n-0123456789abcdeg"
                 })
            Assert.False(NodeIdStore.IsValid(bad), bad ?? "(null)");
    }

    [Fact]
    public void NodeName_NormalizeAndEffectiveFallback()
    {
        Assert.Equal("compute-160", NodeConfigFile.NormalizeNodeName("  compute\u0001-160  "));
        Assert.Equal("", NodeConfigFile.NormalizeNodeName("   "));
        var longName = new string('a', 80);
        Assert.Equal(NodeConfigFile.MaxNodeNameLength, NodeConfigFile.NormalizeNodeName(longName).Length);

        var c = new NodeConfig();
        c.Node.Name = "  edge-42  ";
        NodeConfigFile.Normalize(c);
        Assert.Equal("edge-42", c.Node.Name);
        Assert.Equal("edge-42", NodeConfigFile.EffectiveNodeName(c));
        Assert.False(string.IsNullOrWhiteSpace(NodeConfigFile.EffectiveNodeName(new NodeConfig())));
    }

    [Fact]
    public void AllowRemoteCancel_DefaultsFalse_AndParsesFromFile()
    {
        Assert.False(NodeConfigFile.Defaults().Web.AllowRemoteCancel);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(NodeConfigFile.PathFor(_dir),
            """{"node":{"name":"compute-160"},"web":{"host":"0.0.0.0","port":52718,"readOnly":false,"allowRemoteCancel":true}}""");
        var (cfg, source) = NodeConfigFile.LoadWithStatus(_dir);
        Assert.Equal("file", source);
        Assert.True(cfg.Web.AllowRemoteCancel);
        Assert.Equal("compute-160", cfg.Node.Name);
        Assert.Equal("compute-160", NodeConfigFile.EffectiveNodeName(cfg));

        File.WriteAllText(NodeConfigFile.PathFor(_dir), "{bad");
        var (bad, badSource) = NodeConfigFile.LoadWithStatus(_dir);
        Assert.Equal("invalid", badSource);
        Assert.False(bad.Web.AllowRemoteCancel);
    }
}

/// <summary>v0.97.0：Windows 多节点清单规范化/迁移/DPAPI 存储。</summary>
public class NodeRegistryTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-v097-reg-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void MigrateLegacy_CreatesDefaultNode_AndIsIdempotent()
    {
        var cfg = new AppConfig { NodeApiEndpoint = "192.168.3.160:52718", NodeApiToken = "tok-legacy" };
        Assert.True(NodeRegistry.MigrateLegacy(cfg));
        var node = Assert.Single(cfg.NodeApiNodes);
        Assert.Equal(NodeRegistry.LegacyNodeId, node.Id);
        Assert.Equal("http://192.168.3.160:52718", node.Endpoint);
        Assert.Equal("192.168.3.160", node.Name);
        Assert.Equal("tok-legacy", node.Token);
        Assert.True(node.AllowWrites);
        Assert.True(node.Enabled);

        Assert.False(NodeRegistry.MigrateLegacy(cfg));
        Assert.Single(cfg.NodeApiNodes);

        // 已有清单后不再看旧字段
        var cfg2 = new AppConfig
        {
            NodeApiEndpoint = "http://127.0.0.1:52718",
            NodeApiNodes = new List<NodeApiNode> { new() { Id = "x", Name = "x", Endpoint = "http://127.0.0.1:52800" } }
        };
        Assert.False(NodeRegistry.MigrateLegacy(cfg2));
        Assert.Single(cfg2.NodeApiNodes);
        Assert.Equal("x", cfg2.NodeApiNodes[0].Id);
    }

    [Fact]
    public void MigrateLegacy_InvalidLegacyEndpoint_IsNotMigrated()
    {
        var cfg = new AppConfig { NodeApiEndpoint = "http://example.com:52718", NodeApiToken = "t" };
        Assert.False(NodeRegistry.MigrateLegacy(cfg));
        Assert.Empty(cfg.NodeApiNodes);
        Assert.Empty(NodeRegistry.Active(cfg));
    }

    [Fact]
    public void Normalize_TrimsDropsDedupesAndFillsIdsAndNames()
    {
        var cfg = new AppConfig
        {
            NodeApiNodes = new List<NodeApiNode>
            {
                new() { Id = "a", Name = "  ", Endpoint = " 127.0.0.1:52718 " },
                new() { Id = "", Name = "B", Endpoint = "http://127.0.0.1:52801", Enabled = false },
                new() { Id = "a", Name = "dup", Endpoint = "http://127.0.0.1:52802" },
                new() { Id = "drop", Name = "drop", Endpoint = "   " },
                null!
            }
        };
        var list = NodeRegistry.Normalize(cfg);
        Assert.Equal(3, list.Count);
        Assert.Equal(3, list.Select(n => n.Id).Distinct().Count());
        Assert.All(list, n => Assert.True(n.Id.Length > 0 && n.Name.Length > 0 && n.Endpoint.StartsWith("http")));
        Assert.Equal("127.0.0.1:52718", NodeRegistry.EndpointHostPort(list[0].Endpoint));
        Assert.Equal("127.0.0.1", list[0].Name);
        Assert.Contains(list, n => !n.Enabled);
        Assert.Equal(2, NodeRegistry.Active(cfg).Count);
    }

    [Fact]
    public void Upsert_AddsUpdatesClearsBinding_AndRemove()
    {
        var cfg = new AppConfig();
        var added = NodeRegistry.Upsert(cfg, new NodeApiNode
        {
            Name = " edge ", Endpoint = "127.0.0.1:52718", Token = "t1",
            ExpectedNodeId = "n-0123456789abcdef"
        });
        Assert.StartsWith("node-", added.Id);
        Assert.Equal("edge", added.Name);
        Assert.Equal("http://127.0.0.1:52718", added.Endpoint);
        Assert.Single(cfg.NodeApiNodes);

        var updated = NodeRegistry.Upsert(cfg, new NodeApiNode
        {
            Id = added.Id, Name = "edge-2", Endpoint = "http://127.0.0.1:52801", Token = "t2",
            Enabled = false, AllowWrites = false, ExpectedNodeId = ""
        });
        Assert.Equal(added.Id, updated.Id);
        Assert.Equal("edge-2", updated.Name);
        Assert.Equal("http://127.0.0.1:52801", updated.Endpoint);
        Assert.Equal("t2", updated.Token);
        Assert.False(updated.Enabled);
        Assert.False(updated.AllowWrites);
        Assert.Equal("", updated.ExpectedNodeId);
        Assert.Single(cfg.NodeApiNodes);

        Assert.True(NodeRegistry.Remove(cfg, added.Id));
        Assert.Empty(cfg.NodeApiNodes);
        Assert.False(NodeRegistry.Remove(cfg, added.Id));
    }

    [Fact]
    public void BindNodeId_OnlyBindsWhenEmpty_AndNeverOverwritesExisting()
    {
        var cfg = new AppConfig();
        var node = NodeRegistry.Upsert(cfg, new NodeApiNode { Name = "a", Endpoint = "http://127.0.0.1:52718" });
        Assert.True(NodeRegistry.BindNodeId(cfg, node.Id, "n-0123456789abcdef"));
        Assert.Equal("n-0123456789abcdef", cfg.NodeApiNodes.Single().ExpectedNodeId);
        Assert.False(NodeRegistry.BindNodeId(cfg, node.Id, "n-0123456789abcdef"));
        Assert.False(NodeRegistry.BindNodeId(cfg, node.Id, "n-ffffffffffffffff"));
        Assert.Equal("n-0123456789abcdef", cfg.NodeApiNodes.Single().ExpectedNodeId);
    }

    [Fact]
    public void ConfigStore_EncryptsPerNodeTokens_AndDecryptsOnLoad()
    {
        var store = new ConfigStore(_dir);
        var node = NodeRegistry.Upsert(store.Config, new NodeApiNode
        {
            Name = "a", Endpoint = "http://127.0.0.1:52718", Token = "secret-node-token-123"
        });
        store.Save();

        var raw = File.ReadAllText(Path.Combine(_dir, "config.json"));
        Assert.DoesNotContain("secret-node-token-123", raw);
        Assert.Contains("dpapi:", raw);

        var again = new ConfigStore(_dir);
        var loaded = again.Config.NodeApiNodes.Single(n => n.Id == node.Id);
        Assert.Equal("secret-node-token-123", loaded.Token);
    }

    [Fact]
    public void ConfigStore_LegacySingleNode_MigratesOnLoad_AndPersists()
    {
        var first = new ConfigStore(_dir);
        first.Config.NodeApiEndpoint = "http://127.0.0.1:52718";
        first.Config.NodeApiToken = "legacy-token-xyz";
        first.Save();
        Assert.Empty(first.Config.NodeApiNodes);

        var second = new ConfigStore(_dir);
        var migrated = Assert.Single(second.Config.NodeApiNodes);
        Assert.Equal(NodeRegistry.LegacyNodeId, migrated.Id);
        Assert.Equal("http://127.0.0.1:52718", migrated.Endpoint);
        Assert.Equal("legacy-token-xyz", migrated.Token);
        Assert.True(migrated.AllowWrites);

        var raw = File.ReadAllText(Path.Combine(_dir, "config.json"));
        Assert.Contains("NodeApiNodes", raw);
        Assert.DoesNotContain("legacy-token-xyz", raw);
    }
}

/// <summary>v0.97.0：Windows 多节点看板（Fake INodeApi，不联网）。</summary>
[Collection("Localization")]
public class NodeMultiPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-v097-page-" + Guid.NewGuid().ToString("N"));
    private readonly ConfigStore _store;
    private readonly AuditLogger _audit;
    private readonly FeedbackStore _feedback;

    public NodeMultiPageTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new ConfigStore(_dir);
        _audit = new AuditLogger(_dir);
        _feedback = new FeedbackStore(_dir);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeNodeApi : INodeApi
    {
        public FakeNodeApi(string endpoint) { Endpoint = endpoint; }
        public string Endpoint { get; }
        public bool HasToken => false;
        public Dictionary<string, (int Status, string Body)> Routes { get; } = new(StringComparer.Ordinal);
        public List<(string Path, string Json)> Posts { get; } = new();
        public List<string> Gets { get; } = new();
        public int GetCount => Gets.Count;

        public void SetJson(string path, string body, int status = 200)
            => Routes[path] = (status, body);

        public Task<NodeApiClient.Result> GetAsync(string path, CancellationToken ct = default)
        {
            Gets.Add(path);
            var key = path.Split('?')[0];
            return Task.FromResult(Routes.TryGetValue(key, out var r)
                ? new NodeApiClient.Result(r.Status, r.Body)
                : new NodeApiClient.Result(404, """{"error":"not_found"}"""));
        }

        public Task<NodeApiClient.Result> PostAsync(string path, string json, CancellationToken ct = default)
        {
            Posts.Add((path, json));
            return Task.FromResult(Routes.TryGetValue("POST " + path, out var r)
                ? new NodeApiClient.Result(r.Status, r.Body)
                : new NodeApiClient.Result(200, """{"schemaVersion":1,"action":"freeze","results":[]}"""));
        }
    }

    private sealed class TwoNodes
    {
        public required FakeNodeApi A { get; init; }
        public required FakeNodeApi B { get; init; }
        public required MainViewModel Vm { get; init; }
    }

    private const string EmptySessions = """{"schemaVersion":1,"count":0,"sessions":[]}""";
    private const string EmptyHistory = """{"schemaVersion":1,"count":0,"snapshots":[]}""";
    private const string EmptyEvents = """{"schemaVersion":1,"count":0,"events":[]}""";

    private static string MetaJson(string nodeId, string name, bool readOnly = false, string[]? writes = null)
    {
        var w = writes ?? (readOnly ? Array.Empty<string>() : new[] { "freeze", "unfreeze" });
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            protocolVersion = 2,
            nodeId,
            name,
            version = "0.97.0",
            readOnly,
            capabilities = new[] { "health", "status", "sessions", "jobs", "job-logs", "history", "policy", "policy-events" },
            writeCapabilities = w,
            startedUtc = "2026-12-27T09:00:00Z",
            nowUtc = "2026-12-27T10:00:00Z"
        });
    }

    private static string StatusJson(bool readOnly = false, string? unit = null)
    {
        var scopes = unit == null
            ? Array.Empty<Dictionary<string, object?>>()
            : new[]
            {
                new Dictionary<string, object?>
                {
                    ["unit"] = unit, ["memoryCurrentBytes"] = 2048L, ["frozen"] = false,
                    ["pidsCurrent"] = 2L, ["cpuUsageUsec"] = 1000L, ["group"] = "low", ["priority"] = 2
                }
            };
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["version"] = "0.97.0",
            ["readOnly"] = readOnly,
            ["timeUtc"] = "2026-12-27T10:00:00Z",
            ["status"] = new Dictionary<string, object?>
            {
                ["schemaVersion"] = 1,
                ["supported"] = true,
                ["slice"] = "mempilot.slice",
                ["host"] = new Dictionary<string, object?>
                {
                    ["memAvailableBytes"] = 1073741824L,
                    ["memTotalBytes"] = 4294967296L
                },
                ["sliceMemoryCurrentBytes"] = 123L,
                ["sliceMemoryPeakBytes"] = 456L,
                ["scopes"] = scopes
            },
            ["policy"] = new Dictionary<string, object?>
            {
                ["schemaVersion"] = 1,
                ["autoFreeze"] = false,
                ["minAvailableMb"] = 2048,
                ["hysteresisMb"] = 512,
                ["maxFrozenMinutes"] = 10,
                ["maxFreezePerTick"] = 2,
                ["groups"] = new Dictionary<string, object?>()
            }
        });
    }

    private static string HealthJson(string nodeStatus = "ok")
        => JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            ok = true,
            version = "0.97.0",
            readOnly = false,
            nodeStatus,
            nowUtc = "2026-12-27T10:00:00Z",
            uptimeSeconds = 3600,
            daemon = new
            {
                present = true,
                running = nodeStatus != "down",
                stale = false,
                degraded = nodeStatus == "degraded",
                processAlive = nodeStatus != "down",
                pid = 4321,
                version = "0.97.0",
                intervalSeconds = 5,
                consecutiveErrors = 0,
                uncleanRestarts = 0,
                ageSeconds = 2,
                ticks = 100,
                staleThresholdSeconds = 30
            }
        });

    private static string JobsJson(params (string Id, string Status)[] jobs)
    {
        var arr = jobs.Select(j => new Dictionary<string, object?>
        {
            ["id"] = j.Id,
            ["project"] = "demo",
            ["label"] = "job-" + j.Id,
            ["unit"] = "mempilot-low-20261227100000-1-" + j.Id + ".service",
            ["policyGroup"] = "low",
            ["priority"] = 2,
            ["status"] = j.Status,
            ["createdUtc"] = "2026-12-27T09:00:00Z",
            ["exitCode"] = j.Status == "succeeded" ? 0 : null,
            ["peakMemoryBytes"] = 1024L
        }).ToList();
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["count"] = arr.Count,
            ["jobs"] = arr
        });
    }

    private TwoNodes NewTwoNodes(bool allowWritesA = true, bool allowWritesB = true,
        string? expectedNodeIdA = null, string? expectedNodeIdB = null)
    {
        var a = new FakeNodeApi("http://127.0.0.1:52801");
        var b = new FakeNodeApi("http://127.0.0.1:52802");
        a.SetJson("/api/node/meta", MetaJson("n-aaaaaaaaaaaaaaaa", "node-a"));
        a.SetJson("/api/node/status", StatusJson(unit: "mempilot-low-20261227100000-1-aaaaaaaa.scope"));
        a.SetJson("/api/node/health", HealthJson("ok"));
        a.SetJson("/api/node/sessions", EmptySessions);
        a.SetJson("/api/node/history", EmptyHistory);
        a.SetJson("/api/node/policy/events", EmptyEvents);
        a.SetJson("/api/node/jobs", JobsJson(("jobA", "running")));
        b.SetJson("/api/node/meta", MetaJson("n-bbbbbbbbbbbbbbbb", "node-b"));
        b.SetJson("/api/node/status", StatusJson(unit: "mempilot-low-20261227100000-1-bbbbbbbb.scope"));
        b.SetJson("/api/node/health", HealthJson("degraded"));
        b.SetJson("/api/node/sessions", EmptySessions);
        b.SetJson("/api/node/history", EmptyHistory);
        b.SetJson("/api/node/policy/events", EmptyEvents);
        b.SetJson("/api/node/jobs", JobsJson(("jobB", "running")));

        NodeRegistry.Upsert(_store.Config, new NodeApiNode
        {
            Id = "a", Name = "node-a", Endpoint = a.Endpoint, Token = "", Enabled = true,
            AllowWrites = allowWritesA, ExpectedNodeId = expectedNodeIdA ?? ""
        });
        NodeRegistry.Upsert(_store.Config, new NodeApiNode
        {
            Id = "b", Name = "node-b", Endpoint = b.Endpoint, Token = "", Enabled = true,
            AllowWrites = allowWritesB, ExpectedNodeId = expectedNodeIdB ?? ""
        });
        var vm = new MainViewModel(_store, _audit, _feedback, backgroundScan: false);
        vm.SetNodeApiFactoryForTests(n => n.Id == "a" ? a : b);
        return new TwoNodes { A = a, B = b, Vm = vm };
    }

    [Fact]
    public async Task Refresh_AggregatesTwoNodes_AndOneFailureDoesNotClearOthers()
    {
        var t = NewTwoNodes();
        t.B.SetJson("/api/node/status", "boom", 0);

        await t.Vm.RefreshNodePageAsync(force: true);

        Assert.True(t.Vm.NodeConfigured);
        Assert.Equal(2, t.Vm.NodeOverviewRows.Count);
        var rowA = t.Vm.NodeOverviewRows.Single(r => r.Id == "a");
        var rowB = t.Vm.NodeOverviewRows.Single(r => r.Id == "b");
        Assert.Equal("a", t.Vm.SelectedNodeId);
        Assert.Equal("node-a", rowA.Name);
        Assert.True(rowA.IsSelected);
        Assert.False(rowA.SelectEnabled);
        Assert.True(rowB.SelectEnabled);
        Assert.Contains("Node_RowOk", rowA.StateText);
        Assert.Contains("Node_RowUnreachable", rowB.StateText);
        Assert.Contains("Node_WriteBlocked", rowB.WriteText);
        Assert.Equal("1", rowA.ScopeCountText);
        Assert.Contains("Node_HealthOk", rowA.HealthText);
        Assert.Single(t.Vm.NodeScopeRows);
        Assert.Contains("aaaaaaaa", t.Vm.NodeScopeRows[0].Unit);
        Assert.Single(t.Vm.NodeJobRows);
        Assert.Equal("jobA", t.Vm.NodeJobRows[0].Id);
        Assert.Contains("/api/node/meta", t.B.Gets);
        Assert.Contains("/api/node/status", t.B.Gets);
        Assert.DoesNotContain("/api/node/jobs", t.B.Gets);   // 不可达节点不再拉详情
    }

    [Fact]
    public async Task SelectNode_LoadsThatNodesDetail_AndKeepsStableOverviewRows()
    {
        var t = NewTwoNodes();
        await t.Vm.RefreshNodePageAsync(force: true);
        var rowA = t.Vm.NodeOverviewRows.Single(r => r.Id == "a");
        var rowB = t.Vm.NodeOverviewRows.Single(r => r.Id == "b");
        var bJobsBefore = t.B.Gets.Count(p => p.Contains("/api/node/jobs"));

        await t.Vm.SelectNodeAsync("b");

        Assert.Equal("b", t.Vm.SelectedNodeId);
        Assert.Same(rowA, t.Vm.NodeOverviewRows.Single(r => r.Id == "a"));
        Assert.Same(rowB, t.Vm.NodeOverviewRows.Single(r => r.Id == "b"));
        Assert.True(rowB.IsSelected);
        Assert.False(rowA.IsSelected);
        Assert.Contains("Node_RowOk", rowB.StateText);
        Assert.Contains("Node_HealthDegradedShort", rowB.HealthText);
        Assert.Contains("bbbbbbbb", t.Vm.NodeScopeRows.Single().Unit);
        Assert.Equal("jobB", t.Vm.NodeJobRows.Single().Id);
        Assert.True(t.B.Gets.Count(p => p.Contains("/api/node/jobs")) > bJobsBefore);
    }

    [Fact]
    public async Task SelectedNodeFailure_ClearsDetailButKeepsOverview()
    {
        var t = NewTwoNodes();
        await t.Vm.SelectNodeAsync("b");
        Assert.Single(t.Vm.NodeJobRows);

        t.B.SetJson("/api/node/status", "not-json");
        await t.Vm.RefreshNodePageAsync(force: true);

        Assert.False(t.Vm.NodeCanWrite);
        Assert.Empty(t.Vm.NodeScopeRows);
        Assert.Empty(t.Vm.NodeSessionRows);
        Assert.Empty(t.Vm.NodeEventRows);
        Assert.Empty(t.Vm.NodeJobRows);
        Assert.False(t.Vm.HasNodeTrend);
        Assert.Equal("", t.Vm.NodeHealthText);
        Assert.Equal("", t.Vm.NodeHealthDetailText);
        Assert.Contains("Node_Stale", t.Vm.NodeStatusText);
        Assert.Equal(2, t.Vm.NodeOverviewRows.Count);
        Assert.Contains("Node_RowUnreachable", t.Vm.NodeOverviewRows.Single(r => r.Id == "b").StateText);
        Assert.Contains("Node_RowOk", t.Vm.NodeOverviewRows.Single(r => r.Id == "a").StateText);
    }

    [Fact]
    public async Task NodeIdMismatch_BlocksWritesAndShowsWarning()
    {
        var t = NewTwoNodes(expectedNodeIdA: "n-0000000000000000");
        await t.Vm.RefreshNodePageAsync(force: true);

        Assert.False(t.Vm.NodeCanWrite);
        var row = t.Vm.NodeOverviewRows.Single(r => r.Id == "a");
        Assert.Contains("Node_RowIdentityMismatch", row.StateText);
        Assert.Contains("Node_NodeIdMismatch", row.WarningText);
        Assert.True(t.Vm.HasNodeDetailWarning);
        Assert.Contains("Node_NodeIdMismatch", t.Vm.NodeDetailWarning);
        Assert.All(t.Vm.NodeJobRows, j => Assert.False(j.CanCancel));
        // 不自动覆盖已有绑定
        Assert.Equal("n-0000000000000000", _store.Config.NodeApiNodes.Single(n => n.Id == "a").ExpectedNodeId);

        // 即使直接调用动作也不会发 POST
        t.A.Posts.Clear();
        await t.Vm.FreezeNodeGroupAsync("low");
        await t.Vm.CancelNodeJobAsync("jobA");
        Assert.Empty(t.A.Posts);
    }

    [Fact]
    public async Task FirstMetaNodeId_AutoBinds_AndPersists()
    {
        var t = NewTwoNodes();
        await t.Vm.RefreshNodePageAsync(force: true);

        Assert.True(t.Vm.NodeCanWrite);
        Assert.Equal("n-aaaaaaaaaaaaaaaa", _store.Config.NodeApiNodes.Single(n => n.Id == "a").ExpectedNodeId);
        var reloaded = new ConfigStore(_dir);
        Assert.Equal("n-aaaaaaaaaaaaaaaa", reloaded.Config.NodeApiNodes.Single(n => n.Id == "a").ExpectedNodeId);
        Assert.Equal("n-bbbbbbbbbbbbbbbb", reloaded.Config.NodeApiNodes.Single(n => n.Id == "b").ExpectedNodeId);
    }

    [Fact]
    public async Task WriteCapabilities_ControlFreezeAndCancel_AndJobRowsStable()
    {
        var t = NewTwoNodes();
        t.A.SetJson("/api/node/jobs", JobsJson(("run1", "running"), ("done1", "succeeded")));
        t.A.SetJson("/api/node/meta", MetaJson("n-aaaaaaaaaaaaaaaa", "node-a", writes: Array.Empty<string>()));

        await t.Vm.RefreshNodePageAsync(force: true);
        Assert.False(t.Vm.NodeCanWrite);
        Assert.All(t.Vm.NodeJobRows, j => Assert.False(j.CanCancel));

        t.A.SetJson("/api/node/meta", MetaJson("n-aaaaaaaaaaaaaaaa", "node-a", writes: new[] { "freeze", "unfreeze" }));
        await t.Vm.RefreshNodePageAsync(force: true);
        Assert.True(t.Vm.NodeCanWrite);
        Assert.All(t.Vm.NodeJobRows, j => Assert.False(j.CanCancel));

        t.A.SetJson("/api/node/meta", MetaJson("n-aaaaaaaaaaaaaaaa", "node-a",
            writes: new[] { "freeze", "unfreeze", "job-cancel" }));
        await t.Vm.RefreshNodePageAsync(force: true);
        Assert.True(t.Vm.NodeCanWrite);
        var runRow = t.Vm.NodeJobRows.Single(j => j.Id == "run1");
        Assert.True(runRow.CanCancel);
        Assert.False(t.Vm.NodeJobRows.Single(j => j.Id == "done1").CanCancel);

        await t.Vm.RefreshNodePageAsync(force: true);
        Assert.Same(runRow, t.Vm.NodeJobRows.Single(j => j.Id == "run1"));
    }

    [Fact]
    public async Task AllowWritesOff_BlocksWritesAndWarns()
    {
        var t = NewTwoNodes(allowWritesA: false);
        await t.Vm.RefreshNodePageAsync(force: true);

        Assert.False(t.Vm.NodeCanWrite);
        var row = t.Vm.NodeOverviewRows.Single(r => r.Id == "a");
        Assert.Contains("Node_WriteBlocked", row.WriteText);
        Assert.True(t.Vm.HasNodeDetailWarning);
        Assert.Contains("Node_WriteDisabled", t.Vm.NodeDetailWarning);
        Assert.All(t.Vm.NodeJobRows, j => Assert.False(j.CanCancel));

        t.A.Posts.Clear();
        await t.Vm.FreezeNodeGroupAsync("low");
        await t.Vm.CancelNodeJobAsync("jobA");
        Assert.Empty(t.A.Posts);
    }

    [Fact]
    public async Task OldNodeWithoutMeta_KeepsFreezeCompat_NoCancel()
    {
        var t = NewTwoNodes();
        t.A.SetJson("/api/node/meta", """{"error":"not_found"}""", 404);
        await t.Vm.SelectNodeAsync("a");

        Assert.True(t.Vm.NodeCanWrite);
        Assert.Single(t.Vm.NodeJobRows);
        Assert.False(t.Vm.NodeJobRows.Single().CanCancel);

        t.A.SetJson("/api/node/status", StatusJson(readOnly: true, unit: "mempilot-low-20261227100000-1-aaaaaaaa.scope"));
        await t.Vm.RefreshNodePageAsync(force: true);
        Assert.False(t.Vm.NodeCanWrite);
        Assert.Contains("Node_RowReadOnly", t.Vm.NodeOverviewRows.Single(r => r.Id == "a").StateText);
        Assert.Contains("Node_WriteReadOnly", t.Vm.NodeOverviewRows.Single(r => r.Id == "a").WriteText);
    }

    [Fact]
    public async Task Actions_TargetSelectedNode()
    {
        var t = NewTwoNodes();
        await t.Vm.SelectNodeAsync("b");
        t.A.Posts.Clear();
        t.B.Posts.Clear();

        await t.Vm.FreezeNodeGroupAsync("low");
        var post = Assert.Single(t.B.Posts);
        Assert.Equal("/api/node/freeze", post.Path);
        Assert.Contains("\"group\":\"low\"", post.Json);
        Assert.Empty(t.A.Posts);

        await t.Vm.UnfreezeNodeGroupAsync("low");
        Assert.Equal(2, t.B.Posts.Count);
        Assert.Equal("/api/node/unfreeze", t.B.Posts[1].Path);
    }

    [Fact]
    public async Task CancelNodeJob_PostsToSelectedNode_AndRefreshes()
    {
        var t = NewTwoNodes();
        t.A.SetJson("/api/node/meta", MetaJson("n-aaaaaaaaaaaaaaaa", "node-a",
            writes: new[] { "freeze", "unfreeze", "job-cancel" }));
        await t.Vm.RefreshNodePageAsync(force: true);
        var getsBefore = t.A.GetCount;

        await t.Vm.CancelNodeJobAsync("jobA");

        var post = Assert.Single(t.A.Posts);
        Assert.Equal("/api/node/jobs/cancel", post.Path);
        Assert.Contains("\"jobA\"", post.Json);
        Assert.Empty(t.B.Posts);
        Assert.True(t.A.GetCount > getsBefore);
    }

    [Fact]
    public async Task AllNodesDisabled_ShowsHintAndMakesNoRequests()
    {
        var fake = new FakeNodeApi("http://127.0.0.1:52801");
        NodeRegistry.Upsert(_store.Config, new NodeApiNode
        {
            Id = "off", Name = "off", Endpoint = fake.Endpoint, Enabled = false
        });
        var vm = new MainViewModel(_store, _audit, _feedback, backgroundScan: false);
        vm.SetNodeApiFactoryForTests(_ => fake);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal(0, fake.GetCount);
        Assert.False(vm.NodeConfigured);
        Assert.Empty(vm.NodeOverviewRows);
        Assert.Contains("Node_AllDisabled", vm.NodeStatusText);
    }

    [Fact]
    public async Task InvalidEndpoint_ShowsRowErrorWithoutNetwork()
    {
        var fake = new FakeNodeApi("http://127.0.0.1:52801");
        NodeRegistry.Upsert(_store.Config, new NodeApiNode
        {
            Id = "bad", Name = "bad", Endpoint = "http://example.com:52718"
        });
        var vm = new MainViewModel(_store, _audit, _feedback, backgroundScan: false);
        vm.SetNodeApiFactoryForTests(_ => fake);

        await vm.RefreshNodePageAsync(force: true);

        Assert.Equal(0, fake.GetCount);
        var row = Assert.Single(vm.NodeOverviewRows);
        Assert.Contains("Node_RowUnreachable", row.StateText);
        Assert.Contains("plain http", row.WarningText);
        Assert.False(vm.NodeCanWrite);
    }
}

/// <summary>v0.97.0：token CLI 与 config 输出（进程级环境变量，串行集合）。</summary>
[Collection("node-cli-env")]
public class NodeV097CliTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-v097-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldDataDir = Environment.GetEnvironmentVariable("MEMPILOT_DATA_DIR");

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
            var code = action();
            return (code, swOut.ToString(), swErr.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
    }

    [Fact]
    public void TokenCommand_StatusAndRotate_NeverPrintsTokenValue()
    {
        var dataDir = Path.Combine(_dir, "data");
        Directory.CreateDirectory(dataDir);
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", dataDir);

        var status0 = Capture(() => MemPilot.Node.Program.Run(new[] { "token", "--json" }));
        Assert.Equal(0, status0.Code);
        using (var doc = JsonDocument.Parse(status0.Out))
        {
            Assert.False(doc.RootElement.GetProperty("exists").GetBoolean());
            Assert.Equal(0, doc.RootElement.GetProperty("length").GetInt32());
        }

        var rot1 = Capture(() => MemPilot.Node.Program.Run(new[] { "token", "--rotate", "--json" }));
        Assert.Equal(0, rot1.Code);
        var token1 = File.ReadAllText(NodeTokenStore.PathFor(dataDir)).Trim();
        Assert.Equal(64, token1.Length);
        Assert.DoesNotContain(token1, rot1.Out);
        using (var doc = JsonDocument.Parse(rot1.Out))
        {
            Assert.True(doc.RootElement.GetProperty("rotated").GetBoolean());
            Assert.Equal(64, doc.RootElement.GetProperty("length").GetInt32());
        }
        Assert.Equal(token1, NodeTokenStore.ReadExisting(dataDir));

        var status1 = Capture(() => MemPilot.Node.Program.Run(new[] { "token", "--json" }));
        Assert.Equal(0, status1.Code);
        using (var doc = JsonDocument.Parse(status1.Out))
        {
            Assert.True(doc.RootElement.GetProperty("exists").GetBoolean());
            Assert.Equal(64, doc.RootElement.GetProperty("length").GetInt32());
        }
        Assert.DoesNotContain(token1, status1.Out);

        var human = Capture(() => MemPilot.Node.Program.Run(new[] { "token" }));
        Assert.Equal(0, human.Code);
        Assert.Contains("value not printed", human.Out);
        Assert.DoesNotContain(token1, human.Out);

        var rot2 = Capture(() => MemPilot.Node.Program.Run(new[] { "token", "--rotate", "--json" }));
        Assert.Equal(0, rot2.Code);
        var token2 = File.ReadAllText(NodeTokenStore.PathFor(dataDir)).Trim();
        Assert.NotEqual(token1, token2);
        Assert.DoesNotContain(token2, rot2.Out);

        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "token", "--help" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "token", "--bogus" })).Code);
    }

    [Fact]
    public void ConfigCommand_TextAndJson_ShowNodeNameAndAllowRemoteCancel()
    {
        var dataDir = Path.Combine(_dir, "cfg");
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(Path.Combine(dataDir, "node.json"),
            """{"node":{"name":"edge-42"},"web":{"allowRemoteCancel":true}}""");
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", dataDir);

        var text = Capture(() => MemPilot.Node.Program.Run(new[] { "config" }));
        Assert.Equal(0, text.Code);
        Assert.Contains("edge-42", text.Out);
        Assert.Contains("allowRemoteCancel true", text.Out);

        var json = Capture(() => MemPilot.Node.Program.Run(new[] { "config", "--json" }));
        Assert.Equal(0, json.Code);
        using var doc = JsonDocument.Parse(json.Out);
        var node = doc.RootElement.GetProperty("node");
        Assert.Equal("edge-42", node.GetProperty("node").GetProperty("name").GetString());
        Assert.True(node.GetProperty("web").GetProperty("allowRemoteCancel").GetBoolean());
    }
}
