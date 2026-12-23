namespace MemPilot.Services;

/// <summary>跨项目总览的一个时间点（v0.74.0）：某个项目历史样本内所有运行中项目的合计。</summary>
public sealed record ProjectOverviewPoint(
    DateTime T,
    long TotalWorkingSetBytes,
    int RunningCount,
    int OverCount);

/// <summary>跨项目总览里的单项目摘要（v0.74.0）。不可用统计为 null，不写 0 冒充。</summary>
public sealed record ProjectUsageSummary(
    string Id,
    long? PeakBytes,
    long? AvgBytes,
    long? LastBytes,
    int Samples,
    int OverSamples);

/// <summary>跨项目总览结果（v0.74.0，纯计算、只读展示）。</summary>
public sealed record ProjectOverviewSnapshot(
    IReadOnlyList<ProjectOverviewPoint> Points,
    long? PeakBytes,
    long? AvgBytes,
    long? LatestBytes,
    int Samples,
    int OverEntries,
    IReadOnlyList<ProjectUsageSummary> Projects);

/// <summary>
/// 把项目占用历史样本聚合为跨项目总览（v0.74.0，纯函数）。
///
/// 口径：
/// - 每个样本产出一个 <see cref="ProjectOverviewPoint"/>（空样本也保留，总工作集 0）；
/// - 每条样本内的项目条目（只含运行中项目，来自 <see cref="ProjectHistoryRecorder"/>）：
///   RunningCount 为条目数（或 W 非空数？这里用条目数），OverCount/OverEntries 为评级 `over` 的条目数；
/// - 峰值/均值/最新为「每次样本的总工作集」；均值包含空样本；
/// - 单项目摘要只统计该项目出现的样本（Avg/Peak 仅用非 null 的 W；Last 为最后一次出现的 W）；
/// - 不读取清单/不联网/不写盘；项目名映射由调用方（UI）按清单补。
/// </summary>
public static class ProjectOverview
{
    public static ProjectOverviewSnapshot Build(IReadOnlyList<ProjectHistorySample>? samples)
    {
        var ordered = (samples ?? Array.Empty<ProjectHistorySample>())
            .Where(s => s != null)
            .Select(s => (Sample: s, T: Norm(s.T)))
            .OrderBy(x => x.T)
            .ToList();

        var points = new List<ProjectOverviewPoint>(ordered.Count);
        var acc = new Dictionary<string, Acc>(StringComparer.OrdinalIgnoreCase);
        int overEntries = 0;
        // v0.86.0（R-15）：只用真正观测到工作集的样本做峰值/均值/最新值；
        // 全部 W=null 时保持 null，不写 0（0 会被读成「真的一点没占」）。
        long? peak = null, sumKnown = 0;
        int knownCount = 0;
        long? latest = null;

        foreach (var (s, t) in ordered)
        {
            long total = 0;
            int running = 0, over = 0;
            bool hasItem = false, hasMemory = false;
            foreach (var it in s.Items)
            {
                if (string.IsNullOrWhiteSpace(it.P)) continue;
                running++;
                hasItem = true;
                bool isOver = string.Equals(it.R, "over", StringComparison.OrdinalIgnoreCase);
                if (isOver) { over++; overEntries++; }
                if (it.W is { } w && w > 0) { total += w; hasMemory = true; }

                var a = acc.TryGetValue(it.P, out var existing) ? existing : new Acc();
                a.Samples++;
                if (isOver) a.OverSamples++;
                if (it.W is { } ws)
                {
                    a.Sum += ws;
                    a.N++;
                    a.Peak = a.Peak is { } p ? Math.Max(p, ws) : ws;
                    a.Last = ws;
                }
                acc[it.P] = a;
            }

            points.Add(new ProjectOverviewPoint(t, total, running, over));
            // 空样本 = 确实没有运行项目（已知为 0）；有项目但 W 全为 null = 未知，不计入。
            if (hasMemory || !hasItem)
            {
                peak = peak is { } pk ? Math.Max(pk, total) : total;
                sumKnown += total;
                knownCount++;
                latest = total;
            }
        }

        int n = points.Count;
        long? peakOut = n > 0 ? peak : null;
        long? avgOut = knownCount > 0 ? (long)Math.Round((double)sumKnown!.Value / knownCount) : null;
        var projects = acc
            .Select(kv => new ProjectUsageSummary(
                kv.Key,
                kv.Value.Peak,
                kv.Value.N > 0 ? (long)Math.Round((double)kv.Value.Sum / kv.Value.N) : null,
                kv.Value.Last,
                kv.Value.Samples,
                kv.Value.OverSamples))
            .OrderByDescending(p => p.PeakBytes ?? -1)
            .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ProjectOverviewSnapshot(points, peakOut, avgOut, latest, n, overEntries, projects);
    }

    private static DateTime Norm(DateTime t)
        => t.Kind == DateTimeKind.Utc ? t : t.ToUniversalTime();

    private struct Acc
    {
        public int Samples;
        public int OverSamples;
        public int N;
        public long Sum;
        public long? Peak;
        public long? Last;
    }
}
