using System.IO;
using MemPilot.Helpers;

namespace MemPilot.Services;

/// <summary>
/// 网络健康记录器（v0.44.0）：环形缓冲 + 平时落盘 + 异常现场保留。
///
/// ## 两种数据，两种目的
/// <list type="bullet">
/// <item><b>平时</b>：<c>history/net-yyyyMMdd.jsonl</c>，一帧一行（默认 15 秒），看趋势用。</item>
/// <item><b>异常现场</b>：<c>history/netinc-yyyyMMdd-HHmmss.jsonl</c>，含**异常前 60 帧 + 之后 30 帧**，
/// 1 秒粒度。断连时最值钱的就是这几十秒。</item>
/// </list>
///
/// ## 为什么需要环形缓冲
/// 异常是在发生**之后**才被判定出来的。要还原"断连前的那一分钟"，必须一直在内存里
/// 保留最近 60 帧，命中异常时再把它们倒出来。这也意味着缓冲是持续成本的来源——
/// 60 个小对象，可以忽略。
///
/// ## 异常文件为什么用 netinc 前缀
/// <see cref="DailyJsonl.Prune"/> 用 <c>net-*.jsonl</c> 匹配。如果异常文件也叫
/// <c>net-incident-...</c>，它会被同一套按日清理扫到，而它的文件名末尾不是日期，
/// 解析失败后永远删不掉。换一个不重叠的前缀，两套清理互不干扰。
///
/// ## 并发
/// 单写者：只有 <see cref="NetworkMonitor"/> 的定时器回调调用 <see cref="Record"/>。
/// 与 UsageRecorder/GpuRecorder 的约定一致（DailyJsonl 本身无锁）。
/// </summary>
public sealed class NetworkHealthRecorder
{
    /// <summary>环形缓冲容量（帧）。15 秒 × 60 = 最近 15 分钟；异常时切 1 秒 × 60 = 最近 1 分钟。</summary>
    public const int RingCapacity = 60;
    /// <summary>异常发生后继续按高频记录的帧数。</summary>
    public const int PostIncidentFrames = 30;

    private const string DailyPrefix = "net";
    private const string IncidentPrefix = "netinc";

    private readonly string _dir;          // .../history
    private readonly int _retentionDays;
    private readonly Queue<NetworkFrame> _ring = new();

    private DateTime _lastPruneUtc = DateTime.MinValue;

    // 异常后窗口采集状态
    private List<NetworkFrame>? _capture;
    private string? _capturePath;
    private int _captureRemaining;

    /// <param name="pruneOnCreate">
    /// v0.48.0：CLI 导出必须传 false。构造时会创建目录并清理过期文件，
    /// 而一个声称只读的 `network export` 不能顺手删掉历史。
    /// </param>
    public NetworkHealthRecorder(string dataDir, int retentionDays = 30, bool pruneOnCreate = true)
    {
        _dir = Path.Combine(dataDir, "history");
        _retentionDays = Math.Max(1, retentionDays);
        if (pruneOnCreate)
        {
            try { Directory.CreateDirectory(_dir); } catch { }
            Prune();
        }
    }

    /// <summary>最近一帧（UI 实时显示用）。</summary>
    public NetworkFrame? LastFrame { get; private set; }

    /// <summary>最近一次异常的摘要（UI 用）。</summary>
    public string LastIncidentSummary { get; private set; } = "";

    /// <summary>
    /// 记录一帧。<paramref name="incident"/> 非空表示本帧命中异常。
    /// **绝不抛异常**：调用方是定时器回调。
    /// </summary>
    public void Record(NetworkFrame f, NetworkIncident? incident)
    {
        if (f == null) return;
        LastFrame = f;

        // ① 入环形缓冲（满了丢最老的）
        _ring.Enqueue(f);
        while (_ring.Count > RingCapacity) _ring.Dequeue();

        // ② 平时数据
        try { DailyJsonl.Append(DailyJsonl.PathFor(_dir, DailyPrefix, f.T), f); }
        catch (Exception ex) { Diag.Record("net:record-daily", ex); }

        // ③ 异常现场
        try
        {
            if (incident is { Any: true })
            {
                // 已在采集：只追加，**不续期**。
                //
                // 曾经这里把剩余帧数重置回 30。真机实测（2026-12-08）发现那是个坑：
                // 异常持续时窗口永远结束不了，而异常文件是整文件重写
                // （FlushCapture 每次全量写）→ 文件越长，每秒重写越慢，形成恶性循环。
                // 现在窗口固定，异常持续时最多写满一个文件，下一次异常再开新的。
                if (_capture != null)
                {
                    if (_capture.Count < RingCapacity + PostIncidentFrames)
                        _capture.Add(f);
                }
                else StartCapture(f, incident);
            }
            else if (_capture != null)
            {
                _capture.Add(f);
                _captureRemaining--;
                if (_captureRemaining <= 0) FinishCapture();
            }
        }
        catch (Exception ex) { Diag.Record("net:record-incident", ex); }

        PruneDaily();
    }

    private void StartCapture(NetworkFrame f, NetworkIncident incident)
    {
        // 新异常：把环形缓冲（断连前的现场）先倒出来，再追加当前帧
        _capturePath = PathForIncident(f.T);
        _capture = new List<NetworkFrame>(_ring);   // 含当前帧（刚入队）
        _captureRemaining = PostIncidentFrames;
        LastIncidentSummary = $"{f.T:HH:mm:ss} {incident.Summary}";

        // 先把已有现场落盘一次，这样即使后续崩溃也不会丢
        FlushCapture();
    }

    private void FinishCapture()
    {
        FlushCapture();
        _capture = null;
        _capturePath = null;
        _captureRemaining = 0;
    }

    private void FlushCapture()
    {
        if (_capturePath == null || _capture == null) return;
        // 整文件重写：异常文件很小（≤ 90 帧），重写比追踪追加偏移简单可靠
        try
        {
            Directory.CreateDirectory(_dir);
            var lines = _capture.Select(x => System.Text.Json.JsonSerializer.Serialize(x));
            File.WriteAllLines(_capturePath, lines);
        }
        catch (Exception ex) { Diag.Record("net:capture-flush", ex); }
    }

    private string PathForIncident(DateTime local)
        => Path.Combine(_dir, $"{IncidentPrefix}-{local:yyyyMMdd-HHmmss}.jsonl");

    // ---------------- 保留期 ----------------

    private void PruneDaily()
    {
        if ((DateTime.UtcNow - _lastPruneUtc).TotalHours < 24) return;
        _lastPruneUtc = DateTime.UtcNow;
        Prune();
    }

    private void Prune()
    {
        try { DailyJsonl.Prune(_dir, DailyPrefix, _retentionDays); } catch { }
        // 异常文件单独清理：netinc-yyyyMMdd-HHmmss.jsonl 的日期在前 8 位之后
        try
        {
            var cutoff = DateTime.Now.Date.AddDays(-_retentionDays);
            foreach (var file in Directory.GetFiles(_dir, $"{IncidentPrefix}-*.jsonl"))
            {
                var name = Path.GetFileNameWithoutExtension(file);   // netinc-20261208-145900
                if (name.Length < 14) continue;
                if (DateTime.TryParseExact(name.Substring(7, 8), "yyyyMMdd", null,
                        System.Globalization.DateTimeStyles.AssumeLocal, out var day)
                    && day.Date < cutoff)
                    File.Delete(file);
            }
        }
        catch { }
    }

    // ---------------- 读取（UI 用） ----------------

    /// <summary>最近 days 天的平时帧。</summary>
    public IEnumerable<NetworkFrame> RecentFrames(int days = 1)
        => DailyJsonl.ReadRecent<NetworkFrame>(_dir, DailyPrefix, days);

    /// <summary>
    /// 打包最近的断连现场（v0.48.0）：异常文件 + 最近一天平时帧 + 同级 audit.json。
    /// **只读** history 目录（复制，不移动、不清理）。返回输出目录；无内容可导出时返回 null。
    /// </summary>
    public string? ExportIncidentBundle(string outDir, int maxIncidents = 5)
    {
        Directory.CreateDirectory(outDir);

        int incidents = 0;
        foreach (var f in RecentIncidentFiles(maxIncidents))
        {
            File.Copy(f, Path.Combine(outDir, Path.GetFileName(f)), overwrite: true);
            incidents++;
        }

        int daily = 0;
        var frames = RecentFrames(1).ToList();
        if (frames.Count > 0)
        {
            File.WriteAllLines(Path.Combine(outDir, $"net-daily-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl"),
                frames.Select(x => System.Text.Json.JsonSerializer.Serialize(x)));
            daily = frames.Count;
        }

        bool audit = false;
        var dataDir = Path.GetDirectoryName(_dir);
        var auditPath = dataDir == null ? null : Path.Combine(dataDir, "audit.json");
        if (auditPath != null && File.Exists(auditPath))
        {
            File.Copy(auditPath, Path.Combine(outDir, "audit.json"), overwrite: true);
            audit = true;
        }

        File.WriteAllLines(Path.Combine(outDir, "MANIFEST.txt"), new[]
        {
            $"exported: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            $"incident files: {incidents}",
            $"daily frames (last day): {daily}",
            $"audit.json: {(audit ? "copied" : "absent")}",
            "netinc-*.jsonl = 1s frames around an incident (up to 60 before + 30 after)",
            "net-daily-*.jsonl = ordinary frames of the last day",
        });

        return incidents > 0 || daily > 0 ? outDir : null;
    }

    /// <summary>最近的异常文件路径（新→旧）。</summary>
    public IReadOnlyList<string> RecentIncidentFiles(int max = 20)
    {
        try
        {
            return Directory.GetFiles(_dir, $"{IncidentPrefix}-*.jsonl")
                .OrderByDescending(x => x)
                .Take(max)
                .ToList();
        }
        catch { return Array.Empty<string>(); }
    }
}
