using System.Net;
using System.Runtime.InteropServices;
using MemPilot.Helpers;

namespace MemPilot.Services;

/// <summary>
/// 一条 TCP 连接或 UDP 端点的只读快照（v0.77.0，IPv4）。
/// 仅实时展示使用，**不落盘**（隐私面与 v0.76 相同）。
/// </summary>
public sealed record ConnectionEntry(
    string Protocol,
    int State,
    string LocalAddress,
    int LocalPort,
    string? RemoteAddress,
    int? RemotePort,
    int Pid);

/// <summary>
/// 连接表快照（v0.77.0）：IPv4 的 TCP（全部状态）+ UDP 端点，带 PID 与本机/远端端点。
///
/// 与 <see cref="NetworkHealthSampler"/> 的采样共用同一份 P/Invoke 解析（采样器改为调用本类聚合），
/// 避免两处各自解析 <c>MIB_*ROW_OWNER_PID</c> 而漂移。
/// 失败策略：TCP / UDP 各自 try/catch，失败记 Diag 并留空该块，绝不抛；无需管理员权限；无文件 IO。
/// 边界：只做 IPv4、只做连接/端点计数——**不采集流量字节**（需要 ETW，留后续 spike）。
/// </summary>
public static class NetworkConnections
{
    private const uint ErrorInsufficientBuffer = 122;

    /// <summary>枚举当前 IPv4 TCP 连接与 UDP 端点。任何失败都返回尽可能完整的列表（可能为空）。</summary>
    public static IReadOnlyList<ConnectionEntry> Snapshot()
    {
        var list = new List<ConnectionEntry>();
        try { AppendTcp(list); }
        catch (Exception ex) { Diag.Record("net:conn-tcp", ex); }
        try { AppendUdp(list); }
        catch (Exception ex) { Diag.Record("net:conn-udp", ex); }
        return list;
    }

    /// <summary>IPv4 地址（dwLocalAddr / dwRemoteAddr 的原始字节序）→ 点分十进制。</summary>
    internal static string Ipv4Of(uint addr)
        => new IPAddress(BitConverter.GetBytes(addr)).ToString();

    internal static ConnectionEntry FromTcpRow(NativeMethods.MIB_TCPROW_OWNER_PID r)
        => new("tcp", (int)r.dwState,
            Ipv4Of(r.dwLocalAddr), NetworkHealthSampler.PortOf(r.dwLocalPort),
            Ipv4Of(r.dwRemoteAddr), NetworkHealthSampler.PortOf(r.dwRemotePort),
            (int)r.dwOwningPid);

    internal static ConnectionEntry FromUdpRow(NativeMethods.MIB_UDPROW_OWNER_PID r)
        => new("udp", 0,
            Ipv4Of(r.dwLocalAddr), NetworkHealthSampler.PortOf(r.dwLocalPort),
            null, null,
            (int)r.dwOwningPid);

    private static void AppendTcp(List<ConnectionEntry> list)
    {
        uint size = 0;
        NativeMethods.GetExtendedTcpTable(IntPtr.Zero, ref size, false, NativeMethods.AF_INET,
            NativeMethods.TCP_TABLE_OWNER_PID_ALL, 0);
        if (size == 0) return;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                var rc = NativeMethods.GetExtendedTcpTable(buf, ref size, false, NativeMethods.AF_INET,
                    NativeMethods.TCP_TABLE_OWNER_PID_ALL, 0);
                if (rc == 0)
                {
                    int count = Marshal.ReadInt32(buf);
                    int rowSize = Marshal.SizeOf<NativeMethods.MIB_TCPROW_OWNER_PID>();
                    var rowPtr = IntPtr.Add(buf, 4);
                    for (int i = 0; i < count; i++)
                    {
                        var row = Marshal.PtrToStructure<NativeMethods.MIB_TCPROW_OWNER_PID>(
                            IntPtr.Add(rowPtr, i * rowSize));
                        list.Add(FromTcpRow(row));
                    }
                    return;
                }
                if (rc != ErrorInsufficientBuffer || size == 0) return;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }

    private static void AppendUdp(List<ConnectionEntry> list)
    {
        uint size = 0;
        NativeMethods.GetExtendedUdpTable(IntPtr.Zero, ref size, false, NativeMethods.AF_INET,
            NativeMethods.UDP_TABLE_OWNER_PID, 0);
        if (size == 0) return;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                var rc = NativeMethods.GetExtendedUdpTable(buf, ref size, false, NativeMethods.AF_INET,
                    NativeMethods.UDP_TABLE_OWNER_PID, 0);
                if (rc == 0)
                {
                    int count = Marshal.ReadInt32(buf);
                    int rowSize = Marshal.SizeOf<NativeMethods.MIB_UDPROW_OWNER_PID>();
                    var rowPtr = IntPtr.Add(buf, 4);
                    for (int i = 0; i < count; i++)
                    {
                        var row = Marshal.PtrToStructure<NativeMethods.MIB_UDPROW_OWNER_PID>(
                            IntPtr.Add(rowPtr, i * rowSize));
                        list.Add(FromUdpRow(row));
                    }
                    return;
                }
                if (rc != ErrorInsufficientBuffer || size == 0) return;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }
}
