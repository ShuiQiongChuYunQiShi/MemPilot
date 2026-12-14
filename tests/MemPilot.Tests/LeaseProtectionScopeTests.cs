using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// T03 / Q02 验收（2026-12-14 复盘）：
/// 多租约并存后，保护投影仍按 `List().FirstOrDefault().RequesterPid` 取单个 PID——
/// 两个申请方中只有排序第一的那个的子树被排除，另一个的 worker 可能被压缩或挂起。
/// 自动预留的 RequesterPid=0 还会让整条投影归零。
///
/// 守卫：保护集合必须覆盖全部 active + reserving 租约的 requester 根，忽略 0，
/// 且单个租约归还不影响其他租约的保护。
/// </summary>
public class LeaseProtectionScopeTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
    private static LeaseReliefResult Relief(double afterGb) => new(2, afterGb, "test");

    private static LeaseRequest Req(int requesterPid, int priority, string requester)
        => new()
        {
            TargetAvailableGb = 8,
            TtlSeconds = 3600,
            Requester = requester,
            RequesterPid = requesterPid,
            Priority = priority,
        };

    [Fact]
    public void ActiveRequesterPids_CoversEveryCoexistingLease()
    {
        var m = new LeaseManager();
        m.Acquire(Req(8001, 80, "A"), Relief(7), Now);
        m.Acquire(Req(9001, 30, "B"), Relief(7), Now.AddMinutes(1));

        var pids = m.ActiveRequesterPids(Now.AddMinutes(2));
        Assert.Contains(8001, pids);
        Assert.Contains(9001, pids);
        Assert.Equal(2, pids.Count);
    }

    [Fact]
    public void ReleasingOneLease_KeepsTheOtherProtected()
    {
        var m = new LeaseManager();
        var a = m.Acquire(Req(8001, 80, "A"), Relief(7), Now)!;
        var b = m.Acquire(Req(9001, 30, "B"), Relief(7), Now.AddMinutes(1))!;

        Assert.NotNull(m.Release(a.Id, Now.AddMinutes(2)));
        var pids = m.ActiveRequesterPids(Now.AddMinutes(3));
        Assert.DoesNotContain(8001, pids);
        Assert.Contains(9001, pids);
        Assert.NotNull(b);
    }

    [Fact]
    public void ZeroRequesterPid_DoesNotEraseOtherProtection()
    {
        // 自动 AI 预留（RequesterPid=0）与手动租约并存：0 不参与保护集合，也不得清空其他项。
        var m = new LeaseManager();
        m.Acquire(new LeaseRequest
        {
            TargetAvailableGb = 4,
            TtlSeconds = 3600,
            Requester = "auto:ai-session",
            Priority = 20,
            Project = "auto:ai-session",
        }, Relief(3), Now);
        m.Acquire(Req(7001, 60, "manual"), Relief(6), Now.AddMinutes(1));

        var pids = m.ActiveRequesterPids(Now.AddMinutes(2));
        Assert.DoesNotContain(0, pids);
        Assert.Contains(7001, pids);
    }

    [Fact]
    public void ReservingLease_IsIncludedInProtection()
    {
        // 占位阶段（reserving）也可能撞上自动兜底；它的申请方同样不能被动。
        var m = new LeaseManager();
        m.Acquire(Req(8001, 80, "A"), Relief(7), Now);
        Assert.NotNull(m.TryReserve(Req(9001, 30, "B"), Now.AddMinutes(1)));

        var pids = m.ActiveRequesterPids(Now.AddMinutes(2));
        Assert.Contains(8001, pids);
        Assert.Contains(9001, pids);
    }
}
