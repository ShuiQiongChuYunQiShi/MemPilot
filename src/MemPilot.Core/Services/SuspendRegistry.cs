using System.Diagnostics;
using System.IO;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 挂起记录的负责人（v0.45.0）。恢复时按它分流，**不再从 Reason 文本推断**。
///
/// 缺陷链：v0.17 把重试说明追加进 Reason → v0.24 的孤儿恢复按 Reason 精确相等
/// → 8 个进程永久挂起（bf30cb6）。负责人是结构化字段，展示文案可以自由修改。
/// </summary>
public static class SuspendOwners
{
    /// <summary>由租约负责：租约结束/过期时归还。</summary>
    public const string Lease = "lease";
    /// <summary>用户手动挂起：不擅自恢复（可能是有意为之），但必须可见。</summary>
    public const string Manual = "manual";
    /// <summary>定时挂起：有到期时间，由到期检查负责。</summary>
    public const string Scheduled = "scheduled";
    /// <summary>优先级让出：低优先级项目为高优先级让路，有到期时间，到期自动恢复。</summary>
    public const string Priority = "priority";
    /// <summary>说不清来源的历史记录：不自动恢复，留审计。</summary>
    public const string Unknown = "unknown";

    /// <summary>
    /// 从旧字段推断负责人（只用于迁移没有 Owner 字段的旧 JSON）。
    /// 顺序有意：有到期承诺的最优先，其次才看 Reason 文本。
    /// </summary>
    public static string Infer(string? reason, DateTime? resumeAtUtc)
    {
        if (resumeAtUtc != null) return Scheduled;
        if (reason != null && reason.StartsWith(CleanupEngine.LeaseSuspendReason, StringComparison.Ordinal))
            return Lease;
        if (string.Equals(reason, "手动挂起", StringComparison.Ordinal)) return Manual;
        return Unknown;
    }
}

/// <summary>
/// Registry of processes this tool has suspended, so they can be resumed and are never
/// forgotten (a suspended process nobody remembers is a zombie holding its memory).
/// Persisted to suspended.json and re-validated on startup: a record only survives if a
/// process with the same (pid, startTime) is still running — PID reuse is never mistaken
/// for the original victim. StartTime is stored in UTC everywhere.
/// </summary>
public class SuspendRegistry
{
    private readonly string _path;
    private readonly Dictionary<int, SuspendRecord> _records = new();
    private readonly object _lock = new();

    public SuspendRegistry(string dataDir)
    {
        _path = Path.Combine(dataDir, "suspended.json");
        try { Directory.CreateDirectory(dataDir); } catch { }
        LoadAndValidate();
    }

    private void LoadAndValidate()
    {
        var list = JsonFileStore.Load<List<SuspendRecord>>(_path);

        // v0.42.0（P2）：**账本损坏不能静默当空**。
        //
        // JsonFileStore.Load 在文件损坏时吞异常返回 null（那是它的既定语义）。
        // 但在这里，"返回 null"被当成"没有挂起记录"——而真实情况可能是
        // **文件里有一批进程正被挂着，只是内容读不出来了**。
        // 那批进程会永久失联：UI 看不到、没有到期检查、没有孤儿恢复，连 ghost 日志都没有。
        //
        // 判据：文件存在但读不出内容 = 损坏。文件不存在 = 首次运行，正常。
        if (list == null)
        {
            if (File.Exists(_path))
                Diag.Record("suspend-registry:corrupt",
                    $"{_path} 存在但无法解析——账本可能已损坏，其中记录的挂起进程将无法自动恢复。"
                    + "请检查是否有 .bak 文件，或手动确认那些进程是否仍在运行。");
            return;
        }

        int dropped = 0;
        foreach (var rec in list)
        {
            // v0.45.0：旧账本没有 Owner 字段，加载时一次性迁移（幂等）。
            if (string.IsNullOrEmpty(rec.Owner))
                rec.Owner = SuspendOwners.Infer(rec.Reason, rec.ResumeAtUtc);
            if (IsRecordAlive(rec)) _records[rec.Pid] = rec;
            else
            {
                dropped++;
                // v0.41.0：**有到期承诺却恢复不了的记录，必须留证据**。
                //
                // 这种记录的含义是：我们曾经向用户/向自己承诺「到期会自动恢复它」，
                // 但现在连进程都找不到了（已退出，或 PID 被复用）。
                // 静默丢弃会让"为什么这个进程一直挂着"永远无从排查。
                //
                // 无到期时间的手动挂起不需要这条（用户自己知道他挂过）；
                // 有到期时间的才是"系统承诺过的事没做到"。
                if (rec.ResumeAtUtc != null)
                    Diag.Record("suspend-ghost",
                        $"{rec.Name} (PID {rec.Pid}) 应在 {rec.ResumeAtUtc:u} 恢复，但进程已不存在或 PID 已复用；挂起原因：{rec.Reason}");
            }
        }
        // v0.20.0（P1）：丢弃死记录后必须落盘——旧实现只清理内存，文件里永久残留幽灵记录
        // （实测 11-18 的两条记录挂了 5 天，内存/UI 都看不到，文件永远脏）。
        if (dropped > 0 && !Save())
            Diag.Record("suspend-registry:prune-save-failed",
                $"清掉 {dropped} 条死记录后落盘失败——文件里仍残留它们，下次启动会再清一次");
    }

    private static bool IsRecordAlive(SuspendRecord rec)
    {
        try
        {
            using var p = Process.GetProcessById(rec.Pid);
            return p.StartTime.ToUniversalTime() == rec.StartTime;
        }
        catch { return false; }
    }

    public void Add(int pid, DateTime startTime, string name, string reason,
        DateTime? resumeAtUtc = null, int retryCount = 0, string? owner = null)
    {
        lock (_lock)
        {
            _records[pid] = new SuspendRecord
            {
                Pid = pid,
                StartTime = startTime.ToUniversalTime(),  // normalize: Process.StartTime is local
                Name = name,
                Reason = reason,
                Owner = owner ?? SuspendOwners.Infer(reason, resumeAtUtc),
                ResumeAtUtc = resumeAtUtc?.ToUniversalTime(),
                // v0.42.0：重试次数单独记，**不改写 Reason**（改写会让孤儿恢复认不出来）
                RetryCount = retryCount,
            };
            if (!Save())
            {
                // v0.42.0：落盘失败必须留证据。进程此刻**已经处于挂起状态**，
                // 而记录只在内存里——崩溃/重启后它就是一个无人知晓的僵尸。
                Diag.Record("suspend-registry:save-failed",
                    $"{name} (PID {pid}) 的挂起记录未能落盘；进程已挂起，重启后将无法自动恢复");
            }
        }
    }

    /// <summary>
    /// 把一批挂起记录绑定到来源租约（v0.60.0）。按 (pid, startTime) 精确匹配，
    /// 只填空值、不覆盖已有归属。返回绑定条数。
    /// </summary>
    public int AssignLeaseId(IEnumerable<(int pid, DateTime startTime)> keys, string leaseId)
    {
        if (string.IsNullOrEmpty(leaseId)) return 0;
        int bound = 0;
        lock (_lock)
        {
            foreach (var (pid, startTime) in keys)
            {
                if (!_records.TryGetValue(pid, out var rec)) continue;
                if (rec.StartTime != startTime.ToUniversalTime()) continue;
                if (!string.IsNullOrEmpty(rec.LeaseId)) continue;
                rec.LeaseId = leaseId;
                bound++;
            }
            if (bound > 0) Save();
        }
        return bound;
    }

    /// <summary>
    /// 取出所有已到期的定时挂起记录并从账本移除（v0.15.0）。
    /// 调用方负责真正的恢复动作——本类不碰进程，只记账。
    /// </summary>
    public List<SuspendRecord> TakeExpired(DateTime nowUtc)
    {
        var due = new List<SuspendRecord>();
        lock (_lock)
        {
            foreach (var (pid, rec) in _records.ToList())
            {
                if (rec.ResumeAtUtc is { } at && at <= nowUtc)
                {
                    due.Add(rec);
                    _records.Remove(pid);
                }
            }
            if (due.Count > 0) Save();
        }
        return due;
    }

    public bool Remove(int pid)
    {
        lock (_lock)
        {
            if (!_records.Remove(pid)) return false;
            Save();
            return true;
        }
    }

    public bool IsSuspended(int pid)
    {
        lock (_lock) return _records.ContainsKey(pid);
    }

    /// <summary>Live records; drops entries whose process died or was restarted (start time differs).</summary>
    public List<SuspendRecord> LiveRecords()
    {
        var list = new List<SuspendRecord>();
        lock (_lock)
        {
            var dead = new List<int>();
            foreach (var (pid, rec) in _records)
            {
                if (IsRecordAlive(rec)) list.Add(rec);
                else dead.Add(pid);
            }
            if (dead.Count > 0)
            {
                foreach (var pid in dead) _records.Remove(pid);
                Save();
            }
        }
        return list;
    }

    public HashSet<int> SuspendedPids()
    {
        return LiveRecords().Select(r => r.Pid).ToHashSet();
    }

    /// <summary>
    /// 落盘。返回 false 表示**记录没能写入磁盘**——调用方必须区别对待（v0.42.0）。
    ///
    /// 旧实现是 `private void Save()`，把 JsonFileStore 的 bool 返回值整个丢掉。
    /// 于是"进程已挂起、但记录没落盘"这种状态完全不为人知，重启后变成无人恢复的僵尸。
    /// </summary>
    private bool Save() => JsonFileStore.Save(_path, _records.Values.ToList());
}
