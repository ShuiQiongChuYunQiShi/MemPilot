using MemPilot.Node.Models;

namespace MemPilot.Node.Recording;

/// <summary>
/// v0.96.0：把一个 cgroup 采样点追加为时间线样本（<c>timelines-yyyyMMdd.jsonl</c>）。
/// run（kind=session）与 jobs exec worker（kind=job）共用；写失败吞掉，不影响运行。
/// </summary>
internal static class TimelineRecorder
{
    public static void TryAppend(SessionStore store, string id, string kind, ScopeStats? stats, DateTime? utcNow = null)
    {
        if (store == null || stats == null || string.IsNullOrWhiteSpace(id)) return;
        try
        {
            store.AppendTimeline(new TimelineSample
            {
                SchemaVersion = 1,
                Id = id,
                Kind = kind,
                T = utcNow ?? DateTime.UtcNow,
                MemoryBytes = stats.MemoryCurrentBytes,
                Pids = stats.PidsCurrent,
                CpuUsageUsec = stats.CpuUsageUsec
            });
        }
        catch { }
    }
}
