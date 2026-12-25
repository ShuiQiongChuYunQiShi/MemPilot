using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.92.0（租约 I）：队列纯规则与 LeaseManager 状态机（queued→reserving→active / 超时 / 取消 / 失败）、
/// 优先级与可让位排序、幂等键（重放 / 冲突 / 终态 / 失败释放 / 过期）。
/// </summary>
public class LeaseQueueTests
{
    private static readonly DateTime T0 = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

    private static LeaseRequest Req(string requester = "job", double gb = 4, int priority = 50,
        bool preemptible = true, int wait = 30, string? key = null, int ttl = 600)
        => new()
        {
            Requester = requester,
            TargetAvailableGb = gb,
            Priority = priority,
            Preemptible = preemptible,
            WaitSeconds = wait,
            IdempotencyKey = key,
            TtlSeconds = ttl
        };

    private static LeaseReliefResult Relief(double before = 2, double after = 8)
        => new(before, after, "fake relief");

    // ---------------- LeaseQueuePolicy ----------------

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(45, 45)]
    [InlineData(600, 600)]
    [InlineData(601, 600)]
    [InlineData(99999, 600)]
    public void NormalizeWaitSeconds_Clamps(int input, int expected)
        => Assert.Equal(expected, LeaseQueuePolicy.NormalizeWaitSeconds(input));

    [Fact]
    public void IdempotencyKey_NormalizesEmptyAndRejectsTooLong()
    {
        Assert.True(LeaseQueuePolicy.TryNormalizeIdempotencyKey(null, out var k1));
        Assert.Null(k1);
        Assert.True(LeaseQueuePolicy.TryNormalizeIdempotencyKey("  ", out var k2));
        Assert.Null(k2);
        Assert.True(LeaseQueuePolicy.TryNormalizeIdempotencyKey("  abc-1  ", out var k3));
        Assert.Equal("abc-1", k3);
        var tooLong = new string('k', LeaseQueuePolicy.MaxIdempotencyKeyLength + 1);
        Assert.False(LeaseQueuePolicy.TryNormalizeIdempotencyKey(tooLong, out var k4));
        Assert.Null(k4);
        var exact = new string('k', LeaseQueuePolicy.MaxIdempotencyKeyLength);
        Assert.True(LeaseQueuePolicy.TryNormalizeIdempotencyKey(exact, out var k5));
        Assert.Equal(exact, k5);
    }

    [Fact]
    public void Fingerprint_IgnoresWaitSeconds_DenyOrderAndCase()
    {
        var a = Req("Job", gb: 6, priority: 60, preemptible: false, wait: 0);
        a.DenyNames = new List<string> { "Weixin", "FlClashCore" };
        var b = Req(" job ", gb: 6, priority: 60, preemptible: false, wait: 120);
        b.DenyNames = new List<string> { "flclashcore", "weixin", "WEIXIN" };

        Assert.Equal(LeaseQueuePolicy.Fingerprint(a), LeaseQueuePolicy.Fingerprint(b));
    }

    [Fact]
    public void Fingerprint_ChangesOnSemanticFields()
    {
        var baseReq = Req("job", gb: 6, priority: 60);
        var baseline = LeaseQueuePolicy.Fingerprint(baseReq);

        var moreGb = Req("job", gb: 7, priority: 60);
        var otherPolicy = Req("job", gb: 6, priority: 60);
        otherPolicy.Policy = "hard";
        var otherPriority = Req("job", gb: 6, priority: 61);
        var nonPreemptible = Req("job", gb: 6, priority: 60, preemptible: false);
        var otherTtl = Req("job", gb: 6, priority: 60, ttl: 1200);
        var otherPid = Req("job", gb: 6, priority: 60);
        otherPid.RequesterPid = 4242;
        var denied = Req("job", gb: 6, priority: 60);
        denied.DenyNames = new List<string> { "Weixin" };

        foreach (var r in new[] { moreGb, otherPolicy, otherPriority, nonPreemptible, otherTtl, otherPid, denied })
            Assert.NotEqual(baseline, LeaseQueuePolicy.Fingerprint(r));
    }

    [Fact]
    public void CompareQueueEntries_PriorityThenNonPreemptibleThenFifo()
    {
        var low = new LeaseInfo { Id = "low", Priority = 10, Preemptible = true, EnqueuedUtc = T0 };
        var highPre = new LeaseInfo { Id = "highPre", Priority = 90, Preemptible = true, EnqueuedUtc = T0.AddSeconds(5) };
        var highStrict = new LeaseInfo { Id = "highStrict", Priority = 90, Preemptible = false, EnqueuedUtc = T0.AddSeconds(9) };
        var mid = new LeaseInfo { Id = "mid", Priority = 50, Preemptible = true, EnqueuedUtc = T0.AddSeconds(1) };
        var midStrict = new LeaseInfo { Id = "midStrict", Priority = 50, Preemptible = false, EnqueuedUtc = T0.AddSeconds(2) };

        var list = new List<LeaseInfo> { low, highPre, mid, highStrict, midStrict };
        list.Sort((a, b) => LeaseQueuePolicy.CompareQueueEntries(a, b));

        Assert.Equal(new[] { "highStrict", "highPre", "midStrict", "mid", "low" }, list.Select(x => x.Id).ToArray());
    }

    // ---------------- 状态机 ----------------

    [Fact]
    public void Enqueue_CreatesQueuedState_AndFiresQueueEvent()
    {
        var manager = new LeaseManager();
        var events = new List<(string Id, string Ev)>();
        manager.LeaseEvent += (l, ev) => events.Add((l.Id, ev));

        var entry = manager.TryEnqueue(Req("queued-job", wait: 45), T0);

        Assert.NotNull(entry);
        Assert.Equal("queued", entry!.State);
        Assert.Equal(T0, entry.EnqueuedUtc);
        Assert.Equal(T0.AddSeconds(45), entry.QueueDeadlineUtc);
        Assert.Equal(45, entry.QueueTimeoutSeconds);
        Assert.Empty(manager.List(T0));                        // /api/leases 不包含 queued（旧契约）
        Assert.Single(manager.QueueSnapshot(T0));
        Assert.Equal(1, manager.QueueSnapshot(T0)[0].QueuePosition);
        Assert.Single(events);
        Assert.Equal("排队", events[0].Ev);
    }

    [Fact]
    public void QueueSnapshot_OrdersAndReportsWaited()
    {
        var manager = new LeaseManager();
        manager.TryEnqueue(Req("low", priority: 10), T0);
        manager.TryEnqueue(Req("high", priority: 90), T0.AddSeconds(1));
        manager.TryEnqueue(Req("mid-strict", priority: 50, preemptible: false), T0.AddSeconds(2));
        manager.TryEnqueue(Req("mid", priority: 50, preemptible: true), T0.AddSeconds(3));

        var snap = manager.QueueSnapshot(T0.AddSeconds(10));

        Assert.Equal(new[] { "high", "mid-strict", "mid", "low" }, snap.Select(s => s.Requester).ToArray());
        Assert.Equal(new[] { 1, 2, 3, 4 }, snap.Select(s => s.QueuePosition).ToArray());
        Assert.Equal(9, snap[0].WaitedSeconds, 1);              // high 入队于 T0+1
        Assert.Equal(8, snap[1].WaitedSeconds, 1);              // mid-strict 入队于 T0+2
    }

    [Fact]
    public void PromoteThenComplete_TransitionsQueuedReservingActive_AndRecordsRecent()
    {
        var manager = new LeaseManager();
        var events = new List<string>();
        manager.LeaseEvent += (_, ev) => events.Add(ev);

        var entry = manager.TryEnqueue(Req("job", wait: 60, ttl: 600), T0)!;
        var next = manager.NextQueued(T0.AddSeconds(5))!;
        Assert.Equal(entry.Id, next.Id);

        var promo = manager.TryPromoteQueued(entry.Id, T0.AddSeconds(5));
        Assert.NotNull(promo);
        Assert.Equal("reserving", promo!.Lease.State);
        Assert.Equal(T0.AddSeconds(5), promo.Lease.StartUtc);
        Assert.Equal(T0.AddSeconds(605), promo.Lease.ExpiresUtc);   // TTL 从晋升时起算，不因排队减少
        Assert.Equal(5, promo.Lease.WaitedSeconds, 1);
        Assert.Equal("job", promo.Request.Requester);
        Assert.Equal(LeasePolicy.Soft, promo.Policy);
        Assert.Null(manager.NextQueued(T0.AddSeconds(6)));         // 槽被占，不能再取队首
        Assert.Null(manager.TryPromoteQueued(entry.Id, T0.AddSeconds(6))); // 不是 queued 了

        var done = manager.CompleteReservation(entry.Id, Relief(), T0.AddSeconds(6), LeasePolicy.Soft, null);
        Assert.NotNull(done);
        Assert.Equal("active", done!.State);
        Assert.Equal(6, done.WaitedSeconds, 1);
        Assert.Single(manager.List(T0.AddSeconds(7)));

        var recent = manager.RecentQueue();
        Assert.Single(recent);
        Assert.Equal("granted", recent[0].State);
        Assert.Equal(entry.Id, recent[0].LeaseId);
        Assert.Contains("开始", events);
    }

    [Fact]
    public void TryReserve_BlockedWhileQueueHasLiveEntry_AllowedWhenExpired()
    {
        var manager = new LeaseManager();
        var entry = manager.TryEnqueue(Req("queued", wait: 30), T0)!;

        Assert.Null(manager.TryReserve(Req("direct"), T0.AddSeconds(5)));  // 不允许插队

        // 超时后队列项不再阻挡（即使尚未被 ExpireQueued 清理）
        var direct = manager.TryReserve(Req("direct"), T0.AddSeconds(31));
        Assert.NotNull(direct);
        Assert.Equal("reserving", direct!.State);
        manager.AbortReservation(direct.Id);

        manager.ExpireQueued(T0.AddSeconds(32));
        Assert.Equal("timed_out", manager.FindQueueResult(entry.Id)!.State);
    }

    [Fact]
    public void ExpireQueued_MarksTimedOut_RecordsRecent_AndReleasesIdempotencyKey()
    {
        var manager = new LeaseManager();
        var events = new List<string>();
        manager.LeaseEvent += (_, ev) => events.Add(ev);

        var begin = manager.BeginIdempotent("key-1", "fp", T0);
        Assert.Equal(IdempotencyClaimStatus.New, begin.Status);
        var entry = manager.TryEnqueue(Req("slow", wait: 10, key: "key-1"), T0)!;
        manager.BindIdempotent("key-1", entry.Id, T0);

        Assert.Empty(manager.ExpireQueued(T0.AddSeconds(9)));
        var expired = manager.ExpireQueued(T0.AddSeconds(10));
        Assert.Single(expired);
        Assert.Equal("timed_out", expired[0].State);
        Assert.Equal(10, expired[0].WaitedSeconds, 1);
        Assert.Contains("排队超时", events);

        var result = manager.FindQueueResult(entry.Id);
        Assert.NotNull(result);
        Assert.Equal("timed_out", result!.State);
        Assert.Equal("timed_out", manager.RecentQueue()[0].State);

        // 超时/取消/失败不占用 key：同 key 可重新开始
        var again = manager.BeginIdempotent("key-1", "fp", T0.AddSeconds(11));
        Assert.Equal(IdempotencyClaimStatus.New, again.Status);
        Assert.Empty(manager.List(T0.AddSeconds(11)));
    }

    [Fact]
    public void CancelQueued_OnlyQueued_AndRecordsRecent()
    {
        var manager = new LeaseManager();
        var events = new List<string>();
        manager.LeaseEvent += (_, ev) => events.Add(ev);

        var active = manager.Acquire(Req("active"), Relief(), T0)!;
        var entry = manager.TryEnqueue(Req("waiting", wait: 30, key: "k"), T0)!;
        manager.BindIdempotent("k", entry.Id, T0);

        Assert.Null(manager.CancelQueued(active.Id, T0.AddSeconds(2)));   // 活跃租约不能当排队项取消
        Assert.Null(manager.CancelQueued("nope", T0.AddSeconds(2)));

        var cancelled = manager.CancelQueued(entry.Id, T0.AddSeconds(3));
        Assert.NotNull(cancelled);
        Assert.Equal("cancelled", cancelled!.State);
        Assert.Equal(3, cancelled.WaitedSeconds, 1);
        Assert.Contains("排队取消", events);
        Assert.Equal("cancelled", manager.FindQueueResult(entry.Id)!.State);
        Assert.Equal("cancelled", manager.RecentQueue()[^1].State);
        Assert.Equal("active", manager.FindById(active.Id)!.State);       // 活跃租约未被影响
        Assert.Equal(IdempotencyClaimStatus.New, manager.BeginIdempotent("k", "fp", T0.AddSeconds(4)).Status);
    }

    [Fact]
    public void FailReservation_RecordsFailed_AndReleasesIdempotencyKey()
    {
        var manager = new LeaseManager();
        var events = new List<string>();
        manager.LeaseEvent += (_, ev) => events.Add(ev);

        var entry = manager.TryEnqueue(Req("job", wait: 30, key: "k2"), T0)!;
        manager.BindIdempotent("k2", entry.Id, T0);
        var promo = manager.TryPromoteQueued(entry.Id, T0.AddSeconds(1))!;
        Assert.Equal("reserving", promo.Lease.State);

        var failed = manager.FailReservation(entry.Id, "boom", T0.AddSeconds(2));
        Assert.NotNull(failed);
        Assert.Equal("failed", failed!.State);
        Assert.Equal("boom", failed.Details);
        Assert.Equal("failed", manager.FindQueueResult(entry.Id)!.State);
        Assert.Contains("排队失败", events);
        Assert.Null(manager.NextQueued(T0.AddSeconds(3)));                 // 占位已释放
        Assert.Equal(IdempotencyClaimStatus.New, manager.BeginIdempotent("k2", "fp", T0.AddSeconds(3)).Status);
    }

    [Fact]
    public void QueueFull_ReturnsNull_AndDoesNotEnqueue()
    {
        var manager = new LeaseManager();
        for (int i = 0; i < LeaseManager.MaxQueueLength; i++)
            Assert.NotNull(manager.TryEnqueue(Req("q" + i, wait: 60), T0));

        Assert.Null(manager.TryEnqueue(Req("overflow", wait: 60), T0));
        Assert.Equal(LeaseManager.MaxQueueLength, manager.QueueSnapshot(T0).Count);
    }

    [Fact]
    public void YieldSuggestions_OnlyLowerPriorityPreemptibleActive_AndNeverReleases()
    {
        var manager = new LeaseManager();
        var low = manager.Acquire(Req("low-preemptible", priority: 20, preemptible: true), Relief(), T0)!;
        var mid = manager.Acquire(Req("mid-strict", priority: 30, preemptible: false), Relief(), T0)!;
        var high = manager.Acquire(Req("high-active", priority: 80, preemptible: true), Relief(), T0)!;
        Assert.Empty(manager.YieldSuggestions(T0));

        var entry = manager.TryEnqueue(Req("waiter", priority: 60, preemptible: false, wait: 60), T0.AddSeconds(1))!;
        var suggestions = manager.YieldSuggestions(T0.AddSeconds(2));

        Assert.Single(suggestions);
        Assert.Equal(low.Id, suggestions[0].Id);         // 只有 P20 可让位活跃租约；P30 不可让位；P80 更高
        // 仍全部活跃——只读建议绝不自动释放
        Assert.Equal(3, manager.List(T0.AddSeconds(2)).Count);
        Assert.Equal("active", manager.FindById(mid.Id)!.State);
        Assert.Equal("active", manager.FindById(high.Id)!.State);
        Assert.Equal("queued", manager.FindById(entry.Id)!.State);
    }

    [Fact]
    public void RecentQueue_CapsAtConfiguredCapacity()
    {
        var manager = new LeaseManager();
        for (int i = 0; i < LeaseQueuePolicy.RecentQueueCapacity + 5; i++)
        {
            var e = manager.TryEnqueue(Req("q" + i, wait: 10), T0.AddSeconds(i))!;
            manager.CancelQueued(e.Id, T0.AddSeconds(i + 1));
        }
        var recent = manager.RecentQueue();
        Assert.Equal(LeaseQueuePolicy.RecentQueueCapacity, recent.Count);
        Assert.Equal("q5", recent[0].Requester);        // 最旧 5 条被挤掉
        Assert.Equal("q24", recent[^1].Requester);
    }

    // ---------------- 幂等键 ----------------

    [Fact]
    public void Idempotency_NewReplayConflictPending_AndReleasedTerminal()
    {
        var manager = new LeaseManager();
        const string fp = "target=6;";

        var first = manager.BeginIdempotent("k", fp, T0);
        Assert.Equal(IdempotencyClaimStatus.New, first.Status);
        Assert.Equal(IdempotencyClaimStatus.Pending, manager.BeginIdempotent("k", fp, T0.AddMilliseconds(10)).Status);
        Assert.Equal(IdempotencyClaimStatus.Conflict, manager.BeginIdempotent("k", "other fp", T0.AddMilliseconds(10)).Status);

        var lease = manager.Acquire(Req("job"), Relief(), T0.AddSeconds(1))!;
        manager.BindIdempotent("k", lease.Id, T0.AddSeconds(1));

        var replay = manager.BeginIdempotent("k", fp, T0.AddSeconds(2));
        Assert.Equal(IdempotencyClaimStatus.Replay, replay.Status);
        Assert.Equal(lease.Id, replay.LeaseId);
        Assert.True(replay.Snapshot!.IdempotentReplay);
        Assert.Equal("active", replay.Snapshot.State);

        // 归还后重放返回同一租约的终态快照（不伪造 active，也不新建）
        manager.Release(lease.Id, T0.AddSeconds(10));
        var terminal = manager.BeginIdempotent("k", fp, T0.AddSeconds(11));
        Assert.Equal(IdempotencyClaimStatus.Replay, terminal.Status);
        Assert.Equal(lease.Id, terminal.Snapshot!.Id);
        Assert.Equal("released", terminal.Snapshot.State);
        Assert.True(terminal.Snapshot.IdempotentReplay);
        Assert.Empty(manager.List(T0.AddSeconds(11)));
    }

    [Fact]
    public void Idempotency_ExpiredLease_ReplaysExpiredSnapshot()
    {
        var manager = new LeaseManager();
        manager.BeginIdempotent("k", "fp", T0);
        var lease = manager.Acquire(Req("job", ttl: 60), Relief(), T0)!;
        manager.BindIdempotent("k", lease.Id, T0);

        var replay = manager.BeginIdempotent("k", "fp", T0.AddSeconds(61));
        Assert.Equal(IdempotencyClaimStatus.Replay, replay.Status);
        Assert.Equal("expired", replay.Snapshot!.State);
        Assert.Equal(lease.Id, replay.Snapshot.Id);
    }

    [Fact]
    public void Idempotency_ExpiresAfterRetention_AndForgetReleasesClaim()
    {
        var manager = new LeaseManager();
        manager.BeginIdempotent("k", "fp", T0);
        var after = T0.AddHours(LeaseQueuePolicy.IdempotencyRetentionHours + 1);
        Assert.Equal(IdempotencyClaimStatus.New, manager.BeginIdempotent("k", "fp", after).Status);

        manager.ForgetIdempotent("k");
        Assert.Equal(IdempotencyClaimStatus.New, manager.BeginIdempotent("k", "fp", after).Status);
    }
}
