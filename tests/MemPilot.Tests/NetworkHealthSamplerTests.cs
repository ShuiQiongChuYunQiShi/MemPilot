using MemPilot.Helpers;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.44.0：网络采样器的真实 API 自洽性。
///
/// ## 为什么不 mock 系统调用
/// 这个采样器的价值就在于"真的从系统读到了数"。把 iphlpapi 和 ping mock 掉，
/// 测到的只是我自己写的假数据——真正会坏的地方（结构体布局错、端口字节序反、
/// 接口查询抛异常）全部测不到。
///
/// 所以这里只断言**在任何机器上都必须成立的性质**：
/// 不抛异常、数值在合法范围内、哨兵值语义正确。具体数值随机器变，不去断言。
/// </summary>
[Collection("diag-global")]
public class NetworkHealthSamplerTests
{
    public NetworkHealthSamplerTests() { Diag.Reset(); }

    // ================= 端口字节序（纯函数，可精确断言） =================

    [Theory]
    [InlineData(0x50C3u, 50000)]   // 50000 = 0xC350，表里是小端存放 → 0x50C3
    [InlineData(0xC350u, 20675)]   // 反过来：0xC350 → 0x50*256+0xC3 = 20675
    [InlineData(0x5000u, 80)]      // 80 = 0x0050，表里 → 0x5000
    [InlineData(0x0000u, 0)]       // 未绑定端点
    public void PortOf_SwapsNetworkByteOrder(uint raw, int expected)
    {
        // 这一条错了，整个端口池统计就是错的，而且错得很隐蔽
        //（数字看起来还挺像端口号的）。
        Assert.Equal(expected, NetworkHealthSampler.PortOf(raw));
    }

    // ================= 真实采样：必须不抛且自洽 =================

    [Fact]
    public void Sample_DoesNotThrow()
    {
        var f = new NetworkHealthSampler().Sample();
        Assert.NotNull(f);
    }

    [Fact]
    public void Sample_PortCountsAreWithinRange()
    {
        var f = new NetworkHealthSampler().Sample();

        Assert.InRange(f.TcpPorts, 0, NetworkHealthSampler.DynamicPortCount);
        Assert.InRange(f.UdpPorts, 0, NetworkHealthSampler.DynamicPortCount);
    }

    [Fact]
    public void Sample_GatewayRtt_UsesSentinelForUnknown()
    {
        // 契约：-1 = 超时/无法测量；绝不可能是别的负数
        var f = new NetworkHealthSampler().Sample();

        Assert.True(f.GwRttMs == -1 || f.GwRttMs >= 0,
            $"网关延迟只能是 -1（未知）或非负数，实际 {f.GwRttMs}");
    }

    [Fact]
    public void Sample_TcpStateCounts_AreCoherent()
    {
        var f = new NetworkHealthSampler().Sample();

        Assert.True(f.TcpTotal >= 0);
        Assert.True(f.TimeWait <= f.TcpTotal, "TIME_WAIT 是 TCP 连接的子集");
        Assert.True(f.Established <= f.TcpTotal, "ESTABLISHED 是 TCP 连接的子集");
    }

    [Fact]
    public void FirstSample_HasNoIncrements()
    {
        // 没有基线时增量必须是 0，不能拿系统累计值冒充增量
        var f = new NetworkHealthSampler().Sample();

        Assert.Equal(0, f.Retrans);
        Assert.Equal(0, f.SegSent);
        Assert.Equal(0, f.ConnFail);
        Assert.Equal(0, f.NicErrors);
        Assert.Equal(0, f.NicDiscards);
    }

    [Fact]
    public void SecondSample_IncrementsAreNonNegative()
    {
        var s = new NetworkHealthSampler();
        s.Sample();
        Thread.Sleep(200);
        var f = s.Sample();

        Assert.True(f.Retrans >= 0);
        Assert.True(f.SegSent >= 0);
        Assert.True(f.ConnFail >= 0);
        Assert.True(f.ConnReset >= 0);
        Assert.True(f.NicErrors >= 0);
        Assert.True(f.NicDiscards >= 0);
    }

    [Fact]
    public void RetransRate_IsZeroWhenNothingSent()
    {
        var f = new NetworkFrame { Retrans = 5, SegSent = 0 };
        Assert.Equal(0, f.RetransRate);
    }

    [Fact]
    public void ResetBaseline_MakesNextSampleFirstAgain()
    {
        var s = new NetworkHealthSampler();
        s.Sample();
        s.Sample();
        s.ResetBaseline();

        var f = s.Sample();
        Assert.Equal(0, f.Retrans);
    }

    [Fact]
    public void Sample_TopProcesses_HaveNamesAndCounts()
    {
        var f = new NetworkHealthSampler().Sample();

        Assert.All(f.Top, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.N));
            Assert.True(t.Tcp + t.Udp > 0);
        });
    }
}
