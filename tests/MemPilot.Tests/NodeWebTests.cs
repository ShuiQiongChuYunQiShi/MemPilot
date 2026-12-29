using System.Net;
using System.Net.Http;
using System.Text.Json;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Cli;
using MemPilot.Node.Health;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;
using MemPilot.Node.Web;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.81.0：节点 Web 路由（纯逻辑，无需真 TCP）。</summary>
public class NodeWebRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-web-" + Guid.NewGuid().ToString("N"));
    private const string Manager = "/user.slice/user-1000.slice/user@1000.service";
    private static readonly DateTime Now = new(2026, 12, 22, 13, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Root => Path.Combine(_dir, "cgroup");
    private string SliceDir => Path.Combine(Root, "user.slice", "user-1000.slice", "user@1000.service", "mempilot.slice");

    private void WriteScope(string unit, string frozen = "0", string populated = "1", long mem = 1000)
    {
        var dir = Path.Combine(SliceDir, unit);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "cgroup.freeze"), frozen);
        File.WriteAllText(Path.Combine(dir, "cgroup.events"), "populated " + populated + "\nfrozen " + frozen + "\n");
        File.WriteAllText(Path.Combine(dir, "memory.current"), mem.ToString());
    }

    private NodeWebContext Ctx(bool readOnly = false, string? token = null)
    {
        var dataDir = Path.Combine(_dir, "data");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "cgroup.controllers"), "cpu memory pids\n");
        return new NodeWebContext
        {
            Cgroup = new CgroupV2(Root, Manager),
            Store = new SessionStore(dataDir),
            DataDir = dataDir,
            ReadOnly = readOnly,
            Token = token,
            IsLinux = true,
            Version = "1.2.3",
            UtcNow = () => Now,
            LocalNow = () => Now,
            DashboardHtml = "<html>dash</html>"
        };
    }

    private static (int Status, string ContentType, string Body) Call(NodeWebContext ctx, string method, string path,
        string query = "", string? body = null, string? auth = null)
        => NodeWebRoutes.Handle(ctx, method, path, query, body, auth);

    [Fact]
    public void Dashboard_RootReturnsHtml_WithoutAuth()
    {
        var r = Call(Ctx(token: "secret"), "GET", "/");
        Assert.Equal(200, r.Status);
        Assert.StartsWith("text/html", r.ContentType);
        Assert.Equal("<html>dash</html>", r.Body);
        Assert.Equal(200, Call(Ctx(), "GET", "/index.html").Status);
    }

    [Fact]
    public void Api_RequiresBearerToken_WhenConfigured()
    {
        var ctx = Ctx(token: "secret");
        Assert.Equal(401, Call(ctx, "GET", "/api/node/health").Status);
        Assert.Equal(401, Call(ctx, "GET", "/api/node/health", auth: "Bearer wrong").Status);
        Assert.Equal(200, Call(ctx, "GET", "/api/node/health", auth: "Bearer secret").Status);
        Assert.Equal(200, Call(Ctx(), "GET", "/api/node/health").Status);   // 回环默认无 token
    }

    [Fact]
    public void Status_ReturnsVersionHostShapeAndScopes()
    {
        WriteScope("mempilot-low-20261222130000-111-abcd1234.scope");
        var r = Call(Ctx(), "GET", "/api/node/status");
        Assert.Equal(200, r.Status);
        using var doc = JsonDocument.Parse(r.Body);
        Assert.Equal("1.2.3", doc.RootElement.GetProperty("version").GetString());
        Assert.False(doc.RootElement.GetProperty("readOnly").GetBoolean());
        Assert.Equal(1, doc.RootElement.GetProperty("status").GetProperty("scopes").GetArrayLength());
        Assert.True(doc.RootElement.GetProperty("policy").TryGetProperty("autoFreeze", out _));
    }

    [Fact]
    public void SessionsAndHistory_ReadFromStore()
    {
        var ctx = Ctx();
        ctx.Store.AppendSession(new SessionRecord { Id = "abc", Unit = "u.scope", StartUtc = Now }, Now);
        ctx.Store.AppendScopeSnapshot(new SliceSnapshot { T = Now.AddMinutes(-5), SliceMemoryCurrentBytes = 100 }, Now);
        ctx.Store.AppendScopeSnapshot(new SliceSnapshot { T = Now.AddHours(-3), SliceMemoryCurrentBytes = 50 }, Now);

        using var sessions = JsonDocument.Parse(Call(ctx, "GET", "/api/node/sessions", "days=1&limit=10").Body);
        Assert.Equal(1, sessions.RootElement.GetProperty("count").GetInt32());

        using var history = JsonDocument.Parse(Call(ctx, "GET", "/api/node/history", "hours=1&limit=240").Body);
        Assert.Equal(1, history.RootElement.GetProperty("count").GetInt32());
        Assert.Equal(100, history.RootElement.GetProperty("snapshots")[0].GetProperty("sliceMemoryCurrentBytes").GetInt64());
    }

    [Fact]
    public void PolicyAndEvents_ReportConfiguredGroups()
    {
        WriteScope("mempilot-low-20261222130000-111-abcd1234.scope");
        var ctx = Ctx();
        File.WriteAllText(Path.Combine(ctx.DataDir, "policy.json"),
            """{"groups":{"low":{"priority":2,"freezable":true}}}""");

        using var doc = JsonDocument.Parse(Call(ctx, "GET", "/api/node/policy").Body);
        var g = doc.RootElement.GetProperty("groups")[0];
        Assert.Equal("low", g.GetProperty("group").GetString());
        Assert.Equal(2, g.GetProperty("priority").GetInt32());
        Assert.False(g.GetProperty("frozen").GetBoolean());

        ctx.Store.AppendPolicyEvent(new PolicyEvent { T = Now, Action = "freeze", Unit = "u.scope", Result = "ok" }, Now);
        using var ev = JsonDocument.Parse(Call(ctx, "GET", "/api/node/policy/events", "days=1&limit=10").Body);
        Assert.Equal(1, ev.RootElement.GetProperty("count").GetInt32());
        Assert.Equal("freeze", ev.RootElement.GetProperty("events")[0].GetProperty("action").GetString());
    }

    [Fact]
    public void Freeze_WritesCgroupAndLedger_UnfreezeRestores()
    {
        const string unit = "mempilot-low-20261222130000-111-abcd1234.scope";
        WriteScope(unit);
        var ctx = Ctx();
        var freeze = Call(ctx, "POST", "/api/node/freeze", body: """{"group":"low","reason":"test"}""");
        Assert.Equal(200, freeze.Status);
        var scopeDir = Path.Combine(SliceDir, unit);
        Assert.Equal("1", File.ReadAllText(Path.Combine(scopeDir, "cgroup.freeze")));
        Assert.Single(ctx.Store.ReadPolicyEvents(1, Now));

        // 假 cgroup 树不会像内核那样同步 events，手动反映冻结后的状态
        File.WriteAllText(Path.Combine(scopeDir, "cgroup.events"), "populated 1\nfrozen 1\n");
        var unfreeze = Call(ctx, "POST", "/api/node/unfreeze", body: """{"group":"low"}""");
        Assert.Equal(200, unfreeze.Status);
        Assert.Equal("0", File.ReadAllText(Path.Combine(scopeDir, "cgroup.freeze")));
        Assert.Equal(2, ctx.Store.ReadPolicyEvents(1, Now).Count);
    }

    [Fact]
    public void InvalidNumericQuery_Is400()
    {
        // v0.86.0：文档承诺非法 query 返回 400；旧实现静默回退默认值。
        var ctx = Ctx();
        Assert.Equal(400, Call(ctx, "GET", "/api/node/sessions", "days=abc").Status);
        Assert.Equal(400, Call(ctx, "GET", "/api/node/history", "hours=x").Status);
        Assert.Equal(400, Call(ctx, "GET", "/api/node/policy/events", "limit=1.5").Status);
        Assert.Equal(200, Call(ctx, "GET", "/api/node/sessions", "days=1&limit=10").Status);
    }

    [Fact]
    public void Freeze_ReadOnlyIs403_AndBadRequestsAre400()
    {
        WriteScope("mempilot-low-20261222130000-111-abcd1234.scope");
        Assert.Equal(403, Call(Ctx(readOnly: true), "POST", "/api/node/freeze", body: """{"group":"low"}""").Status);
        Assert.Equal(400, Call(Ctx(), "POST", "/api/node/freeze", body: "{bad").Status);
        Assert.Equal(400, Call(Ctx(), "POST", "/api/node/freeze", body: """{"group":"Bad Name"}""").Status);
        Assert.Equal(400, Call(Ctx(), "POST", "/api/node/freeze", body: "{}").Status);
        Assert.Equal(400, Call(Ctx(), "POST", "/api/node/unfreeze", body: "{}").Status);
    }

    [Fact]
    public void Freeze_WriteFailure_Returns409_WithReport()
    {
        // v0.84.0（R-06）：cgroup 写失败必须是错误状态，不能返回 200 让调用方以为冻结成功。
        const string unit = "mempilot-low-20261222130000-111-abcd1234.scope";
        WriteScope(unit);
        var freezeFile = Path.Combine(SliceDir, unit, "cgroup.freeze");
        File.SetAttributes(freezeFile, FileAttributes.ReadOnly);
        try
        {
            var r = Call(Ctx(), "POST", "/api/node/freeze", body: """{"group":"low"}""");
            Assert.Equal(409, r.Status);
            Assert.Contains("apply_failed", r.Body);
            Assert.Contains("error", r.Body);
        }
        finally { File.SetAttributes(freezeFile, FileAttributes.Normal); }
    }

    [Fact]
    public void UnknownPath404_AndMethod405()
    {
        var ctx = Ctx();
        Assert.Equal(404, Call(ctx, "GET", "/nope").Status);
        Assert.Equal(404, Call(ctx, "GET", "/api/node/nope").Status);
        Assert.Equal(405, Call(ctx, "POST", "/api/node/status").Status);
        Assert.Equal(405, Call(ctx, "GET", "/api/node/freeze").Status);
    }

    [Fact]
    public void EmbeddedDashboard_IsLoadableAndHasMarkers()
    {
        var html = DashboardResource.Load();
        Assert.Contains("<title>MemPilot node</title>", html);
        Assert.Contains("mempilot-node-token", html);
        Assert.Contains("/api/node/status", html);
    }

    [Fact]
    public void ParseQuery_AndAuthorizationHelper()
    {
        var q = NodeWebRoutes.ParseQuery("days=3&limit=10&name=a%20b");
        Assert.Equal("3", q["days"]);
        Assert.Equal("a b", q["name"]);
        Assert.True(NodeWebRoutes.IsAuthorized(null, null));
        Assert.False(NodeWebRoutes.IsAuthorized("t", null));
        Assert.True(NodeWebRoutes.IsAuthorized("t", "Bearer t"));
    }

    // ---------- v0.88.0（R23-04 / R23-05） ----------

    [Fact]
    public void RequireToken_Context_RejectsEmptyToken()
    {
        // 非回环监听必须带 token：IsAuthorized/路由在 RequireToken 下遇到空 token 一律 401。
        Assert.True(NodeWebRoutes.IsAuthorized(null, null, requireToken: false));
        Assert.False(NodeWebRoutes.IsAuthorized(null, null, requireToken: true));
        Assert.False(NodeWebRoutes.IsAuthorized("", "Bearer ", requireToken: true));

        var ctx = new NodeWebContext
        {
            DataDir = Path.Combine(_dir, "data-require"),
            Store = new SessionStore(Path.Combine(_dir, "data-require")),
            Token = null,
            RequireToken = true,
            IsLinux = true,
            Version = "1.2.3"
        };
        Directory.CreateDirectory(ctx.DataDir);
        Assert.Equal(401, Call(ctx, "GET", "/api/node/health").Status);
        Assert.Equal(200, Call(ctx, "GET", "/").Status);   // 看板页仍可看（无写权限）
    }

    [Fact]
    public void UnfreezeAll_OnlyTouchesOwnLedgerScopes_UnlessIncludeOrphans()
    {
        const string ours = "mempilot-low-20261222130000-111-abcd1234.scope";
        const string orphan = "mempilot-high-20261222130000-112-abcd1234.scope";
        WriteScope(ours, frozen: "1");
        WriteScope(orphan, frozen: "1");
        var ctx = Ctx();
        ctx.Store.AppendPolicyEvent(new PolicyEvent { T = Now, Action = "freeze", Unit = ours, Result = "ok" }, Now);

        // 默认 all：只解冻账本自有的 ours，跳过 orphan（报告里标明 not owned）。
        var r1 = Call(ctx, "POST", "/api/node/unfreeze", body: """{"all":true}""");
        Assert.Equal(200, r1.Status);
        Assert.Equal("0", File.ReadAllText(Path.Combine(SliceDir, ours, "cgroup.freeze")));
        Assert.Equal("1", File.ReadAllText(Path.Combine(SliceDir, orphan, "cgroup.freeze")));
        Assert.Contains("not owned", r1.Body);

        // 显式 includeOrphans 才动 orphan。
        var r2 = Call(ctx, "POST", "/api/node/unfreeze", body: """{"all":true,"includeOrphans":true}""");
        Assert.Equal(200, r2.Status);
        Assert.Equal("0", File.ReadAllText(Path.Combine(SliceDir, orphan, "cgroup.freeze")));
    }

    [Fact]
    public void Freeze_LedgerWriteFailure_Returns409()
    {
        // v0.88.0（R23-05）：cgroup 写成功但账本写失败 —— 报告带 error，Web 返回 409。
        // 用一个「数据目录是普通文件」的 store 让 AppendPolicyEvent 抛异常。
        const string unit = "mempilot-low-20261222130000-111-abcd1234.scope";
        WriteScope(unit);
        var blocker = Path.Combine(_dir, "ledger-blocker");
        File.WriteAllText(blocker, "x");
        var ctx = new NodeWebContext
        {
            Cgroup = new CgroupV2(Root, Manager),
            Store = new SessionStore(blocker),
            DataDir = Path.Combine(_dir, "data-ledger-fail"),
            IsLinux = true,
            Version = "1.2.3",
            UtcNow = () => Now,
            LocalNow = () => Now,
        };
        Directory.CreateDirectory(ctx.DataDir);
        var r = Call(ctx, "POST", "/api/node/freeze", body: """{"group":"low","reason":"test"}""");
        Assert.Equal(409, r.Status);
        Assert.Contains("ledger_write_failed", r.Body);
    }

    // ---------- v0.95.0：/api/node/health 心跳与节点健康状态 ----------

    [Fact]
    public void Health_WithoutHeartbeat_StaysOkForApi_ButNodeStatusDown()
    {
        var ctx = Ctx();
        ctx = new NodeWebContext
        {
            Cgroup = ctx.Cgroup, Store = ctx.Store, DataDir = ctx.DataDir,
            IsLinux = true, Version = "1.2.3", UtcNow = () => Now, LocalNow = () => Now,
            StartedUtc = Now.AddSeconds(-90)
        };
        var r = Call(ctx, "GET", "/api/node/health");
        Assert.Equal(200, r.Status);
        using var doc = JsonDocument.Parse(r.Body);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());   // API 可达的旧语义不变
        Assert.Equal("1.2.3", doc.RootElement.GetProperty("version").GetString());
        Assert.False(doc.RootElement.GetProperty("readOnly").GetBoolean());
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("down", doc.RootElement.GetProperty("nodeStatus").GetString());
        Assert.Equal(90, doc.RootElement.GetProperty("uptimeSeconds").GetInt64());
        var daemon = doc.RootElement.GetProperty("daemon");
        Assert.False(daemon.GetProperty("present").GetBoolean());
        Assert.False(daemon.GetProperty("running").GetBoolean());
        Assert.True(daemon.GetProperty("stale").GetBoolean());
    }

    [Fact]
    public void Health_FreshHeartbeat_IsOk_AndReflectsDegradedAndDeadPid()
    {
        var dataDir = Path.Combine(_dir, "health-data");
        Directory.CreateDirectory(dataDir);
        var snapshot = new HealthSnapshot
        {
            Pid = 4321, Version = "1.2.3", StartedUtc = Now.AddMinutes(-10),
            LastTickUtc = Now.AddSeconds(-1), Running = true, Ticks = 7,
            IntervalSeconds = 5, PolicyMode = "observe-only", UncleanRestarts = 1
        };
        Assert.True(HealthHeartbeatFile.Write(dataDir, snapshot));
        var ctx = new NodeWebContext
        {
            DataDir = dataDir, Store = new SessionStore(dataDir), IsLinux = true,
            Version = "1.2.3", UtcNow = () => Now, LocalNow = () => Now,
            StartedUtc = Now.AddMinutes(-5)
        };
        var r = Call(ctx, "GET", "/api/node/health");
        Assert.Equal(200, r.Status);
        using (var doc = JsonDocument.Parse(r.Body))
        {
            Assert.Equal("ok", doc.RootElement.GetProperty("nodeStatus").GetString());
            Assert.Equal(300, doc.RootElement.GetProperty("uptimeSeconds").GetInt64());
            var d = doc.RootElement.GetProperty("daemon");
            Assert.True(d.GetProperty("present").GetBoolean());
            Assert.True(d.GetProperty("running").GetBoolean());
            Assert.False(d.GetProperty("stale").GetBoolean());
            Assert.Equal(4321, d.GetProperty("pid").GetInt32());
            Assert.Equal(7, d.GetProperty("ticks").GetInt64());
            Assert.Equal(30, d.GetProperty("staleThresholdSeconds").GetInt32());
            Assert.Equal("observe-only", d.GetProperty("policyMode").GetString());
        }

        // 连续错误达到阈值 → degraded
        snapshot.ConsecutiveErrors = NodeHealthEvaluator.ErrorDegradedThreshold;
        snapshot.LastError = "sample: boom";
        HealthHeartbeatFile.Write(dataDir, snapshot);
        using (var doc = JsonDocument.Parse(Call(ctx, "GET", "/api/node/health").Body))
        {
            Assert.Equal("degraded", doc.RootElement.GetProperty("nodeStatus").GetString());
            var d = doc.RootElement.GetProperty("daemon");
            Assert.True(d.GetProperty("degraded").GetBoolean());
            Assert.Equal(3, d.GetProperty("consecutiveErrors").GetInt32());
            Assert.Equal("sample: boom", d.GetProperty("lastError").GetString());
        }

        // 注入假 /proc：pid 不在 → stale + down
        var procRoot = Path.Combine(_dir, "proc-health");
        Directory.CreateDirectory(procRoot);
        var ctxDead = new NodeWebContext
        {
            DataDir = dataDir, Store = new SessionStore(dataDir), IsLinux = true,
            Version = "1.2.3", UtcNow = () => Now, LocalNow = () => Now, ProcRoot = procRoot
        };
        using (var doc = JsonDocument.Parse(Call(ctxDead, "GET", "/api/node/health").Body))
        {
            Assert.Equal("down", doc.RootElement.GetProperty("nodeStatus").GetString());
            var d = doc.RootElement.GetProperty("daemon");
            Assert.False(d.GetProperty("processAlive").GetBoolean());
            Assert.True(d.GetProperty("stale").GetBoolean());
            Assert.False(d.GetProperty("running").GetBoolean());
        }
        Directory.CreateDirectory(Path.Combine(procRoot, "4321"));
        using (var doc = JsonDocument.Parse(Call(ctxDead, "GET", "/api/node/health").Body))
        {
            // PID 现在存活、心跳新鲜 → 不再 down；但快照里仍有 3 次连续错误 → degraded
            Assert.Equal("degraded", doc.RootElement.GetProperty("nodeStatus").GetString());
            var d = doc.RootElement.GetProperty("daemon");
            Assert.True(d.GetProperty("processAlive").GetBoolean());
            Assert.False(d.GetProperty("stale").GetBoolean());
            Assert.True(d.GetProperty("running").GetBoolean());
        }
    }
}

/// <summary>v0.81.0：真实 TcpListener HTTP 传输。</summary>
public class NodeWebServerTcpTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-web-tcp-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public async Task ServesDashboardAndApiOverHttp()
    {
        var dataDir = Path.Combine(_dir, "data");
        Directory.CreateDirectory(dataDir);
        var ctx = new NodeWebContext
        {
            Cgroup = null,
            Store = new SessionStore(dataDir),
            DataDir = dataDir,
            ReadOnly = true,
            Token = null,
            IsLinux = true,
            Version = "1.2.3",
            DashboardHtml = "<html>dash-marker</html>"
        };
        using var server = new NodeWebServer(ctx, IPAddress.Loopback, 0);
        server.Start();
        var port = server.Endpoint.Port;
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        var html = await client.GetStringAsync($"http://127.0.0.1:{port}/");
        Assert.Contains("dash-marker", html);

        using var health = await client.GetAsync($"http://127.0.0.1:{port}/api/node/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("\"ok\":true", await health.Content.ReadAsStringAsync());

        using var post = await client.PostAsync($"http://127.0.0.1:{port}/api/node/freeze",
            new StringContent("{\"group\":\"low\"}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);   // read-only

        using var missing = await client.GetAsync($"http://127.0.0.1:{port}/x");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // v0.88.0（R23-04）：空 body 的写请求（Content-Length: 0）也必须过 Content-Type/Origin/Host
        // 校验——旧实现只挂在 Content-Length>0 的分支里，这种请求会直达路由（400 group_required）。
        using (var tcpEmpty = new System.Net.Sockets.TcpClient())
        {
            await tcpEmpty.ConnectAsync(IPAddress.Loopback, port);
            using var rawEmpty = tcpEmpty.GetStream();
            var headEmpty = $"POST /api/node/freeze HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Length: 0\r\n\r\n";
            await rawEmpty.WriteAsync(System.Text.Encoding.ASCII.GetBytes(headEmpty));
            using var readerEmpty = new StreamReader(rawEmpty, System.Text.Encoding.ASCII);
            var statusEmpty = await readerEmpty.ReadLineAsync();
            Assert.Contains("415", statusEmpty);
        }

        // 带 JSON Content-Type 但跨端口 Origin 的写请求同样被拒。
        using (var tcpOrigin = new System.Net.Sockets.TcpClient())
        {
            await tcpOrigin.ConnectAsync(IPAddress.Loopback, port);
            using var rawOrigin = tcpOrigin.GetStream();
            var otherPort = port == 65535 ? port - 1 : port + 1;
            var headOrigin = $"POST /api/node/freeze HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n"
                + $"Content-Type: application/json\r\nOrigin: http://127.0.0.1:{otherPort}\r\nContent-Length: 0\r\n\r\n";
            await rawOrigin.WriteAsync(System.Text.Encoding.ASCII.GetBytes(headOrigin));
            using var readerOrigin = new StreamReader(rawOrigin, System.Text.Encoding.ASCII);
            var statusOrigin = await readerOrigin.ReadLineAsync();
            Assert.Contains("403", statusOrigin);
        }

        // 请求体上限（64 KB）在路由之前生效。用原始 TCP 只发 header：
        // 服务器拒收会直接关闭连接，HttpClient 在写 body 时会先得到连接重置而不是 413。
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        using var raw = tcp.GetStream();
        var head = "POST /api/node/freeze HTTP/1.1\r\nHost: x\r\nContent-Type: application/json\r\nContent-Length: 70000\r\n\r\n";
        await raw.WriteAsync(System.Text.Encoding.ASCII.GetBytes(head));
        using var reader = new StreamReader(raw, System.Text.Encoding.ASCII);
        var statusLine = await reader.ReadLineAsync();
        Assert.Contains("413", statusLine);
    }

    /// <summary>v0.104.0（D02）：真实 TCP 下伪造 Host 的 GET /api/node/sessions 返回 403（DNS rebinding）。</summary>
    [Fact]
    public async Task ApiGetWithForgedHost_IsRejected()
    {
        var dataDir = Path.Combine(_dir, "data-dns");
        Directory.CreateDirectory(dataDir);
        var ctx = new NodeWebContext
        {
            Cgroup = null,
            Store = new SessionStore(dataDir),
            DataDir = dataDir,
            ReadOnly = true,
            Token = null,
            IsLinux = true,
            Version = "1.2.3",
            DashboardHtml = "<html>dash</html>"
        };
        using var server = new NodeWebServer(ctx, IPAddress.Loopback, 0);
        server.Start();
        var port = server.Endpoint.Port;

        using (var tcp = new System.Net.Sockets.TcpClient())
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var raw = tcp.GetStream();
            var head = $"GET /api/node/sessions HTTP/1.1\r\nHost: evil.example:{port}\r\n\r\n";
            await raw.WriteAsync(System.Text.Encoding.ASCII.GetBytes(head));
            using var reader = new StreamReader(raw, System.Text.Encoding.ASCII);
            var statusLine = await reader.ReadLineAsync();
            Assert.Contains("403", statusLine);
            var rest = await reader.ReadToEndAsync();
            Assert.Contains("forbidden_host", rest);
        }

        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        using var ok = await client.GetAsync($"http://127.0.0.1:{port}/api/node/sessions");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }
}

/// <summary>v0.81.0：token 文件与 web 命令参数。</summary>
public class NodeTokenStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-token-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void LoadOrCreate_IsStable_AndReadExistingRequiresMinLength()
    {
        var t1 = NodeTokenStore.LoadOrCreate(_dir);
        Assert.True(t1.Length >= NodeTokenStore.MinTokenLength);
        Assert.Equal(t1, NodeTokenStore.LoadOrCreate(_dir));
        Assert.Equal(t1, NodeTokenStore.ReadExisting(_dir));

        File.WriteAllText(NodeTokenStore.PathFor(_dir), "short");
        Assert.Null(NodeTokenStore.ReadExisting(_dir));
    }
}

[Collection("node-cli-env")]
public class WebCommandTests
{
    [Fact]
    public void Parse_OptionsAndInvalidValues()
    {
        var o = WebCommand.Parse(new[] { "--port", "8080", "--host", "0.0.0.0", "--token", "abc",
            "--read-only", "--open", "--json" }, out var err);
        Assert.Null(err);
        Assert.Equal(8080, o!.Port);
        Assert.Equal("0.0.0.0", o.Host);
        Assert.Equal("abc", o.Token);
        Assert.True(o.ReadOnly);
        Assert.True(o.Open);
        Assert.True(o.Json);

        Assert.Null(WebCommand.Parse(new[] { "--port", "-1" }, out var e1));
        Assert.Contains("--port", e1);
        Assert.Null(WebCommand.Parse(new[] { "--bogus" }, out var e2));
        Assert.True(WebCommand.Parse(new[] { "--help" }, out _)!.Help);

        // v0.88.0（R23-04）：--token 不允许空串；--host :: 解析为非回环（须 token）。
        Assert.Null(WebCommand.Parse(new[] { "--token", "" }, out var e3));
        Assert.Contains("--token", e3);
        var v6 = WebCommand.Parse(new[] { "--host", "::" }, out var e4);
        Assert.Null(e4);
        Assert.False(WebCommand.IsLoopbackHost(v6!.Host));
    }

    [Fact]
    public void IsLoopbackHost_RecognizesLoopbackAndLocalhost()
    {
        Assert.True(WebCommand.IsLoopbackHost("127.0.0.1"));
        Assert.True(WebCommand.IsLoopbackHost("localhost"));
        Assert.True(WebCommand.IsLoopbackHost("::1"));
        Assert.False(WebCommand.IsLoopbackHost("0.0.0.0"));
        Assert.False(WebCommand.IsLoopbackHost("192.168.3.160"));
    }

    [EnvironmentFact("non-linux")]
    public void Run_OnWindowsWithoutCgroup_Returns1()
    {
        if (OperatingSystem.IsLinux()) TestSkip.Because("Windows-only test (non-Linux cgroup path)");
        var oldOut = Console.Out;
        var oldErr = Console.Error;
        try
        {
            Console.SetOut(new StringWriter());
            Console.SetError(new StringWriter());
            Assert.Equal(1, WebCommand.Run(Array.Empty<string>()));
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
    }
}

/// <summary>v0.84.0（R-06）：节点 web 的错误语义与浏览器写防护。</summary>
public class NodeWebSecurityTests
{
    private static Dictionary<string, string> H(params (string Key, string Value)[] kv)
        => kv.ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void WriteRequest_RequiresJsonContentType()
    {
        var r = NodeWebServer.ValidateWriteRequest(
            H(("Host", "127.0.0.1:52718"), ("Content-Type", "text/plain")), loopback: true);
        Assert.NotNull(r);
        Assert.Equal(415, r!.Value.Status);
    }

    [Fact]
    public void WriteRequest_RejectsCrossOrigin()
    {
        var bad = NodeWebServer.ValidateWriteRequest(
            H(("Host", "127.0.0.1:52718"), ("Content-Type", "application/json"), ("Origin", "http://evil.example")),
            loopback: true);
        Assert.NotNull(bad);
        Assert.Equal(403, bad!.Value.Status);

        var ok = NodeWebServer.ValidateWriteRequest(
            H(("Host", "127.0.0.1:52718"), ("Content-Type", "application/json"), ("Origin", "http://127.0.0.1:52718")),
            loopback: true);
        Assert.Null(ok);
    }

    [Fact]
    public void WriteRequest_ComparesFullAuthorityIncludingPort()
    {
        // v0.88.0（R23-04）：旧实现去掉端口，跨端口 Origin 被当成同源。
        var crossPort = NodeWebServer.ValidateWriteRequest(
            H(("Host", "127.0.0.1:52718"), ("Content-Type", "application/json"), ("Origin", "http://127.0.0.1:52719")),
            loopback: true);
        Assert.NotNull(crossPort);
        Assert.Equal(403, crossPort!.Value.Status);
        Assert.Contains("forbidden_origin", crossPort.Value.Body);

        var missingHost = NodeWebServer.ValidateWriteRequest(
            H(("Content-Type", "application/json")), loopback: true);
        Assert.NotNull(missingHost);
        Assert.Equal(400, missingHost!.Value.Status);
    }

    [Fact]
    public void WriteRequest_RejectsNonLoopbackHostWhenBoundToLoopback()
    {
        var bad = NodeWebServer.ValidateWriteRequest(
            H(("Host", "evil.example"), ("Content-Type", "application/json")), loopback: true);
        Assert.NotNull(bad);
        Assert.Equal(403, bad!.Value.Status);

        Assert.Null(NodeWebServer.ValidateWriteRequest(
            H(("Host", "evil.example"), ("Content-Type", "application/json")), loopback: false));
    }

    /// <summary>v0.104.0（D02）：GET 等所有 /api 请求也要校验 Host，防 DNS rebinding 读会话/路径。</summary>
    [Fact]
    public void ReadRequest_RejectsNonLoopbackHostWhenBoundToLoopback()
    {
        var bad = NodeWebServer.ValidateReadRequest(H(("Host", "evil.example:52718")), loopback: true);
        Assert.NotNull(bad);
        Assert.Equal(403, bad!.Value.Status);
        Assert.Contains("forbidden_host", bad.Value.Body);

        Assert.Null(NodeWebServer.ValidateReadRequest(H(("Host", "127.0.0.1:52718")), loopback: true));
        Assert.Null(NodeWebServer.ValidateReadRequest(H(("Host", "localhost:52718")), loopback: true));
        Assert.Null(NodeWebServer.ValidateReadRequest(H(("Host", "[::1]:52718")), loopback: true));
        Assert.Null(NodeWebServer.ValidateReadRequest(H(("Host", "evil.example:52718")), loopback: false));

        var missing = NodeWebServer.ValidateReadRequest(H(), loopback: true);
        Assert.NotNull(missing);
        Assert.Equal(400, missing!.Value.Status);
    }

    [Fact]
    public void IsAuthorized_UsesExactBearer()
    {
        Assert.True(NodeWebRoutes.IsAuthorized("secret", "Bearer secret"));
        Assert.False(NodeWebRoutes.IsAuthorized("secret", "Bearer secre"));
        Assert.False(NodeWebRoutes.IsAuthorized("secret", "Bearer secret2"));
        Assert.False(NodeWebRoutes.IsAuthorized("secret", "bearer secret"));
        Assert.False(NodeWebRoutes.IsAuthorized("secret", null));
        Assert.True(NodeWebRoutes.IsAuthorized(null, null));   // 回环默认不鉴权
    }

    [Fact]
    public void EndpointValidation_RejectsLinkLocal()
    {
        Assert.NotNull(MemPilot.Services.NodeApiClient.ValidateEndpoint("http://169.254.169.254/"));
        Assert.NotNull(MemPilot.Services.NodeApiClient.ValidateEndpoint("http://[fe80::1]/"));
        Assert.Null(MemPilot.Services.NodeApiClient.ValidateEndpoint("http://192.168.3.160:52718"));
        Assert.Null(MemPilot.Services.NodeApiClient.ValidateEndpoint("http://127.0.0.1:52718"));
    }
}
