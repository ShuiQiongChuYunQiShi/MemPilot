using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.74.0 跨项目总览聚合：总工作集/计数/over 项次、时间排序、空样本、
/// null 语义（不写 0 冒充）与单项目摘要（峰值/均值/最新/over 样本）。
/// </summary>
public class ProjectOverviewTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc);
    private const long Mb = 1024 * 1024;

    private static ProjectHistorySample S(DateTime t, params (string Id, string Rating, long? WsMb)[] items) => new()
    {
        T = t,
        Items = items.Select(x => new ProjectHistoryItem
        {
            P = x.Id,
            R = x.Rating,
            W = x.WsMb is { } w ? w * Mb : null,
            N = 1
        }).ToList()
    };

    [Fact]
    public void Build_NoSamples_ReturnsEmptyAndNullStats()
    {
        var r = ProjectOverview.Build(Array.Empty<ProjectHistorySample>());

        Assert.Empty(r.Points);
        Assert.Null(r.PeakBytes);
        Assert.Null(r.AvgBytes);
        Assert.Null(r.LatestBytes);
        Assert.Equal(0, r.Samples);
        Assert.Equal(0, r.OverEntries);
        Assert.Empty(r.Projects);
    }

    [Fact]
    public void Build_ItemsWithoutMemoryValues_KeepStatsNull_NotZero()
    {
        // v0.86.0（R-15）：有项目但所有 W 都不可读 = 未知；峰值/均值/最新值必须是 null。
        var samples = new[]
        {
            S(T0, ("A", "ok", null)),
            S(T0.AddMinutes(5), ("A", "over", null)),
        };

        var r = ProjectOverview.Build(samples);

        Assert.Equal(2, r.Points.Count);
        Assert.Null(r.PeakBytes);
        Assert.Null(r.AvgBytes);
        Assert.Null(r.LatestBytes);
        Assert.Equal(1, r.OverEntries);
    }

    [Fact]
    public void Build_AggregatesTotalsCountsOverAndPerProjectStats()
    {
        var samples = new[]
        {
            S(T0, ("A", "ok", 100), ("B", "high", 300)),
            S(T0.AddMinutes(5), ("A", "ok", 200), ("B", "over", 600)),
            S(T0.AddMinutes(10))   // 空样本：总工作集 0，仍计入时间轴与均值
        };

        var r = ProjectOverview.Build(samples);

        Assert.Equal(3, r.Points.Count);
        Assert.Equal(new[] { 400 * Mb, 800 * Mb, 0L }, r.Points.Select(p => p.TotalWorkingSetBytes).ToArray());
        Assert.Equal(new[] { 2, 2, 0 }, r.Points.Select(p => p.RunningCount).ToArray());
        Assert.Equal(new[] { 0, 1, 0 }, r.Points.Select(p => p.OverCount).ToArray());
        Assert.Equal(800 * Mb, r.PeakBytes);
        Assert.Equal(400 * Mb, r.AvgBytes);      // (400 + 800 + 0) / 3
        Assert.Equal(0L, r.LatestBytes);
        Assert.Equal(3, r.Samples);
        Assert.Equal(1, r.OverEntries);

        Assert.Equal(new[] { "B", "A" }, r.Projects.Select(p => p.Id).ToArray());   // 按峰值降序
        var b = r.Projects[0];
        Assert.Equal(600 * Mb, b.PeakBytes);
        Assert.Equal(450 * Mb, b.AvgBytes);      // (300 + 600) / 2（仅出现的样本）
        Assert.Equal(600 * Mb, b.LastBytes);
        Assert.Equal(2, b.Samples);
        Assert.Equal(1, b.OverSamples);

        var a = r.Projects[1];
        Assert.Equal(200 * Mb, a.PeakBytes);
        Assert.Equal(150 * Mb, a.AvgBytes);
        Assert.Equal(200 * Mb, a.LastBytes);
        Assert.Equal(2, a.Samples);
        Assert.Equal(0, a.OverSamples);
    }

    [Fact]
    public void Build_ProjectGapAndRecovery_KeepsLastSeenAndCountsOverPerSample()
    {
        var samples = new[]
        {
            S(T0, ("A", "over", 150), ("B", "ok", 10)),
            S(T0.AddMinutes(5), ("A", "ok", 250)),            // B 本样本缺席
            S(T0.AddMinutes(10), ("B", "over", 20)),          // A 本样本缺席
        };

        var r = ProjectOverview.Build(samples);

        Assert.Equal(2, r.OverEntries);
        var a = Assert.Single(r.Projects, p => p.Id == "A");
        Assert.Equal(250 * Mb, a.PeakBytes);
        Assert.Equal(200 * Mb, a.AvgBytes);
        Assert.Equal(250 * Mb, a.LastBytes);
        Assert.Equal(2, a.Samples);
        Assert.Equal(1, a.OverSamples);

        var b = Assert.Single(r.Projects, p => p.Id == "B");
        Assert.Equal(20 * Mb, b.PeakBytes);
        Assert.Equal(15 * Mb, b.AvgBytes);
        Assert.Equal(20 * Mb, b.LastBytes);
        Assert.Equal(2, b.Samples);
        Assert.Equal(1, b.OverSamples);
    }

    [Fact]
    public void Build_OverCountsPerPoint()
    {
        var r = ProjectOverview.Build(new[]
        {
            S(T0, ("A", "over", 100), ("B", "over", 200), ("C", "ok", 50))
        });

        var p = Assert.Single(r.Points);
        Assert.Equal(3, p.RunningCount);
        Assert.Equal(2, p.OverCount);
        Assert.Equal(350 * Mb, p.TotalWorkingSetBytes);
        Assert.Equal(2, r.OverEntries);
    }

    [Fact]
    public void Build_NullWorkingSet_IsNotFakedAsZero()
    {
        var samples = new[]
        {
            new ProjectHistorySample
            {
                T = T0,
                Items = { new ProjectHistoryItem { P = "X", R = "ok", W = null, N = 2 } }
            }
        };

        var r = ProjectOverview.Build(samples);

        var p = Assert.Single(r.Points);
        Assert.Equal(0L, p.TotalWorkingSetBytes);   // 样本存在的合计值
        Assert.Equal(1, p.RunningCount);
        var x = Assert.Single(r.Projects);
        Assert.Null(x.PeakBytes);
        Assert.Null(x.AvgBytes);
        Assert.Null(x.LastBytes);
        Assert.Equal(1, x.Samples);
    }

    [Fact]
    public void Build_UnsortedSamples_AreOrderedByTime()
    {
        var t1 = T0.AddMinutes(5);
        var t2 = T0.AddMinutes(10);
        var r = ProjectOverview.Build(new[]
        {
            S(t2, ("A", "ok", 30)),
            S(T0, ("A", "ok", 10)),
            S(t1, ("A", "ok", 20)),
        });

        Assert.Equal(new[] { T0, t1, t2 }, r.Points.Select(p => p.T).ToArray());
        Assert.Equal(10 * Mb, r.Points[0].TotalWorkingSetBytes);
        Assert.Equal(30 * Mb, r.LatestBytes);
        Assert.Equal(20 * Mb, r.AvgBytes);
    }
}
