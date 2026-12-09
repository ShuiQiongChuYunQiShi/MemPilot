using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.53.0：遗留守护进程判定。判据是组合而不是单信号：
/// 规则命中 + 无窗口 + CPU 低 + 寿命够 + 无活跃子进程 +（部分规则）宿主已退出。
/// 宁可漏杀：任何一条不满足都不命中。
/// </summary>
public class OrphanDaemonTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int pid, string name, string cmd, int parent = 0,
        DateTime? start = null, double cpu = 0, bool window = false)
        => new()
        {
            Pid = pid,
            Name = name,
            CommandLine = cmd,
            ParentPid = parent,
            StartTime = start ?? Now.AddHours(-1),
            HasVisibleWindow = window,
            Memory = new MemoryMetrics { CpuPercent = cpu },
        };

    [Fact]
    public void GradleDaemon_Matches()
    {
        var p = P(10, "javaw", "org.gradle.launcher.daemon GradleDaemon", parent: 999);
        var rule = OrphanDaemonPolicy.Match(p, new[] { p }, Now);
        Assert.Equal("gradle-daemon", rule!.Id);
    }

    [Fact]
    public void VisibleWindow_NoMatch()
    {
        var p = P(10, "javaw", "GradleDaemon", window: true);
        Assert.Null(OrphanDaemonPolicy.Match(p, new[] { p }, Now));
    }

    [Fact]
    public void BusyCpu_NoMatch()
    {
        var p = P(10, "javaw", "GradleDaemon", cpu: 5);
        Assert.Null(OrphanDaemonPolicy.Match(p, new[] { p }, Now));
    }

    [Fact]
    public void TooYoung_NoMatch()
    {
        var p = P(10, "javaw", "GradleDaemon", start: Now.AddMinutes(-5));
        Assert.Null(OrphanDaemonPolicy.Match(p, new[] { p }, Now));
    }

    [Fact]
    public void ActiveChild_NoMatch()
    {
        var daemon = P(10, "javaw", "GradleDaemon");
        var child = P(11, "java", "worker", parent: 10, cpu: 5);
        Assert.Null(OrphanDaemonPolicy.Match(daemon, new[] { daemon, child }, Now));
    }

    [Fact]
    public void OrphanOnly_NeedsHostGone()
    {
        var parent = P(5, "code", "code.exe", start: Now.AddHours(-2));
        var server = P(10, "node", "tsserver", parent: 5);
        Assert.Null(OrphanDaemonPolicy.Match(server, new[] { parent, server }, Now));

        // 宿主退出后同一进程才命中
        var rule = OrphanDaemonPolicy.Match(server, new[] { server }, Now);
        Assert.Equal("node-lang-server", rule!.Id);
    }

    [Fact]
    public void PidReuse_CountsAsOrphan()
    {
        // 父 PID 存在，但它是更晚启动的无关进程 → 原父进程已退出。
        var child = P(10, "node", "tsserver", parent: 5, start: Now.AddHours(-3));
        var reused = P(5, "other", "other.exe", start: Now.AddHours(-1));
        Assert.Equal("node-lang-server",
            OrphanDaemonPolicy.Match(child, new[] { child, reused }, Now)!.Id);
    }

    [Fact]
    public void WindowlessJava_IsNotAutoSafe()
    {
        var p = P(10, "javaw", "some.app.Main", parent: 999);
        var rule = OrphanDaemonPolicy.Match(p, new[] { p }, Now);
        Assert.NotNull(rule);
        Assert.False(rule!.AutoSafe);
    }
}
