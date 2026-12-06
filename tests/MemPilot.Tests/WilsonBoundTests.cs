using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.38.0：误报率置信上界（学 download-guard §8.3 的统计纪律）。
///
/// 这个类的存在理由很具体：旧文档写"判红 6 个全部正确，零误报"。
/// "6 个全对"是事实，但"零误报"是统计幻觉——n=6 的 95% 上界约 39%。
/// 本测试把这个换算钉住，防止以后又有人把"样本内没看到"写成"零"。
/// </summary>
public class WilsonBoundTests
{
    [Theory]
    [InlineData(0, 6, 0.35, 0.42)]     // n=6 零误报：上界约 0.39
    [InlineData(0, 20, 0.10, 0.20)]
    [InlineData(0, 60, 0.03, 0.09)]
    [InlineData(0, 400, 0.005, 0.015)]
    public void ZeroFalsePositives_StillHasSubstantialUpperBound(int fp, int n, double low, double high)
    {
        var ub = WilsonBound.UpperBound(fp, n);

        // 核心断言：零误报时上界**不是 0**——这是本类存在的意义。
        Assert.True(ub > 0, $"n={n} 零误报的上界不应为 0");
        Assert.InRange(ub, low, high);
    }

    [Fact]
    public void UpperBound_DecreasesWithMoreSamples()
    {
        var small = WilsonBound.UpperBound(0, 10);
        var medium = WilsonBound.UpperBound(0, 100);
        var large = WilsonBound.UpperBound(0, 1000);

        Assert.True(small > medium, $"{small:F3} 应大于 {medium:F3}");
        Assert.True(medium > large, $"{medium:F3} 应大于 {large:F3}");
    }

    [Fact]
    public void UpperBound_GrowsWithMoreFalsePositives()
    {
        var none = WilsonBound.UpperBound(0, 100);
        var some = WilsonBound.UpperBound(10, 100);
        var many = WilsonBound.UpperBound(50, 100);

        Assert.True(none < some);
        Assert.True(some < many);
    }

    [Fact]
    public void RedTierMinSamples_Is400()
    {
        // DG §8.3 的硬门槛：宣称 ≤1% 需要 n≥384（取 400）。
        Assert.Equal(400, WilsonBound.RedTierMinSamples);
        Assert.Equal(60, WilsonBound.YellowTierMinSamples);
    }

    [Fact]
    public void At400Samples_ZeroFalsePositives_SupportsOnePercentClaim()
    {
        var ub = WilsonBound.UpperBound(0, WilsonBound.RedTierMinSamples);

        // 这才是能说"红级误报率 < 1%"的最小样本量。
        Assert.True(ub <= 0.01, $"n=400 的上界应 ≤1%，实际 {ub:P2}");
    }

    [Fact]
    public void At60Samples_ZeroFalsePositives_DoesNotSupportOnePercentClaim()
    {
        var ub = WilsonBound.UpperBound(0, WilsonBound.YellowTierMinSamples);

        Assert.True(ub > 0.01, $"n=60 不应支持 1% 的宣称，实际上界 {ub:P2}");
        // 精确上界约 6.0%（DG 文档的近似式 3.84/(n+3.84) 给出的也是 6.0%）。
        // DG 表里"≤5% 需 60"是近似取整；精确按要求约 73。
        Assert.True(ub <= 0.07, $"n=60 的上界应在 6% 量级，实际 {ub:P2}");
    }

    [Fact]
    public void ZeroSamples_ReturnsOne_RatherThanZero()
    {
        // 没有样本 = 什么都不知道。返回 0 会让"没测过"看起来像"完美"。
        Assert.Equal(1.0, WilsonBound.UpperBound(0, 0));
    }

    [Theory]
    [InlineData(-5, 10)]
    [InlineData(20, 10)]
    public void InvalidInputs_AreClamped(int fp, int n)
    {
        var ub = WilsonBound.UpperBound(fp, n);

        Assert.InRange(ub, 0.0, 1.0);
    }

    // ---------------- Describe：对外说法的契约 ----------------

    [Fact]
    public void Describe_WithSmallSample_SaysInsufficient()
    {
        var text = WilsonBound.Describe(falsePositives: 0, samples: 6, targetRate: 0.01);

        // 必须明确写"不足"，不能含蓄省略。
        Assert.Contains("不足以宣称", text);
        Assert.Contains("n=6", text);
    }

    [Fact]
    public void Describe_WithEnoughSamples_ConfirmsThreshold()
    {
        var text = WilsonBound.Describe(falsePositives: 0, samples: 400, targetRate: 0.01);

        Assert.Contains("满足", text);
        Assert.DoesNotContain("不足以", text);
    }

    [Fact]
    public void Describe_WithNoSamples_SaysNothingCanBeConcluded()
    {
        var text = WilsonBound.Describe(0, 0, 0.01);

        Assert.Contains("不能得出", text);
    }

    [Fact]
    public void MinimumSamplesForZeroFP_MatchesExactInversion()
    {
        // 精确反解：0 误报时 ub = z²/(n+z²)，解 n = z²/t - z²
        //   ≤1% → 约 382（DG 取整为 400）
        //   ≤5% → 约 73（DG 文档写 60 是近似取整，实际 60 的上界是 6.0%）
        var nForOne = WilsonBound.MinimumSamplesFor(0, 0.01);
        var nForFive = WilsonBound.MinimumSamplesFor(0, 0.05);

        Assert.InRange(nForOne, 375, 390);
        Assert.InRange(nForFive, 68, 80);

        // 反解出来的样本量必须真的达到目标上界——这是自洽性检查
        Assert.True(WilsonBound.UpperBound(0, nForOne) <= 0.01);
        Assert.True(WilsonBound.UpperBound(0, nForFive) <= 0.05);
    }

    [Fact]
    public void MinimumSamplesFor_WithAnyFalsePositive_IsUnreachable()
    {
        // 已经观测到误报时，"任意低的误报率"不可能达到——必须先修规则，不是加样本。
        Assert.Equal(int.MaxValue, WilsonBound.MinimumSamplesFor(1, 0.01));
    }
}
