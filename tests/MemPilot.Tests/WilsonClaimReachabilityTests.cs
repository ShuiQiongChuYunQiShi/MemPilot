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
        // 用户处置（正样本）真的进语料后，Labeled 大于否定数，上界才可能低于 1%。
        // 注：即便 2/600，Wilson 95% 上界仍约 10%——样本量门槛之外，误报计数才是硬约束。
        var fixedShape = new CorpusStats(Total: 600, UserRejected: 0, UserDisposed: 600, AutoRedUnconfirmed: 0);
        Assert.Equal(600, fixedShape.Labeled);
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
