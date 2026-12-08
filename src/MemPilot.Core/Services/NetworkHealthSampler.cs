using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using MemPilot.Helpers;

namespace MemPilot.Services;

/// <summary>
/// 一帧网络健康采样（v0.44.0）。
///
/// ## 为什么需要这个功能
/// 2026-12-07 和 12-08 两次排查「玩游戏偶尔断连」，都只能事后推断：
/// <list type="bullet">
/// <item>第一次推断「Realtek 网卡节能导致断流」→ 关了三项，第二天仍然断连。</item>
/// <item>第二次推断「内存耗尽导致端口分配失败」→ 被采样数据推翻：游戏时提交余量 50% 以上、可用 10 GB。</item>
/// </list>
/// 两次都错的根因不是推理能力，而是**断连那一刻没有任何现场记录**。
/// 本类就是那条记录。
///
/// ## 字段说明
/// 增量字段（Retrans/SegSent/ConnFail/ConnReset/NicErrors/NicDiscards）是**相对上次采样**的差值，
/// 不是系统累计值——只有差值才能反映「这一段时间发生了什么」。
/// 首次采样没有基线，这些字段全为 0。
/// </summary>
public sealed class NetworkFrame
{
    /// <summary>采样时刻（本地时间）。</summary>
    public DateTime T { get; set; }

    // ---- 动态端口池占用（49152-65535 范围内已占用的端口数）----
    /// <summary>TCP 动态端口占用数。</summary>
    public int TcpPorts { get; set; }
    /// <summary>UDP 动态端口占用数。游戏流量几乎全是 UDP，只看 TCP 会完全瞎。</summary>
    public int UdpPorts { get; set; }

    // ---- 连接状态 ----
    public int TcpTotal { get; set; }
    public int TimeWait { get; set; }
    public int Established { get; set; }

    // ---- 自上次采样的增量 ----
    /// <summary>重传段增量。</summary>
    public long Retrans { get; set; }
    /// <summary>发送段增量（重传率的分母）。</summary>
    public long SegSent { get; set; }
    /// <summary>失败连接增量。</summary>
    public long ConnFail { get; set; }
    /// <summary>被重置的连接增量。</summary>
    public long ConnReset { get; set; }
    /// <summary>网卡错误包增量。</summary>
    public long NicErrors { get; set; }
    /// <summary>网卡丢弃包增量。</summary>
    public long NicDiscards { get; set; }

    /// <summary>网关往返延迟（毫秒）。<c>-1</c> = 超时或无法测量——**不是 0**。</summary>
    /// <remarks>
    /// 为什么必须区分 -1 与 0：ICMP 可能被防火墙拦截，那时「测不了」。
    /// 若记为 0 会被当成「延迟极低」，若记为丢包又会被当成「网络坏了」。
    /// 两者都是假结论，所以单独一个哨兵值。
    /// </remarks>
    public int GwRttMs { get; set; } = -1;

    /// <summary>当前活动网卡名（如「以太网」）。</summary>
    public string Link { get; set; } = "";
    /// <summary>系统是否报告网络可用。</summary>
    public bool NetUp { get; set; }

    /// <summary>连接数最多的进程（按 TCP + UDP 合计）。</summary>
    public List<NetProcTop> Top { get; set; } = new();

    /// <summary>本帧的重传率（无发送段时为 0）。</summary>
    public double RetransRate => SegSent > 0 ? (double)Retrans / SegSent : 0;
}

/// <summary>按进程聚合的连接数（v0.44.0）。短字段名控制文件体积。</summary>
public sealed class NetProcTop
{
    public string N { get; set; } = "";
    public int Tcp { get; set; }
    public int Udp { get; set; }
}

/// <summary>
/// 采集一帧网络健康数据（v0.44.0）。
///
/// 数据源全部是系统 API，**不引入新依赖**：
/// <list type="bullet">
/// <item>端口池与每进程连接数：<c>GetExtendedTcpTable</c>（已有）/ <c>GetExtendedUdpTable</c>（本次新增）</item>
/// <item>重传/失败/重置：<see cref="IPGlobalProperties.GetTcpIPv4Statistics"/>（BCL，无需 P/Invoke）</item>
/// <item>网卡错误/丢弃：<see cref="NetworkInterface.GetIPv4Statistics"/>（BCL）</item>
/// <item>网关延迟：<see cref="Ping"/>（BCL）</item>
/// </list>
///
/// 失败策略：每一块单独 try/catch，失败只记 Diag 并留空该块，**绝不抛**。
/// 一帧里某块失败不代表整帧无价值——部分数据也比没有强。
/// </summary>
public sealed class NetworkHealthSampler
{
    /// <summary>Windows 默认动态端口范围起点。</summary>
    public const int DynamicPortStart = 49152;
    /// <summary>Windows 默认动态端口范围终点。</summary>
    public const int DynamicPortEnd = 65535;
    /// <summary>动态端口总数（16384）。</summary>
    public const int DynamicPortCount = DynamicPortEnd - DynamicPortStart + 1;

    private const int TcpStateEstablished = 5;
    private const int TcpStateTimeWait = 11;

    private bool _hasBaseline;
    private long _lastRetrans, _lastSegSent, _lastFail, _lastReset, _lastNicErr, _lastNicDisc;

    /// <summary>采集一帧。任何子系统失败都不会抛出。</summary>
    public NetworkFrame Sample()
    {
        var f = new NetworkFrame { T = DateTime.Now };

        try { SampleTables(f); }
        catch (Exception ex) { Diag.Record("net:sample-tables", ex); }

        try { SampleTcpStats(f); }
        catch (Exception ex) { Diag.Record("net:sample-stats", ex); }

        try { SampleNic(f); }
        catch (Exception ex) { Diag.Record("net:sample-nic", ex); }

        try { SampleGatewayAndLink(f); }
        catch (Exception ex) { Diag.Record("net:sample-gw", ex); }

        return f;
    }

    /// <summary>清空增量基线（测试用：让下一次采样重新从 0 开始算）。</summary>
    internal void ResetBaseline()
    {
        _hasBaseline = false;
        _lastRetrans = _lastSegSent = _lastFail = _lastReset = _lastNicErr = _lastNicDisc = 0;
    }

    // ---------------- 连接表：端口池 + 状态 + 每进程 ---------------- 

    private static void SampleTables(NetworkFrame f)
    {
        var tcpByPid = new Dictionary<uint, int>();
        var udpByPid = new Dictionary<uint, int>();

        // ---- TCP ----
        uint size = 0;
        NativeMethods.GetExtendedTcpTable(IntPtr.Zero, ref size, false, NativeMethods.AF_INET,
            NativeMethods.TCP_TABLE_OWNER_PID_ALL, 0);
        if (size > 0)
        {
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (NativeMethods.GetExtendedTcpTable(buf, ref size, false, NativeMethods.AF_INET,
                        NativeMethods.TCP_TABLE_OWNER_PID_ALL, 0) == 0)
                {
                    int count = Marshal.ReadInt32(buf);
                    int rowSize = Marshal.SizeOf<NativeMethods.MIB_TCPROW_OWNER_PID>();
                    var rowPtr = IntPtr.Add(buf, 4);
                    for (int i = 0; i < count; i++)
                    {
                        var row = Marshal.PtrToStructure<NativeMethods.MIB_TCPROW_OWNER_PID>(
                            IntPtr.Add(rowPtr, i * rowSize));
                        int port = PortOf(row.dwLocalPort);
                        if (port >= DynamicPortStart && port <= DynamicPortEnd) f.TcpPorts++;
                        if (row.dwState == TcpStateTimeWait) f.TimeWait++;
                        else if (row.dwState == TcpStateEstablished) f.Established++;
                        f.TcpTotal++;
                        tcpByPid[row.dwOwningPid] = tcpByPid.TryGetValue(row.dwOwningPid, out var n) ? n + 1 : 1;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        // ---- UDP ----
        size = 0;
        NativeMethods.GetExtendedUdpTable(IntPtr.Zero, ref size, false, NativeMethods.AF_INET,
            NativeMethods.UDP_TABLE_OWNER_PID, 0);
        if (size > 0)
        {
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (NativeMethods.GetExtendedUdpTable(buf, ref size, false, NativeMethods.AF_INET,
                        NativeMethods.UDP_TABLE_OWNER_PID, 0) == 0)
                {
                    int count = Marshal.ReadInt32(buf);
                    int rowSize = Marshal.SizeOf<NativeMethods.MIB_UDPROW_OWNER_PID>();
                    var rowPtr = IntPtr.Add(buf, 4);
                    for (int i = 0; i < count; i++)
                    {
                        var row = Marshal.PtrToStructure<NativeMethods.MIB_UDPROW_OWNER_PID>(
                            IntPtr.Add(rowPtr, i * rowSize));
                        int port = PortOf(row.dwLocalPort);
                        // 端口 0 是未绑定的端点占位，不算占用
                        if (port >= DynamicPortStart && port <= DynamicPortEnd) f.UdpPorts++;
                        udpByPid[row.dwOwningPid] = udpByPid.TryGetValue(row.dwOwningPid, out var n) ? n + 1 : 1;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        f.Top = TopProcesses(tcpByPid, udpByPid, 5);
    }

    /// <summary>
    /// 从连接表行里取出真实端口号。
    ///
    /// 表里的 <c>dwLocalPort</c> 是 DWORD，端口在低 16 位且为**网络字节序**：
    /// 端口 50000（0xC350）在这里是 0x50C3。所以要把两个字节对调。
    /// 直接用它当整数会得到完全错误的端口（0x50C3 = 20675），端口池统计就全错了。
    /// </summary>
    internal static int PortOf(uint dwLocalPort)
    {
        var p = (int)(dwLocalPort & 0xFFFF);
        return ((p & 0xFF) << 8) | ((p >> 8) & 0xFF);
    }

    private static List<NetProcTop> TopProcesses(
        Dictionary<uint, int> tcp, Dictionary<uint, int> udp, int take)
    {
        var merged = new Dictionary<uint, (int tcp, int udp)>();
        foreach (var (pid, n) in tcp) merged[pid] = (n, 0);
        foreach (var (pid, n) in udp)
        {
            merged.TryGetValue(pid, out var v);
            merged[pid] = (v.tcp, n);
        }

        var result = new List<NetProcTop>();
        foreach (var (pid, v) in merged.OrderByDescending(kv => kv.Value.tcp + kv.Value.udp).Take(take))
        {
            if (pid == 0) continue;
            result.Add(new NetProcTop { N = NameOfPid(pid), Tcp = v.tcp, Udp = v.udp });
        }
        return result;
    }

    private static string NameOfPid(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch { return $"pid{pid}"; }
    }

    // ---------------- TCP 统计（增量） ----------------

    private void SampleTcpStats(NetworkFrame f)
    {
        var gp = IPGlobalProperties.GetIPGlobalProperties();
        var t = gp.GetTcpIPv4Statistics();

        long retrans = t.SegmentsResent;
        long sent = t.SegmentsSent;
        long fail = t.FailedConnectionAttempts;
        long reset = t.ResetConnections;

        if (_hasBaseline)
        {
            // Math.Max(0, ...)：计数器理论上单调递增，但进程重启/计数器重置时会回退，
            // 负增量是无意义的噪声，钳到 0。
            f.Retrans = Math.Max(0, retrans - _lastRetrans);
            f.SegSent = Math.Max(0, sent - _lastSegSent);
            f.ConnFail = Math.Max(0, fail - _lastFail);
            f.ConnReset = Math.Max(0, reset - _lastReset);
        }

        _lastRetrans = retrans;
        _lastSegSent = sent;
        _lastFail = fail;
        _lastReset = reset;
    }

    // ---------------- 网卡错误/丢弃（增量） ----------------

    private void SampleNic(NetworkFrame f)
    {
        long err = 0, disc = 0;
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            // 环回与隧道接口的统计没有意义，且 Tunnel（Tailscale 等）查询常抛异常
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            try
            {
                var s = ni.GetIPv4Statistics();
                err += s.IncomingPacketsWithErrors + s.OutgoingPacketsWithErrors;
                disc += s.IncomingPacketsDiscarded + s.OutgoingPacketsDiscarded;
            }
            catch { }   // 单个接口不可查（虚拟网卡常见）不影响其它接口
        }

        if (_hasBaseline)
        {
            f.NicErrors = Math.Max(0, err - _lastNicErr);
            f.NicDiscards = Math.Max(0, disc - _lastNicDisc);
        }
        _lastNicErr = err;
        _lastNicDisc = disc;
    }

    // ---------------- 网关延迟 + 链路 ----------------

    private void SampleGatewayAndLink(NetworkFrame f)
    {
        f.NetUp = NetworkInterface.GetIsNetworkAvailable();

        IPAddress? gateway = null;
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            try
            {
                var props = ni.GetIPProperties();
                var gw = props.GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                                         && !a.Equals(IPAddress.Any));
                if (gw != null)
                {
                    gateway ??= gw;
                    if (string.IsNullOrEmpty(f.Link)) f.Link = ni.Name;
                }
            }
            catch { }
        }

        if (gateway == null) { f.GwRttMs = -1; _hasBaseline = true; return; }

        try
        {
            using var ping = new Ping();
            var reply = ping.Send(gateway, 1000);
            f.GwRttMs = reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : -1;
        }
        catch { f.GwRttMs = -1; }

        _hasBaseline = true;
    }
}
