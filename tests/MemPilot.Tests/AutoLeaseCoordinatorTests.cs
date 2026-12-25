using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 自动预留协调器（v0.27.0）：进程内申请、手动优先、两条竞态。
/// 用真实 LeaseManager + fake relief，覆盖 v0.25.0 旧实现的两个真实缺陷。
/// </summary>
public class AutoLeaseCoordinatorTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);

    private static (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended) Relief(double afterGb)
        => (new LeaseReliefResult(2, afterGb, "test"), new List<LeaseSuspendedProcess>());

    private static LeaseRequest Req(int requesterPid = 4242) => new()
    {
        TargetAvailableGb = 16,
        TtlSeconds = 12 * 3600,
        Policy = "soft",
        Requester = "auto:ai-session",
        // v0.69.0：有可信根身份的会话才触发腾挪；无根（PID 0）走只观察路径。
        RequesterPid = requesterPid
    };

    private static AutoLeaseCoordinator New(LeaseManager m, Func<LeaseRequest, LeasePolicy,
        (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended)>? relief = null)
        => new(m, relief ?? ((_, _) => Relief(10)), () => Now);

    [Fact]
    public void Acquire_WhenSessionActive_AcquiresSoftLease()
    {
        var m = new LeaseManager();
        var c = New(m);
        c.SessionStarted();

        var outcome = c.Acquire(Req());

        Assert.Equal(AutoLeaseOutcomeKind.Acquired, outcome.Kind);
        Assert.NotNull(outcome.LeaseId);
        var lease = m.Current(Now);
        Assert.NotNull(lease);
        Assert.Equal("auto:ai-session", lease!.Requester);
        Assert.Equal("soft", lease.Policy);
        Assert.Equal(10, lease.AchievedAvailableGb);
        Assert.Equal(outcome.LeaseId, c.CurrentLeaseId);
    }

    [Fact]
    public void SessionEnded_ReleasesTheLease()
    {
        var m = new LeaseManager();
        var c = New(m);
        c.SessionStarted();
        c.Acquire(Req());

        var outcome = c.SessionEnded("AI 会话结束");

        Assert.Equal(AutoLeaseOutcomeKind.Released, outcome.Kind);
        Assert.Null(m.Current(Now));
        Assert.Null(c.CurrentLeaseId);
    }

    [Fact]
    public void SessionEnded_DuringRelief_AbortsReservation()
    {
        // v0.25.0 的缺陷：会话在申请返回前结束 → 租约挂到 12h TTL。
        var m = new LeaseManager();
        AutoLeaseCoordinator? c = null;
        c = new AutoLeaseCoordinator(m, (_, _) =>
        {
            c!.SessionEnded("会话在腾挪期间结束");
            return Relief(10);
        }, () => Now);
        c.SessionStarted();

        var outcome = c.Acquire(Req());

        Assert.Equal(AutoLeaseOutcomeKind.Cancelled, outcome.Kind);
        Assert.Null(m.Current(Now));
        Assert.Null(c.CurrentLeaseId);
    }

    [Fact]
    public void ManualLeaseActive_AutoLeaseStillAcquires_AndBothRemain()
    {
        // v0.60：多租约后自动预留不再被手动租约挡住，两者共存。
        var m = new LeaseManager();
        var manual = m.Acquire(new LeaseRequest
        {
            TargetAvailableGb = 8, TtlSeconds = 3600, Requester = "manual-agent"
        }, Relief(7).relief, Now)!;

        var c = New(m);
        c.SessionStarted();
        var outcome = c.Acquire(Req());

        Assert.Equal(AutoLeaseOutcomeKind.Acquired, outcome.Kind);
        Assert.NotNull(m.FindById(manual.Id));         // 手动租约原样保留
        Assert.NotNull(c.CurrentLeaseId);
        Assert.Equal(2, m.List(Now).Count);
    }

    [Fact]
    public void Acquire_WithoutTrustedRoot_OnlyObserves_DoesNotRunRelief()
    {
        // A03-C2：自动会话 RequesterPid=0（无可信根身份）只观察，不触发任何腾挪。
        var m = new LeaseManager();
        int reliefCalls = 0;
        var c = new AutoLeaseCoordinator(m, (_, _) =>
        {
            reliefCalls++;
            return Relief(10);
        }, () => Now, availableGb: () => 6.5);
        c.SessionStarted();

        var outcome = c.Acquire(Req(requesterPid: 0));

        Assert.Equal(AutoLeaseOutcomeKind.Acquired, outcome.Kind);
        Assert.Equal(0, reliefCalls);
        var lease = m.Current(Now)!;
        Assert.Equal(6.5, lease.AchievedAvailableGb);
        Assert.Equal(0, lease.Relief!.Trimmed);
        Assert.Contains("仅观察", lease.Details);
        Assert.True(AutoLeaseCoordinator.IsObservationOnly(Req(requesterPid: 0)));
        Assert.False(AutoLeaseCoordinator.IsObservationOnly(Req(requesterPid: 4242)));
    }

    [Fact]
    public void Acquire_WithoutSessionStart_IsCancelled()
    {
        var m = new LeaseManager();
        var c = New(m);
        var outcome = c.Acquire(Req());
        Assert.Equal(AutoLeaseOutcomeKind.Cancelled, outcome.Kind);
        Assert.Null(m.Current(Now));
    }

    [Fact]
    public void SessionEnded_WithoutLease_IsNothing()
    {
        var m = new LeaseManager();
        var c = New(m);
        c.SessionStarted();
        var outcome = c.SessionEnded("AI 会话结束");
        Assert.Equal(AutoLeaseOutcomeKind.Nothing, outcome.Kind);
    }

    [Fact]
    public void IsAutoLease_UsesRequesterPrefix()
    {
        var auto = new LeaseInfo { Requester = "auto:ai-session" };
        var manual = new LeaseInfo { Requester = "cli" };
        Assert.True(AutoLeaseCoordinator.IsAutoLease(auto));
        Assert.False(AutoLeaseCoordinator.IsAutoLease(manual));
    }

    [Fact]
    public void Acquire_WhenManualRequestQueued_YieldsInsteadOfStealingReliefSlot()
    {
        // v0.92.0：自动预留是低优先级可让位租约——有排队请求时跳过，不抢队首的腾挪槽。
        var m = new LeaseManager();
        int reliefCalls = 0;
        var c = new AutoLeaseCoordinator(m, (_, _) =>
        {
            reliefCalls++;
            return Relief(10);
        }, () => Now);
        c.SessionStarted();
        m.TryEnqueue(new LeaseRequest
        {
            TargetAvailableGb = 8,
            TtlSeconds = 600,
            Policy = "soft",
            Requester = "manual-waiter",
            WaitSeconds = 60
        }, Now);

        var outcome = c.Acquire(Req());

        Assert.Equal(AutoLeaseOutcomeKind.Skipped, outcome.Kind);
        Assert.Contains("排队", outcome.Detail);
        Assert.Equal(0, reliefCalls);
        Assert.Null(m.Current(Now));
    }
}
