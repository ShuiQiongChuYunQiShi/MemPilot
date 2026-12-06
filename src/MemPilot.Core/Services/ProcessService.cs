using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 进程采集与动作原语。
///
/// v0.9.2（三轮复盘 P2）：按职责拆成 partial —— 本文件保留**采集**（枚举/内存/IO/命令行走/窗口/缓存），
/// <c>ProcessService.Actions.cs</c> 放**处置原语**（终止/挂起/恢复/压缩/QoS/线程）。
/// 拆成 partial 而非新类的理由：两者共享同一个进程句柄语义与 TrustVerifier，且 40+ 处调用点
/// 都写作 `_vm.ProcessService.Xxx(...)`；换类名要改一圈调用点，收益不足以抵消回归风险。
/// </summary>
public partial class ProcessService
{
    private readonly TrustVerifier _trust = new();
    private static DateTime _lastEnumDiagUtc = DateTime.MinValue;

    // ---- caches: scheduled tasks & startup items rarely change; do not spawn schtasks every refresh ----
    private static (DateTime time, List<ScheduledTaskInfo> tasks)? _taskCache;
    private static (DateTime time, List<StartupItem> items)? _startupCache;
    private static readonly object _cacheLock = new();

    // file version metadata cache: GetVersionInfo reads the PE header from disk on every call
    private static void FillVersionInfo(ProcessInfo info)
    {
        var path = info.ExecutablePath;
        if (string.IsNullOrEmpty(path)) return;
        var meta = MemPilot.Helpers.ExeMetadataCache.Read(path);
        info.Company = meta.Company;
        info.ProductName = meta.Product;
        info.FileDescription = meta.Description;
        info.FileVersion = meta.Version;
    }

    private static readonly Dictionary<int, string> _cmdlineCache = new();
    private static readonly object _cmdlineLock = new();

    /// <summary>枚举轮次（v0.39.0）。用于"每 N 轮才采一次"的低频字段。</summary>
    private int _enumRound;

    /// <summary>父进程索引的复用缓冲（v0.39.0）。Clear 保留容量，省掉每轮一次大字典分配。</summary>
    private readonly Dictionary<int, ProcessInfo> _byPidScratch = new();

    /// <summary>
    /// 线程计数每多少轮采一次（v0.39.0）。
    /// 枚举 6900 个线程只为填一个历史统计字段，没必要每轮都做。
    /// </summary>
    private const int ThreadCountSampleEvery = 10;

    /// <summary>
    /// 上次采到的线程数，按 PID 缓存（v0.40.2）。
    ///
    /// 用途：中间轮次沿用上次值，而不是填 -1 哨兵。哨兵会流进 UI 与
    /// samples-*.jsonl（历史统计里每 10 轮就有一个 -1），把平均值变成负数。
    /// PID 复用时旧值最多存活 9 轮，且是"上一轮这个 PID 的线程数"，
    /// 作为展示字段的误差可接受（精确值每 10 轮刷新一次）。
    /// </summary>
    private readonly Dictionary<int, int> _lastThreadCounts = new();

    public SystemMemoryInfo GetSystemMemory()
    {
        var ms = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        NativeMethods.GlobalMemoryStatusEx(ref ms);
        return new SystemMemoryInfo
        {
            TotalPhysicalBytes = (long)ms.ullTotalPhys,
            AvailablePhysicalBytes = (long)ms.ullAvailPhys,
            TotalCommitLimitBytes = (long)ms.ullTotalPageFile,
            TotalCommittedBytes = (long)ms.ullTotalPageFile - (long)ms.ullAvailPageFile,
            MemoryLoadPercent = ms.dwMemoryLoad
        };
    }

    public List<ProcessInfo> EnumerateProcesses()
    {
        var result = new List<ProcessInfo>();
        int restricted = 0; // v0.3.9：本轮读取受限的进程数（诊断用）
        _enumRound++;
        var startupItems = GetStartupItemsCached();
        var scheduledTasks = GetScheduledTasksCached();
        var procs = Process.GetProcesses();
        var tcpCounts = GetTcpConnectionCountsByPid();
        var windowPids = GetVisibleWindowPids();
        // v0.39.0：这里预扫 StartTime 是为了后面 TrimCmdlineCache 判断"PID 是否被复用"，
        // 与循环体里的 info.StartTime 是**同一次**系统查询——合并到一个字典里复用，
        // 不再在循环里重复调 p.StartTime（那是一次 NtQueryInformationProcess）。
        var startTimes = new Dictionary<int, DateTime>(procs.Length);
        foreach (var p in procs)
        {
            try { startTimes[p.Id] = p.StartTime; } catch { }
        }

        foreach (var p in procs)
        {
            // v0.40.2（P1）：**p.ProcessName 必须在 try 内读取**。
            //
            // 旧实现在这里构造 ProcessInfo 并读 p.ProcessName——但进程可能在这一刻退出，
            // 读 ProcessName 会抛 InvalidOperationException（"Process has exited"）。
            // 异常发生在 try 之外 → 整个 EnumerateProcesses 抛出 → **整轮枚举失败**，
            // 一个短命进程退圈就能让 UI 卡住/本轮所有数据丢失。
            //
            // 现在：名字读不到就跳过这一个进程，其余照常。用 Pid 兜底不是为了好看——
            // 它让日志能指向"是谁读不到"，而不是一片空白。
            ProcessInfo info;
            try
            {
                info = new ProcessInfo { Pid = p.Id, Name = p.ProcessName };
            }
            catch
            {
                restricted++;
                continue;
            }
            try
            {
                // v0.39.0：复用预扫的 StartTime，不再重复查询（省一次 NtQueryInformationProcess/进程）。
                info.StartTime = startTimes.TryGetValue(p.Id, out var st) ? st : DateTime.MinValue;
                if (info.StartTime == DateTime.MinValue) info.AccessDenied = true;
                try { info.Memory.HandleCount = p.HandleCount; } catch { }

                // one handle serves path / parent / command line / memory / IO
                CollectDetail(p.Id, p, info);

                // visible window + title
                if (windowPids.TryGetValue(p.Id, out var title))
                {
                    info.HasVisibleWindow = true;
                    info.MainWindowTitle = title;
                }
                else if (_windowEnumDegraded)
                {
                    // v0.9.1：窗口枚举失败时"没查到窗口"不可信——按"可能在使用"处理，
                    // 避免进程被当成无窗口而进入 L4/自动清扫/硬租约挂起候选。
                    info.HasVisibleWindow = true;
                    info.WindowEnumDegraded = true;
                }
                try { if (string.IsNullOrEmpty(info.MainWindowTitle)) info.MainWindowTitle = p.MainWindowTitle ?? ""; } catch { }

                info.IsStartupItem = StartupService.IsStartupPath(info.ExecutablePath, startupItems);
                info.IsScheduledTask = ScheduledTaskService.IsScheduledTaskProcess(info.ExecutablePath, scheduledTasks);

                // file metadata (cached) + trust (cached by path)
                if (!string.IsNullOrEmpty(info.ExecutablePath) && File.Exists(info.ExecutablePath))
                {
                    FillVersionInfo(info);
                    var (verified, subject, issuer) = _trust.Verify(info.ExecutablePath);
                    info.SignatureVerified = verified;
                    info.IsSigned = verified;
                    info.SignatureSubject = subject;
                    info.SignatureIssuer = issuer;
                }

                if (tcpCounts.TryGetValue(p.Id, out var tcpCount)) info.Memory.NetworkConnections = tcpCount;
                try { info.Memory.TotalCpuTime = p.TotalProcessorTime; } catch { }

                // thread COUNT only — the per-thread listing is expensive (one syscall per
                // thread for start time) and needed only on the thread tab, on demand.
                //
                // v0.39.0：改为**低频采集**（每 10 轮一次）。
                // 实测 440 个进程 / 约 6900 个线程，每轮为填这一个历史统计字段
                // 枚举全部线程；而它只用于 UsageRecorder 的 samples-*.jsonl 与 UI 列，
                // 每分钟变一次的数字完全没有必要每秒刷新。
                //
                // v0.40.2：中间轮次**沿用上次的值**，不再写 -1 哨兵。
                // 旧实现写 -1，而 -1 会直接流进 UI 列与 samples-*.jsonl——
                // 于是历史统计里每 9 轮就有 1 个 -1，任何"平均线程数"都被污染成负数，
                // 用户看到的线程数也在 12 / -1 / 12 之间跳。哨兵值不该越过数据边界。
                if (_enumRound % ThreadCountSampleEvery == 0)
                {
                    try { info.Memory.ThreadCount = p.Threads.Count; } catch { }
                    if (info.Memory.ThreadCount > 0) _lastThreadCounts[p.Id] = info.Memory.ThreadCount;
                }
                else if (_lastThreadCounts.TryGetValue(p.Id, out var lastThreads))
                {
                    info.Memory.ThreadCount = lastThreads;
                }
                info.Memory.LastActivityUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                restricted++;
                info.AccessDenied = true;
                info.AccessNote = ex.Message;
            }
            result.Add(info);
        }

        // v0.39.0：显式释放 Process 对象。
        //
        // 这是每轮 440 个 IDisposable 对象，每个内部持一个进程句柄与若干内部缓冲区。
        // 旧实现全靠 GC 终结器回收——终结器队列本身也要占内存，且句柄要等一整轮 GC 才关。
        // 全部信息已采集进 ProcessInfo，这里没有任何后续用途。
        foreach (var p in procs) { try { p.Dispose(); } catch { } }

        // v0.3.9：受限进程过多说明数据通路有问题（提权失败/安全软件拦截），
        // 但每轮都记会把诊断刷满，10 分钟最多记一次。
        if (restricted > 0 && (DateTime.UtcNow - _lastEnumDiagUtc).TotalMinutes >= 10)
        {
            _lastEnumDiagUtc = DateTime.UtcNow;
            Diag.Record("proc-enum", $"{restricted}/{result.Count} 个进程读取受限（提权/安全软件？）");
        }

        // child lists from the parent PIDs we just collected
        // v0.39.0：复用类级字典（Clear 保留容量），不再每轮新建一个与进程数同大的 Dictionary。
        _byPidScratch.Clear();
        foreach (var info in result) _byPidScratch[info.Pid] = info;
        foreach (var info in result)
        {
            if (info.ParentPid != 0 && _byPidScratch.TryGetValue(info.ParentPid, out var parent) && parent != info)
            {
                parent.ChildPids ??= new List<int>();
                parent.ChildPids.Add(info.Pid);
            }
        }

        TrimCmdlineCache(startTimes);
        return result;
    }

    /// <summary>One PROCESS_QUERY_LIMITED_INFORMATION handle serves every query we need.</summary>
    private void CollectDetail(int pid, Process p, ProcessInfo info)
    {
        var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) { info.AccessDenied = true; return; }
        try
        {
            info.ExecutablePath = NativeMethods.GetProcessImageNameWin32(h);
            info.ParentPid = QueryParentPid(h);
            info.CommandLine = GetCommandLineCached(pid, h);
            CollectMemory(h, p, info);
            CollectIo(h, info);
        }
        finally { NativeMethods.CloseHandle(h); }
    }

    /// <summary>On-demand full thread listing (thread tab only) — one syscall per thread.</summary>
    public List<ThreadInfo> EnumerateAllThreads(IEnumerable<ProcessInfo> procs)
    {
        var list = new List<ThreadInfo>();
        foreach (var p in procs)
        {
            try
            {
                using var proc = Process.GetProcessById(p.Pid);
                proc.Refresh();
                foreach (ProcessThread t in proc.Threads)
                {
                    list.Add(new ThreadInfo
                    {
                        Tid = t.Id,
                        OwnerPid = p.Pid,
                        State = t.ThreadState,
                        WaitReason = t.WaitReason,
                        Priority = t.BasePriority,
                        TotalCpuTime = t.TotalProcessorTime,
                        StartTime = SafeStartTime(t)
                    });
                }
            }
            catch { }
        }
        return list;
    }

    private void CollectMemory(IntPtr hProcess, Process p, ProcessInfo info)
    {
        // v0.37.0：只读 K32 一次，不再先读一遍 .NET 属性。
        //
        // 旧实现先用 p.WorkingSet64 / PrivateMemorySize64 / PeakWorkingSet64 等赋值，
        // 紧接着又被 K32GetProcessMemoryInfo 的结果**完全覆盖**——前半段是纯浪费。
        // 而且 Process 的这些属性每个都独立发起一次进程查询（不缓存），
        // 466 个进程 × 5 个属性 = 每轮多出两千多次查询，是枚举 280ms 的一部分。
        //
        // 只有 VirtualBytes / PeakVirtualBytes 保留 .NET 来源——K32 的
        // PROCESS_MEMORY_COUNTERS_EX2 不提供虚拟地址空间总量。
        try
        {
            info.Memory.VirtualBytes = p.VirtualMemorySize64;
            info.Memory.PeakVirtualBytes = p.PeakVirtualMemorySize64;
        }
        catch { info.AccessDenied = true; }

        try
        {
            var counters = new NativeMethods.PROCESS_MEMORY_COUNTERS_EX2();
            counters.cb = (uint)Marshal.SizeOf<NativeMethods.PROCESS_MEMORY_COUNTERS_EX2>();
            if (NativeMethods.K32GetProcessMemoryInfo(hProcess, ref counters, counters.cb))
            {
                info.Memory.WorkingSetBytes = (long)counters.WorkingSetSize;
                info.Memory.PeakWorkingSetBytes = (long)counters.PeakWorkingSetSize;
                info.Memory.PrivateWorkingSetBytes = (long)counters.PrivateWorkingSetSize;
                info.Memory.SharedCommitBytes = (long)counters.SharedCommitUsage;
                info.Memory.CommitBytes = (long)counters.PrivateUsage;
                info.Memory.PrivateBytes = (long)counters.PrivateUsage; // commit charge, single source of truth
                info.Memory.PagedPoolBytes = (long)counters.QuotaPagedPoolUsage;
                info.Memory.NonPagedPoolBytes = (long)counters.QuotaNonPagedPoolUsage;
            }
        }
        catch { }
    }

    private void CollectIo(IntPtr hProcess, ProcessInfo info)
    {
        try
        {
            if (NativeMethods.GetProcessIoCounters(hProcess, out var io))
            {
                info.Memory.IoReadBytes = (long)io.ReadTransferCount;
                info.Memory.IoWriteBytes = (long)io.WriteTransferCount;
                info.Memory.IoReadOps = (long)io.ReadOperationCount;
                info.Memory.IoWriteOps = (long)io.WriteOperationCount;
            }
        }
        catch { }
    }

    private static string QueryImagePath(int pid)
    {
        try
        {
            var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "";
            try { return NativeMethods.GetProcessImageNameWin32(h); }
            finally { NativeMethods.CloseHandle(h); }
        }
        catch { return ""; }
    }

    private static int QueryParentPid(IntPtr hProcess)
    {
        try
        {
            var pbi = new NativeMethods.PROCESS_BASIC_INFORMATION();
            int status = NativeMethods.NtQueryInformationProcess(hProcess, (int)NativeMethods.PROCESSINFOCLASS.ProcessBasicInformation, ref pbi, Marshal.SizeOf<NativeMethods.PROCESS_BASIC_INFORMATION>(), out _);
            if (status == 0) return pbi.InheritedFromUniqueProcessId.ToInt32();
        }
        catch { }
        return 0;
    }

    private static string GetCommandLineCached(int pid, IntPtr hProcess)
    {
        lock (_cmdlineLock)
        {
            if (_cmdlineCache.TryGetValue(pid, out var cached)) return cached;
        }
        string value = QueryCommandLine(hProcess);
        lock (_cmdlineLock)
        {
            _cmdlineCache[pid] = value;
        }
        return value;
    }

    private static string QueryCommandLine(IntPtr hProcess)
    {
        try
        {
            {
                var h = hProcess;
                // ProcessCommandLineInformation (60): two-call pattern, then read UNICODE_STRING
                int bufSize = 0x1000;
                var buf = Marshal.AllocHGlobal(bufSize);
                try
                {
                    int status = NativeMethods.NtQueryInformationProcess(h, 60, buf, bufSize, out int ret);
                    if (status != 0 && ret > bufSize)
                    {
                        Marshal.FreeHGlobal(buf);
                        bufSize = ret;
                        buf = Marshal.AllocHGlobal(bufSize);
                        status = NativeMethods.NtQueryInformationProcess(h, 60, buf, bufSize, out ret);
                    }
                    if (status == 0 && ret >= 16)
                    {
                        int length = Marshal.ReadInt16(buf);
                        IntPtr strPtr = Marshal.ReadIntPtr(buf, 8);
                        if (strPtr != IntPtr.Zero && length > 0)
                            return Marshal.PtrToStringUni(strPtr, length / 2) ?? "";
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        catch { }
        return "";
    }

    private static void TrimCmdlineCache(Dictionary<int, DateTime> liveStartTimes)
    {
        lock (_cmdlineLock)
        {
            if (_cmdlineCache.Count < 512) return;   // v0.14：4096→512（500 进程足够，更早回收死 PID 的命令行字符串）
            var live = new HashSet<int>(liveStartTimes.Keys);
            var dead = _cmdlineCache.Keys.Where(k => !live.Contains(k)).ToList();
            foreach (var k in dead) _cmdlineCache.Remove(k);
        }
    }

    private DateTime SafeStartTime(ProcessThread t)
    {
        try { return t.StartTime; } catch { return DateTime.MinValue; }
    }

    /// <summary>PID -> main window title. Filters cloaked (UWP suspended shells), tool windows
    /// and untitled windows so background helper windows don't count as "user is using it".</summary>
    private Dictionary<int, string> GetVisibleWindowPids()
    {
        var map = new Dictionary<int, string>();
        int windowFailures = 0;
        try
        {
            NativeMethods.EnumWindows((hWnd, lParam) =>
            {
                try
                {
                    if (!NativeMethods.IsWindowVisible(hWnd)) return true;
                    int exStyle = NativeMethods.GetWindowLong(hWnd, -20 /*GWL_EXSTYLE*/);
                    if ((exStyle & 0x80 /*WS_EX_TOOLWINDOW*/) != 0) return true;
                    if (NativeMethods.DwmGetWindowAttribute(hWnd, 14 /*DWMWA_CLOAKED*/, out var cloaked, 4) == 0 && cloaked != 0) return true;
                    if (NativeMethods.GetWindowTextLength(hWnd) == 0) return true;
                    NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
                    if (pid != 0 && !map.ContainsKey((int)pid))
                    {
                        var sb = new System.Text.StringBuilder(256);
                        NativeMethods.GetWindowText(hWnd, sb, 256);
                        map[(int)pid] = sb.ToString();
                    }
                }
                catch { windowFailures++; }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            // v0.9.1（复盘 P1）：EnumWindows 整体失败时旧实现返回空 map，
            // 等于"所有进程都没窗口"——而"无窗口"正是 L4/自动清扫/硬租约挂起的准入条件。
            // 标记降级，让调用方按"无法判断"处理（fail-safe：不当作无窗口）。
            Helpers.Diag.Record("proc:windows", ex);
            _windowEnumDegraded = true;
            return map;
        }
        if (windowFailures > 0)
            Helpers.Diag.Record("proc:windows", $"{windowFailures} 个窗口读取失败（其余正常）");
        return map;
    }

    /// <summary>窗口枚举是否降级（此时"无窗口"不可信）。</summary>
    private static bool _windowEnumDegraded;

    private Dictionary<int, int> GetTcpConnectionCountsByPid()
    {
        var dict = new Dictionary<int, int>();
        try
        {
            uint size = 0;
            NativeMethods.GetExtendedTcpTable(IntPtr.Zero, ref size, true, NativeMethods.AF_INET, NativeMethods.TCP_TABLE_OWNER_PID_ALL, 0);
            if (size == 0) return dict;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                uint ret = NativeMethods.GetExtendedTcpTable(buf, ref size, true, NativeMethods.AF_INET, NativeMethods.TCP_TABLE_OWNER_PID_ALL, 0);
                if (ret == 0)
                {
                    int num = Marshal.ReadInt32(buf);
                    int rowSize = Marshal.SizeOf<NativeMethods.MIB_TCPROW_OWNER_PID>();
                    IntPtr rowPtr = buf + 4;
                    for (int i = 0; i < num; i++)
                    {
                        var row = Marshal.PtrToStructure<NativeMethods.MIB_TCPROW_OWNER_PID>(rowPtr);
                        dict[(int)row.dwOwningPid] = dict.TryGetValue((int)row.dwOwningPid, out var c) ? c + 1 : 1;
                        rowPtr += rowSize;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { }
        return dict;
    }

    // ---- caches for slow external data ----

    /// <summary>v0.22.0：schtasks.exe 后台刷新状态（0=空闲，1=刷新中），避免并发重复启动。</summary>
    private static int _taskRefreshRunning;

    /// <summary>
    /// 计划任务列表（10 分钟 TTL）。
    /// v0.22.0：**过期时先返回旧数据并在线程池刷新**（stale-while-revalidate）。
    /// 旧实现在过期的瞬间同步跑 `schtasks.exe /query`（实测 0.6–0.9s），在枚举阶段里
    /// 制造了 11 分钟节律的慢 tick（self-*.jsonl 实证）。首次无缓存时才同步。
    /// </summary>
    public static List<ScheduledTaskInfo> GetScheduledTasksCached()
    {
        List<ScheduledTaskInfo>? stale = null;
        lock (_cacheLock)
        {
            if (_taskCache != null)
            {
                if ((DateTime.UtcNow - _taskCache.Value.time).TotalMinutes < 10)
                    return _taskCache.Value.tasks;
                stale = _taskCache.Value.tasks;
            }
        }

        if (stale != null)
        {
            StartBackgroundTaskRefresh();
            return stale;
        }

        var tasks = new ScheduledTaskService().Enumerate();
        lock (_cacheLock) { _taskCache = (DateTime.UtcNow, tasks); }
        return tasks;
    }

    private static void StartBackgroundTaskRefresh()
    {
        if (Interlocked.Exchange(ref _taskRefreshRunning, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                var tasks = new ScheduledTaskService().Enumerate();
                lock (_cacheLock) { _taskCache = (DateTime.UtcNow, tasks); }
            }
            catch { /* 刷新失败：保留旧缓存，下个 tick 再试 */ }
            finally { Interlocked.Exchange(ref _taskRefreshRunning, 0); }
        });
    }

    public static List<StartupItem> GetStartupItemsCached()
    {
        lock (_cacheLock)
        {
            if (_startupCache != null && (DateTime.UtcNow - _startupCache.Value.time).TotalMinutes < 5)
                return _startupCache.Value.items;
        }
        var items = new StartupService().Enumerate();
        lock (_cacheLock) { _startupCache = (DateTime.UtcNow, items); }
        return items;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate bool EmptyWsDelegate(IntPtr hProcess);
}
