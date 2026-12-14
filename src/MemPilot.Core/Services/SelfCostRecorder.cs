using System.Diagnostics;
using System.Text.Json;
using MemPilot.Helpers;

namespace MemPilot.Services;

/// <summary>
/// 一次全量刷新的分段耗时（v0.20.0，毫秒）。
/// 用途：出现 8–12s 的慢 tick 时能直接看出卡在枚举、分类、显存采样还是 UI marshal。
/// v0.25.0 增加 <c>AfterMs</c>：AfterRefresh 整条阶段流水线（此前完全不计时）。
/// v0.26.0 增加 <c>PrepMs</c>/<c>DetectMs</c>/<c>OtherMs</c>：2026-11-28 的三条慢 tick
/// （1264/1118/1550 ms）里各段之和只有 242–367 ms，因为 refreshAsync 委托开头 5 个动作
/// （含 SCM 服务枚举）和结尾 3 个动作（含 UnusedDetector）从来没被插桩。
/// </summary>
public sealed record RefreshTimings(long EnumMs, long ClassifyMs, long GpuMs, long UiMs,
    long LookupMs = 0, long AfterMs = 0, long PrepMs = 0, long DetectMs = 0, long OtherMs = 0)
{
    /// <summary>无数据（首帧/手动调用未填）。</summary>
    public static readonly RefreshTimings Zero = new(0, 0, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>一分钟的自身开销聚合（写入 history/self-yyyyMMdd.jsonl）。</summary>
public class SelfCostSample
{
    /// <summary>窗口结束时刻（UTC）。</summary>
    public DateTime T { get; set; }
    /// <summary>本分钟全量刷新次数。</summary>
    public int N { get; set; }
    public long P50 { get; set; }
    public long P95 { get; set; }
    public long Max { get; set; }
    /// <summary>自身工作集（MB）。</summary>
    public long Rss { get; set; }
    /// <summary>
    /// 自身私有内存（MB，v0.39.0）。
    ///
    /// 为什么单列它：工作集包含与其他进程共享的 DLL 文件页（实测 74MB 是共享的，
    /// 显卡驱动模块就占 170MB 但那部分系统里只存一份）。**私有内存才是我们真正独占的量**，
    /// 也是内存治理的验收指标。旧采样只有 Rss，看不出"降下来的到底是自己的还是共享的"。
    /// </summary>
    public long PrivateMb { get; set; }
    /// <summary>托管堆大小（MB，v0.39.0）。与 PrivateMb 的差值≈非托管/运行时自身开销。</summary>
    public long GcHeapMb { get; set; }
    /// <summary>自身 CPU 占用（%，按逻辑处理器归一）。</summary>
    public double Cpu { get; set; }
    /// <summary>本分钟新增的阶段失败数。</summary>
    public int Fails { get; set; }
    /// <summary>枚举进程的均值耗时（ms，v0.20.0）。</summary>
    public long EnumMs { get; set; }
    /// <summary>分类/模式保留/负载分类循环的均值耗时（ms，v0.20.0）。</summary>
    public long ClassifyMs { get; set; }
    /// <summary>显存采样的均值耗时（ms，v0.20.0）。慢 tick 常见元凶之一。</summary>
    public long GpuMs { get; set; }
    /// <summary>UI 线程 marshal 等待的均值耗时（ms，v0.20.0）。</summary>
    public long UiMs { get; set; }
    /// <summary>未识别进程在线查询阶段的均值耗时（ms，v0.22.0；v0.22 起非阻塞，应接近 0）。</summary>
    public long LookupMs { get; set; }
    /// <summary>AfterRefresh 阶段流水线的均值耗时（ms，v0.25.0）。
    /// 低可用压缩（available-floor）落在这一段。</summary>
    public long AfterMs { get; set; }
    /// <summary>枚举之前的准备阶段：前台采样、音频枚举、挂起账本、**SCM 服务枚举**（v0.26.0）。</summary>
    public long PrepMs { get; set; }
    /// <summary>ApplyGpuMemory + UnusedDetector.Detect（v0.26.0，500+ 进程逐个判定）。</summary>
    public long DetectMs { get; set; }
    /// <summary>其它未单独成段的动作（规则晋升建议、适配器查询）（v0.26.0）。</summary>
    public long OtherMs { get; set; }
}

/// <summary>
/// 自身开销记录（v0.18.0）。一个调度内存的常驻工具必须能自证它不是负担：
/// 旧实现只在状态栏拼了枚举/分类耗时，既不落盘也没有自身 RSS/CPU——用户无法验证
/// "MemPilot 自己占多少"，而这正是目标用户最在意的一件事。
///
/// 采集方式：全量刷新耗时由引擎用 Stopwatch 包住；轻探针每 5s 调一次 Heartbeat，
/// 承担跨分钟 flush、自身 RSS/CPU 采样与过期清理。每分钟一条，保留 30 天。
/// </summary>
public class SelfCostRecorder
{
    private readonly string _dir;
    private readonly int _retentionDays;
    private readonly object _lock = new();
    private readonly List<long> _ticks = new();
    private readonly List<RefreshTimings> _timings = new();
    private DateTime _windowStartUtc = DateTime.UtcNow;
    private DateTime _lastPruneUtc = DateTime.UtcNow;
    private TimeSpan _lastCpuTime;
    private DateTime _lastCpuSampleUtc = DateTime.UtcNow;
    private int _lastFailuresSeen;
    private int _failuresThisWindow;
    private SelfCostSample? _latest;
    private readonly Process _self = Process.GetCurrentProcess();

    public SelfCostRecorder(string dataDir, int retentionDays = 30)
    {
        _dir = Path.Combine(dataDir, "history");
        _retentionDays = retentionDays;
        try { Directory.CreateDirectory(_dir); } catch { }
        try { _lastCpuTime = _self.TotalProcessorTime; } catch { }
        DailyJsonl.Prune(_dir, "self", _retentionDays);
        _latest = Recent(1).FirstOrDefault();   // 预热：UI 读 Latest() 不再碰磁盘
    }

    public string DirectoryPath => _dir;

    /// <summary>每次全量刷新结束时调用（毫秒 + 分段耗时）。</summary>
    public void RecordTick(long elapsedMs, RefreshTimings timings, int stageFailuresTotal)
    {
        lock (_lock)
        {
            _ticks.Add(elapsedMs);
            _timings.Add(timings ?? RefreshTimings.Zero);
            TrackFailures(stageFailuresTotal);
        }
    }

    /// <summary>分段均值（internal 便于单测）：空列表 → 0。</summary>
    internal static long AverageOf(IReadOnlyList<RefreshTimings> list, Func<RefreshTimings, long> selector)
    {
        if (list.Count == 0) return 0;
        long sum = 0;
        foreach (var t in list) sum += selector(t);
        return (long)Math.Round((double)sum / list.Count);
    }

    /// <summary>轻探针每 5s 调用：跨分钟时落一条聚合，并顺带做过期清理。</summary>
    public void Heartbeat(int stageFailuresTotal)
    {
        SelfCostSample? sample = null;
        lock (_lock)
        {
            TrackFailures(stageFailuresTotal);
            var now = DateTime.UtcNow;
            // v0.68.0：比较完整日期时间。旧实现只比 Minute/Hour，跨日同一时分会被误判为
            // "同一分钟"而跳过落盘（每日窗口）。
            if (now.Year == _windowStartUtc.Year && now.Month == _windowStartUtc.Month &&
                now.Day == _windowStartUtc.Day && now.Hour == _windowStartUtc.Hour &&
                now.Minute == _windowStartUtc.Minute) return;

            sample = BuildLocked(now);
            _ticks.Clear();
            _timings.Clear();
            _failuresThisWindow = 0;
            _windowStartUtc = now;
        }
        Write(sample);
        if ((DateTime.UtcNow - _lastPruneUtc).TotalHours >= 24)
        {
            _lastPruneUtc = DateTime.UtcNow;
            DailyJsonl.Prune(_dir, "self", _retentionDays);
        }
    }

    private void TrackFailures(int total)
    {
        if (total > _lastFailuresSeen) _failuresThisWindow += total - _lastFailuresSeen;
        _lastFailuresSeen = total;
    }

    private SelfCostSample BuildLocked(DateTime nowUtc)
    {
        var ticks = _ticks.Count == 0 ? new List<long> { 0 } : _ticks.OrderBy(x => x).ToList();
        long Pct(double p) => ticks[Math.Min(ticks.Count - 1, (int)Math.Ceiling(p * ticks.Count) - 1)];

        long rss = 0;
        long privateMb = 0;
        long gcHeapMb = 0;
        double cpu = 0;
        try
        {
            // v0.68.0（Q08）：**Process 会缓存这些属性**——不 Refresh 就永远返回首次快照。
            // 现场实测：合成进程分配并触页 64 MiB 后，记录仍为私有 9 / 工作集 34 MiB，
            // 新对象读到 72 / 98 MiB。历史 self-*.jsonl 因此不能用于内存回归。
            _self.Refresh();
            rss = _self.WorkingSet64 / 1048576;
            // v0.39.0：私有内存是内存治理的验收指标（工作集含共享 DLL 页，会误导）。
            privateMb = _self.PrivateMemorySize64 / 1048576;
            gcHeapMb = GC.GetTotalMemory(forceFullCollection: false) / 1048576;
            var cpuNow = _self.TotalProcessorTime;
            var wall = (nowUtc - _lastCpuSampleUtc).TotalSeconds;
            if (wall > 1)
                cpu = Math.Round((cpuNow - _lastCpuTime).TotalSeconds / wall / Environment.ProcessorCount * 100, 2);
            _lastCpuTime = cpuNow;
        }
        catch { }
        _lastCpuSampleUtc = nowUtc;

        return new SelfCostSample
        {
            T = nowUtc,
            N = _ticks.Count,
            P50 = Pct(0.50),
            P95 = Pct(0.95),
            Max = ticks[^1],
            Rss = rss,
            PrivateMb = privateMb,
            GcHeapMb = gcHeapMb,
            Cpu = cpu,
            Fails = _failuresThisWindow,
            EnumMs = AverageOf(_timings, t => t.EnumMs),
            ClassifyMs = AverageOf(_timings, t => t.ClassifyMs),
            GpuMs = AverageOf(_timings, t => t.GpuMs),
            UiMs = AverageOf(_timings, t => t.UiMs),
            LookupMs = AverageOf(_timings, t => t.LookupMs),
            AfterMs = AverageOf(_timings, t => t.AfterMs),
            PrepMs = AverageOf(_timings, t => t.PrepMs),
            DetectMs = AverageOf(_timings, t => t.DetectMs),
            OtherMs = AverageOf(_timings, t => t.OtherMs)
        };
    }

    /// <summary>
    /// 测试专用：强制结算当前窗口（生产由 Heartbeat 跨分钟触发）。
    /// 返回样本并清空累计，避免测试依赖真实时钟跨分钟。
    /// </summary>
    internal SelfCostSample? FlushForTests()
    {
        SelfCostSample? sample;
        lock (_lock)
        {
            sample = BuildLocked(DateTime.UtcNow);
            _ticks.Clear();
            _timings.Clear();
            _failuresThisWindow = 0;
            _windowStartUtc = DateTime.UtcNow;
        }
        Write(sample);
        return sample;
    }

    private void Write(SelfCostSample? sample)
    {
        if (sample == null) return;
        _latest = sample;
        try
        {
            DailyJsonl.Append(
                DailyJsonl.PathFor(_dir, "self", DateTime.Now),
                JsonSerializer.Serialize(sample));
        }
        catch (Exception ex) { Diag.Record("self-cost:write", ex); }
    }

    /// <summary>最近 n 天的聚合（新→旧），主页/诊断页展示用。</summary>
    public List<SelfCostSample> Recent(int days = 2)
        => DailyJsonl.ReadRecent<SelfCostSample>(_dir, "self", days)
                     .OrderByDescending(s => s.T)
                     .ToList();

    /// <summary>最新一条（内存预热，不读盘）；没有数据时返回 null。</summary>
    public SelfCostSample? Latest() => _latest;
}
