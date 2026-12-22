using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

public class AuditLogger
{
    private const int MaxEntries = 2000;
    private readonly string _path;
    private readonly List<AuditEntry> _entries = new();
    private readonly object _lock = new();
    private readonly ArchiveWriter _archive;

    public AuditLogger(string dataDir, int archiveRetentionMonths = 12)
    {
        Directory.CreateDirectory(dataDir);
        _path = Path.Combine(dataDir, "audit.json");
        // v0.18.0：热窗口按条数淘汰，淘汰的条目按天/月归档，不再凭空消失
        _archive = new ArchiveWriter(dataDir, archiveRetentionMonths);
        Load();
    }
    private void Load()
    {
        var existedBefore = File.Exists(_path);
        var list = JsonFileStore.Load<List<AuditEntry>>(_path);

        // v0.42.0（P1）：**审计日志消失必须留证据**。
        //
        // 缺陷现场（2026-12-07）：用户报告游戏卡顿，我来查"MemPilot 当时做了什么"，
        // 结果 audit.json 整个不见了——`12-06 18:29` 还有 333KB。没有它，
        // 我无法证明 MemPilot 当天零动作，用户也无法自证。整个排查卡在这里。
        //
        // 事后查清了机制：AuditLogger 只在 Log() 被调用时才落盘，
        // 而 Log() 只在真正处置/拒绝处置时触发。今天 MemPilot 两段运行都零动作
        // → 文件从未被创建。**这不等于文件没被删过**，而这两件事在外部看完全一样。
        //
        // 现在区分开：
        //   · 文件不存在 + 侧车标记存在  → 曾经有记录，现在没了 → 记 diag
        //   · 文件不存在 + 无侧车标记    → 首次运行/零动作日 → 正常
        //
        // 侧车（audit.seen）在第一次成功落盘时写入，是"这个文件曾经存在过"的证据。
        // v0.48.0：侧车从"一个时间戳"升级为 {bytes, sha256}，于是**被截断/被改写**
        // 也能被发现——旧版只能发现"整个文件消失"。
        var marker = ReadSeenMarker();
        var hadRecordsBefore = marker != null;
        if (!existedBefore && hadRecordsBefore)
        {
            Diag.Record("audit:vanished",
                $"{_path} 曾经存在（侧车 {Path.GetFileName(SeenMarkerPath)} 在），现在不见了。"
                + "可能是被外部删除；本次会话的处置记录会重新建立账本，但历史条目已不可恢复。");
        }
        else if (existedBefore && marker is { Bytes: > 0 })
        {
            var len = new FileInfo(_path).Length;
            // 正常追加一定变长；变短 = 被截断，等长但内容不同 = 被改写。
            bool truncated = len < marker.Bytes;
            bool rewritten = !truncated && len == marker.Bytes
                             && marker.Sha256.Length > 0 && Sha256Of(_path) != marker.Sha256;
            if (truncated || rewritten)
                Diag.Record("audit:tampered",
                    $"{_path} 上次落盘记录 {marker.Bytes} 字节，现在 {len} 字节"
                    + (truncated ? "（被截断）" : "（等长但内容不同，被改写）")
                    + "。历史条目可能已丢失。");
        }

        if (list == null) return;
        _entries.AddRange(list);
        if (_entries.Count > MaxEntries)
        {
            int n = _entries.Count - MaxEntries;
            _archive.Enqueue("audit", _entries.Take(n));
            _entries.RemoveRange(0, n);
        }
    }

    /// <summary>
    /// 「这个账本曾经落盘成功过」的侧车标记（v0.42.0）。
    /// 单独一个空文件，比 audit.json 本身便宜得多，且不会被审计条目的读写路径碰到。
    /// </summary>
    private string SeenMarkerPath => _path + ".seen";
    private int _dirty;
    private int _flushScheduled;

    public void Log(AuditEntry e)
    {
        List<AuditEntry>? evicted = null;
        lock (_lock)
        {
            _entries.Add(e);
            if (_entries.Count > MaxEntries)
            {
                int n = _entries.Count - MaxEntries;
                evicted = _entries.Take(n).ToList();
                _entries.RemoveRange(0, n);
            }
            _dirty = 1;
        }
        if (evicted != null) _archive.Enqueue("audit", evicted);   // 锁外入队
        // v0.9.1（复盘 P1）：不再每条都在锁内全量重写文件（腾挪 20 项 = 20 次全量写盘，
        // 且 UI 线程 Recent() 抢同一把锁）。改为合并写：1.5 秒窗口内的多条合并成一次落盘。
        ScheduleFlush();
    }

    private void ScheduleFlush()
    {
        if (Interlocked.Exchange(ref _flushScheduled, 1) == 1) return;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500).ConfigureAwait(false);
                List<AuditEntry> snapshot;
                lock (_lock)
                {
                    if (_dirty == 0) return;
                    _dirty = 0;
                    snapshot = _entries.ToList();   // 锁内只拷贝，不在锁内做 IO
                }
                if (JsonFileStore.Save(_path, snapshot)) TouchSeenMarker();
            }
            catch (Exception ex) { Helpers.Diag.Record("audit:flush", ex); }
            finally { Interlocked.Exchange(ref _flushScheduled, 0); }
        });
    }

    /// <summary>
    /// 立即落盘（退出前调用，避免最后 1.5 秒的记录丢失）。
    /// </summary>
    public void Flush()
    {
        List<AuditEntry> snapshot;
        lock (_lock)
        {
            if (_dirty == 0) { _archive.Flush(); return; }
            _dirty = 0;
            snapshot = _entries.ToList();
        }
        if (JsonFileStore.Save(_path, snapshot)) TouchSeenMarker();
        _archive.Flush();
    }

    /// <summary>
    /// 写一条**基线条目**，让"这一天 MemPilot 什么都没做"也有据可查（v0.42.0）。
    ///
    /// ## 为什么需要
    /// 审计日志只在真正处置进程时才有内容。一个整天零动作的运行**不会产生任何文件**——
    /// 于是外部看过去，「MemPilot 认真跑了一天没动手」和「MemPilot 的账本被删了」
    /// 完全无法区分。2026-12-07 排查断网时就是卡在这里：我不能证明它零动作。
    ///
    /// 基线让每天的第一次运行至少留下一条自己的痕迹：
    /// 时间戳 + 版本 + 前台 PID + 进程总数。它没有处置语义，只证明"我在场且我干净"。
    ///
    /// 调用时机：UI 完成第一次枚举之后（此时才知道进程数）。重复调用不会刷屏——
    /// 同一天只写一条（按本地日期判断）。
    /// </summary>
    public void LogDailyBaseline(string version, int processCount)
    {
        var today = DateTime.Now.ToString("yyyyMMdd");
        lock (_lock)
        {
            // 已有今天的基线就不重复写（重启多次也只留一条/天）
            if (_entries.Any(e => e.Action == BaselineAction
                                  && e.TimestampUtc.ToLocalTime().ToString("yyyyMMdd") == today))
                return;
        }
        Log(new AuditEntry
        {
            Action = BaselineAction,
            Target = $"{version} / {processCount} 个进程",
            Level = "Baseline",
            Result = "会话基线：本次运行开始（不代表任何处置动作）",
            Code = "session.baseline",
            Details = "daily_baseline"
        });
    }

    /// <summary>基线条目的 Action 名（稳定标识，测试与统计按它过滤）。</summary>
    public const string BaselineAction = "SessionBaseline";

    /// <summary>侧车内容（v0.48.0）。旧版的空文件/ISO 时间戳视为 Bytes=0（只知道"曾经存在"）。</summary>
    private sealed class SeenMarker
    {
        public long Bytes { get; set; }
        public string Sha256 { get; set; } = "";
        public DateTime AtUtc { get; set; }
    }

    private SeenMarker? ReadSeenMarker()
    {
        try
        {
            if (!File.Exists(SeenMarkerPath)) return null;
            var text = File.ReadAllText(SeenMarkerPath).Trim();
            if (text.Length == 0) return new SeenMarker();
            if (text.StartsWith('{'))
                return JsonSerializer.Deserialize<SeenMarker>(text) ?? new SeenMarker();
            // v0.42.0 的旧格式：ISO 时间戳，只知道"曾经存在"
            return new SeenMarker { AtUtc = DateTime.TryParse(text, out var t) ? t : default };
        }
        catch { return new SeenMarker(); }
    }

    private static string Sha256Of(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }

    private void TouchSeenMarker()
    {
        try
        {
            var fi = new FileInfo(_path);
            if (!fi.Exists) return;
            File.WriteAllText(SeenMarkerPath, JsonSerializer.Serialize(new SeenMarker
            {
                Bytes = fi.Length,
                Sha256 = Sha256Of(_path),
                AtUtc = DateTime.UtcNow,
            }));
        }
        catch { }
    }
    public List<AuditEntry> Recent(int n = 500)
    {
        lock (_lock) return _entries.OrderByDescending(e => e.TimestampUtc).Take(n).ToList();
    }
    public int Count { get { lock (_lock) return _entries.Count; } }
}
