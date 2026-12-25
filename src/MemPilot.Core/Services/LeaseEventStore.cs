using System.IO;
using System.Text;
using System.Text.Json;

namespace MemPilot.Services;

/// <summary>
/// 租约事件持久化（v0.94.0）：`%APPDATA%\MemPilot\lease-events.jsonl`，每行一条生命周期事件。
///
/// 约束：
/// - 构造只读、不创建目录/文件（默认关闭租约 API 时不产生副作用）；
/// - Append 才创建目录/文件；seq 持久化接续（重启从最大 seq + 1 继续）；
/// - 保留 7 天 / 最多 2000 条；超限/坏行在下一次 Append 时重写；
/// - 坏行/读写失败 fail-soft（写 Diag，不阻断租约生命周期）；
/// - 事件含 requester/项目/taskId/挂起数，不含令牌、可执行路径、命令行。
/// </summary>
public sealed class LeaseEventStore
{
    public const int SchemaVersion = 1;
    public const int MaxEntries = 2000;
    public const int RetentionDays = 7;

    private static readonly JsonSerializerOptions LineJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _path;
    private readonly object _lock = new();
    private readonly List<LeaseEventEntry> _entries = new();
    private long _nextSeq = 1;
    private bool _needsRewrite;

    /// <summary>节点标识（默认 machineName；跨机聚合时用于区分来源）。</summary>
    public string NodeId { get; set; } = Environment.MachineName;
    /// <summary>节点版本（默认当前程序版本）。</summary>
    public string? NodeVersion { get; set; } = UpdateService.CurrentVersion;

    public string FilePath => _path;

    public LeaseEventStore(string dataDir)
    {
        _path = Path.Combine(dataDir ?? "", "lease-events.jsonl");
        Load();
    }

    public int Count
    {
        get { lock (_lock) return _entries.Count; }
    }

    /// <summary>最新 seq（空库为 0）。</summary>
    public long LatestSeq
    {
        get { lock (_lock) return _entries.Count == 0 ? 0 : _entries[^1].Seq; }
    }

    /// <summary>最早保留的 seq（空库为 0）。</summary>
    public long EarliestSeq
    {
        get { lock (_lock) return _entries.Count == 0 ? 0 : _entries[0].Seq; }
    }

    public string LatestCursor => LeaseEvents.CursorOf(LatestSeq);
    public string EarliestCursor => LeaseEvents.CursorOf(EarliestSeq);

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var valid = new List<LeaseEventEntry>();
            int nonEmpty = 0;
            long maxSeq = 0;
            foreach (var raw in File.ReadAllLines(_path, Encoding.UTF8))
            {
                var line = raw?.Trim() ?? "";
                if (line.Length == 0) continue;
                nonEmpty++;
                try
                {
                    var entry = JsonSerializer.Deserialize<LeaseEventEntry>(line, LineJson);
                    if (entry == null) continue;
                    if (entry.Seq > maxSeq) maxSeq = entry.Seq;
                    valid.Add(entry);
                }
                catch { /* 坏行容忍：跳过 */ }
            }
            valid.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            _entries.AddRange(valid);
            _nextSeq = Math.Max(1, maxSeq + 1);
            int before = _entries.Count;
            TrimLocked(DateTime.UtcNow);
            _needsRewrite = nonEmpty != valid.Count || _entries.Count != before;
        }
        catch (Exception ex)
        {
            try { Helpers.Diag.Record("lease:events-load", ex); } catch { }
        }
    }

    private void TrimLocked(DateTime nowUtc)
    {
        var cutoff = nowUtc.ToUniversalTime().AddDays(-RetentionDays);
        _entries.RemoveAll(e => e != null && e.TimeUtc != default
            && e.TimeUtc.ToUniversalTime() < cutoff);
        if (_entries.Count > MaxEntries)
        {
            _entries.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            _entries.RemoveRange(0, _entries.Count - MaxEntries);
            _needsRewrite = true;
        }
    }

    /// <summary>
    /// 追加一条事件：补齐 seq/cursor/time/node；已过期（早于保留期）返回 null 并忽略；
    /// 写失败 fail-soft（条目仍留在内存并返回已赋 seq 的条目）。
    /// </summary>
    public LeaseEventEntry? Append(LeaseEventEntry? entry, DateTime? nowUtc = null)
    {
        if (entry == null) return null;
        var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
        lock (_lock)
        {
            entry.TimeUtc = entry.TimeUtc == default ? now : entry.TimeUtc.ToUniversalTime();
            if (entry.TimeUtc < now.AddDays(-RetentionDays)) return null;   // 已过期
            entry.SchemaVersion = SchemaVersion;
            entry.Seq = _nextSeq++;
            entry.Cursor = LeaseEvents.CursorOf(entry.Seq);
            entry.Entity ??= new LeaseEventEntity();
            if (string.IsNullOrEmpty(entry.Entity.Id))
                entry.Entity.Id = entry.LeaseId ?? entry.TaskId ?? entry.Requester ?? "";
            entry.Node ??= new LeaseEventNode { Id = NodeId ?? "", Version = NodeVersion };
            _entries.Add(entry);
            int before = _entries.Count;
            TrimLocked(now);
            bool trimmed = _entries.Count < before || _needsRewrite;
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (trimmed)
                {
                    RewriteLocked();
                    _needsRewrite = false;
                }
                else
                {
                    File.AppendAllText(_path, JsonSerializer.Serialize(entry, LineJson) + "\n", new UTF8Encoding(false));
                }
            }
            catch (Exception ex)
            {
                _needsRewrite = true;
                try { Helpers.Diag.Record("lease:events-write", ex); } catch { }
            }
            return entry;
        }
    }

    private void RewriteLocked()
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        foreach (var e in _entries)
            sb.Append(JsonSerializer.Serialize(e, LineJson)).Append('\n');
        var tmp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, _path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static HashSet<string>? NormalizeTypes(IEnumerable<string>? types)
    {
        if (types == null) return null;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in types)
            if (!string.IsNullOrWhiteSpace(t)) set.Add(t.Trim());
        return set.Count == 0 ? null : set;
    }

    private static bool Matches(LeaseEventEntry e, HashSet<string>? filter)
        => filter == null || filter.Contains(e.Type);

    /// <summary>查询 seq &gt; afterSeq 的事件（升序，最多 limit 条；可按类型过滤）。</summary>
    public IReadOnlyList<LeaseEventEntry> Query(long afterSeq, int limit = 100, IEnumerable<string>? types = null)
    {
        if (limit <= 0) limit = 100;
        if (limit > MaxEntries) limit = MaxEntries;
        var filter = NormalizeTypes(types);
        lock (_lock)
        {
            return _entries
                .Where(e => e != null && e.Seq > afterSeq && Matches(e, filter))
                .OrderBy(e => e.Seq)
                .Take(limit)
                .ToList();
        }
    }

    /// <summary>最近 limit 条事件（升序，最多 limit 条；可按类型过滤）。</summary>
    public IReadOnlyList<LeaseEventEntry> QueryRecent(int limit = 100, IEnumerable<string>? types = null)
    {
        if (limit <= 0) limit = 100;
        if (limit > MaxEntries) limit = MaxEntries;
        var filter = NormalizeTypes(types);
        lock (_lock)
        {
            var list = _entries
                .Where(e => e != null && Matches(e, filter))
                .OrderBy(e => e.Seq)
                .ToList();
            if (list.Count > limit) list = list.Skip(list.Count - limit).ToList();
            return list;
        }
    }

    /// <summary>
    /// 游标是否已过期：请求的 after 早于最早保留的 seq - 1（中间有事件被裁剪）。
    /// 空库返回 false（没有可丢失的事件）。
    /// </summary>
    public bool CursorExpired(long afterSeq)
    {
        lock (_lock)
        {
            if (_entries.Count == 0) return false;
            return afterSeq < _entries[0].Seq - 1;
        }
    }
}
