using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.53.0：语料闭环修复后，≤1% 的宣称在结构上才可能成立。
///
/// 旧闭环的缺陷：生产代码从不写 <c>UserDisposed</c>，于是
/// <c>Labeled == UserRejected</c>，Wilson 上界 <c>UpperBound(k, k)</c> 恒为 1.0，
/// <c>SupportsOnePercentClaim</c> 永远是 false —— 标定流程没有可执行的数据来源。
/// </summary>
public class WilsonClaimReachabilityTests
{
    [Fact]
    public void OldClosedLoop_CouldNeverSupportTheClaim()
    {
        // 分子分母相同的形态（只有否定样本、没有正样本）
        var oldShape = new CorpusStats(Total: 600, UserRejected: 600, UserDisposed: 0, AutoRedUnconfirmed: 0);
        Assert.False(oldShape.SupportsOnePercentClaim);
    }

    [Fact]
    public void FixedLoop_CanSupportTheClaim_WhenEnoughSamplesExist()
    {
        // v0.68.0：宣称分母改为"已独立复核的红级样本"（判红且被否定 + 判红且被确认）。
        // 旧断言用 600 条 UserDisposed 当分母，那是弱标签，不能支撑精度宣称。
        var fixedShape = new CorpusStats(Total: 600, UserRejected: 0, UserDisposed: 0,
            AutoRedUnconfirmed: 0, RejectedButRed: 0, ConfirmedTp: 600);
        Assert.Equal(600, fixedShape.ReviewedRedSamples);
        Assert.True(fixedShape.SupportsOnePercentClaim);
    }

    [Fact]
    public void StillRequiresTheSampleThreshold()
    {
        // 上界再低，样本量不够也不许宣称（n≥400）。
        var few = new CorpusStats(Total: 10, UserRejected: 0, UserDisposed: 10, AutoRedUnconfirmed: 0);
        Assert.False(few.SupportsOnePercentClaim);
    }
}
