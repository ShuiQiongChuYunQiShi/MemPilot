using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.94.0：LeaseManager 生命周期事件点——queued/promoted/started/renewed/released/expired/
/// failed/restore_incomplete/guard_alert/queued_* /budget_rejected 与 taskId 全链路透传。
/// </summary>
public class LeaseManagerEventsTests : IDisposable
{
    private readonly string _dir;

    public LeaseManagerEventsTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-mgr-events-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static LeaseRequest Request(string requester, string? taskId = null, int priority = 50,
        int wait = 60, double gb = 6, int ttl = 600, string policy = "soft") => new()
        {
            Requester = requester,
            TaskId = taskId,
            Priority = priority,
            WaitSeconds = wait,
            TargetAvailableGb = gb,
            TtlSeconds = ttl,
            Policy = policy,
            Project = "demo"
        };

    private static LeaseReliefResult Relief(double before = 2, double after = 8)
        => new(before, after, "fake relief");

    private static string[] Types(LeaseEventStore store)
        => store.Query(0, 100).Select(e => e.Type).ToArray();

    [Fact]
    public void Lifecycle_QueuedPromotedStartedRenewedReleased()
    {
        var store = new LeaseEventStore(_dir) { NodeId = "test-node" };
        var manager = new LeaseManager { Events = store };
        var now = DateTime.UtcNow;

        var queued = manager.TryEnqueue(Request("q-job", taskId: " task-q ", priority: 80), now)!;
        var promo = manager.TryPromoteQueued(queued.Id, now.AddSeconds(1))!;
        var lease = manager.CompleteReservation(promo.Lease.Id, Relief(), now.AddSeconds(2),
            LeasePolicy.Soft, new List<LeaseSuspendedProcess>())!;
        var renewed = manager.Renew(lease.Id, 600, now.AddSeconds(3)).lease!;
        Assert.Equal(1, renewed.RenewCount);
        manager.Release(lease.Id, now.AddSeconds(4));

        var events = store.Query(0, 50);
        Assert.Equal(new[]
        {
            LeaseEventTypes.Queued, LeaseEventTypes.Promoted, LeaseEventTypes.Started,
            LeaseEventTypes.Renewed, LeaseEventTypes.Released
        }, events.Select(e => e.Type));
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, events.Select(e => e.Seq));
        Assert.All(events, e => Assert.Equal("task-q", e.TaskId));
        Assert.All(events, e => Assert.Equal("q-job", e.Requester));
        Assert.All(events, e => Assert.Equal("demo", e.Project));
        Assert.All(events, e => Assert.Equal("test-node", e.Node!.Id));
        Assert.Equal("evt-000000000001", events[0].Cursor);

        Assert.Equal("queued", events[0].State);
        Assert.Equal(queued.Id, events[0].QueueId);
        Assert.Equal("reserving", events[1].State);
        Assert.Equal(queued.Id, events[1].LeaseId);
        Assert.Equal("active", events[2].State);
        Assert.Equal("active", events[2].Verdict);
        Assert.Equal(8, events[2].AchievedAvailableGb);
        Assert.Equal(1, events[3].RenewCount);
        Assert.Equal("released", events[4].State);
        Assert.Equal("verified", events[4].Verdict);
        Assert.Equal("released", events[4].Detail);
        Assert.Equal("not-required", events[4].Restore!.Verdict);
    }

    [Fact]
    public void RestoreIncomplete_AddsExtraEvent_AndReleasedCarriesRestoreSummary()
    {
        var store = new LeaseEventStore(_dir) { NodeId = "n" };
        var manager = new LeaseManager { Events = store };
        manager.RestoreHook = l =>
        {
            foreach (var s in l.Suspended)
            {
                s.Restored = false;
                s.Outcome = "failed";
                s.RestoreNote = "cannot resume";
            }
            return (0, l.Suspended.Count);
        };
        var now = DateTime.UtcNow;
        var hard = manager.Acquire(Request("hard-job", taskId: "t-hard"), Relief(), now, LeasePolicy.Hard,
            new List<LeaseSuspendedProcess> { new() { Pid = 7, Name = "idle.exe", Outcome = "pending" } })!;
        var released = manager.Release(hard.Id, now.AddSeconds(5))!;
        Assert.Equal("incomplete", released.RestoreSummary.Verdict);

        var events = store.Query(0, 50);
        Assert.Equal(new[]
        {
            LeaseEventTypes.Started, LeaseEventTypes.Released, LeaseEventTypes.RestoreIncomplete
        }, events.Select(e => e.Type));
        Assert.Equal("incomplete", events[1].Restore!.Verdict);
        Assert.Equal(1, events[1].Restore!.Failed);
        Assert.Equal("restore_incomplete", events[1].Verdict);
        Assert.Equal("restore_incomplete", events[2].Detail);
        Assert.Equal(events[1].Cursor, LeaseEvents.CursorOf(events[1].Seq));
    }

    [Fact]
    public void Expiry_EmitsExpiredEvent()
    {
        var store = new LeaseEventStore(_dir) { NodeId = "n" };
        var manager = new LeaseManager { Events = store };
        var now = DateTime.UtcNow;
        var lease = manager.Acquire(Request("exp-job", taskId: "t-exp", ttl: 30), Relief(), now)!;

        Assert.Empty(manager.List(now.AddSeconds(31)));   // 31s 后 List 触发过期并移除
        Assert.Empty(manager.List(now.AddSeconds(32)));
        var events = store.Query(0, 50);
        Assert.Equal(new[] { LeaseEventTypes.Started, LeaseEventTypes.Expired }, events.Select(e => e.Type));
        Assert.Equal("expired", events[1].State);
        Assert.Equal("expired", events[1].Detail);
        Assert.Equal("t-exp", events[1].TaskId);
        Assert.Equal("verified", events[1].Verdict);
    }

    [Fact]
    public void QueueTerminal_Events_CancelledTimedOutFailed()
    {
        var store = new LeaseEventStore(_dir) { NodeId = "n" };
        var manager = new LeaseManager { Events = store };
        var now = DateTime.UtcNow;

        var a = manager.TryEnqueue(Request("cancel-job", taskId: "t-a"), now)!;
        manager.CancelQueued(a.Id, now.AddSeconds(1));
        var b = manager.TryEnqueue(Request("timeout-job", taskId: "t-b", wait: 1), now)!;
        manager.ExpireQueued(now.AddSeconds(30));
        var c = manager.TryEnqueue(Request("qfail-job", taskId: "t-c"), now.AddSeconds(31))!;
        manager.FailReservation(c.Id, "relief_failed: queued boom", now.AddSeconds(32));
        var d = manager.TryReserve(Request("direct-job", taskId: "t-d"), now.AddSeconds(33))!;
        manager.FailReservation(d.Id, "relief_failed: direct boom", now.AddSeconds(34));

        var events = store.Query(0, 100);
        Assert.Equal(new[]
        {
            LeaseEventTypes.Queued, LeaseEventTypes.QueuedCancelled,
            LeaseEventTypes.Queued, LeaseEventTypes.QueuedTimeout,
            LeaseEventTypes.Queued, LeaseEventTypes.QueuedFailed,
            LeaseEventTypes.Failed
        }, events.Select(e => e.Type));
        Assert.Equal("cancelled", events[1].State);
        Assert.Equal("cancelled", events[1].Verdict);
        Assert.Equal("timed_out", events[3].State);
        Assert.Equal("timed_out", events[3].Verdict);
        Assert.Equal("failed", events[5].State);
        Assert.Contains("queued boom", events[5].Detail);
        Assert.Equal("failed", events[6].State);
        Assert.Equal("failed", events[6].Verdict);
        Assert.Contains("direct boom", events[6].Detail);
        Assert.Equal("t-d", events[6].TaskId);
    }

    [Fact]
    public void GuardAlert_EmitsEventOnce()
    {
        var store = new LeaseEventStore(_dir) { NodeId = "n" };
        var manager = new LeaseManager { Events = store };
        var now = DateTime.UtcNow;
        manager.Acquire(Request("guarded", taskId: "t-g"), Relief(before: 2, after: 8), now);

        var mem = new SystemMemoryInfo { AvailablePhysicalBytes = (long)(5.0 * 1073741824.0) };
        var alerts = manager.CheckGuard(mem, now.AddSeconds(5));
        Assert.Single(alerts);
        Assert.Empty(manager.CheckGuard(mem, now.AddSeconds(10)));   // 每租约只告警一次

        var events = store.Query(0, 50);
        Assert.Equal(new[] { LeaseEventTypes.Started, LeaseEventTypes.GuardAlert }, events.Select(e => e.Type));
        Assert.Contains("侵蚀", events[1].Detail);
        Assert.Equal("t-g", events[1].TaskId);
    }

    [Fact]
    public void BudgetRejected_RecordedAsTaskEvent()
    {
        var store = new LeaseEventStore(_dir) { NodeId = "n" };
        var manager = new LeaseManager { Events = store };
        var req = Request("budget-job", taskId: "t-budget", gb: 12);
        var eval = new LeaseBudgetEvaluation
        {
            Exceeded = true,
            Scopes = new List<LeaseBudgetScopeUsage>
            {
                new() { Kind = "project", Target = "demo", BudgetMb = 8192, RequestedGb = 12,
                        CommittedAfterGb = 12, Exceeded = true }
            }
        };
        manager.RecordBudgetRejected(req, eval, DateTime.UtcNow);
        var ev = Assert.Single(store.Query(0, 10));
        Assert.Equal(LeaseEventTypes.BudgetRejected, ev.Type);
        Assert.Equal("task", ev.Entity.Kind);
        Assert.Equal("t-budget", ev.Entity.Id);
        Assert.Equal("rejected", ev.State);
        Assert.True(ev.Budget!.Exceeded);
        Assert.Contains("project:demo", ev.Detail);
    }

    [Fact]
    public void TaskId_FlowsThroughClone_Evidence_AndLedger_AndNoStoreIsSafe()
    {
        var ledgerDir = Path.Combine(_dir, "ledger");
        var store = new LeaseEventStore(_dir);
        var ledger = new LeaseLedgerStore(ledgerDir);
        var manager = new LeaseManager { Events = store, Ledger = ledger };
        var now = DateTime.UtcNow;
        var lease = manager.Acquire(Request("job", taskId: "  t-1  "), Relief(), now)!;

        Assert.Equal("t-1", lease.TaskId);
        Assert.Equal("t-1", manager.FindById(lease.Id)!.TaskId);
        Assert.Equal("t-1", manager.List(now).Single().TaskId);
        var live = LeaseVerification.ToLiveEntry(manager.FindById(lease.Id)!, now);
        Assert.Equal("t-1", live.TaskId);
        Assert.Contains("\"taskId\":\"t-1\"", JsonSerializer.Serialize(lease,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));

        manager.Release(lease.Id, now.AddSeconds(1));
        Assert.Equal("t-1", ledger.Find(lease.Id)!.TaskId);

        // 无事件存储：照常工作、不抛异常
        var plain = new LeaseManager();
        var plainLease = plain.Acquire(Request("plain", taskId: "t-plain"), Relief(), now)!;
        plain.Renew(plainLease.Id, 600, now.AddSeconds(1));
        plain.Release(plainLease.Id, now.AddSeconds(2));
        plain.RecordBudgetRejected(Request("x"), null, now);
    }
}
