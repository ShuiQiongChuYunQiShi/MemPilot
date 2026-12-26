using MemPilot.Node.Health;
using MemPilot.Node.Models;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.95.0：daemon 心跳文件、健康评估（新鲜度/降级/异常退出）与 health 报告合成。</summary>
public class NodeHealthTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-health-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static HealthSnapshot Fresh(int interval = 5) => new()
    {
        SchemaVersion = 1, Pid = 4321, Version = "0.95.0",
        StartedUtc = Now.AddMinutes(-10), LastTickUtc = Now.AddSeconds(-2),
        Running = true, Ticks = 120, IntervalSeconds = interval, ConsecutiveErrors = 0
    };

    [Fact]
    public void StaleThreshold_IsThreeIntervals_With30sFloor()
    {
        Assert.Equal(30, NodeHealthEvaluator.StaleThresholdSeconds(1));
        Assert.Equal(30, NodeHealthEvaluator.StaleThresholdSeconds(5));
        Assert.Equal(30, NodeHealthEvaluator.StaleThresholdSeconds(10));
        Assert.Equal(60, NodeHealthEvaluator.StaleThresholdSeconds(20));
        Assert.Equal(10800, NodeHealthEvaluator.StaleThresholdSeconds(3600));
    }

    [Fact]
    public void Evaluate_MissingSnapshot_IsDown()
    {
        var v = NodeHealthEvaluator.Evaluate(null, Now);
        Assert.False(v.Present);
        Assert.False(v.Running);
        Assert.True(v.Stale);
        Assert.Equal("down", NodeHealthEvaluator.StatusFromDaemon(v));
    }

    [Fact]
    public void Evaluate_FreshRunning_IsOk()
    {
        var v = NodeHealthEvaluator.Evaluate(Fresh(), Now, processAlive: true);
        Assert.True(v.Present);
        Assert.True(v.Running);
        Assert.False(v.Stale);
        Assert.False(v.Degraded);
        Assert.Equal(2, v.AgeSeconds);
        Assert.Equal(30, v.StaleThresholdSeconds);
        Assert.Equal("ok", NodeHealthEvaluator.StatusFromDaemon(v));
    }

    [Fact]
    public void Evaluate_StaleByAge_IsDown()
    {
        var s = Fresh();
        s.LastTickUtc = Now.AddSeconds(-31);
        var v = NodeHealthEvaluator.Evaluate(s, Now, processAlive: true);
        Assert.True(v.Stale);
        Assert.False(v.Running);
        Assert.Equal("down", NodeHealthEvaluator.StatusFromDaemon(v));

        // interval 20 → 阈值 60 秒：31 秒前仍然新鲜
        var longInterval = Fresh(interval: 20);
        longInterval.LastTickUtc = Now.AddSeconds(-31);
        var v2 = NodeHealthEvaluator.Evaluate(longInterval, Now, processAlive: true);
        Assert.True(v2.Running);
        Assert.False(v2.Stale);
        Assert.Equal("ok", NodeHealthEvaluator.StatusFromDaemon(v2));
    }

    [Fact]
    public void Evaluate_DeadPid_IsStale_UsingInjectedProcRoot()
    {
        var procRoot = Path.Combine(_dir, "proc");
        Directory.CreateDirectory(procRoot);
        var v = NodeHealthEvaluator.Evaluate(Fresh(), Now, procRoot: procRoot);
        Assert.False(v.ProcessAlive);
        Assert.True(v.Stale);
        Assert.False(v.Running);
        Assert.Equal("down", NodeHealthEvaluator.StatusFromDaemon(v));

        Directory.CreateDirectory(Path.Combine(procRoot, "4321"));
        var v2 = NodeHealthEvaluator.Evaluate(Fresh(), Now, procRoot: procRoot);
        Assert.True(v2.ProcessAlive);
        Assert.True(v2.Running);
    }

    [Fact]
    public void Evaluate_ConsecutiveErrorsOrConfigError_IsDegraded()
    {
        var s = Fresh();
        s.ConsecutiveErrors = NodeHealthEvaluator.ErrorDegradedThreshold - 1;
        Assert.Equal("ok", NodeHealthEvaluator.StatusFromDaemon(NodeHealthEvaluator.Evaluate(s, Now, processAlive: true)));

        s.ConsecutiveErrors = NodeHealthEvaluator.ErrorDegradedThreshold;
        s.LastError = "sample boom";
        var v = NodeHealthEvaluator.Evaluate(s, Now, processAlive: true);
        Assert.True(v.Degraded);
        Assert.True(v.Running);
        Assert.Equal("degraded", NodeHealthEvaluator.StatusFromDaemon(v));

        var s2 = Fresh();
        s2.ConfigError = "policy.json invalid";
        var v2 = NodeHealthEvaluator.Evaluate(s2, Now, processAlive: true);
        Assert.True(v2.Degraded);
        Assert.Equal("degraded", NodeHealthEvaluator.StatusFromDaemon(v2));
    }

    [Fact]
    public void Evaluate_CleanStop_IsDownButNotStale()
    {
        var s = Fresh();
        s.Running = false;
        var v = NodeHealthEvaluator.Evaluate(s, Now, processAlive: true);
        Assert.False(v.Running);
        Assert.False(v.Stale);
        Assert.Equal("down", NodeHealthEvaluator.StatusFromDaemon(v));
    }

    [Fact]
    public void HeartbeatFile_WriteReadRoundTrip_AndCorruptTolerance()
    {
        var path = HealthHeartbeatFile.PathFor(_dir);
        Assert.Equal(Path.Combine(_dir, "health.json"), path);
        Assert.Null(HealthHeartbeatFile.Read(_dir));

        var snap = Fresh();
        Assert.True(HealthHeartbeatFile.Write(_dir, snap));
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
        var read = HealthHeartbeatFile.Read(_dir);
        Assert.NotNull(read);
        Assert.Equal(4321, read!.Pid);
        Assert.Equal("0.95.0", read.Version);
        Assert.Equal(120, read.Ticks);
        Assert.True(read.Running);

        File.WriteAllText(path, "{broken");
        Assert.Null(HealthHeartbeatFile.Read(_dir));
    }

    [Fact]
    public void DaemonHeartbeat_TickAndStop_UpdateSnapshotAndFile()
    {
        var hb = new DaemonHeartbeat(_dir, "0.95.0", 555, Now, 5, "observe-only", "/user.slice/u.service",
            aliveChecker: _ => true);
        Assert.True(hb.Write());
        Assert.Equal(0, hb.Snapshot.Ticks);
        Assert.True(hb.Snapshot.Running);

        hb.Tick(Now.AddSeconds(5), 12, null);
        Assert.Equal(1, hb.Snapshot.Ticks);
        Assert.Equal(12, hb.Snapshot.LastTickDurationMs);
        Assert.Equal(0, hb.Snapshot.ConsecutiveErrors);
        Assert.Null(hb.Snapshot.LastError);

        hb.Tick(Now.AddSeconds(10), 20, "sample: boom");
        Assert.Equal(2, hb.Snapshot.Ticks);
        Assert.Equal(1, hb.Snapshot.ConsecutiveErrors);
        Assert.Equal("sample: boom", hb.Snapshot.LastError);

        hb.SetConfigError("policy.json invalid");
        hb.Configure(7, "auto-freeze", "/user.slice/other.service");
        hb.UpdateManager("/user.slice/new.service");
        hb.Write();

        var disk = HealthHeartbeatFile.Read(_dir);
        Assert.NotNull(disk);
        Assert.Equal(2, disk!.Ticks);
        Assert.Equal(1, disk.ConsecutiveErrors);
        Assert.Equal(7, disk.IntervalSeconds);
        Assert.Equal("auto-freeze", disk.PolicyMode);
        Assert.Equal("/user.slice/new.service", disk.ManagerCgroup);
        Assert.Equal("policy.json invalid", disk.ConfigError);

        hb.Stop(Now.AddSeconds(15));
        var stopped = HealthHeartbeatFile.Read(_dir);
        Assert.NotNull(stopped);
        Assert.False(stopped!.Running);
        Assert.Equal(Now.AddSeconds(15), stopped.UpdatedUtc);
    }

    [Fact]
    public void DaemonHeartbeat_CountsUncleanRestart_OnlyWhenPreviousWasRunningAndPidDead()
    {
        Directory.CreateDirectory(_dir);
        var previous = Fresh();
        previous.Pid = 111;
        previous.Running = true;
        previous.UncleanRestarts = 2;
        HealthHeartbeatFile.Write(_dir, previous);

        var hb = new DaemonHeartbeat(_dir, "0.95.0", 222, Now, 5, "observe-only", null,
            aliveChecker: pid => pid != 111);
        Assert.Equal(3, hb.Snapshot.UncleanRestarts);

        // 上次是干净退出（Running=false）→ 不递增
        previous.Running = false;
        HealthHeartbeatFile.Write(_dir, previous);
        var clean = new DaemonHeartbeat(_dir, "0.95.0", 222, Now, 5, "observe-only", null,
            aliveChecker: _ => false);
        Assert.Equal(2, clean.Snapshot.UncleanRestarts);

        // 上次 PID 仍活着（例如锁互斥失效的极端情况）→ 不记异常退出
        previous.Running = true;
        previous.Pid = 111;
        HealthHeartbeatFile.Write(_dir, previous);
        var alive = new DaemonHeartbeat(_dir, "0.95.0", 222, Now, 5, "observe-only", null,
            aliveChecker: _ => true);
        Assert.Equal(2, alive.Snapshot.UncleanRestarts);
    }

    private static DoctorReport Doctor(bool criticalOk = true, bool warnOk = true) => new()
    {
        SchemaVersion = 1,
        Ok = criticalOk,
        Checks = new[]
        {
            new DoctorCheck { Name = "os-linux", Ok = criticalOk, Critical = true, Detail = "x" },
            new DoctorCheck { Name = "policy-config", Ok = warnOk, Critical = false, Detail = "x" }
        }
    };

    [Fact]
    public void HealthReport_StatusMatrix()
    {
        // 无心跳 + doctor 全过 → degraded
        var degraded = NodeHealthReport.Build(_dir, Doctor(), Now);
        Assert.Equal("degraded", degraded.Status);
        Assert.False(degraded.Ok);
        Assert.False(degraded.Daemon.Present);

        // 新鲜心跳 + doctor 非 critical 失败 → degraded
        HealthHeartbeatFile.Write(_dir, Fresh());
        var warn = NodeHealthReport.Build(_dir, Doctor(warnOk: false), Now, processAlive: true);
        Assert.Equal("degraded", warn.Status);
        Assert.False(warn.Ok);

        // 新鲜心跳 + doctor 全过 → ok
        var ok = NodeHealthReport.Build(_dir, Doctor(), Now, processAlive: true);
        Assert.Equal("ok", ok.Status);
        Assert.True(ok.Ok);
        Assert.Equal(2, ok.Checks.Length);

        // critical 失败 → down（即使心跳新鲜）
        var down = NodeHealthReport.Build(_dir, Doctor(criticalOk: false), Now, processAlive: true);
        Assert.Equal("down", down.Status);
        Assert.False(down.Ok);
    }
}
