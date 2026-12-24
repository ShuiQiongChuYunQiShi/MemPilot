using System.Runtime.InteropServices;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

public class ServiceInfo
{
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public uint State { get; set; }
    public uint Type { get; set; }
    public int Pid { get; set; }
    public string BinaryPath { get; set; } = "";
    public bool IsDriver { get; set; }
    /// <summary>
    /// SCM 启动类型（v0.51.0）：2=自动，3=手动，4=禁用。
    /// 只读，仅用于启动项全景；服务永不被本工具禁用。
    /// </summary>
    public uint StartType { get; set; }
}

public class ServiceService
{
    /// <summary>SERVICE_TYPE_ALL = SERVICE_WIN32(0x30) | SERVICE_DRIVER(0xB) | SERVICE_ADAPTER(0x4)。</summary>
    public const uint ServiceTypeAll = 0x0000003F;
    /// <summary>SERVICE_STATE_ALL = SERVICE_ACTIVE(0x1) | SERVICE_INACTIVE(0x2)。</summary>
    public const uint ServiceStateAll = 0x00000003;

    public List<ServiceInfo> EnumerateServices()
    {
        var list = new List<ServiceInfo>();
        var scm = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_ENUMERATE_SERVICE | NativeMethods.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            Diag.Record("services:scm", "OpenSCManager 失败，错误码 " + Marshal.GetLastWin32Error());
            return list;
        }
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint resume = 0;
                uint needed = 0, returned = 0;
                // v0.90.0 修复：此前传 0xFFFFFFFF 作为 SERVICE_TYPE / SERVICE_STATE，
                // 两者都不是合法 SCM 常量（实测 EnumServicesStatusEx 返回 ERROR_INVALID_PARAMETER=87，
                // needed 恒 0 → 服务枚举永远为空：分类的 svcByPid 一直为空、服务页无数据）。
                NativeMethods.EnumServicesStatusEx(scm, 0, ServiceTypeAll, ServiceStateAll,
                    IntPtr.Zero, 0, out needed, out returned, ref resume, null);
                if (needed == 0) break;
                var buf = Marshal.AllocHGlobal((int)needed);
                try
                {
                    resume = 0;
                    if (NativeMethods.EnumServicesStatusEx(scm, 0, ServiceTypeAll, ServiceStateAll,
                            buf, needed, out needed, out returned, ref resume, null))
                    {
                        int structSize = Marshal.SizeOf<NativeMethods.ENUM_SERVICE_STATUS_PROCESS>();
                        IntPtr ptr = buf;
                        for (int i = 0; i < returned; i++)
                        {
                            var s = Marshal.PtrToStructure<NativeMethods.ENUM_SERVICE_STATUS_PROCESS>(ptr);
                            var info = new ServiceInfo
                            {
                                Name = Marshal.PtrToStringAuto(s.lpServiceName) ?? "",
                                DisplayName = Marshal.PtrToStringAuto(s.lpDisplayName) ?? "",
                                State = s.dwCurrentState,
                                Type = s.dwServiceType,
                                Pid = (int)s.dwProcessId,
                                IsDriver = (s.dwServiceType & 0x0000000B) != 0 // kernel/file system driver
                            };
                            // query config for binary path
                            var hSvc = NativeMethods.OpenService(scm, info.Name, NativeMethods.SERVICE_QUERY_CONFIG);
                            if (hSvc != IntPtr.Zero)
                            {
                                try
                                {
                                    uint cfgNeeded = 0;
                                    NativeMethods.QueryServiceConfig(hSvc, IntPtr.Zero, 0, out cfgNeeded);
                                    if (cfgNeeded > 0)
                                    {
                                        var cfgBuf = Marshal.AllocHGlobal((int)cfgNeeded);
                                        try
                                        {
                                            if (NativeMethods.QueryServiceConfig(hSvc, cfgBuf, cfgNeeded, out _))
                                            {
                                                var cfg = Marshal.PtrToStructure<NativeMethods.QUERY_SERVICE_CONFIG>(cfgBuf);
                                                info.BinaryPath = Marshal.PtrToStringAuto(cfg.lpBinaryPathName) ?? "";
                                                info.StartType = cfg.dwStartType;
                                            }
                                        }
                                        finally { Marshal.FreeHGlobal(cfgBuf); }
                                    }
                                }
                                finally { NativeMethods.CloseServiceHandle(hSvc); }
                            }
                            list.Add(info);
                            ptr += structSize;
                        }
                        break;
                    }
                    // 枚举期间服务集合变化（ERROR_MORE_DATA=234）→ 用新大小重试
                    if (Marshal.GetLastWin32Error() != 234) break;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { NativeMethods.CloseServiceHandle(scm); }
        return list;
    }

    public Dictionary<int, List<ServiceInfo>> MapByPid(List<ServiceInfo> services)
    {
        return services.GroupBy(s => s.Pid).ToDictionary(g => g.Key, g => g.ToList());
    }
}

/// <summary>
/// 服务只读盘点的纯映射（v0.90.0，程序总览）：SCM 状态/启动类型 → 本地化资源键、筛选分类、
/// BinaryPath 解析。服务严格只读：本类没有任何启停/禁用逻辑。
/// </summary>
public static class ServiceInventory
{
    public const uint StateStopped = 1;
    public const uint StateStartPending = 2;
    public const uint StateStopPending = 3;
    public const uint StateRunning = 4;
    public const uint StateContinuePending = 5;
    public const uint StatePausePending = 6;
    public const uint StatePaused = 7;

    public const uint StartBoot = 0;
    public const uint StartSystem = 1;
    public const uint StartAuto = 2;
    public const uint StartDemand = 3;
    public const uint StartDisabled = 4;

    public static string StateKey(uint state) => state switch
    {
        StateStopped => "Service_State_Stopped",
        StateStartPending => "Service_State_StartPending",
        StateStopPending => "Service_State_StopPending",
        StateRunning => "Service_State_Running",
        StateContinuePending => "Service_State_ContinuePending",
        StatePausePending => "Service_State_PausePending",
        StatePaused => "Service_State_Paused",
        _ => "Service_State_Unknown",
    };

    public static string StartTypeKey(uint startType) => startType switch
    {
        StartBoot => "Service_Start_Boot",
        StartSystem => "Service_Start_System",
        StartAuto => "Service_Start_Auto",
        StartDemand => "Service_Start_Manual",
        StartDisabled => "Service_Start_Disabled",
        _ => "Service_Start_Unknown",
    };

    public static bool IsRunning(ServiceInfo s) => s != null && s.State == StateRunning;
    public static bool IsAutoStart(ServiceInfo s) => s != null && s.StartType == StartAuto;
    public static bool IsManual(ServiceInfo s) => s != null && s.StartType == StartDemand;
    public static bool IsDisabled(ServiceInfo s) => s != null && s.StartType == StartDisabled;

    /// <summary>从服务的 BinaryPath 解析可执行文件路径（引号/参数/未加引号路径）。</summary>
    public static string ResolveBinaryPath(string? binaryPath)
        => string.IsNullOrWhiteSpace(binaryPath) ? "" : StartupService.ParseExecutable(binaryPath);
}
