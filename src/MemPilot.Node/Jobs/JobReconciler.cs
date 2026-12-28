using MemPilot.Node.Gpu;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Jobs;

/// <summary>
/// v0.96.0：daemon 侧的作业对账——非终态且已过宽限期、但 unit 已不在 <c>mempilot.slice</c> 的作业
/// （worker 异常死亡/未写终态，<c>--collect</c> 下 unit 已消失）标记为 <c>lost</c> 终态。
/// </summary>
internal static class JobReconciler
{
    public static List<JobRecord> ReconcileLost(SessionStore store, IEnumerable<string>? presentUnits,
        DateTime utcNow, int graceSeconds)
    {
        var present = new HashSet<string>(presentUnits ?? Array.Empty<string>(), StringComparer.Ordinal);
        var lost = new List<JobRecord>();
        var grace = Math.Max(0, graceSeconds);
        try { GpuLeaseStore.ExpireStale(store.DataDir, utcNow); } catch { }
        foreach (var job in store.ReadAllJobs())
        {
            if (JobStatus.IsTerminal(job.Status)) continue;
            var created = AsUtc(job.CreatedUtc);
            if ((AsUtc(utcNow) - created).TotalSeconds < grace) continue;
            if (present.Contains(job.Unit)) continue;
            job.Status = JobStatus.Lost;
            job.EndedUtc = AsUtc(utcNow);
            var start = job.StartedUtc is DateTime s ? AsUtc(s) : created;
            job.DurationMs = (long)Math.Max(0, (AsUtc(utcNow) - start).TotalMilliseconds);
            job.Error ??= "unit disappeared before a terminal record was written";
            if (store.TryAppendJob(job, utcNow.ToLocalTime()))
            {
                lost.Add(job);
                if (!string.IsNullOrWhiteSpace(job.GpuLeaseId))
                    GpuLeaseStore.Release(store.DataDir, job.GpuLeaseId, utcNow, "job_lost");
            }
        }
        return lost;
    }

    private static DateTime AsUtc(DateTime value)
        => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
}
