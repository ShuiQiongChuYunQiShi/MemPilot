using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.93.0：租约验证链纯函数——恢复结果分类/汇总、终态 verdict 优先级、账本条目映射。
/// </summary>
public class LeaseEvidenceTests
{
    private static LeaseInfo Lease(string state = "released", double target = 8, double achieved = 8,
        string action = "full", List<LeaseSuspendedProcess>? suspended = null) => new()
    {
        Id = "lease-1",
        State = state,
        TargetAvailableGb = target,
        AchievedAvailableGb = achieved,
        BeforeAvailableGb = 2,
        AfterAvailableGb = achieved,
        Policy = "soft",
        Requester = "job",
        StartUtc = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc),
        ExpiresUtc = new DateTime(2026, 12, 25, 11, 0, 0, DateTimeKind.Utc),
        EndUtc = state is "released" or "expired" or "failed" ? new DateTime(2026, 12, 25, 10, 5, 0, DateTimeKind.Utc) : null,
        Relief = new LeaseReliefResult(2, achieved, "detail", Action: action),
        Suspended = suspended ?? new List<LeaseSuspendedProcess>()
    };

    [Fact]
    public void SummarizeRestore_ClassifiesOutcomes_AndTreatsExitedAsNeutral()
    {
        var none = LeaseVerification.SummarizeRestore(new List<LeaseSuspendedProcess>(), terminal: true);
        Assert.Equal(0, none.Total);
        Assert.Equal("not-required", none.Verdict);

        var ok = LeaseVerification.SummarizeRestore(new List<LeaseSuspendedProcess>
        {
            new() { Pid = 1, Outcome = "restored", Restored = true },
            new() { Pid = 2, Outcome = "exited" }
        }, terminal: true);
        Assert.Equal(2, ok.Total);
        Assert.Equal(1, ok.Restored);
        Assert.Equal(1, ok.Exited);
        Assert.Equal(0, ok.Failed);
        Assert.Equal("ok", ok.Verdict);

        var failed = LeaseVerification.SummarizeRestore(new List<LeaseSuspendedProcess>
        {
            new() { Pid = 1, Outcome = "restored", Restored = true },
            new() { Pid = 2, Outcome = "failed" }
        }, terminal: true);
        Assert.Equal("incomplete", failed.Verdict);
        Assert.Equal(1, failed.Failed);

        var pendingActive = LeaseVerification.SummarizeRestore(new List<LeaseSuspendedProcess>
        {
            new() { Pid = 3, Outcome = "pending" }
        }, terminal: false);
        Assert.Equal("pending", pendingActive.Verdict);

        var pendingTerminal = LeaseVerification.SummarizeRestore(new List<LeaseSuspendedProcess>
        {
            new() { Pid = 3, Outcome = "pending" }
        }, terminal: true);
        Assert.Equal("incomplete", pendingTerminal.Verdict);

        // 兼容旧数据：没有 Outcome 时回退 Restored 布尔；仍无则 pending。
        var legacy = LeaseVerification.SummarizeRestore(new List<LeaseSuspendedProcess>
        {
            new() { Pid = 4, Restored = true, Outcome = "" },
            new() { Pid = 5, Restored = false, Outcome = "" }
        }, terminal: true);
        Assert.Equal(1, legacy.Restored);
        Assert.Equal(1, legacy.Pending);
        Assert.Equal("incomplete", legacy.Verdict);
        Assert.Equal("restored", LeaseVerification.OutcomeOf(new LeaseSuspendedProcess { Restored = true, Outcome = "" }));
        Assert.Equal("pending", LeaseVerification.OutcomeOf(new LeaseSuspendedProcess { Outcome = "" }));
    }

    [Fact]
    public void VerdictOf_AppliesPrecedence_Failed_Restore_Observed_Shortfall_Verified()
    {
        Assert.Equal("verified", LeaseVerification.VerdictOf(Lease()));
        Assert.Equal("shortfall", LeaseVerification.VerdictOf(Lease(achieved: 6.5)));
        Assert.Equal("observed_only", LeaseVerification.VerdictOf(Lease(achieved: 6.5, action: "observe-only")));
        Assert.Equal("restore_incomplete", LeaseVerification.VerdictOf(Lease(
            suspended: new List<LeaseSuspendedProcess> { new() { Pid = 1, Outcome = "failed" } })));
        // restore_incomplete 优先于 shortfall
        Assert.Equal("restore_incomplete", LeaseVerification.VerdictOf(Lease(achieved: 6,
            suspended: new List<LeaseSuspendedProcess> { new() { Pid = 1, Outcome = "failed" } })));
        // failed 最优先（即便有失败的挂起进程）
        Assert.Equal("failed", LeaseVerification.VerdictOf(Lease(state: "failed",
            suspended: new List<LeaseSuspendedProcess> { new() { Pid = 1, Outcome = "failed" } })));
        // 中性退出不破坏 verified
        Assert.Equal("verified", LeaseVerification.VerdictOf(Lease(
            suspended: new List<LeaseSuspendedProcess> { new() { Pid = 1, Outcome = "exited" } })));
    }

    [Fact]
    public void VerdictOf_LiveAndQueueStates()
    {
        Assert.Equal("active", LeaseVerification.VerdictOf(Lease(state: "active")));
        Assert.Equal("reserving", LeaseVerification.VerdictOf(Lease(state: "reserving")));
        Assert.Equal("queued", LeaseVerification.VerdictOf(Lease(state: "queued")));
        Assert.Equal("cancelled", LeaseVerification.VerdictOf(Lease(state: "cancelled")));
        Assert.Equal("timed_out", LeaseVerification.VerdictOf(Lease(state: "timed_out")));
    }

    [Fact]
    public void ToEntry_MapsFields_AndDeepCopiesSuspendedAndBudget()
    {
        var lease = Lease(state: "released", suspended: new List<LeaseSuspendedProcess>
        {
            new() { Pid = 42, Name = "idle.exe", Outcome = "restored", Restored = true, RestoreNote = "ok", PrivateBytes = 1048576 }
        });
        lease.EnqueuedUtc = new DateTime(2026, 12, 25, 9, 59, 0, DateTimeKind.Utc);
        lease.WaitedSeconds = 12.5;
        lease.RenewCount = 2;
        lease.Project = "demo";
        lease.Priority = 70;
        lease.Plan = new LeasePlanLink
        {
            PlanId = "abc123", Feasible = true, ProjectedAvailableGb = 9, ProjectionBasis = "current-only",
            WouldSuspendCount = 0, ExcludedTotal = 5, GeneratedUtc = lease.StartUtc
        };
        lease.Budget = new LeaseBudgetEvaluation
        {
            Scopes = new List<LeaseBudgetScopeUsage>
            {
                new() { Kind = "project", Target = "demo", BudgetMb = 8192, CommittedAfterGb = 8, RemainingAfterGb = 0 }
            }
        };
        var now = new DateTime(2026, 12, 25, 10, 6, 0, DateTimeKind.Utc);
        var entry = LeaseVerification.ToEntry(lease, "lease", "released", "released", now);

        Assert.Equal(1, entry.SchemaVersion);
        Assert.Equal("lease-1", entry.Id);
        Assert.Equal("lease", entry.Kind);
        Assert.Equal("released", entry.Outcome);
        Assert.Equal("verified", entry.Verdict);
        Assert.Equal("demo", entry.Project);
        Assert.Equal(70, entry.Priority);
        Assert.Equal(lease.EnqueuedUtc, entry.EnqueuedUtc);
        Assert.Equal(12.5, entry.WaitedSeconds);
        Assert.Equal(2, entry.RenewCount);
        Assert.Equal(8, entry.AchievedAvailableGb);
        Assert.Equal(0, entry.ShortfallGb);
        Assert.Equal("abc123", entry.Plan!.PlanId);
        Assert.Equal(8192, entry.Budget!.Scopes[0].BudgetMb);
        Assert.Equal("ok", entry.Restore.Verdict);
        Assert.Equal("restored", entry.Suspended[0].Outcome);
        Assert.Equal(now, entry.RecordedUtc);

        // 深拷贝：修改账本条目不影响原租约
        entry.Suspended[0].RestoreNote = "changed";
        entry.Budget.Scopes[0].BudgetMb = 1;
        Assert.Equal("ok", lease.Suspended[0].RestoreNote);
        Assert.Equal(8192, lease.Budget.Scopes[0].BudgetMb);
    }

    [Fact]
    public void ToLiveEntry_MarksQueueKindForQueuedAndTerminalQueueOutcomes()
    {
        var queued = Lease(state: "queued");
        queued.EnqueuedUtc = queued.StartUtc;
        var qEntry = LeaseVerification.ToLiveEntry(queued, DateTime.UtcNow);
        Assert.Equal("queue", qEntry.Kind);
        Assert.Equal("queued", qEntry.Outcome);
        Assert.Null(qEntry.StartUtc);
        Assert.Null(qEntry.ExpiresUtc);

        var active = LeaseVerification.ToLiveEntry(Lease(state: "active"), DateTime.UtcNow);
        Assert.Equal("lease", active.Kind);
        Assert.Equal("active", active.Outcome);
        Assert.Equal("active", active.Verdict);
    }
}
