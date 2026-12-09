using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 一次网络异常（v0.44.0）。可同时命中多条判据，<see cref="Codes"/> 里每条一个原因码。
/// </summary>
public sealed class NetworkIncident
{
    public DateTime T { get; set; }
    /// <summary>命中的原因码，如 <c>port_pool.udp</c>、<c>gw.loss</c>。</summary>
    public List<string> Codes { get; set; } = new();
    /// <summary>给人看的一句话摘要。</summary>
    public string Summary { get; set; } = "";
    /// <summary>触发时的原始帧（保留现场数值）。</summary>
    public NetworkFrame? Frame { get; set; }
    /// <summary>判定这一帧时用的 TCP 重传阈值（v0.48.0，便于解释"为什么没报"）。</summary>
    public double RetransThreshold { get; set; }

    public bool Any => Codes.Count > 0;
}

/// <summary>
/// 判定过程的显式状态（v0.44.0）。
///
/// 为什么把它作为参数传进来而不是藏在静态字段里：
/// 判定需要「连续 N 次」「最近 M 次窗口」这类跨帧信息。把状态显式化之后，
/// <see cref="NetworkIncidentDetector.Detect"/> 仍然是可单测的纯函数——
/// 给定 (帧, 状态) 就有确定输出，不依赖任何全局或系统调用。
/// </summary>
public sealed class NetworkDetectorState
{
    /// <summary>网关连续超时次数。</summary>
    public int GatewayTimeoutStreak { get; set; }

    /// <summary>
    /// 最近若干次网关探测结果：<c>true</c>=通，<c>false</c>=超时且当时系统报告网络不可用（真丢），
    /// <c>null</c>=超时但系统仍报告可用（多半是 ICMP 被防火墙拦，**不能算丢包**）。
    /// </summary>
    public Queue<bool?> GatewayResults { get; } = new();

    /// <summary>上一次采样时系统是否报告网络可用（null = 还没有基线）。</summary>
    public bool? LastNetUp { get; set; }

    /// <summary>最近若干帧的重传率样本（v0.48.0）。</summary>
    public Queue<double> RetransSamples { get; } = new();
    public const int RetransWindow = 120;
    public const int RetransMinSamples = 30;

    /// <summary>
    /// 当前有效重传阈值（v0.48.0）。**只升不降**：下限是固定常量，
    /// 本机基线高（P95×2 更大）时才抬高。理由：阈值过低会把正常抖动报成事故，
    /// 用户学会无视之后真事故也被无视；但也不能为了少报而低于已验证的下限。
    /// </summary>
    public double RetransThreshold { get; private set; } = NetworkIncidentDetector.RetransRateCritical;

    internal void UpdateRetransThreshold()
    {
        RetransThreshold = NetworkIncidentDetector.RetransRateCritical;
        if (RetransSamples.Count < RetransMinSamples) return;
        var sorted = RetransSamples.OrderBy(x => x).ToArray();
        int idx = (int)Math.Min(sorted.Length - 1, Math.Floor(sorted.Length * 0.95));
        RetransThreshold = Math.Max(RetransThreshold, sorted[idx] * 2);
    }

    public void Reset()
    {
        GatewayTimeoutStreak = 0;
        GatewayResults.Clear();
        LastNetUp = null;
        RetransSamples.Clear();
        RetransThreshold = NetworkIncidentDetector.RetransRateCritical;
    }
}

/// <summary>
/// 网络异常判定（v0.44.0）。**纯函数**：只读帧与显式状态，不碰系统。
///
/// ## 判据与阈值
/// <list type="table">
/// <item><term>端口池 ≥ 95%</term><description>实测平时 TCP 占用约 2.7%；系统在 30 天里报过 39 次「端口耗尽」，
/// 说明它确实能被打满。95% 留出余量，早于耗尽报警。</description></item>
/// <item><term>网关连续 3 次超时</term><description>1 秒超时 × 3 = 3 秒不可达。</description></item>
/// <item><term>网关丢包 ≥ 30%（最近 10 次）</term><description>只统计「确定失败」的样本，见 GatewayResults 注释。</description></item>
/// <item><term>TCP 重传率 ≥ 2%</term><description>全局累计已是 0.65%（偏高）；单帧突增到 2% 说明这一段在丢包。</description></item>
/// <item><term>网卡错误/丢弃增量 &gt; 0</term><description>硬件或驱动层异常，任何非零都值得记。</description></item>
/// <item><term>链路切换</term><description>Up→Down 或 Down→Up，就是掉线/重连的瞬间。</description></item>
/// </list>
///
/// ## 无数据不误报
/// ICMP 被防火墙拦截时，所有 ping 都会超时。如果把它当成丢包，就会每天误报。
/// 所以超时但系统仍报告网络可用时记 <c>null</c>（未知），不进丢包率分母。
/// </summary>
public static class NetworkIncidentDetector
{
    /// <summary>端口池占用超过此比例报警。</summary>
    public const double PortPoolCriticalRatio = 0.95;
    /// <summary>网关连续超时多少次算不可达。</summary>
    public const int GatewayTimeoutStreak = 3;
    /// <summary>网关丢包率窗口大小。</summary>
    public const int GatewayLossWindow = 10;
    /// <summary>网关丢包率阈值。</summary>
    public const double GatewayLossRatio = 0.30;
    /// <summary>
    /// 单帧 TCP 重传率阈值。
    ///
    /// 为什么是 5% 而不是更低的 2%：真机 3 分钟验证（2026-12-08）实测，
    /// 15 秒窗口内的重传率在 1.68% / 3.13% / 1.70% 之间来回跳——2% 阈值下
    /// 12 帧里有 9 帧报警。本机全局累计重传率是 0.65%，短窗口的抖动本身就大。
    /// 阈值过低的结果不是"更灵敏"，而是用户学会无视它。
    /// 5% 仍远高于全局水平，突增时依然能抓住。
    /// </summary>
    public const double RetransRateCritical = 0.05;

    // ---- 原因码（稳定字符串，进决策日志的 Code 字段与外部 JSON）----
    public const string CodePortTcp = "port_pool.tcp";
    public const string CodePortUdp = "port_pool.udp";
    public const string CodeGatewayUnreachable = "gw.unreachable";
    public const string CodeGatewayLoss = "gw.loss";
    public const string CodeGatewayIcmpBlocked = "gw.icmp_blocked";
    public const string CodeTcpRetrans = "tcp.retrans";
    public const string CodeNicErrors = "nic.errors";
    public const string CodeLinkDown = "link.down";
    public const string CodeLinkUp = "link.up";

    /// <summary>
    /// 判定一帧。返回 null 表示正常；否则返回命中原因码集合，并**就地更新** <paramref name="state"/>。
    /// </summary>
    public static NetworkIncident? Detect(NetworkFrame f, NetworkDetectorState state)
    {
        if (f == null || state == null) return null;
        var codes = new List<string>();

        // ---------- ① 端口池 ----------
        double tcpRatio = (double)f.TcpPorts / NetworkHealthSampler.DynamicPortCount;
        double udpRatio = (double)f.UdpPorts / NetworkHealthSampler.DynamicPortCount;
        if (tcpRatio >= PortPoolCriticalRatio) codes.Add(CodePortTcp);
        if (udpRatio >= PortPoolCriticalRatio) codes.Add(CodePortUdp);

        // ---------- ② 网关 ----------
        bool? probe;   // true=通 false=确认真丢 null=未知
        if (f.GwRttMs >= 0)
        {
            probe = true;
            state.GatewayTimeoutStreak = 0;
        }
        else
        {
            state.GatewayTimeoutStreak++;
            // 系统仍报告网络可用 → 更可能是 ICMP 被拦，而不是真的断
            probe = f.NetUp ? null : false;
        }

        state.GatewayResults.Enqueue(probe);
        while (state.GatewayResults.Count > GatewayLossWindow) state.GatewayResults.Dequeue();

        if (state.GatewayTimeoutStreak >= GatewayTimeoutStreak)
        {
            // 只在系统也认为网络不可用时才报"不可达"；否则报"测不到"
            if (!f.NetUp) codes.Add(CodeGatewayUnreachable);
            else codes.Add(CodeGatewayIcmpBlocked);
        }

        int known = state.GatewayResults.Count(r => r != null);
        int lost = state.GatewayResults.Count(r => r == false);
        if (known >= 3 && (double)lost / known >= GatewayLossRatio) codes.Add(CodeGatewayLoss);

        // ---------- ③ TCP 重传率 ----------
        // 先按**当前**阈值判定，再把本帧计入样本（本帧不改变自己的判定）。
        if (f.SegSent > 0)
        {
            if (f.RetransRate >= state.RetransThreshold) codes.Add(CodeTcpRetrans);
            state.RetransSamples.Enqueue(f.RetransRate);
            while (state.RetransSamples.Count > NetworkDetectorState.RetransWindow)
                state.RetransSamples.Dequeue();
            state.UpdateRetransThreshold();
        }

        // ---------- ④ 网卡错误/丢弃 ----------
        if (f.NicErrors > 0 || f.NicDiscards > 0) codes.Add(CodeNicErrors);

        // ---------- ⑤ 链路切换 ----------
        if (state.LastNetUp is { } prev && prev != f.NetUp)
            codes.Add(f.NetUp ? CodeLinkUp : CodeLinkDown);
        state.LastNetUp = f.NetUp;

        if (codes.Count == 0) return null;

        return new NetworkIncident
        {
            T = f.T,
            Codes = codes,
            Summary = Summarize(codes),
            Frame = f,
            RetransThreshold = state.RetransThreshold,
        };
    }

    /// <summary>把原因码翻成一句中文摘要（日志与 UI 共用）。</summary>
    public static string Summarize(IEnumerable<string> codes)
    {
        var parts = new List<string>();
        foreach (var c in codes.Distinct())
        {
            parts.Add(c switch
            {
                CodePortTcp => "TCP 动态端口池接近耗尽",
                CodePortUdp => "UDP 动态端口池接近耗尽",
                CodeGatewayUnreachable => "网关不可达",
                CodeGatewayLoss => "网关丢包率高",
                CodeGatewayIcmpBlocked => "网关无响应（可能是 ICMP 被拦，不能断定断网）",
                CodeTcpRetrans => "TCP 重传率突增",
                CodeNicErrors => "网卡错误或丢弃",
                CodeLinkDown => "网络断开",
                CodeLinkUp => "网络恢复",
                _ => c,
            });
        }
        return string.Join("；", parts);
    }
}
