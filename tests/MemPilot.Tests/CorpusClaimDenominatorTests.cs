using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// T08 / Q06 验收（2026-12-14 复盘）：
/// 宣称门槛用 Labeled（= 用户纠正 + 用户处置，**包含未判红的否定**）作分母、
/// RejectedButRed 作分子——400 条 Grade=Unknown 的否定样本即可让
/// SupportsOnePercentClaim 变 true，而真实"已复核红级"样本是 0。
///
/// 守卫：宣称必须只基于"已独立复核的红级样本"（红中误判 / 全部复核红级）。
/// 非红否定、未复核、只有处置都不能支撑精度宣称。
/// </summary>
public class CorpusClaimDenominatorTests
{
    [Fact]
    public void UnknownNegatives_DoNotSatisfyTheClaim()
    {
        // 400 条全是"判 Unknown 却被用户否定"：没有任何已复核的红级样本来支撑 1% 宣称。
        var stats = new CorpusStats(Total: 400, UserRejected: 400, UserDisposed: 0,
            AutoRedUnconfirmed: 0, RejectedButRed: 0, ConfirmedTp: 0);
        Assert.False(stats.SupportsOnePercentClaim,
            $"非红否定被当成了红级分母：n={stats.Total}, claim={stats.Describe()}");
    }

    [Fact]
    public void ReviewedRedSamples_WithZeroErrors_AllowTheClaim()
    {
        // 400 条已复核的红级样本、其中 0 条误判：这是支撑 ≤1% 宣称的唯一形态。
        var stats = new CorpusStats(Total: 400, UserRejected: 0, UserDisposed: 0,
            AutoRedUnconfirmed: 0, RejectedButRed: 0, ConfirmedTp: 400);
        Assert.True(stats.SupportsOnePercentClaim, stats.Describe());
    }

    [Fact]
    public void PartialReviewedRedSamples_DoNotAllowTheClaim()
    {
        var stats = new CorpusStats(Total: 399, UserRejected: 0, UserDisposed: 0,
            AutoRedUnconfirmed: 0, RejectedButRed: 0, ConfirmedTp: 399);
        Assert.False(stats.SupportsOnePercentClaim);
    }

    [Fact]
    public void EmptyCorpus_IsExplicitlyNotEstimated()
    {
        var stats = new CorpusStats(0, 0, 0, 0, 0, 0);
        Assert.False(stats.SupportsOnePercentClaim);
        Assert.Contains("不可估计", stats.Describe());
    }
}
