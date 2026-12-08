using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.44.0：网络异常判定的边界。
///
/// ## 为什么这个功能需要测试而不是"看着对就行"
/// 判定逻辑决定的不是「要不要清理某个进程」，而是「要不要把几十秒的现场数据留下来」。
/// 漏报 = 下次断连仍然没有数据；误报 = 每 15 秒一个假异常，用户学会无视它。
/// 两边都会让这个功能失去价值，所以每条判据都要钉住**刚好到阈值**与**差一点**。
///
/// ## 无数据不误报
/// ICMP 可能被防火墙拦。那时 ping 全超时，若当成丢包，每天都会误报。
/// 这是本文件里最容易被忽略、也最容易在真实机器上踩到的一条。
/// </summary>
public class NetworkIncidentDetectorTests
{
    private static NetworkFrame F(
        int tcpPorts = 100, int udpPorts = 100, int gwRtt = 1, bool netUp = true,
        long retrans = 0, long segSent = 1000, long nicErr = 0, long nicDisc = 0)
        => new()
        {
            T = new DateTime(2026, 12, 8, 15, 0, 0),
            TcpPorts = tcpPorts,
            UdpPorts = udpPorts,
            GwRttMs = gwRtt,
            NetUp = netUp,
            Retrans = retrans,
            SegSent = segSent,
            NicErrors = nicErr,
            NicDiscards = nicDisc,
        };

    private static NetworkIncident? Detect(NetworkFrame f, NetworkDetectorState state)
        => NetworkIncidentDetector.Detect(f, state);

    // ================= 正常帧不误报 =================

    [Fact]
    public void HealthyFrame_ProducesNoIncident()
    {
        var state = new NetworkDetectorState();
        Assert.Null(Detect(F(), state));
    }

    [Fact]
    public void RepeatedHealthyFrames_StayQuiet()
    {
        var state = new NetworkDetectorState();
        for (int i = 0; i < 50; i++)
            Assert.Null(Detect(F(), state));
    }

    // ================= ① 端口池（边界） =================

    [Fact]
    public void PortPool_JustBelowThreshold_IsQuiet()
    {
        // 16384 × 0.95 = 15564.8 → 15564 是 94.99%，不该报
        var state = new NetworkDetectorState();
        Assert.Null(Detect(F(tcpPorts: 15564, udpPorts: 0), state));
    }

    [Fact]
    public void PortPool_AtThreshold_Reports()
    {
        // 15565 / 16384 = 95.003% → 报
        var state = new NetworkDetectorState();
        var i = Detect(F(tcpPorts: 15565, udpPorts: 0), state);
        Assert.NotNull(i);
        Assert.Contains(NetworkIncidentDetector.CodePortTcp, i!.Codes);
    }

    [Fact]
    public void UdpPortPool_IsJudgedSeparately()
    {
        // 游戏流量几乎全是 UDP，只判 TCP 会完全瞎
        var state = new NetworkDetectorState();
        var i = Detect(F(tcpPorts: 0, udpPorts: 16000), state);
        Assert.NotNull(i);
        Assert.Contains(NetworkIncidentDetector.CodePortUdp, i!.Codes);
        Assert.DoesNotContain(NetworkIncidentDetector.CodePortTcp, i.Codes);
    }

    // ================= ② 网关连续超时 =================

    [Fact]
    public void GatewayTimeout_NeedsThreeConsecutive()
    {
        var state = new NetworkDetectorState();
        // 系统报告网络不可用，且 ping 超时 → 真丢
        Assert.Null(Detect(F(gwRtt: -1, netUp: false), state));   // 1
        Assert.Null(Detect(F(gwRtt: -1, netUp: false), state));   // 2
        var third = Detect(F(gwRtt: -1, netUp: false), state);    // 3
        Assert.NotNull(third);
        Assert.Contains(NetworkIncidentDetector.CodeGatewayUnreachable, third!.Codes);
    }

    [Fact]
    public void GatewayTimeout_ResetsOnSuccess()
    {
        var state = new NetworkDetectorState();
        Detect(F(gwRtt: -1, netUp: false), state);
        Detect(F(gwRtt: -1, netUp: false), state);
        Assert.Equal(2, state.GatewayTimeoutStreak);

        Detect(F(gwRtt: 1), state);                                // 通了，清零
        Assert.Equal(0, state.GatewayTimeoutStreak);

        Detect(F(gwRtt: -1, netUp: false), state);                 // 又只是第 1 次
        Assert.Equal(1, state.GatewayTimeoutStreak);
    }

    [Fact]
    public void GatewayTimeout_WhileNetUp_IsReportedAsIcmpBlocked_NotUnreachable()
    {
        // **关键**：ping 超时但系统说网络可用 → 多半是 ICMP 被防火墙拦。
        // 报成"网关不可达"会每天误报一次。
        var state = new NetworkDetectorState();
        NetworkIncident? last = null;
        for (int i = 0; i < 3; i++) last = Detect(F(gwRtt: -1, netUp: true), state);

        Assert.NotNull(last);
        Assert.Contains(NetworkIncidentDetector.CodeGatewayIcmpBlocked, last!.Codes);
        Assert.DoesNotContain(NetworkIncidentDetector.CodeGatewayUnreachable, last.Codes);
    }

    [Fact]
    public void IcmpTimeouts_DoNotCountAsPacketLoss()
    {
        // 10 次"未知"不能算成 100% 丢包
        var state = new NetworkDetectorState();
        NetworkIncident? last = null;
        for (int i = 0; i < 10; i++) last = Detect(F(gwRtt: -1, netUp: true), state);

        Assert.NotNull(last);
        Assert.DoesNotContain(NetworkIncidentDetector.CodeGatewayLoss, last!.Codes);
    }

    // ================= ② 网关丢包窗口 =================

    [Fact]
    public void GatewayLoss_ThirtyPercentInWindow_Reports()
    {
        var state = new NetworkDetectorState();
        // 交替制造"真失败"（NetUp=false + 超时）与成功，凑到 10 个已知样本里 3 个失败
        // 3/10 = 30%
        for (int i = 0; i < 7; i++) Detect(F(gwRtt: 1), state);
        NetworkIncident? last = null;
        for (int i = 0; i < 3; i++) last = Detect(F(gwRtt: -1, netUp: false), state);

        Assert.NotNull(last);
        Assert.Contains(NetworkIncidentDetector.CodeGatewayLoss, last!.Codes);
    }

    [Fact]
    public void GatewayLoss_WindowSlides()
    {
        var state = new NetworkDetectorState();
        // 先制造 3 次失败（会被后续 10 次成功挤出窗口）
        for (int i = 0; i < 3; i++) Detect(F(gwRtt: -1, netUp: false), state);
        for (int i = 0; i < 10; i++) Detect(F(gwRtt: 1), state);
        // 现在窗口里全是成功
        Assert.Null(Detect(F(gwRtt: 1), state));
    }

    // ================= ③ TCP 重传率（边界） =================

    [Fact]
    public void RetransRate_JustBelowThreshold_IsQuiet()
    {
        // 49 / 1000 = 4.9% < 5%
        var state = new NetworkDetectorState();
        Assert.Null(Detect(F(retrans: 49, segSent: 1000), state));
    }

    [Fact]
    public void RetransRate_AtThreshold_Reports()
    {
        // 50 / 1000 = 5.0%
        var state = new NetworkDetectorState();
        var i = Detect(F(retrans: 50, segSent: 1000), state);
        Assert.NotNull(i);
        Assert.Contains(NetworkIncidentDetector.CodeTcpRetrans, i!.Codes);
    }

    [Fact]
    public void RetransRate_TypicalJitter_IsNotAnIncident()
    {
        // 真机 3 分钟验证（2026-12-08）实测的抖动区间：1.68% / 3.13% / 1.70%。
        // 2% 阈值时 12 帧里 9 帧报警——那不是"灵敏"，是噪音。
        foreach (var (retrans, sent) in new[] { (168, 10000L), (313, 10000L), (170, 10000L) })
        {
            var state = new NetworkDetectorState();
            Assert.Null(Detect(F(retrans: retrans, segSent: sent), state));
        }
    }

    [Fact]
    public void RetransRate_WithNoSentSegments_IsNotJudged()
    {
        // 0/0 不能算 100%
        var state = new NetworkDetectorState();
        Assert.Null(Detect(F(retrans: 5, segSent: 0), state));
    }

    // ================= ④ 网卡错误 =================

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(3, 2)]
    public void NicErrorsOrDiscards_AreReported(long err, long disc)
    {
        var state = new NetworkDetectorState();
        var i = Detect(F(nicErr: err, nicDisc: disc), state);
        Assert.NotNull(i);
        Assert.Contains(NetworkIncidentDetector.CodeNicErrors, i!.Codes);
    }

    // ================= ⑤ 链路切换 =================

    [Fact]
    public void LinkDownThenUp_AreBothReported()
    {
        var state = new NetworkDetectorState();
        Assert.Null(Detect(F(netUp: true), state));       // 建立基线

        var down = Detect(F(netUp: false, gwRtt: -1), state);
        Assert.NotNull(down);
        Assert.Contains(NetworkIncidentDetector.CodeLinkDown, down!.Codes);

        var up = Detect(F(netUp: true), state);
        Assert.NotNull(up);
        Assert.Contains(NetworkIncidentDetector.CodeLinkUp, up!.Codes);
    }

    [Fact]
    public void FirstFrame_DoesNotReportLinkEvent()
    {
        // 没有基线时不能凭空报"链路切换"
        var state = new NetworkDetectorState();
        Assert.Null(Detect(F(netUp: true), state));
    }

    // ================= 多判据同时成立 =================

    [Fact]
    public void MultipleCriteria_AllAppearInCodes()
    {
        var state = new NetworkDetectorState();
        var i = Detect(F(tcpPorts: 16000, udpPorts: 16000, retrans: 100, segSent: 1000,
            nicErr: 5), state);

        Assert.NotNull(i);
        Assert.Contains(NetworkIncidentDetector.CodePortTcp, i!.Codes);
        Assert.Contains(NetworkIncidentDetector.CodePortUdp, i.Codes);
        Assert.Contains(NetworkIncidentDetector.CodeTcpRetrans, i.Codes);
        Assert.Contains(NetworkIncidentDetector.CodeNicErrors, i.Codes);
        Assert.True(i.Codes.Count >= 4);
        // 摘要要把每条都讲到
        Assert.False(string.IsNullOrWhiteSpace(i.Summary));
    }

    // ================= 状态可复用、可重置 =================

    [Fact]
    public void Reset_ClearsHistory()
    {
        var state = new NetworkDetectorState();
        for (int i = 0; i < 5; i++) Detect(F(gwRtt: -1, netUp: false), state);
        state.Reset();
        Assert.Null(Detect(F(gwRtt: -1, netUp: false), state));   // 重新从第 1 次算
    }

    [Fact]
    public void NullInputs_DoNotThrow()
    {
        Assert.Null(NetworkIncidentDetector.Detect(null!, new NetworkDetectorState()));
        Assert.Null(NetworkIncidentDetector.Detect(F(), null!));
    }
}
