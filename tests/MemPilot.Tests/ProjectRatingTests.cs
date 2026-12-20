using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.71.0 项目评级纯函数：阈值边界、未知/未运行、GPU 取最差、预算异常。</summary>
public class ProjectRatingTests
{
    private const double Mb = 1024 * 1024.0;

    [Fact]
    public void NotRunning_IsIdle()
    {
        var r = ProjectRating.Evaluate(running: false, null, 100, null, null);
        Assert.Equal(ProjectRatingLevel.Idle, r.Level);
        Assert.Null(r.MemoryRatio);
        Assert.Null(r.GpuRatio);
    }

    [Fact]
    public void RunningWithoutBudget_IsUnknown()
    {
        var r = ProjectRating.Evaluate(true, (long)(50 * Mb), null, null, null);
        Assert.Equal(ProjectRatingLevel.Unknown, r.Level);
        Assert.Null(r.MemoryRatio);
    }

    [Fact]
    public void RunningWithoutMemoryObservation_IsUnknown()
    {
        var r = ProjectRating.Evaluate(true, null, 100, null, null);
        Assert.Equal(ProjectRatingLevel.Unknown, r.Level);
    }

    [Theory]
    [InlineData(69, ProjectRatingLevel.Ok)]
    [InlineData(70, ProjectRatingLevel.High)]     // 边界：≥ 0.7 是 high
    [InlineData(99, ProjectRatingLevel.High)]
    [InlineData(100, ProjectRatingLevel.High)]    // 边界：恰好 1.0 仍是 high（over 要 > 1.0）
    [InlineData(101, ProjectRatingLevel.Over)]
    public void MemoryThresholds(int usedMb, ProjectRatingLevel expected)
    {
        var r = ProjectRating.Evaluate(true, usedMb * 1024 * 1024, 100, null, null);
        Assert.Equal(expected, r.Level);
        Assert.Equal(Math.Round(usedMb / 100.0, 4), r.MemoryRatio);
    }

    [Fact]
    public void GpuOver_WinsEvenWhenMemoryIsOk()
    {
        var r = ProjectRating.Evaluate(true, (long)(10 * Mb), 100, (long)(600 * Mb), 500);
        Assert.Equal(ProjectRatingLevel.Over, r.Level);
        Assert.Equal(0.1, r.MemoryRatio);
        Assert.Equal(1.2, r.GpuRatio);
    }

    [Fact]
    public void GpuHigh_WithUnknownMemoryBudget_GivesHighNotUnknown()
    {
        // 内存有观测但无预算=不可比；显存有预算且 0.8 → high（取最差）
        var r = ProjectRating.Evaluate(true, (long)(10 * Mb), null, (long)(80 * Mb), 100);
        Assert.Equal(ProjectRatingLevel.High, r.Level);
        Assert.Null(r.MemoryRatio);
        Assert.Equal(0.8, r.GpuRatio);
    }

    [Fact]
    public void NonPositiveBudget_IsNotComparable()
    {
        Assert.Equal(ProjectRatingLevel.Unknown,
            ProjectRating.Evaluate(true, 100, 0, null, null).Level);
        Assert.Equal(ProjectRatingLevel.Unknown,
            ProjectRating.Evaluate(true, 100, -5, null, null).Level);
    }
}
