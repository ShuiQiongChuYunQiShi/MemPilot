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

    public void AppendSession(SessionRecord record, DateTime? localNow = null)
        => AppendLine(SessionPathFor(DataDir, localNow ?? DateTime.Now), NodeJson.Serialize(record));

    public void AppendScopeSnapshot(SliceSnapshot snapshot, DateTime? localNow = null)
        => AppendLine(ScopeHistoryPathFor(DataDir, localNow ?? DateTime.Now), NodeJson.Serialize(snapshot));

    public void AppendPolicyEvent(PolicyEvent ev, DateTime? localNow = null)
        => AppendLine(PolicyHistoryPathFor(DataDir, localNow ?? DateTime.Now), NodeJson.Serialize(ev));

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
