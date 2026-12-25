using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.93.0：LeaseManager 证据链——释放/过期先恢复再写终态与账本、失败事件与账本条目、
/// 排队终态账本、Clone 保留 Relief/Plan/Budget/Outcome。
/// </summary>
public class LeaseManagerEvidenceTests : IDisposable
{
    private readonly string _dir;

    public LeaseManagerEvidenceTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-mgr-ev-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static LeaseRequest Req(string requester = "job", double gb = 8, int wait = 0) => new()
        {
            Requester = requester, TargetAvailableGb = gb, TtlSeconds = 60, WaitSeconds = wait
        };

    private static LeaseSuspendedProcess Susp(int pid = 1) => new()
    {
        Pid = pid, Name = "idle.exe", StartTime = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc),
        PrivateBytes = 256 * 1048576, Outcome = "pending"
    };

    [Fact]
    public void Release_RestoresBeforeEventAndLatestTerminalLedgerEntry()
    {
        var ledger = new LeaseLedgerStore(_dir);
        var manager = new LeaseManager { Ledger = ledger };
        var order = new List<string>();
        manager.RestoreHook = l =>
        {
            order.Add("restore");
            foreach (var s in l.Suspended) { s.Restored = true; s.Outcome = "restored"; s.RestoreNote = "ok"; }
            return (l.Suspended.Count, 0);
        };
        manager.LeaseEvent += (l, ev) => { if (ev == "归还") order.Add("event:" + l.Suspended[0].Outcome); };
        var t0 = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
        var relief = new LeaseReliefResult(2, 8.5, "relief", Action: "full", Trimmed: 2, TrimFreedBytes: 1048576);
        var lease = manager.Acquire(Req(), relief, t0, LeasePolicy.Hard, new List<LeaseSuspendedProcess> { Susp() })!;

        var released = manager.Release(lease.Id, t0.AddSeconds(5))!;
        Assert.Equal(new[] { "restore", "event:restored" }, order);
        Assert.True(released.Suspended[0].Restored);
        Assert.Equal("verified", released.Verdict);

        var entry = ledger.Find(lease.Id)!;
        Assert.NotNull(entry);
        Assert.Equal("released", entry.Outcome);
        Assert.Equal("verified", entry.Verdict);
        Assert.Equal("released", entry.EndReason);
        Assert.Equal(1, entry.Restore.Total);
        Assert.Equal(1, entry.Restore.Restored);
        Assert.Equal("ok", entry.Restore.Verdict);
        Assert.Equal("restored", entry.Suspended[0].Outcome);
        Assert.Equal("full", entry.Relief!.Action);
        Assert.True(File.Exists(Path.Combine(_dir, "lease-ledger.jsonl")));
    }

    [Fact]
    public void Expiry_RestoresAndRecordsExpiredLedgerEntry()
    {
        var ledger = new LeaseLedgerStore(_dir);
        var manager = new LeaseManager { Ledger = ledger };
        manager.RestoreHook = l =>
        {
            foreach (var s in l.Suspended) { s.Outcome = "exited"; s.RestoreNote = "进程已退出"; }
            return (0, 0);
        };
        var events = new List<string>();
        manager.LeaseEvent += (_, ev) => events.Add(ev);
        var t0 = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
        var lease = manager.Acquire(Req(gb: 6), new LeaseReliefResult(2, 8, "r"), t0, LeasePolicy.Hard,
            new List<LeaseSuspendedProcess> { Susp() })!;

        // 触发过期（List 内部先 CheckExpirations）
        Assert.Empty(manager.List(t0.AddSeconds(61)));
        Assert.Contains("过期", events);
        var entry = ledger.Find(lease.Id)!;
        Assert.Equal("expired", entry.Outcome);
        Assert.Equal("verified", entry.Verdict);
        Assert.Equal("expired", entry.EndReason);
        Assert.Equal("exited", entry.Suspended[0].Outcome);
        Assert.Equal("ok", entry.Restore.Verdict);            // exited 中性，不算 incomplete
        Assert.Equal(1, entry.Restore.Exited);
    }

    [Fact]
    public void FailReservation_Direct_FiresFailedEventAndRecordsFailedLedger()
    {
        var ledger = new LeaseLedgerStore(_dir);
        var manager = new LeaseManager { Ledger = ledger };
        var events = new List<(string ev, string id)>();
        manager.LeaseEvent += (l, ev) => events.Add((ev, l.Id));
        var t0 = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
        var reserved = manager.TryReserve(Req(), t0)!;
        var failedRelief = new LeaseReliefResult(2, 2, "failed", Failed: 1, Action: "failed",
            Error: "boom", RollbackRestored: 1, RollbackFailed: 0);

        var failed = manager.FailReservation(reserved.Id, "boom", t0.AddSeconds(1),
            failedRelief, new List<LeaseSuspendedProcess> { new() { Pid = 9, Outcome = "restored", Restored = true } });

        Assert.NotNull(failed);
        Assert.Equal("failed", failed!.State);
        Assert.Contains(events, e => e.ev == "失败" && e.id == reserved.Id);
        Assert.Empty(manager.List(t0.AddSeconds(2)));
        var entry = ledger.Find(reserved.Id)!;
        Assert.Equal("lease", entry.Kind);
        Assert.Equal("failed", entry.Outcome);
        Assert.Equal("failed", entry.Verdict);
        Assert.Equal("relief_failed", entry.EndReason);
        Assert.Equal("failed", entry.Relief!.Action);
        Assert.Equal(1, entry.Relief.RollbackRestored);
        Assert.Equal("boom", entry.Detail);
        Assert.Single(entry.Suspended);
    }

    [Fact]
    public void FailReservation_PromotedQueued_FiresQueueFailed_RecordsLeaseFailedEntry()
    {
        var ledger = new LeaseLedgerStore(_dir);
        var manager = new LeaseManager { Ledger = ledger };
        var events = new List<string>();
        manager.LeaseEvent += (_, ev) => events.Add(ev);
        var t0 = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
        var queued = manager.TryEnqueue(Req(wait: 60), t0)!;
        var promo = manager.TryPromoteQueued(queued.Id, t0.AddSeconds(2))!;
        Assert.NotNull(promo);

        var failed = manager.FailReservation(queued.Id, "boom", t0.AddSeconds(3));
        Assert.NotNull(failed);
        Assert.Contains("排队失败", events);
        var entry = ledger.Find(queued.Id)!;
        Assert.Equal("lease", entry.Kind);
        Assert.Equal("failed", entry.Outcome);
        Assert.Equal("failed", entry.Verdict);
        Assert.Equal(3, entry.WaitedSeconds);
        Assert.Contains(manager.RecentQueue(), r => r.State == "failed" && r.Id == queued.Id);
    }

    [Fact]
    public void CancelAndExpireQueue_RecordQueueLedgerEntries()
    {
        var ledger = new LeaseLedgerStore(_dir);
        var manager = new LeaseManager { Ledger = ledger };
        var t0 = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
        var a = manager.TryEnqueue(Req("cancel", wait: 60), t0)!;
        Assert.NotNull(manager.CancelQueued(a.Id, t0.AddSeconds(1)));
        var b = manager.TryEnqueue(Req("timeout", wait: 60), t0)!;
        Assert.Single(manager.ExpireQueued(t0.AddSeconds(61)));

        var entries = ledger.Query(10);
        Assert.Equal(2, entries.Count);
        var cancelled = entries.Single(e => e.Id == a.Id);
        Assert.Equal("queue", cancelled.Kind);
        Assert.Equal("cancelled", cancelled.Outcome);
        Assert.Equal("cancelled", cancelled.Verdict);
        Assert.Equal("queue_cancelled", cancelled.EndReason);
        var timedOut = entries.Single(e => e.Id == b.Id);
        Assert.Equal("queue", timedOut.Kind);
        Assert.Equal("timed_out", timedOut.Outcome);
        Assert.Equal("timed_out", timedOut.Verdict);
        Assert.Equal("queue_timeout", timedOut.EndReason);
        Assert.Equal(60, timedOut.QueueTimeoutSeconds);
    }

    [Fact]
    public void Clone_PreservesReliefPlanBudgetAndSuspendedOutcome()
    {
        var manager = new LeaseManager();
        var t0 = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
        var req = Req();
        req.PlanLink = new LeasePlanLink { PlanId = "p123", Feasible = true, ProjectionBasis = "current-only" };
        req.BudgetScopes = new List<LeaseBudgetScope> { new() { Kind = "project", Target = "demo", BudgetMb = 8192 } };
        req.Project = "demo";
        var sp = Susp();
        sp.Outcome = "exited";
        var reserved = manager.TryReserve(req, t0)!;
        var lease = manager.CompleteReservation(reserved.Id, new LeaseReliefResult(2, 8, "r", Action: "full", Trimmed: 1),
            t0, LeasePolicy.Soft, new List<LeaseSuspendedProcess> { sp })!;

        var copy = manager.FindById(lease.Id)!;
        Assert.NotNull(copy.Relief);
        Assert.Equal(1, copy.Relief!.Trimmed);
        Assert.Equal("p123", copy.Plan!.PlanId);
        Assert.Equal(8192, copy.Budget!.Scopes[0].BudgetMb);
        Assert.Equal("exited", copy.Suspended[0].Outcome);
        Assert.Equal("active", copy.Verdict);
        Assert.Equal("ok", copy.RestoreSummary.Verdict);
    }
}
