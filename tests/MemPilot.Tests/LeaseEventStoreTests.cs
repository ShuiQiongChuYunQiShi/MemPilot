using System.Text;
using System.Text.Json;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.94.0：租约生命周期事件存储（lease-events.jsonl）——构造只读、单调 seq/游标、
/// 持久化接续、游标过期、保留期/上限裁剪、坏行容忍与写失败 fail-soft。
/// </summary>
public class LeaseEventStoreTests : IDisposable
{
    private readonly string _dir;

    public LeaseEventStoreTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-events-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static LeaseInfo Lease(string id = "abc123", string state = "active", string? taskId = null)
        => new()
        {
            Id = id,
            State = state,
            Requester = "job-a",
            Project = "demo",
            TaskId = taskId,
            Priority = 50,
            Policy = "soft",
            TargetAvailableGb = 8,
            AchievedAvailableGb = 7.5,
            StartUtc = DateTime.UtcNow.AddMinutes(-1),
            ExpiresUtc = DateTime.UtcNow.AddMinutes(30),
            EndUtc = state is "released" or "expired" or "failed" ? DateTime.UtcNow : null
        };

    private static LeaseEventEntry Event(string type, string id = "abc123", DateTime? time = null,
        string? detail = null)
        => LeaseEvents.FromLease(type, Lease(id, type switch
        {
            LeaseEventTypes.Released => "released",
            LeaseEventTypes.Expired => "expired",
            LeaseEventTypes.Failed => "failed",
            LeaseEventTypes.Queued => "queued",
            _ => "active"
        }), detail, time);

    [Fact]
    public void Construct_IsReadOnly_AndAppendPersistsMonotonicSeq()
    {
        var store = new LeaseEventStore(_dir);
        Assert.Equal(0, store.Count);
        Assert.Equal(0, store.LatestSeq);
        Assert.Equal("evt-000000000000", store.LatestCursor);
        Assert.False(File.Exists(store.FilePath));
        Assert.False(Directory.Exists(_dir));

        var e1 = store.Append(Event(LeaseEventTypes.Queued, "a"));
        var e2 = store.Append(Event(LeaseEventTypes.Started, "a"));
        Assert.NotNull(e1);
        Assert.NotNull(e2);
        Assert.Equal(1, e1!.Seq);
        Assert.Equal("evt-000000000001", e1.Cursor);
        Assert.Equal(2, e2!.Seq);
        Assert.Equal("evt-000000000002", e2.Cursor);
        Assert.Equal(1, e1.SchemaVersion);
        Assert.Equal("lease", e1.Entity.Kind);
        Assert.Equal("a", e1.Entity.Id);
        Assert.Equal("a", e1.LeaseId);
        Assert.Equal("a", e1.QueueId);        // queued 是排队事件
        Assert.NotNull(e1.Node);
        Assert.NotEmpty(e1.Node!.Id);
        Assert.True(File.Exists(store.FilePath));
        Assert.Equal(2, File.ReadAllLines(store.FilePath).Length);

        // 重开接续 seq（不重置）
        var reloaded = new LeaseEventStore(_dir);
        Assert.Equal(2, reloaded.Count);
        Assert.Equal(2, reloaded.LatestSeq);
        var e3 = reloaded.Append(Event(LeaseEventTypes.Released, "a"));
        Assert.Equal(3, e3!.Seq);
        Assert.Equal("evt-000000000003", e3.Cursor);
    }

    [Fact]
    public void Query_AfterLimitTypes_AndRecent()
    {
        var store = new LeaseEventStore(_dir);
        var now = DateTime.UtcNow;
        store.Append(Event(LeaseEventTypes.Queued, "a", now), now);
        store.Append(Event(LeaseEventTypes.Started, "a", now), now);
        store.Append(Event(LeaseEventTypes.Failed, "b", now), now);
        store.Append(Event(LeaseEventTypes.Released, "a", now), now);
        store.Append(Event(LeaseEventTypes.GuardAlert, "b", now), now);

        Assert.Equal(new long[] { 3, 4, 5 }, store.Query(2, 10).Select(e => e.Seq));
        Assert.Equal(new long[] { 1, 2 }, store.Query(0, 2).Select(e => e.Seq));
        Assert.Equal(new long[] { 3 }, store.Query(0, 10, new[] { LeaseEventTypes.Failed }).Select(e => e.Seq));
        Assert.Equal(new long[] { 3, 5 }, store.Query(0, 10, new[] { "lease.failed", "lease.guard_alert" }).Select(e => e.Seq));
        Assert.Empty(store.Query(5, 10));
        Assert.Equal(new long[] { 4, 5 }, store.QueryRecent(2).Select(e => e.Seq));
        Assert.Equal(new long[] { 5 }, store.QueryRecent(5, new[] { LeaseEventTypes.GuardAlert }).Select(e => e.Seq));

        // 空库列表语义：返回空而不是 null
        var empty = new LeaseEventStore(Path.Combine(_dir, "empty"));
        Assert.Empty(empty.Query(0, 10));
        Assert.Empty(empty.QueryRecent(10));
        Assert.False(empty.CursorExpired(0));
    }

    [Fact]
    public void CursorExpired_WhenOldEventsTrimmed()
    {
        var store = new LeaseEventStore(_dir);
        var baseTime = DateTime.UtcNow;
        for (int i = 0; i < 5; i++) store.Append(Event(LeaseEventTypes.Started, "a" + i, baseTime), baseTime);
        Assert.False(store.CursorExpired(0));
        Assert.False(store.CursorExpired(4));
        Assert.False(store.CursorExpired(5));

        // 8 天后追加一条：旧条目超出 7 天保留期被裁剪，earliest 变为 6 → 旧游标过期
        var future = baseTime.AddDays(8);
        var last = store.Append(Event(LeaseEventTypes.Released, "a9", future), future);
        Assert.Equal(6, last!.Seq);
        Assert.Equal(6, store.EarliestSeq);
        Assert.True(store.CursorExpired(0));
        Assert.True(store.CursorExpired(4));
        Assert.False(store.CursorExpired(5));
        Assert.False(store.CursorExpired(6));
        Assert.Single(store.QueryRecent(10));
    }

    [Fact]
    public void CorruptLines_Tolerated_AndRewrittenOnNextAppend()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "lease-events.jsonl");
        var valid = new LeaseEventEntry
        {
            SchemaVersion = 1, Seq = 5, Cursor = "evt-000000000005", Type = LeaseEventTypes.Started,
            TimeUtc = DateTime.UtcNow.AddMinutes(-1), Entity = new LeaseEventEntity { Kind = "lease", Id = "a" },
            LeaseId = "a", Requester = "job", State = "active"
        };
        File.WriteAllText(path,
            JsonSerializer.Serialize(valid) + "\n{not-json\n\n" + new string('x', 10) + "\n", new UTF8Encoding(false));

        var store = new LeaseEventStore(_dir);
        Assert.Equal(1, store.Count);
        Assert.Equal(5, store.LatestSeq);

        var next = store.Append(Event(LeaseEventTypes.Released, "a"));
        Assert.Equal(6, next!.Seq);
        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => JsonDocument.Parse(line));
        Assert.Equal(2, new LeaseEventStore(_dir).Count);
    }

    [Fact]
    public void CapAndRetention_TrimsOldest_AndKeepsNewest()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "lease-events.jsonl");
        var recent = DateTime.UtcNow.AddHours(-1);
        var sb = new StringBuilder();
        for (int seq = 1; seq <= LeaseEventStore.MaxEntries + 5; seq++)
        {
            sb.Append(JsonSerializer.Serialize(new LeaseEventEntry
            {
                SchemaVersion = 1, Seq = seq, Cursor = LeaseEvents.CursorOf(seq),
                Type = LeaseEventTypes.Started, TimeUtc = recent,
                Entity = new LeaseEventEntity { Kind = "lease", Id = "L" + seq },
                LeaseId = "L" + seq, Requester = "job", State = "active"
            })).Append('\n');
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

        var store = new LeaseEventStore(_dir);
        Assert.Equal(LeaseEventStore.MaxEntries, store.Count);
        Assert.Equal(6, store.EarliestSeq);     // 1..5 被裁
        Assert.Equal(LeaseEventStore.MaxEntries + 5, store.LatestSeq);

        var added = store.Append(Event(LeaseEventTypes.Released, "new"));
        Assert.Equal(LeaseEventStore.MaxEntries + 6, added!.Seq);
        Assert.Equal(LeaseEventStore.MaxEntries, store.Count);
        Assert.Equal(7, store.EarliestSeq);     // 6 被裁
        Assert.Equal(LeaseEventStore.MaxEntries, File.ReadAllLines(path).Length);
    }

    [Fact]
    public void Append_IgnoresExpiredEvent_AndFailSoftOnWriteError()
    {
        var store = new LeaseEventStore(_dir);
        var old = Event(LeaseEventTypes.Started, "old", DateTime.UtcNow.AddDays(-10));
        Assert.Null(store.Append(old, DateTime.UtcNow));
        Assert.Equal(0, store.Count);
        Assert.False(File.Exists(store.FilePath));

        // 写路径被同名目录占住：Append 仍不抛异常，内存里保留已分配 seq
        var blockedDir = Path.Combine(_dir, "blocked");
        Directory.CreateDirectory(Path.Combine(blockedDir, "lease-events.jsonl"));
        var blocked = new LeaseEventStore(blockedDir);
        var ok = blocked.Append(Event(LeaseEventTypes.Started, "a"));
        Assert.NotNull(ok);
        Assert.Equal(1, ok!.Seq);
        Assert.Equal(1, blocked.Count);
    }

    [Fact]
    public void FromLease_PopulatesStructuredFields()
    {
        var now = new DateTime(2026, 12, 26, 1, 2, 3, DateTimeKind.Utc);
        var lease = Lease("L1", "released", "job-42");
        lease.EndUtc = now;
        lease.Plan = new LeasePlanLink { PlanId = "p123" };
        lease.RenewCount = 2;
        lease.EnqueuedUtc = now.AddMinutes(-5);
        lease.WaitedSeconds = 12.34;
        lease.Suspended = new List<LeaseSuspendedProcess>
        {
            new() { Pid = 1, Name = "a.exe", Outcome = "restored", Restored = true },
            new() { Pid = 2, Name = "b.exe", Outcome = "exited" },
            new() { Pid = 3, Name = "c.exe", Outcome = "failed" }
        };

        var ev = LeaseEvents.FromLease(LeaseEventTypes.Released, lease, "released", now);
        Assert.Equal(LeaseEventTypes.Released, ev.Type);
        Assert.Equal("job-42", ev.TaskId);
        Assert.Equal("L1", ev.LeaseId);
        Assert.Null(ev.QueueId);
        Assert.Equal("released", ev.State);
        Assert.Equal("restore_incomplete", ev.Verdict);
        Assert.Equal(8, ev.TargetAvailableGb);
        Assert.Equal(7.5, ev.AchievedAvailableGb);
        Assert.Equal(0.5, ev.ShortfallGb);
        Assert.Equal(2, ev.RenewCount);
        Assert.Equal(12.3, ev.WaitedSeconds);
        Assert.Equal("p123", ev.PlanId);
        Assert.NotNull(ev.Restore);
        Assert.Equal(3, ev.Restore!.Total);
        Assert.Equal(1, ev.Restore.Restored);
        Assert.Equal(1, ev.Restore.Exited);
        Assert.Equal(1, ev.Restore.Failed);
        Assert.Equal("incomplete", ev.Restore.Verdict);
        Assert.Equal(now, ev.TimeUtc);

        // 排队事件：QueueId 有值、Expires/Shortfall 为空
        var queued = LeaseEvents.FromLease(LeaseEventTypes.Queued, Lease("Q1", "queued"));
        Assert.Equal("Q1", queued.QueueId);
        Assert.Null(queued.ExpiresUtc);
        Assert.Null(queued.ShortfallGb);
        Assert.Equal("queued", queued.Verdict);
    }

    [Fact]
    public void CursorParsing_RoundTrips_AndRejectsInvalid()
    {
        Assert.Equal("evt-000000000042", LeaseEvents.CursorOf(42));
        Assert.Equal("evt-000000000000", LeaseEvents.CursorOf(-1));
        Assert.True(LeaseEvents.TryParseCursor("evt-000000000042", out var seq));
        Assert.Equal(42, seq);
        Assert.True(LeaseEvents.TryParseCursor("42", out seq));
        Assert.Equal(42, seq);
        Assert.False(LeaseEvents.TryParseCursor("", out _));
        Assert.False(LeaseEvents.TryParseCursor("evt-", out _));
        Assert.False(LeaseEvents.TryParseCursor("evt-12x", out _));
        Assert.False(LeaseEvents.TryParseCursor("-1", out _));
        Assert.False(LeaseEvents.TryParseCursor("abc", out _));
    }

    [Fact]
    public void BudgetRejectedFactory_UsesTaskEntity_AndClonesBudget()
    {
        var req = new LeaseRequest
        {
            Requester = "job-a", Project = "budgeted", TaskId = "  task-9  ", TargetAvailableGb = 12, Priority = 70
        };
        var eval = new LeaseBudgetEvaluation
        {
            Exceeded = true,
            Scopes = new List<LeaseBudgetScopeUsage>
            {
                new() { Kind = "project", Target = "budgeted", BudgetMb = 8192, RequestedGb = 12,
                        CommittedAfterGb = 12, Exceeded = true }
            }
        };
        var now = new DateTime(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc);
        var ev = LeaseEvents.BudgetRejected(req, eval, now);
        Assert.Equal(LeaseEventTypes.BudgetRejected, ev.Type);
        Assert.Equal("task", ev.Entity.Kind);
        Assert.Equal("task-9", ev.Entity.Id);
        Assert.Equal("task-9", ev.TaskId);
        Assert.Equal("rejected", ev.State);
        Assert.Equal("budgeted", ev.Project);
        Assert.Equal(70, ev.Priority);
        Assert.Contains("project:budgeted", ev.Detail);
        Assert.True(ev.Budget!.Exceeded);
        Assert.NotSame(eval, ev.Budget);
        Assert.Equal(now, ev.TimeUtc);

        // 无 taskId：实体回退 requester
        var noTask = LeaseEvents.BudgetRejected(new LeaseRequest { Requester = "worker", TargetAvailableGb = 4 }, null, now);
        Assert.Equal("task", noTask.Entity.Kind);
        Assert.Equal("worker", noTask.Entity.Id);
        Assert.Null(noTask.TaskId);
        Assert.Equal("lease_budget_exceeded", noTask.Detail);
    }
}
