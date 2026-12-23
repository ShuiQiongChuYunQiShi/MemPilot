using MemPilot.Helpers;

namespace MemPilot.Services;

/// <summary>
/// 网络健康采样驱动器（v0.44.0）。节奏模型与 <see cref="GpuMonitor"/> 一致：
/// 一次性定时器 + 每次 Tick 末尾 <c>ScheduleNext</c>，而不是固定周期。
///
/// ## 为什么异常时要加密到 1 秒
/// 断连通常只持续几秒。15 秒一帧很可能整段都错过，只剩"前后都正常"的死数据。
/// 所以一旦判定异常，立刻切到 1 秒粒度，持续 <see cref="NetworkHealthRecorder.PostIncidentFrames"/>
/// 帧后再回到常态间隔。这与 Recorder 的异常窗口长度一致，两个组件不需要互相协调。
///
/// ## 防重入
/// 采样里包含一次可能阻塞 1 秒的 ping。若上一次还没跑完、定时器又触发，
/// 两个线程会同时读连接表并写同一个文件。用 <c>Interlocked.Exchange</c> 直接跳过重叠的 tick
/// （与 GpuMonitor 相同的做法）。
/// </summary>
public sealed class NetworkMonitor : IDisposable
{
    public const int MinIntervalSeconds = 5;
    public const int MaxIntervalSeconds = 300;

    private readonly Func<NetworkFrame> _sample;
    private readonly NetworkHealthRecorder _recorder;
    private readonly NetworkDetectorState _detector = new();
    private readonly Action<NetworkIncident>? _onIncident;

    private Timer? _timer;
    private int _ticking;
    private int _intervalSeconds = 15;
    private int _fastFramesLeft;

    /// <param name="onIncident">
    /// 异常回调（由 App 层接到 DecisionLog / 通知）。放回调而不是让 Core 直接依赖日志，
    /// 与 GpuMonitor 的 <c>AiSessionChanged</c> 事件同一思路。
    /// </param>
    public NetworkMonitor(NetworkHealthSampler sampler, NetworkHealthRecorder recorder,
        Action<NetworkIncident>? onIncident = null)
        : this(() => sampler.Sample(), recorder, onIncident)
    {
        if (sampler == null) throw new ArgumentNullException(nameof(sampler));
    }

    /// <summary>
    /// 注入采样委托的构造（v0.44.0，仅测试用）。
    ///
    /// 为什么需要：<see cref="Tick"/> 的核心行为是「异常后切 1 秒、窗口结束回常态」，
    /// 而这依赖真实的系统网络才能触发。用委托注入确定性的帧序列，
    /// 这条行为才真正可测，而不是只靠读源码断言。
    /// </summary>
    internal NetworkMonitor(Func<NetworkFrame> sample, NetworkHealthRecorder recorder,
        Action<NetworkIncident>? onIncident = null)
    {
        _sample = sample ?? throw new ArgumentNullException(nameof(sample));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _onIncident = onIncident;
    }

    /// <summary>记录器（UI 读最近帧与异常列表）。</summary>
    public NetworkHealthRecorder Recorder => _recorder;

    /// <summary>最近一次异常（UI 用）。</summary>
    public NetworkIncident? LastIncident { get; private set; }

    /// <summary>当前有效采样间隔（诊断用）。</summary>
    public int EffectiveIntervalSeconds { get; private set; }

    /// <summary>启动。可重复调用（先 Stop 再重建定时器）。</summary>
    public void Start(int intervalSeconds, Func<bool> enabled)
    {
        _intervalSeconds = Math.Clamp(intervalSeconds, MinIntervalSeconds, MaxIntervalSeconds);
        EffectiveIntervalSeconds = _intervalSeconds;
        _enabledFunc = enabled ?? (() => true);
        Stop();
        _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    private Func<bool> _enabledFunc = () => true;

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;   // 上一次还没结束：跳过
        try
        {
            if (!_enabledFunc())
                return;

            var frame = _sample();
            var incident = NetworkIncidentDetector.Detect(frame, _detector);

            if (incident is { Any: true })
            {
                LastIncident = incident;
                _fastFramesLeft = NetworkHealthRecorder.PostIncidentFrames;
                try { _onIncident?.Invoke(incident); }
                catch (Exception ex) { Diag.Record("net:on-incident", ex); }
            }

            _recorder.Record(frame, incident);

            if (_fastFramesLeft > 0) _fastFramesLeft--;
        }
        catch (Exception ex) { Diag.Record("net:tick", ex); }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
            ScheduleNext();
        }
    }

    private Action<TimeSpan>? _schedulerForTests;

    /// <summary>测试注入调度器（v0.85.0）：把等待真实 Timer 的用例改成手动推进。</summary>
    internal void UseSchedulerForTests(Action<TimeSpan> scheduler) => _schedulerForTests = scheduler;

    /// <summary>测试手动驱动一次 tick（真实路径，含防重入与调度）。</summary>
    internal void TickForTests() => Tick();

    private void ScheduleNext()
    {
        // 异常后窗口内用 1 秒粒度，其余用配置间隔
        EffectiveIntervalSeconds = _fastFramesLeft > 0 ? 1 : _intervalSeconds;
        var delay = TimeSpan.FromSeconds(EffectiveIntervalSeconds);
        if (_schedulerForTests != null) { _schedulerForTests(delay); return; }
        try { _timer?.Change(delay, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        Stop();
    }
}
