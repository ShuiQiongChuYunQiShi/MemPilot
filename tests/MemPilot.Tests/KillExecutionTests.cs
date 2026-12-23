using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.84.0（R-08）：已确认集合的执行。
/// 不变量：确认框展示的集合 = 执行的集合。确认后新出现的进程不得被执行；
/// 同 PID 但启动时间变化（PID 复用）跳过；执行回调（真实路径会再走 Guard/OpenVerified）的结果如实计数。
/// </summary>
public class KillExecutionTests
{
    private static readonly DateTime Base = new(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int pid, DateTime start) => new()
    {
        Pid = pid,
        Name = "p" + pid,
        StartTime = start,
    };

    private static ProjectKillItem Item(ProcessInfo p) => new(p, p.Name, p.Pid, "family:dg");

    [Fact]
    public void Execute_OnlyPlannedTargets_NewProcessesAreNotKilled()
    {
        var a = P(100, Base.AddHours(-1));
        var appearedAfterConfirm = P(101, Base.AddHours(-1));
        var called = new List<int>();

        var r = KillExecution.Run(new[] { Item(a) }, new[] { a, appearedAfterConfirm },
            p => { called.Add(p.Pid); return (true, "ok"); });

        Assert.Equal(new[] { 100 }, called);
        Assert.Equal(1, r.Requested);
        Assert.Equal(1, r.Killed);
        Assert.Equal(0, r.Skipped);
    }

    [Fact]
    public void Execute_PidReusedOrExited_IsSkipped()
    {
        var planned = P(200, Base.AddHours(-1));
        var reused = P(200, Base);   // 同 PID，新的启动时间

        var r = KillExecution.Run(new[] { Item(planned) }, new[] { reused }, _ => (true, "ok"));

        Assert.Equal(0, r.Killed);
        Assert.Equal(1, r.Skipped);
        Assert.Contains(r.Lines, l => l.Contains("已变化"));

        var exited = KillExecution.Run(new[] { Item(planned) }, Array.Empty<ProcessInfo>(), _ => (true, "ok"));
        Assert.Equal(1, exited.Skipped);
    }

    [Fact]
    public void Execute_ExecutorFailure_CountedAsFailed_AndExceptionIsCaught()
    {
        var a = P(300, Base.AddHours(-1));
        var b = P(301, Base.AddHours(-1));

        var r = KillExecution.Run(new[] { Item(a), Item(b) }, new[] { a, b }, p =>
            p.Pid == 300 ? (false, "denied") : throw new InvalidOperationException("boom"));

        Assert.Equal(0, r.Killed);
        Assert.Equal(2, r.Failed);
        Assert.Contains(r.Lines, l => l.Contains("denied"));
        Assert.Contains(r.Lines, l => l.Contains("boom"));
    }

    [Fact]
    public void Execute_EmptyPlan_DoesNothing()
    {
        var r = KillExecution.Run(Array.Empty<ProjectKillItem>(), null, _ => (true, "ok"));
        Assert.Equal(0, r.Requested);
        Assert.Empty(r.Lines);
    }

    // ---------- v0.88.0（R23-03）：执行时刻重新枚举 live 快照 ----------

    [Fact]
    public void Execute_UsesLiveSnapshotAtExecutionTime_NotCallerStaleCopy()
    {
        // 调用时的旧快照里 PID 400 仍在（同一启动时间），但执行时刻重新枚举发现 PID 已被复用。
        var planned = P(400, Base.AddHours(-1));
        var stale = new[] { planned };
        var freshReused = P(400, Base);
        int enumerations = 0;

        var r = KillExecution.Run(new[] { Item(planned) }, stale, _ => (true, "ok"),
            () => { enumerations++; return new[] { freshReused }; });

        Assert.Equal(1, enumerations);
        Assert.Equal(0, r.Killed);
        Assert.Equal(1, r.Skipped);
        Assert.Contains(r.Lines, l => l.Contains("已变化") && l.Contains("重新确认"));
    }

    [Fact]
    public void Execute_LiveSnapshotAddsNewProcess_NewProcessIsNotKilled()
    {
        // 确认后同族又起了新进程：新快照里出现 401，但计划集合里没有它 → 不执行。
        var a = P(400, Base.AddHours(-1));
        var newlyAppeared = P(401, Base);
        var called = new List<int>();

        var r = KillExecution.Run(new[] { Item(a) }, Array.Empty<ProcessInfo>(),
            p => { called.Add(p.Pid); return (true, "ok"); },
            () => new[] { a, newlyAppeared });

        Assert.Equal(new[] { 400 }, called);
        Assert.Equal(1, r.Killed);
        Assert.Equal(0, r.Skipped);
    }

    [Fact]
    public void Execute_LiveSnapshotThrows_FallsBackToCallerSnapshot()
    {
        var a = P(400, Base.AddHours(-1));

        var r = KillExecution.Run(new[] { Item(a) }, new[] { a }, _ => (true, "ok"),
            () => throw new InvalidOperationException("enum failed"));

        Assert.Equal(1, r.Killed);
    }
}
