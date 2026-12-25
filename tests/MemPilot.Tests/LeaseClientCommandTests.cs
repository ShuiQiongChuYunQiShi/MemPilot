using System.Net.Http;
using System.Text.Json;
using MemPilot.App.Cli;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.94.0：`mempilot lease <status|plan|acquire|renew|release|queue|cancel|events|evidence|ledger>`
/// CLI 客户端——参数解析、请求转发（含 taskId/planId/游标/类型过滤）、输出与退出码。
/// 用 Fake ILeaseApi，不触真实 HTTP/进程。
/// </summary>
public class LeaseClientCommandTests
{
    private sealed class FakeApi : ILeaseApi
    {
        public bool HasToken => true;
        public List<(string Method, string Path, string? Body, TimeSpan? Timeout)> Calls { get; } = new();
        public Func<string, string, string?, LeaseHttp.Result> Handler { get; set; } =
            (_, _, _) => new LeaseHttp.Result(200, "{}");

        public Task<LeaseHttp.Result> CallAsync(HttpMethod method, string path, string? json = null,
            CancellationToken ct = default, TimeSpan? timeout = null)
        {
            Calls.Add((method.Method, path, json, timeout));
            return Task.FromResult(Handler(method.Method, path, json));
        }

        public string Explain(LeaseHttp.Result r) => $"explained:{r.Status}";
    }

    private static (int code, string stdout, string stderr, FakeApi api) Run(string sub, string[] args,
        Func<string, string, string?, LeaseHttp.Result>? handler = null, Func<bool>? stop = null)
    {
        var api = new FakeApi();
        if (handler != null) api.Handler = handler;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = LeaseClient.RunWithIO(sub, args, stdout, stderr, api, stop);
        return (code, stdout.ToString(), stderr.ToString(), api);
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void Status_HumanAndJson()
    {
        const string body = """
        {"version":"0.94.0","availableGb":12.5,"totalGb":32.0,"leases":[{"id":"a"}],
         "eventsLatestCursor":"evt-000000000003","schemaVersion":1,"capabilities":["lease","lease.events"]}
        """;
        var (code, stdout, stderr, api) = Run("status", Array.Empty<string>(),
            (_, _, _) => new LeaseHttp.Result(200, body));
        Assert.Equal(0, code);
        Assert.Equal("", stderr);
        Assert.Contains("MemPilot 0.94.0", stdout);
        Assert.Contains("available 12.5/32.0 GB", stdout);
        Assert.Contains("active leases 1", stdout);
        Assert.Contains("events evt-000000000003", stdout);
        Assert.Contains("schema v1", stdout);
        Assert.Contains("capabilities: lease, lease.events", stdout);
        Assert.Equal("GET /api/status", api.Calls.Single().Method + " " + api.Calls.Single().Path);

        var (code2, stdout2, _, _) = Run("status", new[] { "--json" },
            (_, _, _) => new LeaseHttp.Result(200, body));
        Assert.Equal(0, code2);
        Assert.Equal("0.94.0", Json(stdout2).GetProperty("version").GetString());
    }

    [Fact]
    public void Plan_ForwardsAllOptions_AndPrintsPlan()
    {
        const string plan = """
        {"planId":"p123","feasible":true,"projectedAvailableGb":9.0,"shortfallGb":0,
         "projectionBasis":"current-only","wouldSuspend":[{"pid":1}],"excluded":{"total":2}}
        """;
        var args = new[]
        {
            "--gb", "8", "--policy", "hard", "--project", "demo", "--task-id", " t1 ", "--requester", "job",
            "--pid", "123", "--priority", "70", "--ttl", "600", "--deny", "Weixin, chrome", "--json"
        };
        var (code, stdout, _, api) = Run("plan", args, (_, _, _) => new LeaseHttp.Result(200, plan));
        Assert.Equal(0, code);
        Assert.Equal("POST /api/plan", api.Calls.Single().Method + " " + api.Calls.Single().Path);
        var sent = Json(api.Calls.Single().Body!);
        Assert.Equal(8, sent.GetProperty("targetAvailableGb").GetDouble());
        Assert.Equal("hard", sent.GetProperty("policy").GetString());
        Assert.Equal("demo", sent.GetProperty("project").GetString());
        Assert.Equal("t1", sent.GetProperty("taskId").GetString());
        Assert.Equal("job", sent.GetProperty("requester").GetString());
        Assert.Equal(123, sent.GetProperty("requesterPid").GetInt32());
        Assert.Equal(70, sent.GetProperty("priority").GetInt32());
        Assert.Equal(600, sent.GetProperty("ttlSeconds").GetInt32());
        Assert.Equal(new[] { "Weixin", "chrome" },
            sent.GetProperty("denyNames").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("p123", Json(stdout).GetProperty("planId").GetString());

        var (code2, human, _, _) = Run("plan", new[] { "--gb", "8" },
            (_, _, _) => new LeaseHttp.Result(200, plan));
        Assert.Equal(0, code2);
        Assert.Contains("plan p123: feasible", human);
        Assert.Contains("wouldSuspend 1", human);
        Assert.Contains("excluded 2", human);
    }

    [Fact]
    public void Acquire_ForwardsWaitIdempotencyPlanIdTaskId()
    {
        const string lease = """
        {"id":"L1","state":"active","achievedAvailableGb":7.5,"targetAvailableGb":6.0,"shortfallGb":0.0,
         "verdict":"verified","expiresUtc":"2026-12-26T12:00:00Z"}
        """;
        var args = new[]
        {
            "--gb", "6", "--wait", "30", "--idempotency-key", "k1", "--plan-id", "p1", "--task-id", "t1",
            "--project", "demo", "--requester", "job", "--priority", "60", "--ttl", "900",
            "--policy", "soft", "--pid", "42", "--deny", "Weixin", "--json"
        };
        var (code, stdout, _, api) = Run("acquire", args, (_, _, _) => new LeaseHttp.Result(200, lease));
        Assert.Equal(0, code);
        Assert.Equal("POST /api/lease", api.Calls.Single().Method + " " + api.Calls.Single().Path);
        var sent = Json(api.Calls.Single().Body!);
        Assert.Equal(6, sent.GetProperty("targetAvailableGb").GetDouble());
        Assert.Equal(900, sent.GetProperty("ttlSeconds").GetInt32());
        Assert.Equal("soft", sent.GetProperty("policy").GetString());
        Assert.Equal("job", sent.GetProperty("requester").GetString());
        Assert.Equal(60, sent.GetProperty("priority").GetInt32());
        Assert.Equal("demo", sent.GetProperty("project").GetString());
        Assert.Equal(30, sent.GetProperty("waitSeconds").GetInt32());
        Assert.Equal("k1", sent.GetProperty("idempotencyKey").GetString());
        Assert.Equal("p1", sent.GetProperty("planId").GetString());
        Assert.Equal("t1", sent.GetProperty("taskId").GetString());
        Assert.Equal(42, sent.GetProperty("requesterPid").GetInt32());
        Assert.Equal("Weixin", sent.GetProperty("denyNames")[0].GetString());
        Assert.True(api.Calls.Single().Timeout > TimeSpan.FromSeconds(30));
        Assert.Equal("L1", Json(stdout).GetProperty("id").GetString());

        var (code2, human, _, _) = Run("acquire", new[] { "--gb", "6" },
            (_, _, _) => new LeaseHttp.Result(200, lease));
        Assert.Equal(0, code2);
        Assert.Contains("lease L1: state active", human);
        Assert.Contains("achieved 7.5/6.0 GB", human);
        Assert.Contains("verdict verified", human);
    }

    [Fact]
    public void Acquire_BudgetConflict_Exit4_AndServerError_Exit1()
    {
        var (code, _, stderr, _) = Run("acquire", new[] { "--gb", "20" },
            (_, _, _) => new LeaseHttp.Result(409, """{"error":"lease_budget_exceeded","detail":"too much"}"""));
        Assert.Equal(LeaseClient.ExitConflict, code);
        Assert.Contains("explained:409", stderr);

        var (code2, _, stderr2, _) = Run("acquire", new[] { "--gb", "20" },
            (_, _, _) => new LeaseHttp.Result(500, """{"error":"relief_failed"}"""));
        Assert.Equal(LeaseClient.ExitFailed, code2);
        Assert.Contains("explained:500", stderr2);

        var (code3, _, stderr3, _) = Run("acquire", new[] { "--gb", "20" },
            (_, _, _) => new LeaseHttp.Result(503, """{"error":"events_unavailable"}"""));
        Assert.Equal(LeaseClient.ExitUnavailable, code3);
        Assert.Contains("explained:503", stderr3);
    }

    [Fact]
    public void RenewReleaseQueueCancelEvidenceLedger()
    {
        var (rc, rOut, _, rApi) = Run("renew", new[] { "--id", "L1", "--ttl", "600" },
            (m, p, _) => p.EndsWith("/renew")
                ? new LeaseHttp.Result(200, """{"id":"L1","renewCount":2,"expiresUtc":"2026-12-26T13:00:00Z"}""")
                : new LeaseHttp.Result(404, "{}"));
        Assert.Equal(0, rc);
        Assert.Equal("POST /api/lease/L1/renew", rApi.Calls.Single().Method + " " + rApi.Calls.Single().Path);
        Assert.Equal(600, Json(rApi.Calls.Single().Body!).GetProperty("ttlSeconds").GetInt32());
        Assert.Contains("renewed lease L1", rOut);
        Assert.Contains("renewCount 2", rOut);

        var (dc, dOut, _, dApi) = Run("release", new[] { "--id", "L1" },
            (_, _, _) => new LeaseHttp.Result(200,
                """{"id":"L1","state":"released","verdict":"restore_incomplete","suspended":[{"outcome":"restored"},{"outcome":"exited"},{"outcome":"failed"}]}"""));
        Assert.Equal(0, dc);
        Assert.Equal("DELETE /api/lease/L1", dApi.Calls.Single().Method + " " + dApi.Calls.Single().Path);
        Assert.Contains("released lease L1: state released", dOut);
        Assert.Contains("verdict restore_incomplete", dOut);
        Assert.Contains("restore failed 1/3", dOut);

        var (qc, qOut, _, qApi) = Run("queue", Array.Empty<string>(),
            (_, _, _) => new LeaseHttp.Result(200,
                """{"entries":[{"position":1,"id":"q1","requester":"job","priority":80,"targetAvailableGb":6,"waitedSeconds":3.2,"timeoutSeconds":60,"state":"queued"}],"holder":null,"yieldSuggestions":[],"recent":[]}"""));
        Assert.Equal(0, qc);
        Assert.Equal("GET /api/queue", qApi.Calls.Single().Method + " " + qApi.Calls.Single().Path);
        Assert.Contains("queue: 1 waiting", qOut);
        Assert.Contains("#1 q1", qOut);
        Assert.Contains("job", qOut);

        var (cc, cOut, _, cApi) = Run("cancel", new[] { "q1" },
            (_, _, _) => new LeaseHttp.Result(200, """{"id":"q1","state":"cancelled"}"""));
        Assert.Equal(0, cc);
        Assert.Equal("DELETE /api/queue/q1", cApi.Calls.Single().Method + " " + cApi.Calls.Single().Path);
        Assert.Contains("cancelled queued request q1", cOut);

        var (ec, eOut, _, eApi) = Run("evidence", new[] { "--id", "L1" },
            (_, _, _) => new LeaseHttp.Result(200,
                """{"id":"L1","kind":"lease","outcome":"released","verdict":"verified","requester":"job","project":"demo","targetAvailableGb":8,"achievedAvailableGb":8,"shortfallGb":0,"restore":{"total":1,"restored":1,"exited":0,"failed":0,"pending":0,"verdict":"ok"}}"""));
        Assert.Equal(0, ec);
        Assert.Equal("GET /api/lease/L1/evidence", eApi.Calls.Single().Method + " " + eApi.Calls.Single().Path);
        Assert.Contains("evidence L1: kind lease · outcome released · verdict verified", eOut);
        Assert.Contains("restore: total 1 · restored 1", eOut);
        Assert.Contains("ok", eOut);

        var (lc, lOut, _, lApi) = Run("ledger", new[] { "--limit", "5" },
            (_, _, _) => new LeaseHttp.Result(200,
                """{"total":3,"entries":[{"id":"L1","kind":"lease","outcome":"released","verdict":"verified","requester":"job","targetAvailableGb":8,"recordedUtc":"2026-12-26T01:00:00Z"}]}"""));
        Assert.Equal(0, lc);
        Assert.Equal("GET /api/leases/ledger?limit=5", lApi.Calls.Single().Method + " " + lApi.Calls.Single().Path);
        Assert.Contains("ledger: 1 entries (total 3)", lOut);
        Assert.Contains("L1", lOut);
    }

    [Fact]
    public void Events_SingleShot_JsonLines_Human_AndCursorExpired()
    {
        const string feed = """
        {"schemaVersion":1,"cursor":"evt-000000000002","latestCursor":"evt-000000000002","earliestCursor":"evt-000000000001",
         "events":[
           {"seq":1,"cursor":"evt-000000000001","type":"lease.started","leaseId":"L1","requester":"job-a","taskId":"t1","timeUtc":"2026-12-26T01:00:00Z","detail":"started"},
           {"seq":2,"cursor":"evt-000000000002","type":"lease.failed","leaseId":"L2","requester":"job-b","timeUtc":"2026-12-26T01:01:00Z","detail":"relief_failed: boom"}
         ]}
        """;
        var args = new[] { "--after", "evt-000000000000", "--limit", "5", "--types", "lease.started,lease.failed", "--wait", "2", "--json" };
        var (code, stdout, _, api) = Run("events", args, (_, _, _) => new LeaseHttp.Result(200, feed));
        Assert.Equal(0, code);
        var path = api.Calls.Single().Path;
        Assert.StartsWith("/api/events?", path);
        Assert.Contains("limit=5", path);
        Assert.Contains("after=evt-000000000000", path);
        Assert.Contains("types=lease.started%2Clease.failed", path);
        Assert.Contains("waitSeconds=2", path);
        Assert.True(api.Calls.Single().Timeout > TimeSpan.FromSeconds(20));
        Assert.Equal("evt-000000000002", Json(stdout).GetProperty("cursor").GetString());

        var (hc, human, _, _) = Run("events", new[] { "--after", "evt-000000000000" },
            (_, _, _) => new LeaseHttp.Result(200, feed));
        Assert.Equal(0, hc);
        Assert.Contains("lease.started", human);
        Assert.Contains("job-a", human);
        Assert.Contains("lease.failed", human);
        Assert.Contains("relief_failed: boom", human);
        Assert.Contains("cursor evt-000000000002 · latest evt-000000000002", human);

        var (jc, jl, _, _) = Run("events", new[] { "--after", "evt-000000000000", "--json-lines" },
            (_, _, _) => new LeaseHttp.Result(200, feed));
        Assert.Equal(0, jc);
        var lines = jl.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal("lease.started", Json(lines[0]).GetProperty("type").GetString());
        Assert.Equal("lease.failed", Json(lines[1]).GetProperty("type").GetString());

        var (ec, _, es, _) = Run("events", new[] { "--after", "evt-000000000001" },
            (_, _, _) => new LeaseHttp.Result(410, """{"error":"cursor_expired","earliestCursor":"evt-000000000005"}"""));
        Assert.Equal(LeaseClient.ExitFailed, ec);
        Assert.Contains("explained:410", es);
    }

    [Fact]
    public void Events_Follow_LongPollsWithAdvancedCursor()
    {
        int call = 0;
        string first = """
        {"schemaVersion":1,"cursor":"evt-000000000001","latestCursor":"evt-000000000001","earliestCursor":"evt-000000000001",
         "events":[{"seq":1,"cursor":"evt-000000000001","type":"lease.started","leaseId":"L1","requester":"job-a","timeUtc":"2026-12-26T01:00:00Z"}]}
        """;
        string second = """
        {"schemaVersion":1,"cursor":"evt-000000000001","latestCursor":"evt-000000000001","earliestCursor":"evt-000000000001","events":[]}
        """;
        var (code, stdout, _, api) = Run("events", new[] { "--follow" }, (_, _, _) =>
        {
            call++;
            return new LeaseHttp.Result(200, call == 1 ? first : second);
        }, stop: () => call >= 2);
        Assert.Equal(0, code);
        Assert.Equal(2, api.Calls.Count);
        var p1 = api.Calls[0].Path;
        Assert.StartsWith("/api/events?", p1);
        Assert.Contains("waitSeconds=1", p1);          // follow 缺省 wait=1
        Assert.DoesNotContain("after=", p1);
        var p2 = api.Calls[1].Path;
        Assert.Contains("after=evt-000000000001", p2);
        Assert.Contains("lease.started", stdout);
        Assert.Contains("job-a", stdout);
    }

    [Fact]
    public void UsageErrors_Help_Unavailable()
    {
        var (u1, _, e1, _) = Run("status", new[] { "--nope" });
        Assert.Equal(LeaseClient.ExitUsage, u1);
        Assert.Contains("unknown option", e1);

        var (u2, _, e2, _) = Run("plan", Array.Empty<string>());
        Assert.Equal(LeaseClient.ExitUsage, u2);
        Assert.Contains("--gb", e2);

        var (u3, _, e3, _) = Run("cancel", Array.Empty<string>());
        Assert.Equal(LeaseClient.ExitUsage, u3);
        Assert.Contains("--id", e3);

        var (u4, _, e4, _) = Run("bogus", Array.Empty<string>());
        Assert.Equal(LeaseClient.ExitUsage, u4);
        Assert.Contains("unknown lease command", e4);

        var (h, hOut, _, _) = Run("help", Array.Empty<string>());
        Assert.Equal(0, h);
        Assert.Contains("mempilot lease <command>", hOut);

        var (un, _, unErr, _) = Run("status", Array.Empty<string>(),
            (_, _, _) => new LeaseHttp.Result(0, "connection refused"));
        Assert.Equal(LeaseClient.ExitUnavailable, un);
        Assert.Contains("explained:0", unErr);

        // 无 API 注入 + 空数据目录 → 没有 token，退出 3
        var dir = Path.Combine(TestTmp.Dir, "lease-cli-notoken-" + Guid.NewGuid().ToString("N"));
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int noToken = LeaseClient.RunWithIO("status", new[] { "--data-dir", dir }, stdout, stderr);
        Assert.Equal(LeaseClient.ExitUnavailable, noToken);
        Assert.Contains("no lease token", stderr.ToString());
    }
}
