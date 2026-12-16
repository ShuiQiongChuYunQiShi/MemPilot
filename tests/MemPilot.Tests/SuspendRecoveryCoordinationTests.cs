using System.Diagnostics;
using System.Text.Json;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// A01（2026-12-15 执行手册）：中断后也要有明确的恢复责任人。
///
/// 覆盖：
/// - 领取后中断 → 新实例显式接管并恢复一次；动作已开始的中断 → 人工待核对（不盲目重放）；
/// - 身份不可读 ≠ 已退出（保留、有限重试、耗尽转可见待办）；
/// - 明确退出 / PID 复用 → 零动作结清；
/// - 意图/确认/终态落盘失败时保留可见证据、阻止新动作；旧版无状态记录仍可处理。
///
/// 所有原生恢复/挂起调用都用计数替身，不碰真实后台进程。
/// </summary>
[Collection("diag-global")]
public class SuspendRecoveryCoordinationTests : IDisposable
{
    private readonly string _dir;
    private static readonly DateTime Base = new(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc);

    public SuspendRecoveryCoordinationTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "a01-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string NewDir(string name)
    {
        var d = Path.Combine(_dir, name);
        Directory.CreateDirectory(d);
        return d;
    }

    private static (int pid, DateTime start) Self()
    {
        using var p = Process.GetCurrentProcess();
        return (p.Id, p.StartTime.ToUniversalTime());
    }

    private static SuspendRecord SeedSuspended(string dir, DateTime dueUtc, out DateTime suspendedAtUtc)
    {
        var (pid, start) = Self();
        var reg = new SuspendRegistry(dir);
        Assert.True(reg.AddIntent(pid, start, "self", "定时挂起", dueUtc, SuspendOwners.Scheduled));
        Assert.True(reg.MarkSuspended(pid));
        suspendedAtUtc = reg.LiveRecords().Single().SuspendedAtUtc;
        return reg.LiveRecords().Single();
    }

    private (CleanupEngine cleanup, ResidentEngine engine, DecisionLog decisions) CreateEngine(
        string dir, Func<DateTime> clock)
    {
        var config = new ConfigStore(dir);
        var audit = new AuditLogger(dir);
        var decisions = new DecisionLog(dir);
        var cleanup = new CleanupEngine(new ProcessService(), audit, dir);
        var engine = new ResidentEngine(config, cleanup, new NativeMemoryCleanerService(), audit, decisions,
            new UsageRecorder(dir), BehaviorLedger.Load(Path.Combine(dir, "behavior.json")));
        engine.UtcNow = clock;
        return (cleanup, engine, decisions);
    }

    // 计数顺序：[0] opens, [1] resumes, [2] closes
    private static int[] StubHealthy(CleanupEngine cleanup,
        VerifiedOpenOutcome openOutcome = VerifiedOpenOutcome.Opened)
    {
        var c = new int[3];
        cleanup.ProbeLiveness = _ => SuspendLiveness.AliveSame;
        cleanup.OpenVerifiedDetailed = (_, _, _) =>
        {
            c[0]++;
            return openOutcome == VerifiedOpenOutcome.Opened
                ? new VerifiedOpenResult(new IntPtr(0x1234), VerifiedOpenOutcome.Opened)
                : new VerifiedOpenResult(IntPtr.Zero, openOutcome);
        };
        cleanup.ResumeHandle = _ => c[1]++;
        cleanup.CloseHandle = _ => c[2]++;
        return c;
    }

    // ================= A01-C1：新实例接管 / 人工待核对 =================

    [Fact]
    public void ClaimedExpiry_AfterReopen_NewInstanceTakesOverAndRestoresOnce()
    {
        var dir = NewDir("c1-takeover");
        var due = Base.AddHours(1);
        var rec = SeedSuspended(dir, due, out var suspendedAt);
        var r1 = new SuspendRegistry(dir);
        Assert.Single(r1.ClaimExpired(Base.AddHours(2)));   // 领取成功，随后中断（RestoreStarted 未写）

        // 重载：显式迁移回 suspended（原领取者已不存在，动作尚未开始）
        var inspected = new SuspendRegistry(dir).LiveRecords().Single();
        Assert.Equal(SuspendStates.Suspended, inspected.State);
        Assert.Equal(suspendedAt, inspected.SuspendedAtUtc);
        Assert.Equal(due.ToUniversalTime(), inspected.ResumeAtUtc);
        Assert.Equal(due.ToUniversalTime(), inspected.OriginalResumeAtUtc);

        var now = Base.AddHours(2);
        var (cleanup, engine, decisions) = CreateEngine(dir, () => now);
        var counts = StubHealthy(cleanup);

        engine.ResumeExpiredSuspends();
        Assert.Equal(1, counts[0]);
        Assert.Equal(1, counts[1]);
        Assert.Equal(1, counts[2]);
        Assert.Empty(cleanup.Suspended.LiveRecords());

        // 再次 tick + 重载：不重复处置
        engine.ResumeExpiredSuspends();
        Assert.Empty(new SuspendRegistry(dir).LiveRecords());
        Assert.Equal(1, counts[1]);
    }

    [Fact]
    public void RestoreStartedBeforeInterrupt_BecomesVisiblePendingVerify_NoBlindReplay()
    {
        var dir = NewDir("c1-unknown");
        var due = Base.AddHours(1);
        SeedSuspended(dir, due, out var suspendedAt);
        var r1 = new SuspendRegistry(dir);
        Assert.Single(r1.ClaimExpired(Base.AddHours(2)));
        Assert.True(r1.MarkRestoreStarted(Self().pid, Base.AddHours(2)));   // 动作已开始 → 结果不确定

        var now = Base.AddHours(2);
        var (cleanup, engine, _) = CreateEngine(dir, () => now);
        var counts = StubHealthy(cleanup);

        // 重载迁移：待人工核对（原因 + 原计划时间 + 下一步可见）
        var pending = cleanup.Suspended.LiveRecords().Single();
        Assert.Equal(SuspendStates.PendingVerify, pending.State);
        Assert.Equal(SuspendPendingReasons.RestoreOutcomeUnknown, pending.PendingReason);
        Assert.Equal(due.ToUniversalTime(), pending.OriginalResumeAtUtc);
        Assert.Equal(suspendedAt, pending.SuspendedAtUtc);
        Assert.Contains("待人工核对", pending.Display);
        Assert.Contains("恢复动作被中断", pending.Display);

        // 推进 24 小时并 tick 两次：不自动领取、不重复动作
        now = Base.AddDays(2);
        engine.ResumeExpiredSuspends();
        engine.ResumeExpiredSuspends();
        Assert.Equal(0, counts[1]);
        Assert.Equal(0, counts[0]);
        Assert.Equal(SuspendStates.PendingVerify, cleanup.Suspended.LiveRecords().Single().State);

        // 再重载仍是可见待办，身份与时间保持
        var reloaded = new SuspendRegistry(dir).LiveRecords().Single();
        Assert.Equal(SuspendStates.PendingVerify, reloaded.State);
        Assert.Equal(due.ToUniversalTime(), reloaded.OriginalResumeAtUtc);
        Assert.Equal(suspendedAt, reloaded.SuspendedAtUtc);
    }

    // ================= A01-C2：不可读 / 随后可读 / 退出 / PID 复用 =================

    [Fact]
    public void Unreadable_IsRetainedWithBoundedRetries_ThenRecoversWhenReadable()
    {
        var dir = NewDir("c2-unreadable-then-readable");
        var due = Base.AddHours(1);
        SeedSuspended(dir, due, out _);
        var now = Base.AddHours(2);
        var (cleanup, engine, _) = CreateEngine(dir, () => now);
        int opens = 0, resumes = 0, closes = 0;
        cleanup.ProbeLiveness = _ => SuspendLiveness.Unreadable;
        cleanup.OpenVerifiedDetailed = (_, _, _) => { opens++; return new VerifiedOpenResult(new IntPtr(1), VerifiedOpenOutcome.Opened); };
        cleanup.ResumeHandle = _ => resumes++;
        cleanup.CloseHandle = _ => closes++;

        engine.ResumeExpiredSuspends();
        var rec = cleanup.Suspended.LiveRecords().Single();
        Assert.Equal(SuspendStates.Suspended, rec.State);
        Assert.Equal(1, rec.RetryCount);
        Assert.Equal(due.ToUniversalTime(), rec.OriginalResumeAtUtc);
        Assert.Equal(0, opens);
        Assert.Equal(0, resumes);
        Assert.Equal(0, closes);

        // 同一时刻重复 tick：同一义务不在途两次（不累加、不动作）
        engine.ResumeExpiredSuspends();
        Assert.Equal(1, cleanup.Suspended.LiveRecords().Single().RetryCount);
        Assert.Equal(0, opens);

        // 5 分钟后身份可读 → 接管并恢复一次
        cleanup.ProbeLiveness = _ => SuspendLiveness.AliveSame;
        now = now.AddMinutes(5);
        engine.ResumeExpiredSuspends();
        Assert.Equal(1, opens);
        Assert.Equal(1, resumes);
        Assert.Equal(1, closes);
        Assert.Empty(cleanup.Suspended.LiveRecords());
        Assert.Empty(new SuspendRegistry(dir).LiveRecords());
    }

    [Fact]
    public void Unreadable_RetriesExhaust_BecomesVisiblePendingVerify_NeverDeleted()
    {
        var dir = NewDir("c2-unreadable-exhaust");
        var due = Base.AddHours(1);
        SeedSuspended(dir, due, out _);
        var now = Base.AddHours(2);
        var (cleanup, engine, _) = CreateEngine(dir, () => now);
        int resumes = 0;
        cleanup.ProbeLiveness = _ => SuspendLiveness.Unreadable;
        cleanup.OpenVerifiedDetailed = (_, _, _) => throw new InvalidOperationException("不可读时不得打开句柄");
        cleanup.ResumeHandle = _ => resumes++;
        cleanup.CloseHandle = _ => { };

        // 首次 tick + 3 次重试（每次 5 分钟后）→ 耗尽转待核对
        engine.ResumeExpiredSuspends();
        for (int i = 0; i < 3; i++)
        {
            now = now.AddMinutes(5);
            engine.ResumeExpiredSuspends();
        }
        var rec = cleanup.Suspended.LiveRecords().Single();
        Assert.Equal(SuspendStates.PendingVerify, rec.State);
        Assert.Equal(SuspendPendingReasons.IdentityUnreadable, rec.PendingReason);
        Assert.Equal(due.ToUniversalTime(), rec.OriginalResumeAtUtc);
        Assert.Equal(0, resumes);

        // 再推进一天、再重载：仍在、不自动动作
        now = now.AddDays(1);
        engine.ResumeExpiredSuspends();
        var reloaded = new SuspendRegistry(dir).LiveRecords().Single();
        Assert.Equal(SuspendStates.PendingVerify, reloaded.State);
        Assert.Equal(0, resumes);
    }

    [Theory]
    [InlineData("exited")]
    [InlineData("reused")]
    public void ExitedOrPidReused_SettlesWithoutNativeAction(string kind)
    {
        SuspendLiveness liveness = kind == "exited" ? SuspendLiveness.Exited : SuspendLiveness.PidReused;
        var dir = NewDir("c2-gone-" + kind);
        var due = Base.AddHours(1);
        SeedSuspended(dir, due, out _);
        var now = Base.AddHours(2);
        var (cleanup, engine, _) = CreateEngine(dir, () => now);
        int opens = 0, resumes = 0;
        cleanup.ProbeLiveness = _ => liveness;
        cleanup.OpenVerifiedDetailed = (_, _, _) => { opens++; return new VerifiedOpenResult(IntPtr.Zero, VerifiedOpenOutcome.HandleFailed); };
        cleanup.ResumeHandle = _ => resumes++;
        cleanup.CloseHandle = _ => { };

        engine.ResumeExpiredSuspends();
        Assert.Equal(0, opens);
        Assert.Equal(0, resumes);
        Assert.False(cleanup.Suspended.IsSuspended(Self().pid));
        Assert.Empty(new SuspendRegistry(dir).LiveRecords());
    }

    [Fact]
    public void HandleIdentityMismatch_IsTreatedAsPidReused_NoResumeNoLeak()
    {
        var dir = NewDir("c2-handle-mismatch");
        var due = Base.AddHours(1);
        SeedSuspended(dir, due, out _);
        var now = Base.AddHours(2);
        var (cleanup, engine, _) = CreateEngine(dir, () => now);
        var counts = StubHealthy(cleanup, VerifiedOpenOutcome.IdentityMismatch);

        engine.ResumeExpiredSuspends();
        Assert.Equal(1, counts[0]);
        Assert.Equal(0, counts[1]);
        Assert.Equal(0, counts[2]);   // 未签发句柄（OpenVerifiedDetailed 内部已关闭）
        Assert.Empty(cleanup.Suspended.LiveRecords());
    }

    [Fact]
    public void PendingVerify_WithLeaseOwner_IsNotAutoResumedByOrphanPath()
    {
        var dir = NewDir("c2-orphan-skip");
        var (pid, start) = Self();
        var reg = new SuspendRegistry(dir);
        Assert.True(reg.Add(pid, start, "self", CleanupEngine.LeaseSuspendReason, null, owner: SuspendOwners.Lease));
        Assert.True(reg.MarkPendingVerify(pid, SuspendPendingReasons.IdentityUnreadable));

        var cleanup = new CleanupEngine(new ProcessService(), new AuditLogger(dir), dir);
        int resumes = 0;
        cleanup.ProbeLiveness = _ => SuspendLiveness.AliveSame;
        cleanup.ResumeHandle = _ => resumes++;
        cleanup.CloseHandle = _ => { };

        var (restored, failed, orphaned) = cleanup.ResumeOrphansOnStartup();
        Assert.Equal(0, restored);
        Assert.Equal(0, failed);
        Assert.Equal(1, orphaned);
        Assert.Equal(0, resumes);
        Assert.Equal(SuspendStates.PendingVerify, cleanup.Suspended.LiveRecords().Single().State);
    }

    // ================= A01-C3：落盘失败与旧版记录 =================

    [Fact]
    public void IntentWriteFailure_AbortsBeforeAnyAction_NoStrayRecord()
    {
        var badDir = Path.Combine(_dir, "not-a-directory");
        File.WriteAllText(badDir, "blocker");   // 让 suspended.json 无法落盘
        var cleanup = new CleanupEngine(new ProcessService(), new AuditLogger(_dir), badDir);
        int suspends = 0, closes = 0;
        cleanup.OpenVerified = (_, _, _) => new IntPtr(0x2222);
        cleanup.SuspendHandle = _ => suspends++;
        cleanup.CloseHandle = _ => closes++;

        var p = new ProcessInfo
        {
            Pid = 920001,
            Name = "fake-target",
            StartTime = DateTime.Now.AddHours(-1),
            Category = ProcessCategory.ThirdPartyApp,
        };
        var r = cleanup.SuspendTimed(p, "测试", TimeSpan.FromHours(1));
        Assert.False(r.Success);
        Assert.Equal(0, suspends);                  // 首种零动作
        Assert.Equal(1, closes);                    // 句柄已释放
        Assert.False(cleanup.Suspended.IsSuspended(p.Pid));   // 不残留仅内存记录
    }

    [Fact]
    public void MarkSuspended_SaveFailure_KeepsRecordVisible_ThenMigratesToPending()
    {
        Diag.Reset();
        var dir = NewDir("c3-confirm-save-fail");
        var due = Base.AddHours(1);
        var (pid, start) = Self();
        var reg = new SuspendRegistry(dir);
        Assert.True(reg.AddIntent(pid, start, "self", "定时挂起", due, SuspendOwners.Scheduled));

        using (var lockStream = new FileStream(Path.Combine(dir, "suspended.json"),
                   FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(reg.MarkSuspended(pid));   // 确认写失败
            var rec = reg.LiveRecords().Single();   // 内存按动作事实保留
            Assert.Equal(SuspendStates.Suspended, rec.State);
        }
        Assert.Contains(Diag.Recent(), l => l.Contains("mark-suspended-save-failed", StringComparison.Ordinal));

        // 磁盘仍停在 intent；重载后转为可见的待人工核对（保留原计划时间与原因）
        var reloaded = new SuspendRegistry(dir).LiveRecords().Single();
        Assert.Equal(SuspendStates.PendingVerify, reloaded.State);
        Assert.Equal(SuspendPendingReasons.IntentUnconfirmed, reloaded.PendingReason);
        Assert.Equal(due.ToUniversalTime(), reloaded.OriginalResumeAtUtc);
    }

    [Fact]
    public void Complete_SaveFailure_KeepsClaimedRecord_BlocksRepeatAction_ThenPendingOnReload()
    {
        var dir = NewDir("c3-final-save-fail");
        var due = Base.AddHours(1);
        SeedSuspended(dir, due, out var suspendedAt);
        var now = Base.AddHours(2);
        var (cleanup, engine, _) = CreateEngine(dir, () => now);
        var counts = StubHealthy(cleanup);

        FileStream? lockStream = null;
        try
        {
            cleanup.ResumeHandle = _ =>
            {
                counts[1]++;
                // 恢复动作成功后、结清落盘前锁住文件：模拟终态写失败
                lockStream = new FileStream(Path.Combine(dir, "suspended.json"),
                    FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            };

            engine.ResumeExpiredSuspends();
            Assert.Equal(1, counts[1]);
            var kept = cleanup.Suspended.LiveRecords().Single();
            Assert.Equal(SuspendStates.RestoreClaimed, kept.State);
            Assert.NotNull(kept.RestoreStartedUtc);

            // 同一实例再次 tick：不重复恢复（同实例排他）
            engine.ResumeExpiredSuspends();
            Assert.Equal(1, counts[1]);
            Assert.Equal(1, counts[0]);
        }
        finally { lockStream?.Dispose(); }

        // 重启后无法确认动作结果 → 可见待人工核对，原始时间保持
        var reloaded = new SuspendRegistry(dir).LiveRecords().Single();
        Assert.Equal(SuspendStates.PendingVerify, reloaded.State);
        Assert.Equal(SuspendPendingReasons.RestoreOutcomeUnknown, reloaded.PendingReason);
        Assert.Equal(due.ToUniversalTime(), reloaded.OriginalResumeAtUtc);
        Assert.Equal(suspendedAt, reloaded.SuspendedAtUtc);
    }

    [Fact]
    public void LegacyRecord_WithoutState_IsStillClaimedAndRestored()
    {
        var dir = NewDir("c3-legacy-state");
        var (pid, start) = Self();
        var due = Base.AddHours(1);
        var json = "[{"
            + $"\"Pid\":{pid},"
            + $"\"StartTime\":\"{start:O}\","
            + "\"Name\":\"self\","
            + $"\"SuspendedAtUtc\":\"{Base:O}\","
            + $"\"ResumeAtUtc\":\"{due:O}\","
            + "\"Reason\":\"定时挂起\","
            + "\"Owner\":\"scheduled\""
            + "}]";
        File.WriteAllText(Path.Combine(dir, "suspended.json"), json);

        var now = Base.AddHours(2);
        var (cleanup, engine, _) = CreateEngine(dir, () => now);
        var counts = StubHealthy(cleanup);

        engine.ResumeExpiredSuspends();
        Assert.Equal(1, counts[1]);
        Assert.Empty(new SuspendRegistry(dir).LiveRecords());
    }

    [Fact]
    public void LegacyRestoreClaimed_WithoutActionMarker_IsTakenOverAndRestored()
    {
        var dir = NewDir("c3-legacy-claimed");
        var (pid, start) = Self();
        var due = Base.AddHours(1);
        var json = JsonSerializer.Serialize(new[]
        {
            new
            {
                Pid = pid,
                StartTime = start,
                Name = "self",
                SuspendedAtUtc = Base,
                ResumeAtUtc = (DateTime?)due,
                Reason = "定时挂起",
                RetryCount = 0,
                Owner = "scheduled",
                State = SuspendStates.RestoreClaimed,
            }
        });
        File.WriteAllText(Path.Combine(dir, "suspended.json"), json);

        var now = Base.AddHours(2);
        var (cleanup, engine, _) = CreateEngine(dir, () => now);
        var counts = StubHealthy(cleanup);

        engine.ResumeExpiredSuspends();
        Assert.Equal(1, counts[1]);
        Assert.Empty(new SuspendRegistry(dir).LiveRecords());
    }
}
