using System.Globalization;
using System.Text;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;

namespace MemPilot.Node.Recording;

internal sealed class SessionStore
{
    public string DataDir { get; }
    public string HistoryDir => Path.Combine(DataDir, "history");
    /// <summary>v0.95.0：JSONL 单文件大小轮转配置；daemon 热重载 node.json 时可直接更新。</summary>
    public JsonlRotation Rotation { get; set; } = JsonlRotation.Default;

    public SessionStore(string dataDir, JsonlRotation? rotation = null)
    {
        DataDir = dataDir;
        if (rotation != null) Rotation = rotation;
    }

    public static string SessionPathFor(string dataDir, DateTime localDate)
        => Path.Combine(dataDir, "sessions-" + localDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");

    public static string ScopeHistoryPathFor(string dataDir, DateTime localDate)
        => Path.Combine(dataDir, "history", "scopes-" + localDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");

    public static string PolicyHistoryPathFor(string dataDir, DateTime localDate)
        => Path.Combine(dataDir, "history", "policy-" + localDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");

    /// <summary>v0.96.0：后台作业账本 <c>jobs-yyyyMMdd.jsonl</c>（追加行、同 id 取最后一行）。</summary>
    public static string JobPathFor(string dataDir, DateTime localDate)
        => Path.Combine(dataDir, "jobs-" + localDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");

    /// <summary>v0.96.0：run/jobs 采样时间线 <c>timelines-yyyyMMdd.jsonl</c>。</summary>
    public static string TimelinePathFor(string dataDir, DateTime localDate)
        => Path.Combine(dataDir, "timelines-" + localDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");

    public static string JobLogsDirFor(string dataDir) => Path.Combine(dataDir, "logs", "jobs");

    /// <summary>作业 stdout/stderr 合并日志路径；id 必须通过 <see cref="IsValidJobId"/> 防路径遍历。</summary>
    public static string JobLogPathFor(string dataDir, string id)
        => Path.Combine(JobLogsDirFor(dataDir), id + ".log");

    /// <summary>id 只允许字母/数字开头，后接字母数字、下划线或连字符（≤64 字符）。</summary>
    public static bool IsValidJobId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) return false;
        if (!char.IsAsciiLetterOrDigit(id[0])) return false;
        foreach (var c in id)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-')) return false;
        return true;
    }

    public void AppendSession(SessionRecord record, DateTime? localNow = null)
        => AppendLine(SessionPathFor(DataDir, localNow ?? DateTime.Now), NodeJson.Serialize(record));

    public void AppendScopeSnapshot(SliceSnapshot snapshot, DateTime? localNow = null)
        => AppendLine(ScopeHistoryPathFor(DataDir, localNow ?? DateTime.Now), NodeJson.Serialize(snapshot));

    public void AppendPolicyEvent(PolicyEvent ev, DateTime? localNow = null)
        => AppendLine(PolicyHistoryPathFor(DataDir, localNow ?? DateTime.Now), NodeJson.Serialize(ev));

    public void AppendJob(JobRecord record, DateTime? localNow = null)
        => AppendLine(JobPathFor(DataDir, localNow ?? DateTime.Now), NodeJson.Serialize(record));

    public void AppendTimeline(TimelineSample sample, DateTime? localNow = null)
        => AppendLine(TimelinePathFor(DataDir, localNow ?? DateTime.Now), NodeJson.Serialize(sample));

    /// <summary>
    /// v0.96.0：追加一条作业记录，但**终态不可覆盖**——若该 id 的最新记录已是终态
    /// （succeeded/failed/canceled/timed_out/lost），本次写入被拒绝并返回 false。
    /// v0.103.0（D19）：检查与追加在同一把跨进程锁（jobs.lock）内完成——旧实现先 FindJob 再 AppendJob
    /// 无锁，worker 与 reconciler 可各自通过检查并写入互相覆盖的终态。
    /// </summary>
    public bool TryAppendJob(JobRecord record, DateTime? localNow = null)
    {
        if (record == null || !IsValidJobId(record.Id)) return false;
        Directory.CreateDirectory(DataDir);
        using var _ = AcquireJobLock();
        var existing = FindJob(record.Id);
        if (existing != null && JobStatus.IsTerminal(existing.Status)) return false;
        AppendJob(record, localNow);
        return true;
    }

    private FileStream AcquireJobLock()
    {
        var path = Path.Combine(DataDir, "jobs.lock");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(fs.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                    catch { }
                }
                return fs;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(25);
            }
        }
    }

    private void AppendLine(string path, string line)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var bytes = new UTF8Encoding(false).GetBytes(line + "\n");
        FileRotation.RotateIfNeeded(path, bytes.Length, Rotation);
        using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        // v0.86.0：会话/策略账本含 argv、cwd，保持仅本人可读（旧实现按 umask 可能是 0644）。
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(fs.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
            catch { }
        }
        fs.Write(bytes, 0, bytes.Length);
    }

    /// <summary>v0.95.0：读一个按日文件及其大小轮转文件（旧→新），坏行跳过。</summary>
    private static void ReadDayFiles(string path, Action<string> onLine)
    {
        foreach (var file in FileRotation.EnumerateWithRotations(path))
        {
            try
            {
                foreach (var raw in File.ReadLines(file)) onLine(raw);
            }
            catch { }
        }
    }

    public List<SessionRecord> ReadSessions(int days = 7, int limit = 50, DateTime? localToday = null)
    {
        var today = (localToday ?? DateTime.Now).Date;
        var list = new List<SessionRecord>();
        if (days < 1) days = 1;
        for (int i = 0; i < days; i++)
        {
            var path = SessionPathFor(DataDir, today.AddDays(-i));
            ReadDayFiles(path, raw =>
            {
                var rec = NodeJson.TryDeserialize<SessionRecord>(raw);
                if (rec != null) list.Add(rec);
            });
        }
        return list
            .OrderByDescending(s => s.StartUtc)
            .ThenByDescending(s => s.EndUtc)
            .Take(limit > 0 ? limit : int.MaxValue)
            .ToList();
    }

    /// <summary>读最近 N 小时内写入的 slice 快照（按时间升序，最多 limit 条）；坏行跳过。</summary>
    public List<SliceSnapshot> ReadRecentSnapshots(int hours = 1, int limit = 240, DateTime? localNow = null)
    {
        var now = localNow ?? DateTime.Now;
        var cutoffUtc = now.ToUniversalTime() - TimeSpan.FromHours(Math.Max(1, hours));
        var list = new List<SliceSnapshot>();
        var days = Math.Max(1, (now.Date - cutoffUtc.ToLocalTime().Date).Days + 1);
        for (int i = 0; i < days; i++)
        {
            var path = ScopeHistoryPathFor(DataDir, now.Date.AddDays(-i));
            ReadDayFiles(path, raw =>
            {
                var snap = NodeJson.TryDeserialize<SliceSnapshot>(raw);
                if (snap != null && snap.T.ToUniversalTime() >= cutoffUtc) list.Add(snap);
            });
        }
        return list.OrderBy(s => s.T).TakeLast(limit > 0 ? limit : int.MaxValue).ToList();
    }

    /// <summary>读最近 N 天的策略账本，按时间升序；坏行跳过。</summary>
    public List<PolicyEvent> ReadPolicyEvents(int days = 7, DateTime? localToday = null)
    {
        var today = (localToday ?? DateTime.Now).Date;
        var list = new List<PolicyEvent>();
        if (days < 1) days = 1;
        for (int i = 0; i < days; i++)
        {
            var path = PolicyHistoryPathFor(DataDir, today.AddDays(-i));
            ReadDayFiles(path, raw =>
            {
                var ev = NodeJson.TryDeserialize<PolicyEvent>(raw);
                if (ev != null) list.Add(ev);
            });
        }
        return list.OrderBy(e => e.T).ToList();
    }

    /// <summary>
    /// 读 history/ 下全部 policy-*.jsonl（按时间升序，坏行跳过）。
    /// v0.88.0（R23-05）：启动恢复用全量而不是固定 7 天窗口——超过 7 天的旧冻结
    /// 仍要能重建所有权与超时解冻，否则 maxFrozenMinutes 永久失效。
    /// </summary>
    public List<PolicyEvent> ReadAllPolicyEvents()
    {
        var list = new List<PolicyEvent>();
        try
        {
            if (!Directory.Exists(HistoryDir)) return list;
            // 只枚举基文件（policy-YYYYMMDD.jsonl），再各自合并 .1/.2 轮转文件（旧→新）。
            foreach (var path in Directory.EnumerateFiles(HistoryDir, "policy-*.jsonl"))
            {
                ReadDayFiles(path, raw =>
                {
                    var ev = NodeJson.TryDeserialize<PolicyEvent>(raw);
                    if (ev != null) list.Add(ev);
                });
            }
        }
        catch { }
        return list.OrderBy(e => e.T).ToList();
    }

    /// <summary>
    /// v0.96.0：读最近 N 天的作业，同一 id 取最后一行（后一天覆盖前一天），按创建时间倒序。
    /// 坏行跳过；<paramref name="status"/> 非空时只保留该状态。
    /// </summary>
    public List<JobRecord> ReadJobs(int days = 7, int limit = 50, DateTime? localToday = null, string? status = null)
    {
        var today = (localToday ?? DateTime.Now).Date;
        if (days < 1) days = 1;
        var byId = new Dictionary<string, JobRecord>(StringComparer.Ordinal);
        for (int i = days - 1; i >= 0; i--)
        {
            var path = JobPathFor(DataDir, today.AddDays(-i));
            ReadDayFiles(path, raw =>
            {
                var rec = NodeJson.TryDeserialize<JobRecord>(raw);
                if (rec != null && !string.IsNullOrWhiteSpace(rec.Id)) byId[rec.Id] = rec;
            });
        }
        IEnumerable<JobRecord> query = byId.Values;
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(j => string.Equals(j.Status, status.Trim(), StringComparison.Ordinal));
        return query
            .OrderByDescending(j => j.CreatedUtc)
            .ThenByDescending(j => j.Id, StringComparer.Ordinal)
            .Take(limit > 0 ? limit : int.MaxValue)
            .ToList();
    }

    /// <summary>v0.96.0：扫描全部 jobs-*.jsonl（旧→新、同 id 取最后一行），用于 reconcile 与按 id 查找。</summary>
    public List<JobRecord> ReadAllJobs()
    {
        var byId = new Dictionary<string, JobRecord>(StringComparer.Ordinal);
        try
        {
            if (!Directory.Exists(DataDir)) return new List<JobRecord>();
            var files = Directory.EnumerateFiles(DataDir, "jobs-*.jsonl")
                .OrderBy(p => p, StringComparer.Ordinal).ToList();
            foreach (var path in files)
                ReadDayFiles(path, raw =>
                {
                    var rec = NodeJson.TryDeserialize<JobRecord>(raw);
                    if (rec != null && !string.IsNullOrWhiteSpace(rec.Id)) byId[rec.Id] = rec;
                });
        }
        catch { }
        return byId.Values.OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>v0.96.0：按 id 找最新作业记录（跨日/跨轮转文件）；不存在返回 null。</summary>
    public JobRecord? FindJob(string id)
    {
        if (!IsValidJobId(id)) return null;
        JobRecord? found = null;
        try
        {
            if (!Directory.Exists(DataDir)) return null;
            var files = Directory.EnumerateFiles(DataDir, "jobs-*.jsonl")
                .OrderBy(p => p, StringComparer.Ordinal).ToList();
            foreach (var path in files)
                ReadDayFiles(path, raw =>
                {
                    var rec = NodeJson.TryDeserialize<JobRecord>(raw);
                    if (rec != null && string.Equals(rec.Id, id, StringComparison.Ordinal)) found = rec;
                });
        }
        catch { }
        return found;
    }

    /// <summary>v0.96.0：按 id 找 run 会话记录（供 replay 回落）；不存在返回 null。</summary>
    public SessionRecord? FindSessionById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        SessionRecord? found = null;
        try
        {
            if (!Directory.Exists(DataDir)) return null;
            var files = Directory.EnumerateFiles(DataDir, "sessions-*.jsonl")
                .OrderBy(p => p, StringComparer.Ordinal).ToList();
            foreach (var path in files)
                ReadDayFiles(path, raw =>
                {
                    var rec = NodeJson.TryDeserialize<SessionRecord>(raw);
                    if (rec != null && string.Equals(rec.Id, id, StringComparison.Ordinal)) found = rec;
                });
        }
        catch { }
        return found;
    }

    /// <summary>
    /// v0.96.0：读某 id 的采样时间线（本地日期范围，旧→新）；<paramref name="limit"/> &gt; 0 时保留最后 N 条。
    /// </summary>
    public List<TimelineSample> ReadTimeline(string id, DateTime fromLocalDate, DateTime toLocalDate, int limit = 0)
    {
        var list = new List<TimelineSample>();
        if (string.IsNullOrWhiteSpace(id)) return list;
        var from = fromLocalDate.Date;
        var to = toLocalDate.Date;
        if (to < from) { var t = from; from = to; to = t; }
        var span = (int)(to - from).TotalDays;
        if (span > 3660) { from = to.AddDays(-3660); span = 3660; }
        for (int i = span; i >= 0; i--)
        {
            var path = TimelinePathFor(DataDir, from.AddDays(i));
            ReadDayFiles(path, raw =>
            {
                var s = NodeJson.TryDeserialize<TimelineSample>(raw);
                if (s != null && string.Equals(s.Id, id, StringComparison.Ordinal)) list.Add(s);
            });
        }
        var ordered = list.OrderBy(s => s.T).ToList();
        if (limit > 0 && ordered.Count > limit)
            ordered = ordered.Skip(ordered.Count - limit).ToList();
        return ordered;
    }

    public int PruneJobs(int retentionDays, DateTime? localToday = null)
        => PruneDaily(DataDir, "jobs", retentionDays, localToday);

    public int PruneTimelines(int retentionDays, DateTime? localToday = null)
        => PruneDaily(DataDir, "timelines", retentionDays, localToday);

    /// <summary>v0.96.0：删除 retentionDays 之前修改的作业日志（含轮转文件）；按 mtime 判断。</summary>
    public int PruneJobLogs(int retentionDays, DateTime? localToday = null)
    {
        int removed = 0;
        try
        {
            var dir = JobLogsDirFor(DataDir);
            if (!Directory.Exists(dir)) return 0;
            var cutoffUtc = (localToday ?? DateTime.Now).Date.AddDays(-Math.Max(0, retentionDays)).ToUniversalTime();
            foreach (var file in Directory.GetFiles(dir))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                    {
                        File.Delete(file);
                        removed++;
                    }
                }
                catch { }
            }
        }
        catch { }
        return removed;
    }

    public int PruneSessions(int retentionDays, DateTime? localToday = null)
        => PruneDaily(DataDir, "sessions", retentionDays, localToday);

    public int PruneScopeHistory(int retentionDays, DateTime? localToday = null)
        => PruneDaily(HistoryDir, "scopes", retentionDays, localToday);

    public int PrunePolicyHistory(int retentionDays, DateTime? localToday = null)
        => PruneDaily(HistoryDir, "policy", retentionDays, localToday);

    internal static int PruneDaily(string dir, string prefix, int retentionDays, DateTime? localToday = null)
    {
        int removed = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            var cutoff = (localToday ?? DateTime.Now).Date.AddDays(-Math.Max(0, retentionDays));
            // v0.95.0：同时匹配大小轮转文件（前缀-YYYYMMDD.jsonl.N）。
            foreach (var file in Directory.GetFiles(dir, prefix + "-*.jsonl*"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (name.Length <= prefix.Length + 1) continue;
                var dayPart = name[(prefix.Length + 1)..];
                var dot = dayPart.IndexOf(".jsonl", StringComparison.Ordinal);
                if (dot >= 0) dayPart = dayPart[..dot];
                if (dayPart.Length != 8 ||
                    !DateTime.TryParseExact(dayPart, "yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var day))
                    continue;
                if (day.Date < cutoff)
                {
                    File.Delete(file);
                    removed++;
                }
            }
        }
        catch { }
        return removed;
    }
}

internal sealed class SessionAggregator
{
    private long _sumCurrent;
    private int _samplesWithCurrent;

    public int SampleCount { get; private set; }
    public long? PeakMemoryBytes { get; private set; }
    public long? PeakPids { get; private set; }
    public long? CpuUsageUsec { get; private set; }
    public long? CpuThrottledUsec { get; private set; }
    public long? OomKills { get; private set; }
    public long? MemoryMaxEvents { get; private set; }

    public long? AvgMemoryBytes => _samplesWithCurrent > 0 ? _sumCurrent / _samplesWithCurrent : null;

    public void Observe(ScopeStats? stats)
    {
        if (stats == null) return;
        SampleCount++;
        var memPeak = stats.MemoryPeakBytes ?? stats.MemoryCurrentBytes;
        if (memPeak is long pk) PeakMemoryBytes = PeakMemoryBytes is long old ? Math.Max(old, pk) : pk;
        if (stats.MemoryCurrentBytes is long cur)
        {
            _sumCurrent += cur;
            _samplesWithCurrent++;
        }
        var pids = stats.PidsPeak ?? stats.PidsCurrent;
        if (pids is long p) PeakPids = PeakPids is long oldP ? Math.Max(oldP, p) : p;
        if (stats.CpuUsageUsec is long cpu) CpuUsageUsec = CpuUsageUsec is long oldC ? Math.Max(oldC, cpu) : cpu;
        if (stats.CpuThrottledUsec is long thr) CpuThrottledUsec = CpuThrottledUsec is long oldT ? Math.Max(oldT, thr) : thr;
        if (stats.OomKills is long oom) OomKills = OomKills is long oldO ? Math.Max(oldO, oom) : oom;
        if (stats.MemoryMaxEvents is long mev) MemoryMaxEvents = MemoryMaxEvents is long oldM ? Math.Max(oldM, mev) : mev;
    }
}

internal static class DaemonRunner
{
    public static SliceSnapshot? SampleOnce(CgroupV2 cgroup, SessionStore store, DateTime utcNow, DateTime localNow)
    {
        if (!cgroup.TryGetSliceDir(out var sliceDir)) return null;
        if (!Directory.Exists(sliceDir)) return null;
        var (cur, peak) = cgroup.ReadSliceMemory();
        var snap = new SliceSnapshot
        {
            SchemaVersion = 1,
            T = utcNow,
            SliceMemoryCurrentBytes = cur,
            SliceMemoryPeakBytes = peak,
            Scopes = cgroup.ReadScopes()
        };
        store.AppendScopeSnapshot(snap, localNow);
        return snap;
    }
}
