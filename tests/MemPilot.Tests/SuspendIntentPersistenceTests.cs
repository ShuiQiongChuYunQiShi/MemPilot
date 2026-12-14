using System.Diagnostics;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// T05 / Q04 验收（2026-12-14 复盘）：
/// 挂起顺序是"先挂起、后记账"，记账 Save 失败只写诊断；到期恢复用 TakeExpired
/// 先把记录从账本删除再恢复——"动作已发生但记录未提交"和"取走记录后中断"两个窗口
/// 都会让恢复义务失联（最坏：进程永久挂起，没人知道）。
///
/// 守卫：意图必须在动作前可读；领取到期不删除记录（可重入）；只有明确终态才结清；
/// 旧格式记录加载后仍可见；两条到期互不影响。
/// </summary>
public class SuspendIntentPersistenceTests : IDisposable
{
    private readonly string _dir;

    public SuspendIntentPersistenceTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "suspend-intent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static readonly DateTime Now = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    private static (int pid, DateTime start, string name) Self()
    {
        using var p = Process.GetCurrentProcess();
        return (p.Id, p.StartTime.ToUniversalTime(), p.ProcessName);
    }

    private SuspendRegistry Reopen() => new(_dir);

    [Fact]
    public void Intent_IsReadableBeforeTheActionHappens()
    {
        var (pid, start, name) = Self();
        var reg = new SuspendRegistry(_dir);
        Assert.True(reg.AddIntent(pid, start, name, "测试意图", Now.AddHours(2), SuspendOwners.Priority));
        Assert.Equal(SuspendStates.Intent, Assert.Single(reg.LiveRecords()).State);

        // 模拟"意图已写、动作未确认"时重启：记录必须仍可见，并转为待核对（可恢复、不自动重放挂起）。
        var rec = Assert.Single(Reopen().LiveRecords());
        Assert.Equal(SuspendStates.PendingVerify, rec.State);
    }

    [Fact]
    public void ClaimedExpiry_StaysVisibleUntilCompleted()
    {
        var (pid, start, name) = Self();
        var reg = new SuspendRegistry(_dir);
        Assert.True(reg.AddIntent(pid, start, name, "定时挂起", Now.AddHours(1), SuspendOwners.Scheduled));
        reg.MarkSuspended(pid);

        var claimed = reg.ClaimExpired(Now.AddHours(2));
        Assert.Single(claimed);

        // 模拟"领取后、恢复前"崩溃：重载必须仍能看到这条未结义务。
        var reloaded = Reopen().LiveRecords();
        var rec = Assert.Single(reloaded);
        Assert.Equal(SuspendStates.RestoreClaimed, rec.State);

        Assert.True(reg.Complete(pid));
        Assert.Empty(Reopen().LiveRecords());
    }

    [Fact]
    public void LegacyRecords_WithoutState_AreTreatedAsSuspended()
    {
        var (pid, start, name) = Self();
        var json = "[{"
            + $"\"Pid\":{pid},"
            + $"\"StartTime\":\"{start:O}\","
            + $"\"Name\":\"{name}\","
            + $"\"SuspendedAtUtc\":\"{Now:O}\","
            + $"\"ResumeAtUtc\":\"{Now.AddHours(1):O}\","
            + "\"Reason\":\"定时挂起\","
            + "\"RetryCount\":0,"
            + "\"Owner\":\"scheduled\""
            + "}]";
        File.WriteAllText(Path.Combine(_dir, "suspended.json"), json);

        var reg = Reopen();
        var rec = Assert.Single(reg.LiveRecords());
        Assert.True(rec.State is null or SuspendStates.Suspended);

        var claimed = reg.ClaimExpired(Now.AddHours(2));
        Assert.Single(claimed);
    }

    [Fact]
    public void TwoDueRecords_ClaimAndCompleteAreIndependent()
    {
        // 假 PID 只存在于内存账本（LiveRecords 会校验存活并清理），用于验证批量领取互不影响。
        var reg = new SuspendRegistry(_dir);
        Assert.True(reg.AddIntent(910001, Now.AddHours(-2), "fake-a", "定时挂起", Now.AddMinutes(-1),
            SuspendOwners.Scheduled));
        reg.MarkSuspended(910001);
        Assert.True(reg.AddIntent(910002, Now.AddHours(-2), "fake-b", "定时挂起", Now.AddMinutes(-1),
            SuspendOwners.Scheduled));
        reg.MarkSuspended(910002);

        var claimed = reg.ClaimExpired(Now);
        Assert.Equal(2, claimed.Count);
        Assert.True(reg.Complete(910001));
        Assert.False(reg.IsSuspended(910001));
        Assert.True(reg.IsSuspended(910002));
        Assert.True(reg.Complete(910002));
        Assert.False(reg.IsSuspended(910002));
    }
}
