using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.92.0（租约 I）：服务端队列 HTTP 行为——长轮询授予、排队超时、DELETE 取消、断连自动取消、
/// 优先级/不可让位排序派发、幂等键重放/冲突（body 与 Idempotency-Key 头）、429 队满、
/// 腾挪失败返回 500 并释放 key、status/queue 能力与限制。
/// </summary>
public class LeaseApiQueueTests : IDisposable
{
    private readonly LeaseManager _manager = new();
    private readonly LeaseApiService _api;
    private readonly int _port;
    private const string Token = "test-token-0123456789abcdef";
    private readonly ManualResetEventSlim _gate = new(false);
    private readonly ManualResetEventSlim _reliefEntered = new(false);
    private readonly object _orderLock = new();
    private readonly List<string> _reliefOrder = new();
    private int _reliefCalls;
    private int _boomCalls;

    public LeaseApiQueueTests()
    {
        _api = new LeaseApiService(
            mem: () => new SystemMemoryInfo
            {
                AvailablePhysicalBytes = (long)(6.4 * 1024 * 1024 * 1024),
                TotalPhysicalBytes = (long)(31.7 * 1024 * 1024 * 1024),
                TotalCommitLimitBytes = (long)(55.4 * 1024 * 1024 * 1024),
                TotalCommittedBytes = (long)(38.0 * 1024 * 1024 * 1024)
            },
            reliefExecutor: (req, policy) =>
            {
                Interlocked.Increment(ref _reliefCalls);
                lock (_orderLock) _reliefOrder.Add(req.Requester ?? "");
                _reliefEntered.Set();
                if (req.Requester == "blocker") _gate.Wait(10000);   // 卡住腾挪，制造排队
                if (req.Requester == "boom" && Interlocked.Increment(ref _boomCalls) == 1)
                    throw new InvalidOperationException("boom relief failure");
                var suspended = policy == LeasePolicy.Hard
                    ? new List<LeaseSuspendedProcess> { new() { Pid = 4242, Name = "idle.exe", StartTime = DateTime.UtcNow } }
                    : new List<LeaseSuspendedProcess>();
                return (new LeaseReliefResult(2, 8.2, "fake relief"), suspended);
            },
            manager: _manager,
            token: () => Token,
            port: () => 0);
        Assert.True(_api.Start(), "随机端口应能监听");
        _port = _api.BoundPort;
    }

    public void Dispose()
    {
        try { _gate.Set(); } catch { }
        _api.Dispose();
    }

    private async Task<(int status, string body)> Call(string method, string path, string? body = null,
        Dictionary<string, string>? headers = null, int timeoutSeconds = 20)
    {
        using var client = new TcpClient("127.0.0.1", _port);
        using var stream = client.GetStream();
        var sb = new StringBuilder();
        sb.Append($"{method} {path} HTTP/1.1\r\nHost: 127.0.0.1\r\n");
        sb.Append($"Authorization: Bearer {Token}\r\n");
        if (headers != null)
            foreach (var kv in headers) sb.Append($"{kv.Key}: {kv.Value}\r\n");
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

    private async Task<JsonElement> WaitQueueAsync(Func<JsonElement, bool> predicate, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        string last = "";
        while (true)
        {
            var (status, body) = await Call("GET", "/api/queue");
            last = body;
            if (status == 200)
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement.Clone();
                if (predicate(root)) return root;
            }
            if (DateTime.UtcNow >= deadline)
                throw new Xunit.Sdk.XunitException("queue condition not met; last body: " + last);
            await Task.Delay(50);
        }
    }

    private static string IdOf(string body)
    {
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("id").GetString()!;
    }

    private static string ErrorOf(string body)
    {
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("error").GetString()!;
    }

    // ---------------- status / queue ----------------

    [Fact]
    public async Task Status_AdvertisesQueueCapabilitiesLimitsAndLength()
    {
        var (status, body) = await Call("GET", "/api/status");
        Assert.Equal(200, status);
        Assert.Contains("\"lease.queue\"", body);
        Assert.Contains("\"lease.idempotency\"", body);
        Assert.Contains("\"queueLength\":0", body);
        Assert.Contains("\"maxQueueWaitSeconds\":600", body);
        Assert.Contains("\"maxQueueLength\":32", body);
    }

    [Fact]
    public async Task QueueEndpoint_EmptyShape()
    {
        var (status, body) = await Call("GET", "/api/queue");
        Assert.Equal(200, status);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal(0, root.GetProperty("entries").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("holder").ValueKind);
        Assert.Equal(0, root.GetProperty("yieldSuggestions").GetArrayLength());
        Assert.Equal(0, root.GetProperty("recent").GetArrayLength());
        Assert.Equal(600, root.GetProperty("limits").GetProperty("maxWaitSeconds").GetInt32());
        Assert.Equal(32, root.GetProperty("limits").GetProperty("maxQueueLength").GetInt32());
        Assert.True(root.TryGetProperty("generatedUtc", out _));
    }

    [Fact]
    public async Task CancelQueued_UnknownOrActive_Returns404()
    {
        var (_, b) = await Call("POST", "/api/lease", """{"targetAvailableGb":6,"requester":"active"}""");
        var id = IdOf(b);

        var (s1, b1) = await Call("DELETE", "/api/queue/" + id);
        Assert.Equal(404, s1);
        Assert.Contains("not_found_or_not_queued", b1);

        var (s2, _) = await Call("DELETE", "/api/queue/does-not-exist");
        Assert.Equal(404, s2);
        Assert.Equal("active", _manager.FindById(id)!.State);   // 活跃租约未被误伤
    }

    // ---------------- 长轮询 / 超时 / 取消 / 断连 ----------------

    [Fact]
    public async Task WaitSeconds_QueuesBehindBlocker_ThenGranted()
    {
        var blocker = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"blocker","ttlSeconds":600}""");
        Assert.True(_reliefEntered.Wait(10_000), "blocker 腾挪应已开始");

        var second = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"second","waitSeconds":10}""");

        var q = await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 1);
        var entry = q.GetProperty("entries")[0];
        Assert.Equal("second", entry.GetProperty("requester").GetString());
        Assert.Equal(1, entry.GetProperty("position").GetInt32());
        Assert.Equal("queued", entry.GetProperty("state").GetString());
        Assert.Equal(10, entry.GetProperty("timeoutSeconds").GetInt32());
        Assert.Equal("blocker", q.GetProperty("holder").GetProperty("requester").GetString());
        Assert.Equal(600, q.GetProperty("limits").GetProperty("maxWaitSeconds").GetInt32());
        Assert.Equal(32, q.GetProperty("limits").GetProperty("maxQueueLength").GetInt32());

        _gate.Set();
        var (bs, _) = await blocker;
        Assert.Equal(200, bs);
        var (s2, b2) = await second;
        Assert.Equal(200, s2);
        Assert.Contains("\"state\":\"active\"", b2);
        Assert.Contains("\"requester\":\"second\"", b2);
        Assert.Contains("\"waitedSeconds\":", b2);

        var q2 = await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 0
                                              && root.GetProperty("recent").GetArrayLength() >= 1);
        var recent = q2.GetProperty("recent");
        var last = recent[recent.GetArrayLength() - 1];
        Assert.Equal("granted", last.GetProperty("state").GetString());
        Assert.Equal("second", last.GetProperty("requester").GetString());
        Assert.False(string.IsNullOrEmpty(last.GetProperty("leaseId").GetString()));
    }

    [Fact]
    public async Task WaitSeconds_Timeout_Returns409QueueTimeoutWithHolder()
    {
        var blocker = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"blocker","ttlSeconds":600}""");
        Assert.True(_reliefEntered.Wait(10_000));

        var (status, body) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"slow","waitSeconds":1}""");

        Assert.Equal(409, status);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("queue_timeout", root.GetProperty("error").GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("queueId").GetString()));
        Assert.Equal(1, root.GetProperty("queueTimeoutSeconds").GetInt32());
        Assert.True(root.GetProperty("waitedSeconds").GetDouble() >= 0.8);
        Assert.Equal("blocker", root.GetProperty("holder").GetProperty("requester").GetString());
        Assert.True(root.GetProperty("retryAfterSeconds").GetInt32() >= 1);

        _gate.Set();
        Assert.Equal(200, (await blocker).status);
        var q = await WaitQueueAsync(r => r.GetProperty("recent").GetArrayLength() >= 1);
        Assert.Equal("timed_out", q.GetProperty("recent")[0].GetProperty("state").GetString());
        Assert.Equal("slow", q.GetProperty("recent")[0].GetProperty("requester").GetString());
    }

    [Fact]
    public async Task CancelQueued_ByDelete_MakesWaiterReturnQueueCancelled()
    {
        var blocker = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"blocker","ttlSeconds":600}""");
        Assert.True(_reliefEntered.Wait(10_000));

        var waiter = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"cancel-me","waitSeconds":15}""");
        var q = await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 1);
        var id = q.GetProperty("entries")[0].GetProperty("id").GetString()!;

        var (ds, db) = await Call("DELETE", "/api/queue/" + id);
        Assert.Equal(200, ds);
        Assert.Contains("\"state\":\"cancelled\"", db);

        var (ws, wb) = await waiter;
        Assert.Equal(409, ws);
        Assert.Equal("queue_cancelled", ErrorOf(wb));
        Assert.Contains(id, wb);
        Assert.Equal(1, _reliefCalls);                       // 只有 blocker 执行了腾挪

        _gate.Set();
        Assert.Equal(200, (await blocker).status);
        var after = await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 0);
        Assert.Equal(0, after.GetProperty("entries").GetArrayLength());
    }

    [Fact]
    public async Task ClientDisconnect_CancelsQueuedEntry_WithoutGranting()
    {
        var blocker = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"blocker","ttlSeconds":600}""");
        Assert.True(_reliefEntered.Wait(10_000));

        using (var raw = new TcpClient("127.0.0.1", _port))
        {
            var stream = raw.GetStream();
            const string body = """{"targetAvailableGb":6,"requester":"gone","waitSeconds":30}""";
            var req = $"POST /api/lease HTTP/1.1\r\nHost: 127.0.0.1\r\nAuthorization: Bearer {Token}\r\n" +
                      $"Content-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(req));
            await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 1);
            raw.Close();                                    // 断开连接
        }

        var after = await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 0, 6000);
        var recent = after.GetProperty("recent");
        Assert.True(recent.GetArrayLength() >= 1);
        Assert.Equal("cancelled", recent[recent.GetArrayLength() - 1].GetProperty("state").GetString());

        _gate.Set();
        Assert.Equal(200, (await blocker).status);
        var (s, b) = await Call("POST", "/api/lease", """{"targetAvailableGb":4,"requester":"after-gone"}""");
        Assert.Equal(200, s);                               // 断连取消后槽位正常可用
        Assert.Contains("\"requester\":\"after-gone\"", b);
    }

    // ---------------- 优先级 / 可让位 ----------------

    [Fact]
    public async Task PriorityAndPreemptible_OrderDispatch()
    {
        var blocker = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"blocker","ttlSeconds":600}""");
        Assert.True(_reliefEntered.Wait(10_000));

        var p10 = Call("POST", "/api/lease", """{"targetAvailableGb":4,"requester":"p10","priority":10,"waitSeconds":15}""");
        var p90 = Call("POST", "/api/lease", """{"targetAvailableGb":4,"requester":"p90","priority":90,"waitSeconds":15}""");
        var p50s = Call("POST", "/api/lease", """{"targetAvailableGb":4,"requester":"p50strict","priority":50,"preemptible":false,"waitSeconds":15}""");
        var p50p = Call("POST", "/api/lease", """{"targetAvailableGb":4,"requester":"p50pre","priority":50,"preemptible":true,"waitSeconds":15}""");

        var q = await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 4);
        var queuedOrder = q.GetProperty("entries").EnumerateArray()
            .Select(e => e.GetProperty("requester").GetString()).ToArray();
        Assert.Equal(new[] { "p90", "p50strict", "p50pre", "p10" }, queuedOrder);
        Assert.Equal(new[] { 1, 2, 3, 4 },
            q.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("position").GetInt32()).ToArray());

        _gate.Set();
        Assert.Equal(200, (await blocker).status);
        foreach (var t in new[] { p10, p90, p50s, p50p })
            Assert.Equal(200, (await t).status);

        await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 0);
        lock (_orderLock)
            Assert.Equal(new[] { "blocker", "p90", "p50strict", "p50pre", "p10" }, _reliefOrder.ToArray());
        Assert.Equal(5, _reliefCalls);
    }

    [Fact]
    public async Task YieldSuggestions_AreAdvisory_AndDoNotReleaseActiveLeases()
    {
        // 先授予低优先级可让位租约；再卡住腾挪让高优先级请求排队
        var low = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"low-preemptible","priority":20,"preemptible":true}""");
        Assert.Equal(200, low.status);
        var lowId = IdOf(low.body);

        var blocker = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"blocker","priority":80,"ttlSeconds":600}""");
        Assert.True(_reliefEntered.Wait(10_000));
        var waiter = Call("POST", "/api/lease",
            """{"targetAvailableGb":4,"requester":"high-waiter","priority":90,"waitSeconds":15}""");

        var q = await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 1
                                              && root.GetProperty("yieldSuggestions").GetArrayLength() >= 1);
        var suggestions = q.GetProperty("yieldSuggestions");
        Assert.Equal(1, suggestions.GetArrayLength());
        Assert.Equal(lowId, suggestions[0].GetProperty("leaseId").GetString());
        Assert.True(suggestions[0].GetProperty("preemptible").GetBoolean());
        Assert.Equal("active", _manager.FindById(lowId)!.State);   // 只读建议，绝不自动释放

        _gate.Set();
        Assert.Equal(200, (await blocker).status);
        Assert.Equal(200, (await waiter).status);
    }

    // ---------------- 幂等键 ----------------

    [Fact]
    public async Task Idempotency_ReplayConflictHeaderAndTerminal()
    {
        var first = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"idem","idempotencyKey":"k-1"}""");
        Assert.Equal(200, first.status);
        var id1 = IdOf(first.body);
        Assert.DoesNotContain("\"idempotentReplay\":true", first.body);
        Assert.Equal(1, _reliefCalls);

        var second = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"idem","idempotencyKey":"k-1"}""");
        Assert.Equal(200, second.status);
        Assert.Contains("\"idempotentReplay\":true", second.body);
        Assert.Equal(id1, IdOf(second.body));
        Assert.Equal(1, _reliefCalls);                      // 重放不重新腾挪

        var conflict = await Call("POST", "/api/lease",
            """{"targetAvailableGb":8,"requester":"idem","idempotencyKey":"k-1"}""");
        Assert.Equal(409, conflict.status);
        Assert.Equal("idempotency_conflict", ErrorOf(conflict.body));
        Assert.Equal(1, _reliefCalls);

        // 请求头形式
        var hdr1 = await Call("POST", "/api/lease", """{"targetAvailableGb":5,"requester":"hdr"}""",
            new Dictionary<string, string> { ["Idempotency-Key"] = "k-2" });
        Assert.Equal(200, hdr1.status);
        var hdr2 = await Call("POST", "/api/lease", """{"targetAvailableGb":5,"requester":"hdr"}""",
            new Dictionary<string, string> { ["Idempotency-Key"] = "k-2" });
        Assert.Equal(200, hdr2.status);
        Assert.Contains("\"idempotentReplay\":true", hdr2.body);
        Assert.Equal(IdOf(hdr1.body), IdOf(hdr2.body));

        // body 与头不一致 → 400；超长 → 400
        var mismatch = await Call("POST", "/api/lease",
            """{"targetAvailableGb":5,"requester":"hdr","idempotencyKey":"k-3"}""",
            new Dictionary<string, string> { ["Idempotency-Key"] = "k-4" });
        Assert.Equal(400, mismatch.status);
        Assert.Equal("idempotency_key_mismatch", ErrorOf(mismatch.body));

        var tooLong = new string('x', 129);
        var (ls, lb) = await Call("POST", "/api/lease",
            "{\"targetAvailableGb\":5,\"requester\":\"x\",\"idempotencyKey\":\"" + tooLong + "\"}");
        Assert.Equal(400, ls);
        Assert.Equal("idempotency_key_too_long", ErrorOf(lb));

        // 归还后重放返回同一租约的终态快照（不是伪造 active，也不新建）
        Assert.Equal(200, (await Call("DELETE", "/api/lease/" + id1)).status);
        var afterRelease = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"idem","idempotencyKey":"k-1"}""");
        Assert.Equal(200, afterRelease.status);
        Assert.Contains("\"idempotentReplay\":true", afterRelease.body);
        Assert.Contains("\"state\":\"released\"", afterRelease.body);
        Assert.Equal(id1, IdOf(afterRelease.body));
    }

    [Fact]
    public async Task Idempotency_ReplayOfQueuedRequest_WaitsForSameGrant()
    {
        var blocker = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"blocker","ttlSeconds":600}""");
        Assert.True(_reliefEntered.Wait(10_000));

        const string body = """{"targetAvailableGb":6,"requester":"qidem","waitSeconds":10,"idempotencyKey":"qk"}""";
        var firstTask = Call("POST", "/api/lease", body);
        await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 1);
        var secondTask = Call("POST", "/api/lease", body);
        await Task.Delay(100);                              // 让第二个请求追上 Pending / Replay

        _gate.Set();
        var (s1, b1) = await firstTask;
        var (s2, b2) = await secondTask;
        Assert.Equal(200, s1);
        Assert.Equal(200, s2);
        Assert.Equal(IdOf(b1), IdOf(b2));
        Assert.Contains("\"idempotentReplay\":true", b2);
        Assert.Equal(2, _reliefCalls);                      // blocker + 只授予一次
    }

    // ---------------- 队满 / 腾挪失败 ----------------

    [Fact]
    public async Task QueueFull_Returns429_AndDoesNotLeakRelief()
    {
        var blocker = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"blocker","ttlSeconds":600}""");
        Assert.True(_reliefEntered.Wait(10_000));

        var waiters = new List<Task<(int status, string body)>>();
        for (int i = 0; i < LeaseManager.MaxQueueLength; i++)
            waiters.Add(Call("POST", "/api/lease",
                $"{{\"targetAvailableGb\":4,\"requester\":\"w{i}\",\"waitSeconds\":30}}", timeoutSeconds: 30));

        var q = await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == LeaseManager.MaxQueueLength, 20000);

        var (fs, fb) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":4,"requester":"overflow","waitSeconds":5}""");
        Assert.Equal(429, fs);
        Assert.Equal("queue_full", ErrorOf(fb));
        Assert.Contains("\"queueLength\":32", fb);

        // 取消全部排队项，等待方都应收到 queue_cancelled
        foreach (var entry in q.GetProperty("entries").EnumerateArray())
        {
            var id = entry.GetProperty("id").GetString()!;
            var (ds, _) = await Call("DELETE", "/api/queue/" + id);
            Assert.Equal(200, ds);
        }
        foreach (var t in waiters)
        {
            var (ws, wb) = await t;
            Assert.Equal(409, ws);
            Assert.Equal("queue_cancelled", ErrorOf(wb));
        }

        _gate.Set();
        Assert.Equal(200, (await blocker).status);
        Assert.Equal(1, _reliefCalls);
    }

    [Fact]
    public async Task QueuedReliefFailure_Returns500_RecordsFailed_AndReleasesKey()
    {
        var blocker = Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"blocker","ttlSeconds":600}""");
        Assert.True(_reliefEntered.Wait(10_000));

        const string body = """{"targetAvailableGb":6,"requester":"boom","waitSeconds":10,"idempotencyKey":"bk"}""";
        var boomTask = Call("POST", "/api/lease", body);
        await WaitQueueAsync(root => root.GetProperty("entries").GetArrayLength() == 1);

        _gate.Set();
        Assert.Equal(200, (await blocker).status);
        var (bs, bb) = await boomTask;
        Assert.Equal(500, bs);
        Assert.Equal("relief_failed", ErrorOf(bb));

        var q = await WaitQueueAsync(root => root.GetProperty("recent").GetArrayLength() >= 1);
        Assert.Equal("failed", q.GetProperty("recent")[0].GetProperty("state").GetString());

        // 失败不占用 key：同 key 重试直接新建租约（boom 只抛一次），不是重放
        var retry = await Call("POST", "/api/lease", body);
        Assert.Equal(200, retry.status);
        Assert.DoesNotContain("\"idempotentReplay\":true", retry.body);
        Assert.Equal("active", _manager.FindById(IdOf(retry.body))!.State);
    }
}
