using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.93.0（租约 II）：API 层的验证链/预算/证据——planId 关联、预算 409、失败账本与回滚、
/// 归还终态快照刷新、/api/leases/ledger、/api/lease/{id}/evidence、status 能力与限制。
/// </summary>
public class LeaseApiEvidenceTests : IDisposable
{
    private const string Token = "test-token-0123456789abcdef";
    private readonly string _dir;
    private readonly LeaseLedgerStore _ledger;
    private readonly LeaseManager _manager;
    private readonly LeaseApiService _api;
    private readonly int _port;
    private string _reliefMode = "ok";
    private readonly ManualResetEventSlim _blockGate = new(false);
    private readonly ManualResetEventSlim _blockEntered = new(false);

    public LeaseApiEvidenceTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-api-ev-" + Guid.NewGuid().ToString("N"));
        _ledger = new LeaseLedgerStore(_dir);
        _manager = new LeaseManager { Ledger = _ledger };
        _manager.RestoreHook = l =>
        {
            foreach (var s in l.Suspended)
            {
                s.Restored = true;
                s.Outcome = "restored";
                s.RestoreNote = "进程已恢复";
            }
            return (l.Suspended.Count, 0);
        };
        _api = new LeaseApiService(
            mem: () => new SystemMemoryInfo
            {
                AvailablePhysicalBytes = (long)(6.4 * 1024 * 1024 * 1024),
                TotalPhysicalBytes = (long)(31.7 * 1024 * 1024 * 1024),
                TotalCommitLimitBytes = (long)(55.4 * 1024 * 1024 * 1024),
                TotalCommittedBytes = (long)(38.0 * 1024 * 1024 * 1024)
            },
            reliefExecutor: Relief,
            manager: _manager,
            token: () => Token,
            port: () => 0,
            planExecutor: Plan,
            resolveRequesterStartTime: pid => pid == 1234
                ? new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc)
                : null,
            canonicalizeProject: p => LeaseManager.NormalizeProject(p),
            budgetResolver: ResolveBudget);
        Assert.True(_api.Start(), "随机端口应能监听");
        _port = _api.BoundPort;
    }

    public void Dispose()
    {
        try { _blockGate.Set(); } catch { }
        try { _api.Dispose(); } catch { }
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended) Relief(LeaseRequest req, LeasePolicy policy)
    {
        if (req.Requester == "blocker")
        {
            _blockEntered.Set();
            _blockGate.Wait(5000);   // 卡住腾挪槽，制造排队窗口
        }
        if (_reliefMode == "throw") throw new InvalidOperationException("boom relief failure");
        if (_reliefMode == "failed")
            return (new LeaseReliefResult(2, 2, "failed relief", Failed: 1,
                Action: "failed", Error: "boom result", RollbackRestored: 1, RollbackFailed: 0),
                new List<LeaseSuspendedProcess>());
        var suspended = policy == LeasePolicy.Hard
            ? new List<LeaseSuspendedProcess>
            {
                new()
                {
                    Pid = 4242, Name = "idle.exe",
                    StartTime = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc),
                    PrivateBytes = 1024 * 1048576, Outcome = "pending"
                }
            }
            : new List<LeaseSuspendedProcess>();
        return (new LeaseReliefResult(2, 8.5, "fake relief", Action: "full",
                Trimmed: 2, TrimAttempted: 3, TrimFreedBytes: 1048576,
                Suspended: suspended.Count, SuspendCandidates: suspended.Count,
                SuspendBytes: suspended.Sum(s => s.PrivateBytes)),
            suspended);
    }

    private static LeasePlan Plan(LeaseRequest req, LeasePolicy policy)
    {
        double current = 5;
        double projected = policy == LeasePolicy.Hard ? 10 : current;
        return new LeasePlan
        {
            TargetAvailableGb = req.TargetAvailableGb,
            CurrentAvailableGb = current,
            ProjectedAvailableGb = projected,
            ShortfallGb = Math.Max(0, req.TargetAvailableGb - projected),
            Feasible = projected >= req.TargetAvailableGb,
            Policy = policy == LeasePolicy.Hard ? "hard" : "soft",
            ProjectionBasis = policy == LeasePolicy.Hard ? "hard-upper-bound" : "current-only",
            WouldSuspend = policy == LeasePolicy.Hard
                ? new List<LeasePlanSuspend> { new() { Pid = 9, Name = "idle.exe", PrivateBytes = 2048L * 1048576 } }
                : new List<LeasePlanSuspend>(),
            Excluded = new LeasePlanExcluded
            {
                Total = 3, ByReason = new Dictionary<string, int> { ["category"] = 3 }
            }
        };
    }

    private static IReadOnlyList<LeaseBudgetScope> ResolveBudget(LeaseRequest req)
    {
        var list = new List<LeaseBudgetScope>();
        if (string.Equals(req.Project, "budgeted", StringComparison.OrdinalIgnoreCase))
            list.Add(new LeaseBudgetScope { Kind = "project", Target = "budgeted", BudgetMb = 8192, Source = "policy" });
        if (req.RequesterPid == 777)
            list.Add(new LeaseBudgetScope { Kind = "app", Target = "python.exe", BudgetMb = 4096, Source = "policy:name" });
        return list;
    }

    private async Task<(int status, string body)> Call(string method, string path, string? body = null,
        int timeoutSeconds = 20)
    {
        using var client = new TcpClient("127.0.0.1", _port);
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

    [Fact]
    public async Task Plan_ReturnsPlanIdGeneratedUtcBudget()
    {
        var (status, body) = await Call("POST", "/api/plan",
            """{"targetAvailableGb":6,"policy":"soft","requester":"job-a","project":"budgeted"}""");
        Assert.Equal(200, status);
        var root = Json(body);
        Assert.Equal(12, root.GetProperty("planId").GetString()!.Length);
        Assert.True(root.GetProperty("generatedUtc").GetDateTime() > DateTime.UtcNow.AddMinutes(-1));
        var scope = root.GetProperty("budget").GetProperty("scopes")[0];
        Assert.Equal("project", scope.GetProperty("kind").GetString());
        Assert.Equal("budgeted", scope.GetProperty("target").GetString());
        Assert.Equal(8192, scope.GetProperty("budgetMb").GetInt32());
        Assert.Equal(0, scope.GetProperty("committedBeforeGb").GetDouble());
        Assert.Equal(8, scope.GetProperty("availableBeforeGb").GetDouble());
        Assert.False(root.GetProperty("budget").GetProperty("exceeded").GetBoolean());
        Assert.Equal("current-only", root.GetProperty("projectionBasis").GetString());
        Assert.Equal(3, root.GetProperty("excluded").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Lease_WithMatchingPlanId_LinksEvidence_AndLedgerExportsIt()
    {
        var (ps, pb) = await Call("POST", "/api/plan",
            """{"targetAvailableGb":6,"policy":"soft","requester":"job-a","project":"budgeted"}""");
        Assert.Equal(200, ps);
        var planId = Json(pb).GetProperty("planId").GetString()!;

        var leaseBody = $$"""{"targetAvailableGb":6,"policy":"soft","requester":"job-a","project":"budgeted","planId":"{{planId}}","idempotencyKey":"idem-a"}""";
        var (ls, lb) = await Call("POST", "/api/lease", leaseBody);
        Assert.Equal(200, ls);
        var lease = Json(lb);
        var id = lease.GetProperty("id").GetString()!;
        Assert.Equal(planId, lease.GetProperty("plan").GetProperty("planId").GetString());
        Assert.Equal("matched", lease.GetProperty("plan").GetProperty("status").GetString());
        Assert.Equal("current-only", lease.GetProperty("plan").GetProperty("projectionBasis").GetString());
        Assert.Equal(8192, lease.GetProperty("budget").GetProperty("scopes")[0].GetProperty("budgetMb").GetInt32());
        Assert.Equal(6, lease.GetProperty("budget").GetProperty("scopes")[0].GetProperty("committedAfterGb").GetDouble());
        Assert.Equal("active", lease.GetProperty("verdict").GetString());
        Assert.Equal(2, lease.GetProperty("relief").GetProperty("trimmed").GetInt32());
        Assert.Equal("full", lease.GetProperty("relief").GetProperty("action").GetString());
        Assert.Equal(1048576, lease.GetProperty("relief").GetProperty("trimFreedBytes").GetInt64());

        // 活跃证据端点（不落盘，实时派生）
        var (es, eb) = await Call("GET", $"/api/lease/{id}/evidence");
        Assert.Equal(200, es);
        var live = Json(eb);
        Assert.Equal(id, live.GetProperty("id").GetString());
        Assert.Equal("lease", live.GetProperty("kind").GetString());
        Assert.Equal("active", live.GetProperty("outcome").GetString());
        Assert.Equal(planId, live.GetProperty("plan").GetProperty("planId").GetString());

        // 归还 → 终态 verdict/restoreSummary/账本
        var (ds, db) = await Call("DELETE", $"/api/lease/{id}");
        Assert.Equal(200, ds);
        var released = Json(db);
        Assert.Equal("released", released.GetProperty("state").GetString());
        Assert.Equal("verified", released.GetProperty("verdict").GetString());
        Assert.Equal("not-required", released.GetProperty("restoreSummary").GetProperty("verdict").GetString());
        Assert.Equal(planId, released.GetProperty("plan").GetProperty("planId").GetString());
        Assert.Equal(8.5, released.GetProperty("relief").GetProperty("afterGb").GetDouble());

        // 归还后证据端点读账本
        var (es2, eb2) = await Call("GET", $"/api/lease/{id}/evidence");
        Assert.Equal(200, es2);
        var ledgerEntry = Json(eb2);
        Assert.Equal("released", ledgerEntry.GetProperty("outcome").GetString());
        Assert.Equal("verified", ledgerEntry.GetProperty("verdict").GetString());
        Assert.Equal("released", ledgerEntry.GetProperty("endReason").GetString());
        Assert.Equal(planId, ledgerEntry.GetProperty("plan").GetProperty("planId").GetString());

        // 账本导出端点（新→旧）
        var (gs, gb) = await Call("GET", "/api/leases/ledger?limit=1");
        Assert.Equal(200, gs);
        var ledger = Json(gb);
        Assert.Equal(1, ledger.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(1, ledger.GetProperty("total").GetInt32());
        Assert.Equal(id, ledger.GetProperty("entries")[0].GetProperty("id").GetString());

        // status 能力与限制
        var (ss, sb) = await Call("GET", "/api/status");
        Assert.Equal(200, ss);
        var statusRoot = Json(sb);
        var caps = statusRoot.GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("lease.budget", caps);
        Assert.Contains("lease.evidence", caps);
        Assert.Contains("lease.ledger", caps);
        Assert.Contains("lease.plan-link", caps);
        Assert.Equal(LeaseLedgerStore.MaxEntries, statusRoot.GetProperty("limits").GetProperty("ledgerMaxEntries").GetInt32());
        Assert.Equal(LeaseLedgerStore.RetentionDays, statusRoot.GetProperty("limits").GetProperty("ledgerRetentionDays").GetInt32());
        Assert.Equal(1, statusRoot.GetProperty("ledgerEntries").GetInt32());
    }

    [Fact]
    public async Task Lease_PlanUnknownOrMismatch_Returns400_AndReleasesIdempotencyKey()
    {
        var (s1, b1) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"job-b","planId":"does-not-exist","idempotencyKey":"idem-plan"}""");
        Assert.Equal(400, s1);
        Assert.Equal("plan_not_found", Json(b1).GetProperty("error").GetString());
        Assert.Empty(_manager.List(DateTime.UtcNow));

        var (ps, pb) = await Call("POST", "/api/plan",
            """{"targetAvailableGb":8,"requester":"job-b"}""");
        Assert.Equal(200, ps);
        var planId = Json(pb).GetProperty("planId").GetString()!;

        // 同 planId 但 target 不同 → 指纹不匹配
        var (s2, b2) = await Call("POST", "/api/lease",
            $$"""{"targetAvailableGb":6,"requester":"job-b","planId":"{{planId}}","idempotencyKey":"idem-plan"}""");
        Assert.Equal(400, s2);
        Assert.Equal("plan_mismatch", Json(b2).GetProperty("error").GetString());

        // 失败不锁幂等键：同 key 同请求（target 8）带上匹配的 planId 可以成功
        var (s3, b3) = await Call("POST", "/api/lease",
            $$"""{"targetAvailableGb":8,"requester":"job-b","planId":"{{planId}}","idempotencyKey":"idem-plan"}""");
        Assert.Equal(200, s3);
        var lease = Json(b3);
        Assert.Equal(planId, lease.GetProperty("plan").GetProperty("planId").GetString());
        Assert.Equal("matched", lease.GetProperty("plan").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Budget_Exceeded_Returns409WithScopes_NoQueue_AndReleasesKey()
    {
        var (s1, b1) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"job-c","project":"budgeted"}""");
        Assert.Equal(200, s1);
        var id = Json(b1).GetProperty("id").GetString()!;

        var (s2, b2) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":4,"requester":"job-d","project":"budgeted","waitSeconds":10,"idempotencyKey":"idem-budget"}""");
        Assert.Equal(409, s2);
        var err = Json(b2);
        Assert.Equal("lease_budget_exceeded", err.GetProperty("error").GetString());
        var scope = err.GetProperty("scopes")[0];
        Assert.Equal("project", scope.GetProperty("kind").GetString());
        Assert.Equal(6, scope.GetProperty("committedBeforeGb").GetDouble());
        Assert.Equal(2, scope.GetProperty("availableBeforeGb").GetDouble());
        Assert.Equal(10, scope.GetProperty("committedAfterGb").GetDouble());
        Assert.True(scope.GetProperty("exceeded").GetBoolean());
        Assert.Single(_manager.List(DateTime.UtcNow));
        Assert.Empty(_manager.QueueSnapshot(DateTime.UtcNow));

        // 归还后额度释放；此前失败尝试未锁幂等键，同 key 可成功
        var (ds, _) = await Call("DELETE", $"/api/lease/{id}");
        Assert.Equal(200, ds);
        var (s3, b3) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":4,"requester":"job-d","project":"budgeted","idempotencyKey":"idem-budget"}""");
        Assert.Equal(200, s3);
        Assert.Equal(4, Json(b3).GetProperty("budget").GetProperty("scopes")[0].GetProperty("committedAfterGb").GetDouble());
    }

    [Fact]
    public async Task Budget_AppScope_MatchedByRequesterPid()
    {
        var (s1, b1) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":3,"requester":"job-app-1","requesterPid":777}""");
        Assert.Equal(200, s1);
        var lease = Json(b1);
        var scope = lease.GetProperty("budget").GetProperty("scopes")[0];
        Assert.Equal("app", scope.GetProperty("kind").GetString());
        Assert.Equal("python.exe", scope.GetProperty("target").GetString());
        Assert.Equal(4096, scope.GetProperty("budgetMb").GetInt32());
        Assert.Equal(3, scope.GetProperty("committedAfterGb").GetDouble());

        var (s2, b2) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":2,"requester":"job-app-2","requesterPid":777}""");
        Assert.Equal(409, s2);
        Assert.Equal("lease_budget_exceeded", Json(b2).GetProperty("error").GetString());
        Assert.Equal("app", Json(b2).GetProperty("scopes")[0].GetProperty("kind").GetString());
        Assert.Equal(3, Json(b2).GetProperty("scopes")[0].GetProperty("committedBeforeGb").GetDouble());
    }

    [Fact]
    public async Task ReliefException_Returns500WithLeaseId_AndRecordsFailedLedger()
    {
        _reliefMode = "throw";
        var (status, body) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"boom","idempotencyKey":"idem-boom"}""");
        Assert.Equal(500, status);
        var root = Json(body);
        Assert.Equal("relief_failed", root.GetProperty("error").GetString());
        Assert.Contains("boom relief failure", root.GetProperty("detail").GetString());
        var leaseId = root.GetProperty("leaseId").GetString()!;
        Assert.Empty(_manager.List(DateTime.UtcNow));
        Assert.Empty(_manager.QueueSnapshot(DateTime.UtcNow));

        var entry = _ledger.Find(leaseId)!;
        Assert.NotNull(entry);
        Assert.Equal("failed", entry.Outcome);
        Assert.Equal("failed", entry.Verdict);
        Assert.Equal("relief_failed", entry.EndReason);
        Assert.Contains("boom relief failure", entry.Detail);

        var (es, eb) = await Call("GET", $"/api/lease/{leaseId}/evidence");
        Assert.Equal(200, es);
        Assert.Equal("failed", Json(eb).GetProperty("outcome").GetString());

        // 失败不锁幂等键：恢复腾挪后同 key 重试成功
        _reliefMode = "ok";
        var (retryStatus, _) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"boom","idempotencyKey":"idem-boom"}""");
        Assert.Equal(200, retryStatus);
    }

    [Fact]
    public async Task FailedReliefResult_ReturnsRolledBackCounts_AndLedgerHasRelief()
    {
        _reliefMode = "failed";
        var (status, body) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"requester":"fail-result"}""");
        Assert.Equal(500, status);
        var root = Json(body);
        Assert.Equal("relief_failed", root.GetProperty("error").GetString());
        Assert.Equal("boom result", root.GetProperty("detail").GetString());
        Assert.Equal(1, root.GetProperty("rolledBack").GetProperty("restored").GetInt32());
        Assert.Equal(0, root.GetProperty("rolledBack").GetProperty("failed").GetInt32());
        var leaseId = root.GetProperty("leaseId").GetString()!;

        var entry = _ledger.Find(leaseId)!;
        Assert.Equal("failed", entry.Outcome);
        Assert.Equal("failed", entry.Relief!.Action);
        Assert.Equal("boom result", entry.Relief.Error);
        Assert.Equal(1, entry.Relief.RollbackRestored);
        Assert.Equal(0, entry.Relief.RollbackFailed);
        Assert.Empty(_manager.List(DateTime.UtcNow));
    }

    [Fact]
    public async Task Release_RefreshesIdempotencyTerminalSnapshot_WithRestoreOutcomes()
    {
        var body = """{"targetAvailableGb":6,"policy":"hard","requester":"hard-job","idempotencyKey":"k-hard"}""";
        var (s1, b1) = await Call("POST", "/api/lease", body);
        Assert.Equal(200, s1);
        var lease = Json(b1);
        var id = lease.GetProperty("id").GetString()!;
        Assert.Equal("pending", lease.GetProperty("suspended")[0].GetProperty("outcome").GetString());

        var (ds, db) = await Call("DELETE", $"/api/lease/{id}");
        Assert.Equal(200, ds);
        var released = Json(db);
        Assert.Equal("verified", released.GetProperty("verdict").GetString());
        Assert.Equal("ok", released.GetProperty("restoreSummary").GetProperty("verdict").GetString());
        Assert.Equal("restored", released.GetProperty("suspended")[0].GetProperty("outcome").GetString());
        Assert.True(released.GetProperty("suspended")[0].GetProperty("restored").GetBoolean());

        // 幂等重放返回恢复后的终态快照（而不是归还前捕获的 pending）
        var (rs, rb) = await Call("POST", "/api/lease", body);
        Assert.Equal(200, rs);
        var replay = Json(rb);
        Assert.True(replay.GetProperty("idempotentReplay").GetBoolean());
        Assert.Equal("released", replay.GetProperty("state").GetString());
        Assert.Equal("verified", replay.GetProperty("verdict").GetString());
        Assert.Equal("restored", replay.GetProperty("suspended")[0].GetProperty("outcome").GetString());
        Assert.Equal("ok", replay.GetProperty("restoreSummary").GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task Release_WithFailedRestore_RecordsRestoreIncompleteVerdict()
    {
        _manager.RestoreHook = l =>
        {
            foreach (var s in l.Suspended) { s.Outcome = "failed"; s.RestoreNote = "access denied"; }
            return (0, l.Suspended.Count);
        };
        var (s1, b1) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":6,"policy":"hard","requester":"hard-fail"}""");
        Assert.Equal(200, s1);
        var id = Json(b1).GetProperty("id").GetString()!;
        var (ds, db) = await Call("DELETE", $"/api/lease/{id}");
        Assert.Equal(200, ds);
        var released = Json(db);
        Assert.Equal("restore_incomplete", released.GetProperty("verdict").GetString());
        Assert.Equal("incomplete", released.GetProperty("restoreSummary").GetProperty("verdict").GetString());
        Assert.Equal(1, released.GetProperty("restoreSummary").GetProperty("failed").GetInt32());
        var entry = _ledger.Find(id)!;
        Assert.Equal("restore_incomplete", entry.Verdict);
        Assert.Equal(1, entry.Restore.Failed);
        Assert.Equal("incomplete", entry.Restore.Verdict);
    }

    [Fact]
    public async Task QueueCancelAndTimeout_RecordLedgerEntries_AndEvidenceEndpoint()
    {
        _blockGate.Reset();
        _blockEntered.Reset();
        var blockerTask = Call("POST", "/api/lease", """{"targetAvailableGb":2,"requester":"blocker"}""");
        Assert.True(_blockEntered.Wait(3000), "blocker relief should be running");

        async Task<string> WaitQueuedAsync(Func<string, bool>? match = null)
        {
            for (int i = 0; i < 100; i++)
            {
                var q = _manager.QueueSnapshot(DateTime.UtcNow);
                var hit = q.FirstOrDefault(x => match == null || match(x.Id));
                if (hit != null) return hit.Id;
                await Task.Delay(20);
            }
            throw new Xunit.Sdk.XunitException("queue entry not observed");
        }

        // 1) API 取消排队项 → 等待中的 POST 得到 queue_cancelled
        var cancelTask = Call("POST", "/api/lease",
            """{"targetAvailableGb":4,"requester":"q-cancel","waitSeconds":30}""");
        var cancelId = await WaitQueuedAsync();
        var (cs, cb) = await Call("DELETE", "/api/queue/" + cancelId);
        Assert.Equal(200, cs);
        Assert.Equal("cancelled", Json(cb).GetProperty("state").GetString());
        var (cancelStatus, cancelBody) = await cancelTask;
        Assert.Equal(409, cancelStatus);
        Assert.Equal("queue_cancelled", Json(cancelBody).GetProperty("error").GetString());

        // 2) 排队超时 → 409 queue_timeout，账本记录 timed_out
        var timeoutTask = Call("POST", "/api/lease",
            """{"targetAvailableGb":4,"requester":"q-timeout","waitSeconds":2}""");
        var timeoutId = await WaitQueuedAsync();
        var (timeoutStatus, timeoutBody) = await timeoutTask;
        Assert.Equal(409, timeoutStatus);
        var te = Json(timeoutBody);
        Assert.Equal("queue_timeout", te.GetProperty("error").GetString());
        Assert.Equal(timeoutId, te.GetProperty("queueId").GetString());

        _blockGate.Set();
        var (bs, _) = await blockerTask;
        Assert.Equal(200, bs);

        var entries = _ledger.Query(10);
        Assert.Equal(2, entries.Count);
        Assert.Equal("timed_out", entries[0].Outcome);
        Assert.Equal("queue", entries[0].Kind);
        Assert.Equal("cancelled", entries[1].Outcome);

        var (es, eb) = await Call("GET", $"/api/lease/{timeoutId}/evidence");
        Assert.Equal(200, es);
        var ev = Json(eb);
        Assert.Equal("queue", ev.GetProperty("kind").GetString());
        Assert.Equal("timed_out", ev.GetProperty("outcome").GetString());
        Assert.Equal("timed_out", ev.GetProperty("verdict").GetString());

        var (ns, nb) = await Call("GET", "/api/lease/ghost/evidence");
        Assert.Equal(404, ns);
        Assert.Equal("not_found", Json(nb).GetProperty("error").GetString());
    }
}
