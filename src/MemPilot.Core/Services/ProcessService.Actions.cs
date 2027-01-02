using System.Diagnostics;
using System.Runtime.InteropServices;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>已验证句柄的打开结果（v0.69.0）。</summary>
public enum VerifiedOpenOutcome
{
    Opened,
    HandleFailed,
    IdentityMismatch,
}

public readonly record struct VerifiedOpenResult(IntPtr Handle, VerifiedOpenOutcome Outcome);

/// <summary>
/// 处置原语（v0.9.2 从 ProcessService.cs 拆出）：终止 / 挂起 / 恢复 / 工作集压缩 /
/// 内存优先级 / EcoQoS / 线程级挂起恢复。全部是"直接对进程动手"的操作，
/// 与采集逻辑分开以便一眼看清「哪些代码会改变系统状态」。
/// 安全筛选不在这里——调用方必须先过 TrimSelection / 各入口的守卫。
/// </summary>
public partial class ProcessService
{
    // ---- action primitives ----

    // v0.18.0：复检与动作共用同一句柄。
    // 旧实现是「按 PID 复检一次，再按 PID OpenProcess 一次」——两次打开之间进程可能退出、
    // PID 被复用，复检通过不代表动作打在同一对象上（TOCTOU）。现在：一次 OpenProcess →
    // GetProcessTimes 校验启动时间 → 用同一句柄执行。启动时间读不到（MinValue）一律拒绝，
    // 因为挂起登记会把这个未知值写进 SuspendRegistry，到期恢复时必然比对失败 → 进程永久挂起。

    /// <summary>打开进程并校验它仍是快照里的那个。成功返回调用方负责关闭的句柄；失败返回 Zero。</summary>
    public IntPtr OpenVerified(int pid, uint access, DateTime expectedStartTime)
    {
        var r = OpenVerifiedDetailed(pid, access, expectedStartTime);
        return r.Outcome == VerifiedOpenOutcome.Opened ? r.Handle : IntPtr.Zero;
    }

    /// <summary>
    /// 与 <see cref="OpenVerified"/> 同一实现，但把失败分成"打不开"与"打开了但身份已变"
    /// （v0.69.0）。调用方据此区分"句柄失败/跳过"与"PID 复用/身份错误"，
    /// 不再把两种原因混成一个 Zero。
    /// </summary>
    public VerifiedOpenResult OpenVerifiedDetailed(int pid, uint access, DateTime expectedStartTime)
    {
        if (pid <= 0 || expectedStartTime == DateTime.MinValue)
            return new(IntPtr.Zero, VerifiedOpenOutcome.HandleFailed);
        var h = NativeMethods.OpenProcess(access | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero)
            return new(IntPtr.Zero, VerifiedOpenOutcome.HandleFailed);
        if (HandleMatchesStartTime(h, expectedStartTime))
            return new(h, VerifiedOpenOutcome.Opened);
        NativeMethods.CloseHandle(h);
        return new(IntPtr.Zero, VerifiedOpenOutcome.IdentityMismatch);
    }

    /// <summary>句柄指向的进程创建时间是否等于快照里的启动时间（UTC 归一比较）。</summary>
    public static bool HandleMatchesStartTime(IntPtr h, DateTime expectedStartTime)
    {
        if (h == IntPtr.Zero || expectedStartTime == DateTime.MinValue) return false;
        try
        {
            if (!NativeMethods.GetProcessTimes(h, out var created, out _, out _, out _)) return false;
            return DateTime.FromFileTimeUtc(created.ToInt64()) == expectedStartTime.ToUniversalTime();
        }
        catch { return false; }
    }

    public void TerminateProcessHandle(IntPtr h)
    {
        if (h == IntPtr.Zero) throw new Exception("无效的进程句柄");
        if (!NativeMethods.TerminateProcess(h, 1)) throw new Exception("TerminateProcess failed");
    }

    /// <summary>Suspend the whole process atomically using an already-verified handle.</summary>
    public void SuspendProcessHandle(IntPtr h)
    {
        if (h == IntPtr.Zero) throw new Exception("无效的进程句柄");
        int status = NativeMethods.NtSuspendProcess(h);
        if (status != 0) throw new Exception($"NtSuspendProcess 0x{status:X}");
    }

    public void ResumeProcessHandle(IntPtr h)
    {
        if (h == IntPtr.Zero) throw new Exception("无效的进程句柄");
        int status = NativeMethods.NtResumeProcess(h);
        if (status != 0) throw new Exception($"NtResumeProcess 0x{status:X}");
    }

    public bool TrimWorkingSetHandle(IntPtr h)
    {
        if (h == IntPtr.Zero) return false;
        try
        {
            var psapi = NativeLibrary.Load("kernel32.dll"); // K32* exports live here, not in psapi
            try
            {
                var proc = NativeLibrary.GetExport(psapi, "K32EmptyWorkingSet");
                var del = Marshal.GetDelegateForFunctionPointer<EmptyWsDelegate>(proc);
                return del(h);
            }
            finally { NativeLibrary.Free(psapi); }
        }
        catch { return false; }
    }

    /// <summary>Read private working set through an already-open handle (no second OpenProcess).</summary>
    public long ReadPrivateWorkingSetHandle(IntPtr h)
    {
        if (h == IntPtr.Zero) return -1;
        try
        {
            var counters = new NativeMethods.PROCESS_MEMORY_COUNTERS_EX2();
            counters.cb = (uint)Marshal.SizeOf<NativeMethods.PROCESS_MEMORY_COUNTERS_EX2>();
            return NativeMethods.K32GetProcessMemoryInfo(hProcess: h, ref counters, counters.cb)
                ? (long)counters.PrivateWorkingSetSize
                : -1;
        }
        catch { return -1; }
    }

    public static void CloseProcessHandle(IntPtr h)
    {
        if (h != IntPtr.Zero) NativeMethods.CloseHandle(h);
    }

    public void TerminateProcess(int pid)
    {
        var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_TERMINATE, false, pid);
        if (h == IntPtr.Zero) throw new Exception("OpenProcess(PROCESS_TERMINATE) failed");
        try
        {
            if (!NativeMethods.TerminateProcess(h, 1)) throw new Exception("TerminateProcess failed");
        }
        finally { NativeMethods.CloseHandle(h); }
    }

    public void ResumeProcess(int pid)
    {
        var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_SUSPEND_RESUME, false, pid);
        if (h == IntPtr.Zero) throw new Exception("OpenProcess(PROCESS_SUSPEND_RESUME) failed");
        try
        {
            int status = NativeMethods.NtResumeProcess(h);
            if (status != 0) throw new Exception($"NtResumeProcess 0x{status:X}");
        }
        finally { NativeMethods.CloseHandle(h); }
    }

    /// <summary>Top-level visible windows owned by pid (used for graceful WM_CLOSE).</summary>
    public List<IntPtr> GetProcessWindowHandles(int pid)
    {
        var handles = new List<IntPtr>();
        try
        {
            NativeMethods.EnumWindows((hWnd, lParam) =>
            {
                try
                {
                    NativeMethods.GetWindowThreadProcessId(hWnd, out uint wpid);
                    if (wpid == (uint)pid && NativeMethods.IsWindowVisible(hWnd))
                        handles.Add(hWnd);
                }
                catch { }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return handles;
    }

    /// <summary>进程当前是否有可见顶层窗口（v0.13.0：GracefulClose 快速失败的判定）。</summary>
    public bool HasVisibleWindows(int pid) => GetProcessWindowHandles(pid).Count > 0;

    /// <summary>
    /// 读单个进程当前私有工作集（v0.13.0：L1Trim 遥测修复）。
    /// 失败返回 -1（AccessDenied/已退出）。旧审计用全局可用内存做前后差，
    /// 测量窗口 ~0.6s 内系统噪声比单进程回收量还大——出现"可用内存反而下降却记成功"。
    /// 现在直接测被压缩进程自己的工作集差值，账本才与事实一致。
    /// </summary>
    public long ReadPrivateWorkingSet(int pid)
    {
        try
        {
            var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_INFORMATION | 0x0100, false, pid);
            if (h == IntPtr.Zero) return -1;
            try
            {
                var counters = new NativeMethods.PROCESS_MEMORY_COUNTERS_EX2();
                counters.cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.PROCESS_MEMORY_COUNTERS_EX2>();
                return NativeMethods.K32GetProcessMemoryInfo(hProcess: h, ref counters, counters.cb)
                    ? (long)counters.PrivateWorkingSetSize
                    : -1;
            }
            finally { NativeMethods.CloseHandle(h); }
        }
        catch { return -1; }
    }

    public void PostCloseToWindows(int pid)
    {
        foreach (var h in GetProcessWindowHandles(pid))
            NativeMethods.PostMessage(h, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
    }

    public void TrimWorkingSet(int pid)
    {
        try
        {
            var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_SET_QUOTA, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    var psapi = NativeLibrary.Load("kernel32.dll"); // K32* exports live here, not in psapi
                    try
                    {
                        var proc = NativeLibrary.GetExport(psapi, "K32EmptyWorkingSet");
                        var del = Marshal.GetDelegateForFunctionPointer<EmptyWsDelegate>(proc);
                        del(h);
                    }
                    finally { NativeLibrary.Free(psapi); }
                }
                catch { }
                finally { NativeMethods.CloseHandle(h); }
            }
        }
        catch { }
    }

    /// <summary>Lower memory priority (1..5, very low .. normal). Pages of this process become
    /// first candidates for repurposing — the polite version of "clean this app's memory".</summary>
    public bool SetMemoryPriority(int pid, uint priority)
    {
        try
        {
            var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                var info = new NativeMethods.PROCESS_MEMORY_PRIORITY { MemoryPriority = priority };
                return NativeMethods.SetProcessInformation(h, (int)NativeMethods.PROCESS_INFORMATION_CLASS.ProcessMemoryPriority, ref info, Marshal.SizeOf<NativeMethods.PROCESS_MEMORY_PRIORITY>());
            }
            finally { NativeMethods.CloseHandle(h); }
        }
        catch { return false; }
    }

    /// <summary>
    /// 读取进程内存优先级（1=VERY_LOW .. 5=NORMAL）；打不开或读取失败返回 null。
    /// v0.107.0：输入法优先级守护用（只读，不改变进程状态）。
    /// </summary>
    public uint? GetMemoryPriority(int pid)
    {
        try
        {
            var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                if (NativeMethods.GetProcessInformation(h,
                        (int)NativeMethods.PROCESS_INFORMATION_CLASS.ProcessMemoryPriority,
                        out var info, Marshal.SizeOf<NativeMethods.PROCESS_MEMORY_PRIORITY>()))
                    return info.MemoryPriority;
                return null;
            }
            finally { NativeMethods.CloseHandle(h); }
        }
        catch { return null; }
    }

    /// <summary>EcoQoS / power throttling: let the scheduler deprioritize this process instead of killing it.</summary>
    public bool SetEcoMode(int pid, bool on)
    {
        try
        {
            var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                var info = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
                {
                    Version = 1,
                    ControlMask = 0x1, // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                    StateMask = on ? 0x1u : 0x0u
                };
                return NativeMethods.SetProcessInformation(h, (int)NativeMethods.PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, ref info, Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>());
            }
            finally { NativeMethods.CloseHandle(h); }
        }
        catch { return false; }
    }

    public void SuspendThread(int tid)
    {
        var h = NativeMethods.OpenThread(NativeMethods.THREAD_SUSPEND_RESUME, false, (uint)tid);
        if (h != IntPtr.Zero)
        {
            NativeMethods.SuspendThread(h);
            NativeMethods.CloseHandle(h);
        }
    }

    public void ResumeThread(int tid)
    {
        var h = NativeMethods.OpenThread(NativeMethods.THREAD_SUSPEND_RESUME, false, (uint)tid);
        if (h != IntPtr.Zero)
        {
            NativeMethods.ResumeThread(h);
            NativeMethods.CloseHandle(h);
        }
    }
}
