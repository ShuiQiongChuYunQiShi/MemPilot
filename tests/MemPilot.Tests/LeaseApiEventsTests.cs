using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.94.0：API 层事件流——游标查询、长轮询、游标过期 410、SSE 回放/实时/Last-Event-ID/鉴权/连接上限、
/// /api/schema、/api/status 能力与限制、预算拒绝事件（task 实体）、无事件存储时的 503。
/// </summary>
public class LeaseApiEventsTests : IDisposable
{
    private const string Token = "test-token-0123456789abcdef";
    private readonly string _dir;
    private readonly LeaseEventStore _events;
    private readonly LeaseLedgerStore _ledger;
    private readonly LeaseManager _manager;
    private readonly LeaseApiService _api;
    private readonly int _port;

    public LeaseApiEventsTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-api-evts-" + Guid.NewGuid().ToString("N"));
        _events = new LeaseEventStore(_dir) { NodeId = "test-node" };
        _ledger = new LeaseLedgerStore(_dir);
        _manager = new LeaseManager { Ledger = _ledger, Events = _events };
        _manager.RestoreHook = Restore;
        _api = CreateApi(_dir, _manager);
        Assert.True(_api.Start(), "随机端口应能监听");
        _port = _api.BoundPort;
    }

    public void Dispose()
    {
        try { _api.Dispose(); } catch { }
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static LeaseApiService CreateApi(string dir, LeaseManager manager) => new(
        mem: () => new SystemMemoryInfo
        {
            AvailablePhysicalBytes = (long)(6.4 * 1024 * 1024 * 1024),
            TotalPhysicalBytes = (long)(31.7 * 1024 * 1024 * 1024),
            TotalCommitLimitBytes = (long)(55.4 * 1024 * 1024 * 1024),
            TotalCommittedBytes = (long)(38.0 * 1024 * 1024 * 1024)
        },
        reliefExecutor: Relief,
        manager: manager,
        token: () => Token,
        port: () => 0,
        planExecutor: Plan,
        resolveRequesterStartTime: null,
        canonicalizeProject: p => LeaseManager.NormalizeProject(p),
        budgetResolver: ResolveBudget);

    private static (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended) Relief(
        LeaseRequest req, LeasePolicy policy)
    {
        var suspended = policy == LeasePolicy.Hard
            ? new List<LeaseSuspendedProcess>
            {
                new() { Pid = 4242, Name = "idle.exe", StartTime = DateTime.UtcNow, Outcome = "pending" }
            }
            : new List<LeaseSuspendedProcess>();
        return (new LeaseReliefResult(2, 8.5, "fake relief", Action: "full",
                Suspended: suspended.Count, SuspendCandidates: suspended.Count),
            suspended);
    }

    private static (int restored, int failed) Restore(LeaseInfo lease)
    {
        foreach (var s in lease.Suspended)
        {
            s.Restored = true;
            s.Outcome = "restored";
            s.RestoreNote = "ok";
        }
        return (lease.Suspended.Count, 0);
    }

    private static LeasePlan Plan(LeaseRequest req, LeasePolicy policy) => new()
    {
        TargetAvailableGb = req.TargetAvailableGb,
        CurrentAvailableGb = 5,
        ProjectedAvailableGb = policy == LeasePolicy.Hard ? 10 : 5,
        ShortfallGb = Math.Max(0, req.TargetAvailableGb - (policy == LeasePolicy.Hard ? 10 : 5)),
        Feasible = policy == LeasePolicy.Hard && req.TargetAvailableGb <= 10,
        Policy = policy == LeasePolicy.Hard ? "hard" : "soft",
        ProjectionBasis = policy == LeasePolicy.Hard ? "hard-upper-bound" : "current-only",
        WouldSuspend = new List<LeasePlanSuspend>(),
        Excluded = new LeasePlanExcluded { Total = 0, ByReason = new Dictionary<string, int>() }
    };

    private static IReadOnlyList<LeaseBudgetScope> ResolveBudget(LeaseRequest req)
    {
        if (string.Equals(req.Project, "budgeted", StringComparison.OrdinalIgnoreCase))
            return new[] { new LeaseBudgetScope { Kind = "project", Target = "budgeted", BudgetMb = 8192, Source = "policy" } };
        return Array.Empty<LeaseBudgetScope>();
    }

    private async Task<(int status, string body)> Call(string method, string path, string? body = null,
        string? token = Token, string? lastEventId = null, int timeoutSeconds = 20)
    {
        using var client = new TcpClient("127.0.0.1", _port);
        using var stream = client.GetStream();
        var sb = new StringBuilder();
        sb.Append($"{method} {path} HTTP/1.1\r\nHost: 127.0.0.1\r\n");
        if (token != null) sb.Append($"Authorization: Bearer {token}\r\n");
        if (lastEventId != null) sb.Append($"Last-Event-ID: {lastEventId}\r\n");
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
        catch (OperationCanceledException)
        {
            return (-1, "client timeout");
        }
        var raw = Encoding.UTF8.GetString(ms.ToArray());
        var line1 = raw.Split("\r\n")[0];
        int status = int.TryParse(line1.Split(' ').ElementAtOrDefault(1), out var s) ? s : -1;
        var bodyStart = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return (status, bodyStart < 0 ? "" : raw[(bodyStart + 4)..]);
    }

    private static JsonElement Json(string body) => JsonDocument.Parse(body).RootElement.Clone();

    private async Task<(TcpClient client, NetworkStream stream, StringBuilder seen)> OpenSse(string path,
        string? token = Token, string? lastEventId = null)
    {
        var client = new TcpClient("127.0.0.1", _port);
        var stream = client.GetStream();
        var sb = new StringBuilder();
        sb.Append($"GET {path} HTTP/1.1\r\nHost: 127.0.0.1\r\nAccept: text/event-stream\r\n");
        if (token != null) sb.Append($"Authorization: Bearer {token}\r\n");
        if (lastEventId != null) sb.Append($"Last-Event-ID: {lastEventId}\r\n");
        sb.Append("\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(sb.ToString()));
        return (client, stream, new StringBuilder());
    }

    private static async Task<string> ReadUntilAsync(NetworkStream stream, StringBuilder sb,
        Func<string, bool> done, int timeoutMs = 5000)
    {
        var buf = new byte[8192];
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            while (!done(sb.ToString()))
            {
                int n = await stream.ReadAsync(buf, cts.Token);
                if (n <= 0) break;
                sb.Append(Encoding.UTF8.GetString(buf, 0, n));
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        return sb.ToString();
    }

    private async Task<string> AcquireAsync(string requester, string taskId = "", double gb = 6,
        string? project = null, string extra = "")
    {
        var task = string.IsNullOrEmpty(taskId) ? "" : $",\"taskId\":\"{taskId}\"";
        var proj = project == null ? "" : $",\"project\":\"{project}\"";
        var body = $$"""{"targetAvailableGb":{{gb}},"policy":"soft","requester":"{{requester}}"{{task}}{{proj}}{{extra}}}""";
        var (status, resp) = await Call("POST", "/api/lease", body);
        Assert.Equal(200, status);
        return Json(resp).GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task LeaseAndRelease_EmitEvents_QueryWithCursorAndTypes()
    {
        var (ps, pb) = await Call("POST", "/api/plan",
            """{"targetAvailableGb":6,"policy":"soft","requester":"job-a","taskId":" task-1 "}""");
        Assert.Equal(200, ps);
        var planId = Json(pb).GetProperty("planId").GetString()!;

        var (ls, lb) = await Call("POST", "/api/lease",
            $$"""{"targetAvailableGb":6,"policy":"soft","requester":"job-a","taskId":" task-1 ","planId":"{{planId}}"}""");
        Assert.Equal(200, ls);
        var lease = Json(lb);
        var id = lease.GetProperty("id").GetString()!;
        Assert.Equal("task-1", lease.GetProperty("taskId").GetString());
        Assert.Equal(planId, lease.GetProperty("plan").GetProperty("planId").GetString());

        // 初始快照（无 after）：返回最近事件，cursor/latestCursor 指向最新
        var (es, eb) = await Call("GET", "/api/events");
        Assert.Equal(200, es);
        var feed = Json(eb);
        Assert.Equal(1, feed.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(1, feed.GetProperty("events").GetArrayLength());
        var started = feed.GetProperty("events")[0];
        Assert.Equal("lease.started", started.GetProperty("type").GetString());
        Assert.Equal("task-1", started.GetProperty("taskId").GetString());
        Assert.Equal(id, started.GetProperty("leaseId").GetString());
        Assert.Equal("job-a", started.GetProperty("requester").GetString());
        Assert.Equal(JsonValueKind.Null, started.GetProperty("project").ValueKind);
        Assert.Equal("active", started.GetProperty("verdict").GetString());
        Assert.Equal("test-node", started.GetProperty("node").GetProperty("id").GetString());
        Assert.Equal("evt-000000000001", started.GetProperty("cursor").GetString());
        Assert.Equal("evt-000000000001", feed.GetProperty("cursor").GetString());
        Assert.Equal("evt-000000000001", feed.GetProperty("latestCursor").GetString());
        Assert.Equal("evt-000000000001", feed.GetProperty("earliestCursor").GetString());

        // 显式 after + types
        var (s2, b2) = await Call("GET", "/api/events?after=evt-000000000000&limit=1");
        Assert.Equal(200, s2);
        Assert.Equal(1, Json(b2).GetProperty("events").GetArrayLength());
        var (s3, b3) = await Call("GET", "/api/events?after=evt-000000000001&types=lease.started");
        Assert.Equal(200, s3);
        Assert.Equal(0, Json(b3).GetProperty("events").GetArrayLength());
        Assert.Equal("evt-000000000001", Json(b3).GetProperty("cursor").GetString());

        // 归还 → released 事件 + 账本证据带 taskId
        var (ds, db) = await Call("DELETE", $"/api/lease/{id}");
        Assert.Equal(200, ds);
        Assert.Equal("verified", Json(db).GetProperty("verdict").GetString());
        var (s4, b4) = await Call("GET", "/api/events?after=evt-000000000001");
        Assert.Equal(200, s4);
        var afterEvents = Json(b4).GetProperty("events");
        Assert.Equal(1, afterEvents.GetArrayLength());
        Assert.Equal("lease.released", afterEvents[0].GetProperty("type").GetString());
        Assert.Equal("released", afterEvents[0].GetProperty("state").GetString());
        Assert.Equal("verified", afterEvents[0].GetProperty("verdict").GetString());
        Assert.Equal("not-required", afterEvents[0].GetProperty("restore").GetProperty("verdict").GetString());
        var (evs, evb) = await Call("GET", $"/api/lease/{id}/evidence");
        Assert.Equal(200, evs);
        Assert.Equal("task-1", Json(evb).GetProperty("taskId").GetString());

        // 非法游标 400；limit 钳制不报错
        var (bs, bb) = await Call("GET", "/api/events?after=not-a-cursor");
        Assert.Equal(400, bs);
        Assert.Equal("bad_cursor", Json(bb).GetProperty("error").GetString());
        var (clampS, clampB) = await Call("GET", "/api/events?limit=9999");
        Assert.Equal(200, clampS);
        Assert.Equal(2, Json(clampB).GetProperty("events").GetArrayLength());
    }

    [Fact]
    public async Task LongPoll_ReturnsWhenEventArrives_AndTimesOutEmpty()
    {
        var (s0, b0) = await Call("GET", "/api/events");
        Assert.Equal(200, s0);
        Assert.Equal("evt-000000000000", Json(b0).GetProperty("cursor").GetString());

        var started = DateTime.UtcNow;
        var pollTask = Task.Run(() => Call("GET", "/api/events?after=evt-000000000000&waitSeconds=5", timeoutSeconds: 10));
        await Task.Delay(200);
        await AcquireAsync("job-live", "t-live");
        var (ps, pb) = await pollTask;
        var elapsed = (DateTime.UtcNow - started).TotalSeconds;
        Assert.Equal(200, ps);
        Assert.True(elapsed < 4.5, $"long-poll should wake on new event, took {elapsed:F1}s");
        var events = Json(pb).GetProperty("events");
        Assert.Equal(1, events.GetArrayLength());
        Assert.Equal("lease.started", events[0].GetProperty("type").GetString());
        Assert.Equal("job-live", events[0].GetProperty("requester").GetString());
        Assert.Equal("t-live", events[0].GetProperty("taskId").GetString());
        Assert.Equal("evt-000000000001", Json(pb).GetProperty("cursor").GetString());

        // 超时：无新事件，等待约 waitSeconds 后返回空列表且 cursor 保持
        var t2 = DateTime.UtcNow;
        var (ts, tb) = await Call("GET", "/api/events?after=evt-000000000001&waitSeconds=1", timeoutSeconds: 10);
        var waited = (DateTime.UtcNow - t2).TotalSeconds;
        Assert.Equal(200, ts);
        Assert.True(waited >= 0.8, $"long-poll should wait for timeout, waited {waited:F2}s");
        Assert.True(waited < 4.5, $"long-poll timeout too slow: {waited:F2}s");
        Assert.Equal(0, Json(tb).GetProperty("events").GetArrayLength());
        Assert.Equal("evt-000000000001", Json(tb).GetProperty("cursor").GetString());
    }

    [Fact]
    public async Task CursorExpired_Returns410_OnEventsAndSse()
    {
        var staleDir = Path.Combine(TestTmp.Dir, "lease-api-evts-stale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staleDir);
        var now = DateTime.UtcNow.AddHours(-1);
        var lines = new StringBuilder();
        foreach (var seq in new long[] { 5, 6 })
        {
            var entry = new LeaseEventEntry
            {
                SchemaVersion = 1, Seq = seq, Cursor = LeaseEvents.CursorOf(seq), Type = LeaseEventTypes.Started,
                TimeUtc = now, Entity = new LeaseEventEntity { Kind = "lease", Id = "L" + seq },
                LeaseId = "L" + seq, Requester = "job", State = "active"
            };
            lines.Append(JsonSerializer.Serialize(entry)).Append('\n');
        }
        File.WriteAllText(Path.Combine(staleDir, "lease-events.jsonl"), lines.ToString(), new UTF8Encoding(false));
        var store = new LeaseEventStore(staleDir) { NodeId = "stale-node" };
        var manager = new LeaseManager { Events = store };
        using var api = CreateApi(staleDir, manager);
        Assert.True(api.Start());
        var port = api.BoundPort;

        async Task<(int, string)> Send(string path)
        {
            using var c = new TcpClient("127.0.0.1", port);
            using var st = c.GetStream();
            var req = $"GET {path} HTTP/1.1\r\nHost: 127.0.0.1\r\nAuthorization: Bearer {Token}\r\n\r\n";
            await st.WriteAsync(Encoding.UTF8.GetBytes(req));
            var buf = new byte[8192];
            using var ms = new MemoryStream();
            using var cts = new CancellationTokenSource(5000);
            try
            {
                int n;
                while ((n = await st.ReadAsync(buf, cts.Token)) > 0) ms.Write(buf, 0, n);
            }
            catch (OperationCanceledException) { }
            var raw = Encoding.UTF8.GetString(ms.ToArray());
            int status = int.TryParse(raw.Split("\r\n")[0].Split(' ').ElementAtOrDefault(1), out var s) ? s : -1;
            var idx = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            return (status, idx < 0 ? "" : raw[(idx + 4)..]);
        }

        var (s410, b410) = await Send("/api/events?after=evt-000000000002");
        Assert.Equal(410, s410);
        var expired = Json(b410);
        Assert.Equal("cursor_expired", expired.GetProperty("error").GetString());
        Assert.Equal("evt-000000000005", expired.GetProperty("earliestCursor").GetString());
        Assert.Equal("evt-000000000006", expired.GetProperty("latestCursor").GetString());

        var (sok, bok) = await Send("/api/events?after=evt-000000000004");
        Assert.Equal(200, sok);
        Assert.Equal(2, Json(bok).GetProperty("events").GetArrayLength());

        var (sseS, sseB) = await Send("/api/events/stream?after=evt-000000000002");
        Assert.Equal(410, sseS);
        Assert.Equal("cursor_expired", Json(sseB).GetProperty("error").GetString());

        try { Directory.Delete(staleDir, true); } catch { }
    }

    [Fact]
    public async Task Sse_ReplaysAfterCursor_AndStreamsLiveEvents()
    {
        var leaseId = await AcquireAsync("job-sse", "t-sse");
        Assert.Equal(200, (await Call("DELETE", $"/api/lease/{leaseId}")).status);

        // 回放：after=evt-0 → 收到 started + released
        var (client1, stream1, seen1) = await OpenSse("/api/events/stream?after=evt-000000000000");
        try
        {
            var text = await ReadUntilAsync(stream1, seen1,
                s => s.Contains("text/event-stream") && s.Contains("\"type\":\"lease.released\""));
            Assert.Contains("HTTP/1.1 200 OK", text);
            Assert.Contains("Content-Type: text/event-stream", text);
            Assert.Contains("retry: 1000", text);
            Assert.Contains("id: evt-000000000001", text);
            Assert.Contains("event: lease.started", text);
            Assert.Contains($"\"leaseId\":\"{leaseId}\"", text);
            Assert.Contains("id: evt-000000000002", text);
            Assert.Contains("event: lease.released", text);
        }
        finally { client1.Dispose(); }

        // 实时：从最新游标订阅 → 新事件到达即推送
        var (client2, stream2, seen2) = await OpenSse("/api/events/stream?after=evt-000000000002");
        try
        {
            await ReadUntilAsync(stream2, seen2, s => s.Contains("retry: 1000"), 3000);
            await AcquireAsync("job-sse-live", "t-live-2");
            var live = await ReadUntilAsync(stream2, seen2,
                s => s.Contains("event: lease.started") && s.Contains("job-sse-live"), 5000);
            Assert.Contains("event: lease.started", live);
            Assert.Contains("\"type\":\"lease.started\"", live);
            Assert.Contains("job-sse-live", live);
            Assert.Contains("t-live-2", live);
            Assert.Contains("id: evt-000000000003", live);
        }
        finally { client2.Dispose(); }
    }

    [Fact]
    public async Task Sse_LastEventIdHeader_OverridesQuery_AndAuthIsRequired()
    {
        var l1 = await AcquireAsync("job-old", "t-old");
        var l2 = await AcquireAsync("job-new", "t-new");
        Assert.Equal(200, (await Call("DELETE", $"/api/lease/{l2}")).status);

        // Last-Event-ID=evt-2 覆盖 query after=evt-0：不重放旧事件，只推新事件
        var (client, stream, seen) = await OpenSse("/api/events/stream?after=evt-000000000000",
            lastEventId: "evt-000000000002");
        try
        {
            await ReadUntilAsync(stream, seen, s => s.Contains("retry: 1000"), 3000);
            Assert.DoesNotContain($"\"leaseId\":\"{l1}\"", seen.ToString());
            await AcquireAsync("job-after-header", "t-after");
            var text = await ReadUntilAsync(stream, seen, s => s.Contains("job-after-header"), 5000);
            Assert.Contains("job-after-header", text);
            Assert.DoesNotContain($"\"leaseId\":\"{l1}\"", text);
        }
        finally { client.Dispose(); }

        // 鉴权：缺 token → 401 JSON；坏游标 → 400；无事件存储见另一测试
        var (c401, s401, seen401) = await OpenSse("/api/events/stream", token: null);
        try
        {
            var t = await ReadUntilAsync(s401, seen401, s => s.Contains("unauthorized"), 3000);
            Assert.Contains("401", t);
            Assert.Contains("unauthorized", t);
        }
        finally { c401.Dispose(); }

        var (c400, s400, seen400) = await OpenSse("/api/events/stream?after=bogus");
        try
        {
            var t = await ReadUntilAsync(s400, seen400, s => s.Contains("bad_cursor"), 3000);
            Assert.Contains("400", t);
            Assert.Contains("bad_cursor", t);
        }
        finally { c400.Dispose(); }
    }

    [Fact]
    public async Task Sse_ConnectionCap_Returns503SseBusy()
    {
        var held = new List<TcpClient>();
        try
        {
            for (int i = 0; i < LeaseApiService.MaxSseConnections; i++)
            {
                var (c, s, seen) = await OpenSse("/api/events/stream?after=evt-000000000000");
                var text = await ReadUntilAsync(s, seen, t => t.Contains("retry: 1000"), 3000);
                Assert.Contains("200 OK", text);
                held.Add(c);
            }
            var (c9, s9, seen9) = await OpenSse("/api/events/stream?after=evt-000000000000");
            try
            {
                var text = await ReadUntilAsync(s9, seen9, t => t.Contains("sse_busy"), 3000);
                Assert.Contains("503", text);
                Assert.Contains("sse_busy", text);
                Assert.Contains($"\"maxSseConnections\":{LeaseApiService.MaxSseConnections}", text);
            }
            finally { c9.Dispose(); }
        }
        finally
        {
            foreach (var c in held) c.Dispose();
        }
    }

    [Fact]
    public async Task SchemaAndStatus_ExposeV094CapabilitiesAndLimits()
    {
        var (sNoAuth, _) = await Call("GET", "/api/schema", token: null);
        Assert.Equal(401, sNoAuth);

        var (ss, sb) = await Call("GET", "/api/schema");
        Assert.Equal(200, ss);
        var schema = Json(sb);
        Assert.Equal(1, schema.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("test-node", schema.GetProperty("node").GetProperty("id").GetString());
        Assert.Contains("task", schema.GetProperty("kinds").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("lease", schema.GetProperty("kinds").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("resource", schema.GetProperty("kinds").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(16, schema.GetProperty("eventTypes").GetArrayLength());
        Assert.True(schema.TryGetProperty("endpoints", out _));

        var (st, body) = await Call("GET", "/api/status");
        Assert.Equal(200, st);
        var status = Json(body);
        Assert.Equal(1, status.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("test-node", status.GetProperty("nodeId").GetString());
        Assert.StartsWith("evt-", status.GetProperty("eventsLatestCursor").GetString());
        Assert.Equal(0, status.GetProperty("sseConnections").GetInt32());
        var caps = status.GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()).ToList();
        foreach (var cap in new[] { "lease.events", "lease.sse", "lease.schema", "lease.task-schema",
                                        "lease.domains", "lease.resources", "lease.service" })
            Assert.Contains(cap, caps);
        Assert.DoesNotContain("lease.shadows", caps);   // 本测试未注入 shadowProvider
        var limits = status.GetProperty("limits");
        Assert.Equal(LeaseEventStore.MaxEntries, limits.GetProperty("eventsMaxEntries").GetInt32());
        Assert.Equal(LeaseEventStore.RetentionDays, limits.GetProperty("eventsRetentionDays").GetInt32());
        Assert.Equal(LeaseApiService.MaxEventWaitSeconds, limits.GetProperty("maxEventWaitSeconds").GetInt32());
        Assert.Equal(LeaseApiService.MaxEventLimit, limits.GetProperty("maxEventLimit").GetInt32());
        Assert.Equal(LeaseApiService.MaxSseConnections, limits.GetProperty("maxSseConnections").GetInt32());
        Assert.Equal(LeaseApiService.MaxEventWaiters, limits.GetProperty("maxEventWaiters").GetInt32());
    }

    [Fact]
    public async Task BudgetRejected_EmitsTaskEvent_AndCreatesNoLease()
    {
        var body = """{"targetAvailableGb":10,"policy":"soft","requester":"budget-job","project":"budgeted","taskId":" budget-job "}""";
        var (s, b) = await Call("POST", "/api/lease", body);
        Assert.Equal(409, s);
        Assert.Equal("lease_budget_exceeded", Json(b).GetProperty("error").GetString());

        var (es, eb) = await Call("GET", "/api/events?types=lease.budget_rejected");
        Assert.Equal(200, es);
        var events = Json(eb).GetProperty("events");
        Assert.Equal(1, events.GetArrayLength());
        var ev = events[0];
        Assert.Equal("lease.budget_rejected", ev.GetProperty("type").GetString());
        Assert.Equal("task", ev.GetProperty("entity").GetProperty("kind").GetString());
        Assert.Equal("budget-job", ev.GetProperty("entity").GetProperty("id").GetString());
        Assert.Equal("budget-job", ev.GetProperty("taskId").GetString());
        Assert.Equal("rejected", ev.GetProperty("state").GetString());
        Assert.Contains("project:budgeted", ev.GetProperty("detail").GetString());
        Assert.True(ev.GetProperty("budget").GetProperty("exceeded").GetBoolean());
        Assert.Equal("evt-000000000001", ev.GetProperty("cursor").GetString());

        var (ls, lb) = await Call("GET", "/api/leases");
        Assert.Equal(200, ls);
        Assert.Equal(0, Json(lb).GetArrayLength());
        var (ledS, ledB) = await Call("GET", "/api/leases/ledger");
        Assert.Equal(200, ledS);
        Assert.Equal(0, Json(ledB).GetProperty("total").GetInt32());
        Assert.False(File.Exists(Path.Combine(_dir, "lease-ledger.jsonl")));
    }

    [Fact]
    public async Task NoEventsStore_Returns503_AndStatusIsSafe()
    {
        var dir2 = Path.Combine(TestTmp.Dir, "lease-api-evts-none-" + Guid.NewGuid().ToString("N"));
        var manager = new LeaseManager();
        using var api = CreateApi(dir2, manager);
        Assert.True(api.Start());
        var port = api.BoundPort;

        async Task<(int status, string body)> Send(string method, string path)
        {
            using var c = new TcpClient("127.0.0.1", port);
            using var st = c.GetStream();
            var req = $"{method} {path} HTTP/1.1\r\nHost: 127.0.0.1\r\nAuthorization: Bearer {Token}\r\n\r\n";
            await st.WriteAsync(Encoding.UTF8.GetBytes(req));
            var buf = new byte[8192];
            using var ms = new MemoryStream();
            using var cts = new CancellationTokenSource(5000);
            try
            {
                int n;
                while ((n = await st.ReadAsync(buf, cts.Token)) > 0) ms.Write(buf, 0, n);
            }
            catch (OperationCanceledException) { }
            var raw = Encoding.UTF8.GetString(ms.ToArray());
            int status = int.TryParse(raw.Split("\r\n")[0].Split(' ').ElementAtOrDefault(1), out var s) ? s : -1;
            var idx = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            return (status, idx < 0 ? "" : raw[(idx + 4)..]);
        }

        var (e1, b1) = await Send("GET", "/api/events");
        Assert.Equal(503, e1);
        Assert.Equal("events_unavailable", Json(b1).GetProperty("error").GetString());
        var (e2, b2) = await Send("GET", "/api/events/stream?after=evt-000000000000");
        Assert.Equal(503, e2);
        Assert.Equal("events_unavailable", Json(b2).GetProperty("error").GetString());
        var (st, stb) = await Send("GET", "/api/status");
        Assert.Equal(200, st);
        Assert.Equal("evt-000000000000", Json(stb).GetProperty("eventsLatestCursor").GetString());
        try { Directory.Delete(dir2, true); } catch { }
    }
}
