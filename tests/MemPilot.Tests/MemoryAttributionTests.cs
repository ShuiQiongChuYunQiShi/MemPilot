using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.88.0（R23-19）：主页「今天内存为什么紧」归因（纯函数）。</summary>
public class MemoryAttributionTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public void Buckets_ByAvailablePercent()
    {
        // 16 GB 总内存：可用 30% → ok；20% → tight；10% → pressure；5% → critical
        Assert.Equal("ok", MemoryAttribution.Build(5 * Gb, 16 * Gb, null, null, 0, 0).Bucket);
        Assert.Equal("tight", MemoryAttribution.Build(3 * Gb, 16 * Gb, null, null, 0, 0).Bucket);
        Assert.Equal("pressure", MemoryAttribution.Build((long)(1.6 * Gb), 16 * Gb, null, null, 0, 0).Bucket);
        Assert.Equal("critical", MemoryAttribution.Build((long)(0.8 * Gb), 16 * Gb, null, null, 0, 0).Bucket);
    }

    [Fact]
    public void NoTotal_IsUnknown_NoData()
    {
        var a = MemoryAttribution.Build(0, 0, null, null, 0, 0);
        Assert.False(a.HasData);
        Assert.Equal("unknown", a.Bucket);
    }

    [Fact]
    public void TopShare_IsPercentOfUsed_NotOfTotal()
    {
        // 16 GB 总，4 GB 可用 → 已用 12 GB；最高行 6 GB → 50%
        var a = MemoryAttribution.Build(4 * Gb, 16 * Gb, "chrome", 6 * Gb, 5, 2);
        Assert.Equal(50, a.TopPercentOfUsed);
        Assert.Equal("chrome", a.TopName);
        Assert.Equal(5, a.DecisionsLast24h);
        Assert.Equal(2, a.CleanupDecisionsLast24h);
    }

    [Fact]
    public void TopShare_ZeroWhenNoTop()
    {
        var a = MemoryAttribution.Build(8 * Gb, 16 * Gb, null, null, 0, 0);
        Assert.Equal(0, a.TopPercentOfUsed);
    }
}
