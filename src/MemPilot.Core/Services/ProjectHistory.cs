using System.IO;
using System.Text.Json;
using MemPilot.Helpers;

namespace MemPilot.Services;

/// <summary>
/// 一条项目历史样本里的单个项目（v0.73.0）。短字段名控制文件体积（同 GpuSample/UsageTopProc）。
/// 不可用一律 null，不写 0 冒充。
/// </summary>
public sealed class ProjectHistoryItem
{
    /// <summary>项目 id（外部项目清单里的规范 Id）。</summary>
    public string P { get; set; } = "";
    /// <summary>评级等级（小写：ok / high / over；与 projects CLI 的 rating.level 同口径）。</summary>
    public string R { get; set; } = "";
    /// <summary>工作集字节；未观测为 null。</summary>
    public long? W { get; set; }
    /// <summary>专用显存字节；不可用为 null。</summary>
    public long? G { get; set; }
    /// <summary>CPU 百分比；未采样为 null。</summary>
    public double? C { get; set; }
    /// <summary>归属进程数。</summary>
    public int N { get; set; }
}

/// <summary>
/// 一条项目占用样本（v0.73.0，5 分钟一条）。只记录**运行中**项目；未运行不写条目
/// （趋势靠时间轴断点表达）。**不包含**进程名、路径或命令行——只有项目 id 与聚合数值。
/// </summary>
public sealed class ProjectHistorySample
{
    public DateTime T { get; set; }
    public List<ProjectHistoryItem> Items { get; set; } = new();
}

/// <summary>
/// 项目占用历史记录器（v0.73.0）：`%APPDATA%\MemPilot\history\projects-yyyyMMdd.jsonl`，
/// 按本地日切分、5 分钟一条、保留 `UsageRetentionDays` 天（默认 30）。
///
/// 只记录运行中的外部项目（项目 id / 评级 / 工作集 / 显存 / CPU / 进程数）。
/// 不含进程名、路径、命令行；写盘失败记 Diag 不抛异常，不影响观测。
/// </summary>
public sealed class ProjectHistoryRecorder
{
    public const int SampleIntervalMinutes = 5;
    private const string Prefix = "projects";

    private readonly string _dir;
    private readonly int _retentionDays;
    private DateTime _lastSampleUtc = DateTime.MinValue;
    private DateTime _lastPruneUtc = DateTime.UtcNow;

    public ProjectHistoryRecorder(string dataDir, int retentionDays = 30)
    {
        _dir = Path.Combine(dataDir, "history");
        _retentionDays = Math.Max(1, retentionDays);
        try { Directory.CreateDirectory(_dir); } catch { }
        _lastSampleUtc = LoadLastSampleUtc();
        Prune();
    }

    public string HistoryDirectory => _dir;

    /// <summary>每 24h 运行期执行一次过期清理（同 UsageRecorder）。</summary>
    private void PruneDaily()
    {
        if ((DateTime.UtcNow - _lastPruneUtc).TotalHours < 24) return;
        _lastPruneUtc = DateTime.UtcNow;
        Prune();
    }

    private string PathFor(DateTime localDate) => DailyJsonl.PathFor(_dir, Prefix, localDate);

    /// <summary>从最新落盘样本恢复节流基线，避免重启后立刻多写一条。</summary>
    private DateTime LoadLastSampleUtc()
    {
        try
        {
            for (int i = 0; i <= 1; i++)
            {
                var path = PathFor(DateTime.Now.AddDays(-i));
                if (!File.Exists(path)) continue;
                var line = File.ReadLines(path).LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
                if (line == null) continue;
                var s = JsonSerializer.Deserialize<ProjectHistorySample>(line);
                if (s != null && s.T != default) return s.T.ToUniversalTime();
            }
        }
        catch { }
        return DateTime.MinValue;
    }

    /// <summary>
    /// 到达 5 分钟采样点时写一条样本并返回它；未到点返回 null。
    /// 哪怕当前没有运行中的项目也写一条空样本（Items 为空），保持时间轴连续。
    /// </summary>
    public ProjectHistorySample? RecordIfDue(IReadOnlyList<ExternalProjectObservation> observations, DateTime nowUtc)
    {
        PruneDaily();
        var now = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime();
        var elapsed = now - _lastSampleUtc;
        // 时间回拨（elapsed < 0）允许写入并重置基线，避免时钟调整后长期卡住。
        if (_lastSampleUtc != DateTime.MinValue && elapsed >= TimeSpan.Zero
            && elapsed.TotalMinutes < SampleIntervalMinutes)
            return null;
        _lastSampleUtc = now;

        var sample = new ProjectHistorySample { T = now };
        foreach (var o in observations)
        {
            if (!o.Running || string.IsNullOrWhiteSpace(o.Id)) continue;
            sample.Items.Add(new ProjectHistoryItem
            {
                P = o.Id,
                R = o.Rating.Level.ToString().ToLowerInvariant(),
                W = o.WorkingSetBytes,
                G = o.GpuBytes,
                C = o.CpuPercent,
                N = o.ProcessCount
            });
        }

        try
        {
            Directory.CreateDirectory(_dir);
            File.AppendAllText(PathFor(now.ToLocalTime()),
                JsonSerializer.Serialize(sample) + Environment.NewLine);
        }
        catch (Exception ex) { Diag.Record("project-history:write", ex); }
        return sample;
    }

    /// <summary>
    /// 读取窗口内（默认最近 24h，可注入 now 供测试）的样本，按时间升序；坏行跳过。
    /// </summary>
    public List<ProjectHistorySample> ReadWindow(TimeSpan window, DateTime? nowUtc = null)
    {
        var result = new List<ProjectHistorySample>();
        try
        {
            var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
            var since = now - window;
            int days = Math.Max(1, (int)Math.Ceiling(window.TotalDays));
            var localDay = now.ToLocalTime().Date;
            for (int i = 0; i <= days; i++)
            {
                var path = PathFor(localDay.AddDays(-i));
                if (!File.Exists(path)) continue;
                foreach (var line in File.ReadLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var s = JsonSerializer.Deserialize<ProjectHistorySample>(line);
                        if (s == null || s.T == default) continue;
                        var t = s.T.Kind == DateTimeKind.Utc ? s.T : s.T.ToUniversalTime();
                        if (t >= since && t <= now.AddMinutes(1)) result.Add(s);
                    }
                    catch { }
                }
            }
        }
        catch { }
        return result.OrderBy(s => s.T).ToList();
    }

    public int Prune() => DailyJsonl.Prune(_dir, Prefix, _retentionDays);
}
