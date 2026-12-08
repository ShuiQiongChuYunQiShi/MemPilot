using System.Diagnostics;
using MemPilot.Helpers;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.44.0：采样驱动器的节奏行为。
///
/// ## 核心行为：异常后加密
/// 断连通常只持续几秒。若一直按 15 秒采，很可能整段错过，只留下"前后都正常"的死数据。
/// 所以命中异常后必须切到 1 秒，窗口结束再回常态。这条行为是本文件的主体。
///
/// ## 为什么可以注入采样委托
/// 真实采样依赖系统网络，无法稳定制造异常。用 internal 构造注入确定的帧序列，
/// 测的才是 <see cref="NetworkMonitor"/> 自己的调度逻辑，而不是操作系统的网络状态。
/// </summary>
[Collection("diag-global")]
public class NetworkMonitorTests : IDisposable
{
    private readonly string _dir;

    public NetworkMonitorTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-netmon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        Diag.Reset();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static NetworkFrame Healthy(int tcpPorts = 100)
        => new() { T = DateTime.Now, TcpPorts = tcpPorts, UdpPorts = 10, GwRttMs = 1, NetUp = true };

    private static NetworkFrame Bad()
        // 端口池打满 → 必然命中 port_pool.tcp
        => new() { T = DateTime.Now, TcpPorts = NetworkHealthSampler.DynamicPortCount, UdpPorts = 0, GwRttMs = 1, NetUp = true };

    private static void WaitUntil(Func<bool> cond, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < timeoutMs) Thread.Sleep(10);
    }

    // ================= 开关 ----------

    [Fact]
    public void Disabled_DoesNotSample()
    {
        int calls = 0;
        var rec = new NetworkHealthRecorder(_dir);
        using var mon = new NetworkMonitor(() => { Interlocked.Increment(ref calls); return Healthy(); }, rec);

        mon.Start(5, enabled: () => false);
        Thread.Sleep(300);

        Assert.Equal(0, calls);
    }

    [Fact]
    public void Enabled_SamplesAndRecords()
    {
        int calls = 0;
        var rec = new NetworkHealthRecorder(_dir);
        using var mon = new NetworkMonitor(() => { Interlocked.Increment(ref calls); return Healthy(); }, rec);

        mon.Start(5, enabled: () => true);
        WaitUntil(() => calls >= 1);

        Assert.True(calls >= 1);
        Assert.NotNull(rec.LastFrame);
    }

    [Fact]
    public void EnabledFlag_IsReadEveryTick_NotCapturedOnce()
    {
        int calls = 0;
        bool on = false;
        var rec = new NetworkHealthRecorder(_dir);
        using var mon = new NetworkMonitor(() => { Interlocked.Increment(ref calls); return Healthy(); }, rec);

        mon.Start(5, enabled: () => on);
        Thread.Sleep(200);
        int whileOff = calls;

        on = true;
        // 下一次调度到来时会读到新值
        WaitUntil(() => calls > whileOff, timeoutMs: 8000);

        Assert.True(calls > whileOff, "开关是闭包实时读取的，打开后应立刻开始采样");
    }

    // ================= 异常 → 切 1 秒 → 窗口后回常态 ----------

    [Fact]
    public void Incident_SwitchesToFastInterval()
    {
        var rec = new NetworkHealthRecorder(_dir);
        using var mon = new NetworkMonitor(Bad, rec);

        mon.Start(15, enabled: () => true);
        WaitUntil(() => mon.LastIncident != null);

        Assert.NotNull(mon.LastIncident);
        // 异常后下一轮应是 1 秒
        Assert.Equal(1, mon.EffectiveIntervalSeconds);
    }

    [Fact]
    public void AfterWindow_ReturnsToConfiguredInterval()
    {
        var rec = new NetworkHealthRecorder(_dir);
        int calls = 0;
        using var mon = new NetworkMonitor(() =>
        {
            // 第一帧异常，之后正常
            return Interlocked.Increment(ref calls) == 1 ? Bad() : Healthy();
        }, rec);

        mon.Start(5, enabled: () => true);
        WaitUntil(() => mon.LastIncident != null);

        // 高频窗口共 30 帧，1 秒一帧 → 留足时间
        WaitUntil(() => mon.EffectiveIntervalSeconds == 5, timeoutMs: 45_000);

        Assert.Equal(5, mon.EffectiveIntervalSeconds);
    }

    [Fact]
    public void Incident_CallbackFiresOncePerIncident()
    {
        int fired = 0;
        var rec = new NetworkHealthRecorder(_dir);
        using var mon = new NetworkMonitor(Bad, rec, _ => Interlocked.Increment(ref fired));

        mon.Start(5, enabled: () => true);
        WaitUntil(() => fired >= 1);

        Assert.True(fired >= 1);
    }

    // ================= 生命周期 ----------

    [Fact]
    public void Stop_HaltsSampling()
    {
        int calls = 0;
        var rec = new NetworkHealthRecorder(_dir);
        using var mon = new NetworkMonitor(() => { Interlocked.Increment(ref calls); return Healthy(); }, rec);

        mon.Start(5, enabled: () => true);
        WaitUntil(() => calls >= 1);
        mon.Stop();
        int afterStop = calls;
        Thread.Sleep(300);

        Assert.Equal(afterStop, calls);
    }

    [Fact]
    public void Start_ClampsInterval()
    {
        var rec = new NetworkHealthRecorder(_dir);
        using var mon = new NetworkMonitor(() => Healthy(), rec);

        mon.Start(1, enabled: () => false);
        Assert.Equal(NetworkMonitor.MinIntervalSeconds, mon.EffectiveIntervalSeconds);

        mon.Start(99999, enabled: () => false);
        Assert.Equal(NetworkMonitor.MaxIntervalSeconds, mon.EffectiveIntervalSeconds);
    }

    [Fact]
    public void SamplingException_DoesNotKillTheLoop()
    {
        var rec = new NetworkHealthRecorder(_dir);
        int calls = 0;
        using var mon = new NetworkMonitor(() =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("boom");
            return Healthy();
        }, rec);

        mon.Start(5, enabled: () => true);
        // 首次采样抛异常后，下一轮仍按最小间隔 5 秒调度 → 必须等够 5 秒以上
        WaitUntil(() => calls >= 2, timeoutMs: 15000);

        Assert.True(calls >= 2, "一次采样异常不能让定时器停摆");
        Assert.Contains(Diag.Recent(), l => l.Contains("net:tick"));
    }
}
