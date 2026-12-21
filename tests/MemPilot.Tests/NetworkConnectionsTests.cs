using MemPilot.Helpers;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.77.0：连接表快照（IPv4 TCP + UDP）。真实 API 只断言在任何机器上都成立的性质，
/// 结构映射用构造的 MIB 行精确断言；端口字节序复用 NetworkHealthSampler.PortOf 的既有测试。
/// </summary>
[Collection("diag-global")]
public class NetworkConnectionsTests
{
    public NetworkConnectionsTests() { Diag.Reset(); }

    [Fact]
    public void Snapshot_NeverThrows_AndEntriesAreWellFormed()
    {
        var conns = NetworkConnections.Snapshot();
        Assert.NotNull(conns);
        foreach (var c in conns)
        {
            Assert.True(c.Protocol is "tcp" or "udp", $"unexpected protocol: {c.Protocol}");
            Assert.InRange(c.LocalPort, 0, 65535);
            Assert.InRange(c.Pid, 0, int.MaxValue);
            Assert.False(string.IsNullOrWhiteSpace(c.LocalAddress));
            if (c.Protocol == "udp")
            {
                Assert.Null(c.RemoteAddress);
                Assert.Null(c.RemotePort);
                Assert.Equal(0, c.State);
            }
            else if (c.RemotePort is { } rp)
            {
                Assert.InRange(rp, 0, 65535);
                Assert.False(string.IsNullOrWhiteSpace(c.RemoteAddress));
            }
        }
    }

    [Fact]
    public void FromTcpRow_MapsEndpointsStateAndPid()
    {
        var row = new NativeMethods.MIB_TCPROW_OWNER_PID
        {
            dwState = 5,
            dwLocalAddr = 0x0100007Fu,   // 127.0.0.1（内存字节序 7F 00 00 01）
            dwLocalPort = 0x5000u,       // 80
            dwRemoteAddr = 0x04030201u,  // 1.2.3.4
            dwRemotePort = 0x50C3u,      // 表内原始值 0x50C3 → PortOf 换字节后 = 50000
            dwOwningPid = 4321,
        };

        var e = NetworkConnections.FromTcpRow(row);

        Assert.Equal("tcp", e.Protocol);
        Assert.Equal(5, e.State);
        Assert.Equal("127.0.0.1", e.LocalAddress);
        Assert.Equal(80, e.LocalPort);
        Assert.Equal("1.2.3.4", e.RemoteAddress);
        Assert.Equal(50000, e.RemotePort);
        Assert.Equal(4321, e.Pid);
    }

    [Fact]
    public void FromUdpRow_HasLocalEndpointOnly()
    {
        var row = new NativeMethods.MIB_UDPROW_OWNER_PID
        {
            dwLocalAddr = 0,
            dwLocalPort = 0x3500u,       // 53
            dwOwningPid = 999,
        };

        var e = NetworkConnections.FromUdpRow(row);

        Assert.Equal("udp", e.Protocol);
        Assert.Equal(0, e.State);
        Assert.Equal("0.0.0.0", e.LocalAddress);
        Assert.Equal(53, e.LocalPort);
        Assert.Null(e.RemoteAddress);
        Assert.Null(e.RemotePort);
        Assert.Equal(999, e.Pid);
    }

    [Theory]
    [InlineData(0x0100007Fu, "127.0.0.1")]
    [InlineData(0x00000000u, "0.0.0.0")]
    [InlineData(0x08080808u, "8.8.8.8")]
    public void Ipv4Of_FormatsNetworkByteOrder(uint raw, string expected)
        => Assert.Equal(expected, NetworkConnections.Ipv4Of(raw));
}
