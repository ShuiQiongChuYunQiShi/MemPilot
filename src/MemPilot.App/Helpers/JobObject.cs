using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MemPilot.Helpers;

/// <summary>
/// 子进程托管（v0.25.0）：把子进程绑进一个 Job Object 并设置 KILL_ON_JOB_CLOSE。
///
/// 为什么必须：Windows 没有 Unix 的进程组信号。`mempilot lease run -- python gen.py` 的
/// 包装进程如果被 taskkill 或崩溃，python 会继续跑——而租约 TTL 到期会把挂起的进程全部恢复，
/// 于是任务和恢复出来的程序抢内存。Job 句柄关闭时内核会终止所有成员进程。
///
/// v0.99.0 硬限：
/// - <paramref name="jobMemoryLimitBytes"/> → JOB_OBJECT_LIMIT_JOB_MEMORY + JobMemoryLimit
///   （整个 Job 的提交内存硬上限；超额分配失败）；
/// - <paramref name="cpuRatePercent"/>（1..100）→ JobObjectCpuRateControlInformation
///   ENABLE | HARD_CAP，CpuRate = percent × 100（内核硬性限速）。
///
/// 降级行为：拿不到/绑不上 Job 或硬限设置失败时 <see cref="IsValid"/> / <see cref="Assign"/>
/// 返回 false（硬限失败即失效，绝不静默降级为"无硬限"）。
/// </summary>
internal sealed class JobObject : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const int JobObjectCpuRateControlInformation = 15;
    private const uint JobObjectLimitJobMemory = 0x200;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private const uint CpuRateControlEnable = 0x1;
    private const uint CpuRateControlHardCap = 0x4;

    private IntPtr _handle;

    public JobObject(long? jobMemoryLimitBytes = null, int? cpuRatePercent = null)
    {
        LastError = "";
        if (jobMemoryLimitBytes is <= 0)
        {
            LastError = "jobMemoryLimitBytes must be > 0";
            return;
        }
        if (cpuRatePercent is < 1 or > 100)
        {
            LastError = "cpuRatePercent must be 1..100";
            return;
        }

        _handle = CreateJobObjectW(IntPtr.Zero, null);
        if (_handle == IntPtr.Zero)
        {
            LastError = "CreateJobObjectW failed: " + Marshal.GetLastWin32Error();
            return;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JobObjectLimitKillOnJobClose
                              | (jobMemoryLimitBytes is > 0 ? JobObjectLimitJobMemory : 0)
            }
        };
        if (jobMemoryLimitBytes is > 0)
            info.JobMemoryLimit = new UIntPtr((ulong)Math.Max(0, jobMemoryLimitBytes.Value));

        if (!SetExtendedInfo(info))
        {
            LastError = "SetInformationJobObject(ExtendedLimit) failed: " + Marshal.GetLastWin32Error();
            Dispose();
            return;
        }
        MemoryLimitApplied = jobMemoryLimitBytes is > 0;

        if (cpuRatePercent is { } percent)
        {
            var cpuInfo = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
            {
                ControlFlags = CpuRateControlEnable | CpuRateControlHardCap,
                CpuRate = (uint)(percent * 100)
            };
            if (!SetCpuRateInfo(cpuInfo))
            {
                LastError = "SetInformationJobObject(CpuRateControl) failed: " + Marshal.GetLastWin32Error();
                Dispose();
                return;
            }
            CpuRateApplied = true;
            CpuRatePercent = percent;
        }
    }

    public bool IsValid => _handle != IntPtr.Zero;
    public bool MemoryLimitApplied { get; private set; }
    public bool CpuRateApplied { get; private set; }
    public int? CpuRatePercent { get; private set; }
    public string LastError { get; private set; } = "";

    public bool Assign(Process process)
    {
        if (_handle == IntPtr.Zero || process == null) return false;
        try { return AssignProcessToJobObject(_handle, process.Handle); }
        catch { return false; }
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        // 关闭句柄 = 触发 KILL_ON_JOB_CLOSE，成员进程全部终止
        try { CloseHandle(_handle); } catch { }
        _handle = IntPtr.Zero;
    }

    private bool SetExtendedInfo(JOBOBJECT_EXTENDED_LIMIT_INFORMATION info)
    {
        int len = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        IntPtr buf = Marshal.AllocHGlobal(len);
        try
        {
            Marshal.StructureToPtr(info, buf, false);
            return SetInformationJobObject(_handle, JobObjectExtendedLimitInformation, buf, (uint)len);
        }
        catch { return false; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private bool SetCpuRateInfo(JOBOBJECT_CPU_RATE_CONTROL_INFORMATION info)
    {
        int len = Marshal.SizeOf<JOBOBJECT_CPU_RATE_CONTROL_INFORMATION>();
        IntPtr buf = Marshal.AllocHGlobal(len);
        try
        {
            Marshal.StructureToPtr(info, buf, false);
            return SetInformationJobObject(_handle, JobObjectCpuRateControlInformation, buf, (uint)len);
        }
        catch { return false; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>测试用：回读内核里生效的 Job 限额（验证硬限真的写进了内核）。</summary>
    internal (long? JobMemoryLimit, uint LimitFlags, uint? CpuRate, uint CpuControlFlags, bool CpuRateRead)
        QueryAppliedLimitsForTests()
    {
        long? mem = null;
        uint flags = 0;
        if (_handle != IntPtr.Zero)
        {
            int len = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                if (QueryInformationJobObject(_handle, JobObjectExtendedLimitInformation, buf, (uint)len, out _))
                {
                    var info = Marshal.PtrToStructure<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(buf);
                    flags = info.BasicLimitInformation.LimitFlags;
                    ulong limit = info.JobMemoryLimit.ToUInt64();
                    if ((flags & JobObjectLimitJobMemory) != 0) mem = (long)limit;
                }
            }
            catch { /* 回读失败按未设置处理 */ }
            finally { Marshal.FreeHGlobal(buf); }
        }
        uint? cpu = null;
        uint cpuFlags = 0;
        bool read = false;
        if (_handle != IntPtr.Zero)
        {
            int len = Marshal.SizeOf<JOBOBJECT_CPU_RATE_CONTROL_INFORMATION>();
            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                if (QueryInformationJobObject(_handle, JobObjectCpuRateControlInformation, buf, (uint)len, out _))
                {
                    var info = Marshal.PtrToStructure<JOBOBJECT_CPU_RATE_CONTROL_INFORMATION>(buf);
                    cpuFlags = info.ControlFlags;
                    cpu = info.CpuRate;
                    read = true;
                }
            }
            catch { }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return (mem, flags, cpu, cpuFlags, read);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
    {
        public uint ControlFlags;
        /// <summary>CpuRate（100..10000）与 Weight 的联合体；本实现只用 CpuRate。</summary>
        public uint CpuRate;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInfoClass,
        IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(IntPtr hJob, int jobObjectInfoClass,
        IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength, out uint returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
