using System.Diagnostics;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// Executes cleanup actions (the L0-L4 ladder) and builds/executes make-room plans.
/// Action semantics:
///   L1 trim: pushes private working set to standby — cheap, safe, best-effort.
///   L2 suspend: freezes CPU activity only; does NOT free memory. Tracked in SuspendRegistry.
///   L3 graceful close: WM_CLOSE to owned windows, waits for exit, optional L4 escalation.
///   L4 force kill: last resort, never applied automatically by the resident engine.
/// </summary>
public class CleanupEngine
{
    private readonly ProcessService _procs;
    private readonly AuditLogger _audit;
    private readonly NativeMemoryCleanerService _memCleaner = new();
    public SuspendRegistry Suspended { get; }
    public DisposalRegistry Disposals { get; }

    public CleanupEngine(ProcessService procs, AuditLogger audit, string dataDir)
    {
        _procs = procs;
        _audit = audit;
        Suspended = new SuspendRegistry(dataDir);
        Disposals = new DisposalRegistry(dataDir);
        TrimFeedback = new TrimFeedbackStore(dataDir);   // v0.25.0：压缩收益历史
    }

    /// <summary>压缩收益历史（v0.25.0）。排序用它把"工作集大"换成"预计可回收"。</summary>
    public TrimFeedbackStore TrimFeedback { get; }

    public record ActionResult(bool Success, string Message, bool Exited);

    public record BatchTrimResult(int Trimmed, int Failed, long FreedBytes, long SignedFreedBytes = 0);

    /// <summary>
    /// 压缩给定候选集的工作集（EmptyWorkingSet）。只压缩、不结束任何进程。
    ///
    /// v0.9.2（三轮复盘 P2）：**不再内部筛选**——原来这里用的是全套 6 份安全判定里最弱的一份
    /// （只看受保护/系统/安全/反作弊/驱动 + CPU），不看用途、音频、白名单、最小存活期。
    /// 现在要求调用方传入已筛选的候选集（`TrimSelection.BuildSafeTrimSet`），
    /// 保证"什么问题都不看"的路径不存在；自身 PID 仍然无条件排除。
    /// </summary>
    /// <param name="applyEcoQos">
    /// v0.30.0：压缩前先给目标进程设 EcoQoS + 内存优先级 VERY_LOW。
    ///
    /// 为什么：`EmptyWorkingSet` 只把页面挪到 standby list，进程下次访问会软缺页读回
    /// （实测 175 μs/MB，压 500MB 回读要 87ms）。降优先级后调度器更不倾向把 CPU 给它，
    /// 页面回弹更慢、更少，从而减少"压了又长回来"的循环——这正是 TrimFlow 的做法。
    /// 归还时不需要恢复：EcoQoS 与内存优先级都是可逆的调度提示，进程重启即复位；
    /// 且我们只在"用户不用的后台"上设置，恢复意义有限（用户手动取消见右键菜单）。
    /// 失败不影响压缩主流程。
    /// </param>
    public BatchTrimResult TrimWorkingSets(List<ProcessInfo> procs, bool applyEcoQos = false)
    {
        long before = _procs.GetSystemMemory().AvailablePhysicalBytes;
        int ok = 0, fail = 0, self = Environment.ProcessId;
        // v0.29.0（P0）：记录被压缩的进程名，写进审计 Details。
        // 事故依据：2026-11-30 的 L1TrimAll 审计只有"压缩 91 个"，Details 为空，
        // 线上无法判断是否压到了游戏——排查只能靠猜与外部监测脚本。
        var trimmedNames = new List<string>(procs.Count);
        var failedNames = new List<string>();
        var ecoPids = new List<int>();
        foreach (var p in procs)
        {
            if (p.Pid == self) continue;      // 永远不压自己

            // v0.30.0：先降调度优先级再压缩，减少回弹（失败不影响主流程）
            // v0.31.0：加约束——EcoQoS 是**持久状态改变**（进程重启才复位），
            // 只对"确实没人用"的进程设置：无窗口 + 几乎零 CPU + 几乎零 IO。
            // 复用游戏态的收紧门槛（1% / 256KB/s），比平时的 5%/1MB 更严——
            // 因为这里改的是进程的调度优先级，不只是把页面挪走。
            if (applyEcoQos && IsEcoQosSafe(p))
            {
                try
                {
                    _procs.SetEcoMode(p.Pid, true);
                    _procs.SetMemoryPriority(p.Pid, 1);   // MEMORY_PRIORITY_VERY_LOW
                    ecoPids.Add(p.Pid);
                }
                catch { }
            }

            // v0.25.0：逐进程测"压前工作集 → 压后工作集"，喂给排序用的历史释放率。
            // 读不到（进程已退出 / 权限）就用快照值或跳过观测，绝不影响清理本身。
            long wsBefore = p.Memory.PrivateWorkingSetBytes;
            try
            {
                long live = _procs.ReadPrivateWorkingSet(p.Pid);
                if (live > 0) wsBefore = live;
            }
            catch { }

            try { _procs.TrimWorkingSet(p.Pid); ok++; trimmedNames.Add(p.Name); }
            catch { fail++; failedNames.Add(p.Name); continue; }

            try
            {
                long wsAfter = _procs.ReadPrivateWorkingSet(p.Pid);
                if (wsBefore > 0 && wsAfter >= 0 && wsAfter < wsBefore)
                    // v0.26.0：只登记，60 秒后再结算回弹——"压完能压到 0"人人都能做到，
                    // 区别在于会不会马上长回来（v0.25.0 的即时指标全是 1.0，没有区分度）。
                    TrimFeedback.BeginObservation(p.Name, p.Pid, p.StartTime, wsBefore, wsAfter,
                        DateTime.UtcNow);
            }
            catch { }
        }
        TrimFeedback.Flush();
        long after = _procs.GetSystemMemory().AvailablePhysicalBytes;
        // v0.68.0（Q07）：保留带符号净差——FreedBytes 仍是"释放量"（非负），
        // 但调用方需要方向时读 SignedFreedBytes（系统噪声可能让可用内存反而下降）。
        long signedDelta = after - before;
        long freed = Math.Max(0, signedDelta);
        _audit.Log(new AuditEntry
        {
            Action = "L1TrimAll",
            Target = "-",
            Level = "L1Trim",
            Result = $"压缩 {ok} 个进程工作集（失败 {fail}），可用内存 +{freed / 1048576.0:F0} MB",
            MemoryBeforeBytes = before,
            MemoryAfterBytes = after,
            // v0.29.0：进程名单进审计，线上可追溯"压了谁"。截断到 60 个，
            // 避免单条审计过大（完整名单在批量日志里意义有限，关键是有没有可疑进程）。
            Details = BuildTrimDetails(trimmedNames, failedNames)
                      + (ecoPids.Count > 0 ? $"；已设效率模式 {ecoPids.Count} 个" : "")
        });
        return new BatchTrimResult(ok, fail, freed, signedDelta);
    }

    /// <summary>
    /// 是否允许给这个进程设 EcoQoS / VERY_LOW 内存优先级（v0.31.0）。
    ///
    /// 为什么需要额外判据：压缩工作集是**可逆**的（进程访问就软缺页读回），
    /// 而 EcoQoS 是**持久状态改变**——它改的是进程的调度策略与内存优先级，
    /// 只有进程重启才复位。误设在一个正在跑编译/推理的后台上，会让它一直跑不快，
    /// 而用户完全不知道发生了什么。
    ///
    /// 门槛比平时更严：复用游戏态的 1% CPU / 256KB IO（平时是 5% / 1MB），
    /// 并要求无窗口。调用方已经过 DisposalGuard，这里只补"够不够闲"这一层。
    ///
    /// v0.43.0：改为 <c>internal</c> 以便单测直接覆盖（csproj 已有 InternalsVisibleTo，
    /// 先例见本文件的 IsStillSameProcess）。此前它是 private 且**零测试覆盖**——
    /// 这个"够不够闲"的判定从来没被单独验证过。
    /// </summary>
    internal static bool IsEcoQosSafe(ProcessInfo p)
    {
        // v0.43.0（P1）：输入法即使进了候选也不得降优先级。
        //
        // 缺陷现场（2026-12-07 真机）：wetype_server 的 Private 632 MB / WorkingSet 183 MB。
        // 它是输入法引擎，天然没有窗口、低 CPU——正好通过下面所有判据。
        // 但 EcoQoS + MEMORY_PRIORITY_VERY_LOW 是**持久状态改变**（进程重启才复位），
        // 比压缩本身后果更重：它会让引擎长期被调度器排到最后，每次击键都慢。
        //
        // 这是一个独立于 DisposalGuard 的最后防线：即使将来有调用点绕过 guard
        // 直接把进程塞进 TrimWorkingSets，这里也不会给它降优先级。
        if (DisposalGuard.IsInputMethod(p.Name)) return false;
        if (p.HasVisibleWindow) return false;
        if (p.Memory.CpuPercent >= DisposalContext.GameActiveMaxCpuPercent) return false;
        double io = p.Memory.IoReadRateBytesPerSec + p.Memory.IoWriteRateBytesPerSec;
        if (io >= DisposalContext.GameActiveMaxIoBytesPerSec) return false;
        // 工作/娱乐/AI 用途的进程哪怕暂时闲着也别降优先级——用户随时会切回去
        if (p.Workload is WorkloadKind.Work or WorkloadKind.Ai or WorkloadKind.Entertainment) return false;
        return true;
    }

    /// <summary>
    /// 批量压缩的审计详情（v0.29.0）：列出被压缩的进程名。
    ///
    /// 为什么需要：2026-11-30 的断网事故排查时，`L1TrimAll` 审计只有"压缩 91 个"，
    /// Details 为空，无法判断游戏是否在名单里，只能靠外部 ping 监测反推。
    /// 名单按进程名去重计数（同名多 PID 合成 "name×3"），最多列 60 项。
    /// </summary>
    private static string BuildTrimDetails(List<string> trimmed, List<string> failed)
    {
        const int MaxNames = 60;
        static string Summarize(List<string> names)
        {
            var grouped = names
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key)
                .ToList();
            if (grouped.Count <= MaxNames) return string.Join(", ", grouped);
            return string.Join(", ", grouped.Take(MaxNames)) + $" 等 {grouped.Count - MaxNames} 种";
        }

        var parts = new List<string>();
        if (trimmed.Count > 0) parts.Add("压缩: " + Summarize(trimmed));
        if (failed.Count > 0) parts.Add("失败: " + Summarize(failed));
        return parts.Count == 0 ? "" : string.Join(" | ", parts);
    }

    /// <param name="suspendReason">L2 挂起写进账本的原因（v0.24.0）。租约挂起传"租约挂起"，
    /// 这样启动时可以识别"租约期间崩溃留下的孤儿"并自动恢复——旧实现硬编码"手动挂起"，
    /// 而租约账本只在内存，崩溃重启后那批进程没有任何恢复路径。</param>
    /// <param name="guard">
    /// v0.31.0：**必填**。v0.30.0 时它是可选参数（默认 null），结果 9 处调用点里只有 1 处传了——
    /// 而源码守卫测试只断言"文件里出现过 guard:"，于是假绿。改成必填后，漏传是编译错误，
    /// 不再依赖任何人记得。
    ///
    /// 用户显式手动操作传 <see cref="DisposalContext.ManualOverride"/>=true 的上下文
    /// （越过偏好性拒绝，但不越过安全不变式）。
    /// </param>
    public ActionResult Execute(ProcessInfo p, CleanupActionLevel level, int gracefulTimeoutSec,
        DisposalContext guard,
        bool escalateToKill = false, string suspendReason = "手动挂起")
    {
        if (guard == null) return new ActionResult(false, "缺少安全网关上下文，已拒绝执行", false);

        // v0.30.0：安全网关（在 TOCTOU 复检之前——先判"该不该动"，再判"动的是不是同一个"）。
        {
            var kind = level switch
            {
                CleanupActionLevel.L1Trim => DisposalKind.L1Trim,
                CleanupActionLevel.L2Suspend => DisposalKind.L2Suspend,
                CleanupActionLevel.L3GracefulClose => DisposalKind.L3Close,
                CleanupActionLevel.L4ForceKill => DisposalKind.L4Kill,
                _ => DisposalKind.L1Trim,
            };
            var verdict = DisposalGuard.Check(p, kind, guard);
            if (!verdict.Allowed)
            {
                _audit.Log(new AuditEntry
                {
                    Action = level.ToString(),
                    Target = $"{p.Name} (PID {p.Pid})",
                    Level = level.ToString(),
                    Result = $"拒绝：{verdict.Detail}" + (guard.ManualOverride ? "（手动操作仍未越过安全不变式）" : "")
                });
                return new ActionResult(false, verdict.Detail, false);
            }
        }

        // v0.18.0（P0）：复检与动作共用同一句柄，消除 TOCTOU。
        // 旧实现按 PID 复检一次、再按 PID OpenProcess 一次——两次打开之间进程可能退出、
        // PID 被复用，复检通过不代表动作打在同一对象上。
        // L2 及以上必须验证通过才动手；启动时间读不到（MinValue）一律拒绝——挂起登记会把
        // 这个未知值写进 SuspendRegistry，到期恢复必然比对失败，进程会永久挂起。
        // L1 只压缩工作集、不改变进程状态，验证失败时回退按 PID 执行（零风险动作不该被连坐）。
        IntPtr handle = IntPtr.Zero;
        if (level >= CleanupActionLevel.L2Suspend)
        {
            uint access = level switch
            {
                CleanupActionLevel.L2Suspend => NativeMethods.PROCESS_SUSPEND_RESUME,
                CleanupActionLevel.L4ForceKill => NativeMethods.PROCESS_TERMINATE,
                _ => escalateToKill
                    ? NativeMethods.PROCESS_TERMINATE | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION
                    : NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION
            };
            handle = _procs.OpenVerified(p.Pid, access, p.StartTime);
            if (handle == IntPtr.Zero)
            {
                var msg = p.StartTime == DateTime.MinValue
                    ? "无法确认进程身份（读不到启动时间），已拒绝执行"
                    : $"目标已不是原进程（PID {p.Pid} 可能已被复用或已退出），已拒绝执行";
                _audit.Log(new AuditEntry
                {
                    Action = level.ToString(),
                    Target = $"{p.Name} (PID {p.Pid})",
                    Level = level.ToString(),
                    Result = "跳过：" + msg
                });
                return new ActionResult(false, msg, false);
            }
        }
        else if (level == CleanupActionLevel.L1Trim)
        {
            handle = _procs.OpenVerified(p.Pid,
                NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_SET_QUOTA, p.StartTime);
        }

        long before = _procs.GetSystemMemory().AvailablePhysicalBytes;
        string result;
        bool exited = false;
        try
        {
            switch (level)
            {
                case CleanupActionLevel.L1Trim:
                    {
                        // v0.13.0 遥测修复：记录被压缩进程自己的私有工作集差值（旧的全局
                        // Before/After 在 0.6s 窗口里全是系统噪声，出现"回收后可用反而降"的假账）
                        long wsBefore = handle != IntPtr.Zero
                            ? _procs.ReadPrivateWorkingSetHandle(handle)
                            : _procs.ReadPrivateWorkingSet(p.Pid);
                        if (handle != IntPtr.Zero) _procs.TrimWorkingSetHandle(handle);
                        else _procs.TrimWorkingSet(p.Pid);
                        System.Threading.Thread.Sleep(300);
                        long wsAfter = handle != IntPtr.Zero
                            ? _procs.ReadPrivateWorkingSetHandle(handle)
                            : _procs.ReadPrivateWorkingSet(p.Pid);
                        result = wsBefore > 0 && wsAfter >= 0
                            ? $"工作集已回收（该进程私有工作集 {wsBefore / 1048576.0:F0} → {wsAfter / 1048576.0:F0} MB）"
                            : "工作集已回收";
                    }
                    break;
                case CleanupActionLevel.L2Suspend:
                    // v0.68.0（Q04）：**先写意图再动作**。意图落盘失败 = 放弃动作，
                    // 否则进程已冻结而记录只在内存里——崩溃/重启后永久失联。
                    if (!Suspended.AddIntent(p.Pid, p.StartTime, p.Name, suspendReason))
                    {
                        result = "挂起记录未能落盘，已放弃挂起（避免进程失联）";
                        return new ActionResult(false, result, false);
                    }
                    try
                    {
                        _procs.SuspendProcessHandle(handle);
                    }
                    catch
                    {
                        Suspended.Remove(p.Pid);   // 动作失败：清掉意图（没有恢复义务）
                        throw;
                    }
                    // 动作已生效：状态转 suspended（落盘失败时记录仍保留为 intent，重载后待核对）
                    Suspended.MarkSuspended(p.Pid);
                    result = "进程已挂起（可在“已挂起”中恢复）";
                    break;
                case CleanupActionLevel.L3GracefulClose:
                    // 句柄所有权转移给 GracefulClose（它在 finally 里关闭）
                    var r = GracefulClose(p, gracefulTimeoutSec, escalateToKill, handle);
                    handle = IntPtr.Zero;
                    result = r.message; exited = r.exited;
                    break;
                case CleanupActionLevel.L4ForceKill:
                    _procs.TerminateProcessHandle(handle);
                    result = "已强制结束";
                    exited = true;
                    break;
                default:
                    result = "级别无效";
                    break;
            }
        }
        catch (Exception ex)
        {
            result = "失败: " + ex.Message;
        }
        finally
        {
            ProcessService.CloseProcessHandle(handle);   // L3 转移所有权时 handle 已置零
        }
        long after = _procs.GetSystemMemory().AvailablePhysicalBytes;
        _audit.Log(new AuditEntry
        {
            Action = level.ToString(),
            Target = $"{p.Name} (PID {p.Pid})",
            Level = level.ToString(),
            Result = result,
            MemoryBeforeBytes = before,
            MemoryAfterBytes = after,
            Details = p.CategoryReason
        });
        WindowsEventLog.TryWrite($"MemPilot {level}: {p.Name} (PID {p.Pid}) -> {result}");
        // keep a relaunchable record of close/kill attempts (the closest thing to an undo)
        if (level is CleanupActionLevel.L3GracefulClose or CleanupActionLevel.L4ForceKill)
        {
            Disposals.Add(new DisposalRecord
            {
                Pid = p.Pid,
                Name = p.Name,
                ExePath = p.ExecutablePath,
                Action = level.ToString(),
                Exited = exited
            });
        }
        return new ActionResult(result.StartsWith("失败") == false, result, exited);
    }

    /// <summary>
    /// 目标是否仍是快照里那个进程：PID 相同且启动时间一致（PID 复用会拿到不同 startTime）。
    /// v0.18.0（P0）：StartTime 未知时由「放行」改为**拒绝**。旧行为会把 DateTime.MinValue
    /// 写进 SuspendRegistry，到期恢复时 IsAliveSame 必然比对失败 → 进程永久挂起且记账被清除，
    /// 比「不能处置」严重得多。动作路径已改用 OpenVerified 共用同一句柄（见 Execute）。
    /// </summary>
    internal static bool IsStillSameProcess(ProcessInfo p)
    {
        if (p.Pid <= 0 || p.StartTime == DateTime.MinValue) return false;
        try
        {
            using var live = System.Diagnostics.Process.GetProcessById(p.Pid);
            return live.StartTime == p.StartTime;
        }
        catch { return false; }   // 进程已退出 / 无法打开 → 不能确认是同一个
    }

    /// <summary>
    /// 定时挂起（v0.15.0）：挂起并登记到期恢复时刻。到期由 ResidentEngine 的
    /// ResumeExpiredSuspends 自动恢复；应用关闭期间到期则在下次启动时补恢复。
    /// 沿用 Execute 的 (pid,startTime) 复检，防止 PID 复用挂错进程。
    /// </summary>
    public ActionResult SuspendTimed(ProcessInfo p, string reason, TimeSpan holdDuration,
        DisposalContext? guard = null, string? owner = null)
    {
        // v0.31.0：定时挂起也是处置，必须过网关（此前完全绕过——垃圾建议卡的"挂起 2h/8h"
        // 只依赖上游 JunkSweeper 的过滤，而候选快照可能已经过期）。
        if (guard != null)
        {
            var verdict = DisposalGuard.Check(p, DisposalKind.L2Suspend, guard);
            if (!verdict.Allowed)
            {
                _audit.Log(new AuditEntry
                {
                    Action = "L2Suspend",
                    Target = $"{p.Name} (PID {p.Pid})",
                    Level = "L2Suspend",
                    Result = $"拒绝：{verdict.Detail}"
                });
                return new ActionResult(false, verdict.Detail, false);
            }
        }

        // v0.18.0：身份未知直接拒绝——否则登记的是 MinValue，到期恢复必然失败。
        if (p.StartTime == DateTime.MinValue)
            return new ActionResult(false, "无法确认进程身份（读不到启动时间），已拒绝挂起", false);
        var handle = _procs.OpenVerified(p.Pid, NativeMethods.PROCESS_SUSPEND_RESUME, p.StartTime);
        if (handle == IntPtr.Zero)
            return new ActionResult(false, "目标已不是原进程（PID 可能已被复用或已退出），已拒绝", false);
        // v0.68.0（Q04）：**动作前先写意图**。旧顺序是"先挂起、后记账"——Save 失败只写诊断，
        // 进程已冻结而记录只在内存里，崩溃后就是无人恢复的僵尸。意图落盘失败直接放弃动作。
        if (!Suspended.AddIntent(p.Pid, p.StartTime, p.Name, reason,
                DateTime.UtcNow + holdDuration, owner))
            return new ActionResult(false, "挂起记录未能落盘，已放弃动作（避免进程失联）", false);

        try
        {
            _procs.SuspendProcessHandle(handle);
        }
        catch (Exception ex)
        {
            Suspended.Remove(p.Pid);   // 动作失败：清掉意图
            return new ActionResult(false, "挂起失败: " + ex.Message, false);
        }
        finally
        {
            ProcessService.CloseProcessHandle(handle);
        }

        // 动作已生效：状态转 suspended。落盘失败仍保留 intent 记录（重载后待核对），
        // 记录与动作不一致时宁可多一条待核对，也不让义务消失。
        Suspended.MarkSuspended(p.Pid);
        _audit.Log(new AuditEntry
        {
            Action = "L2Suspend",
            Target = $"{p.Name} (PID {p.Pid})",
            Level = "L2Suspend",
            Result = $"定时挂起 {holdDuration.TotalHours:F0} 小时（{reason}），到期自动恢复"
        });
        return new ActionResult(true, $"已挂起 {holdDuration.TotalHours:F0} 小时，到期自动恢复", false);
    }

    /// <summary>
    /// 按记录恢复（v0.17.0）：先复检 (pid, startTime)，再调 Resume——定时挂起记录可能
    /// 存活数小时，期间原进程退出、PID 被复用时，绝不能再调 ResumeProcess（会恢复错进程）。
    /// </summary>
    public ActionResult ResumeRecord(MemPilot.Models.SuspendRecord rec)
    {
        // v0.18.0：MinValue 记录无法安全恢复（按 PID 恢复可能恢复错进程）——清除并留审计。
        if (rec.StartTime == DateTime.MinValue)
        {
            Suspended.Remove(rec.Pid);
            _audit.Log(new AuditEntry
            {
                Action = "Resume",
                Target = $"{rec.Name} (PID {rec.Pid})",
                Level = "Resume",
                Result = "跳过：挂起记录没有可靠的启动时间，无法安全恢复（可能恢复错进程），请手动检查该进程"
            });
            return new ActionResult(false, "挂起记录没有可靠的启动时间，无法安全恢复", false);
        }
        // v0.68.0（Q04）：区分四种结果——"暂时不可读"不能当"已退出"并删除记录。
        var liveness = SuspendRegistry.Probe(rec);
        if (liveness == SuspendLiveness.Unreadable)
            return new ActionResult(false, "身份暂时不可读（权限/安全软件），保留挂起记录等待重试", false);
        if (liveness != SuspendLiveness.AliveSame)
        {
            Suspended.Remove(rec.Pid);   // 进程明确已退出 / PID 复用
            return new ActionResult(false, "进程已退出或 PID 已被复用，无需恢复", false);
        }
        return Resume(rec.Pid, rec.Name, rec.StartTime);
    }

    /// <summary>(pid, startTime) 是否仍是同一个活着的进程。</summary>
    public static bool IsAliveSame(int pid, DateTime startUtc)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.StartTime.ToUniversalTime() == startUtc.ToUniversalTime();
        }
        catch { return false; }
    }

    /// <summary>租约挂起写进账本的原因（v0.24.0）。稳定标识。</summary>
    public const string LeaseSuspendReason = "租约挂起";

    /// <summary>
    /// 恢复指定负责人留下的挂起记录（v0.24.0；v0.45.0 改为按 <see cref="SuspendRecord.Owner"/>
    /// 而不是 Reason 文本匹配）。保留给"明确知道要恢复哪一类"的调用方。
    /// </summary>
    public (int restored, int failed) ResumeOrphans(string owner)
    {
        int restored = 0, failed = 0;
        foreach (var r in Suspended.LiveRecords()
                     .Where(x => string.Equals(x.Owner, owner, StringComparison.Ordinal)).ToList())
        {
            var res = Resume(r.Pid, r.Name, r.StartTime);
            if (res.Success) restored++; else failed++;
        }
        return (restored, failed);
    }

    /// <summary>
    /// 启动时按「**有没有人负责叫醒它**」分流恢复（v0.42.0，取代按 reason 精确匹配）。
    ///
    /// ## 缺陷现场（2026-11-26 实证，8 个进程永久挂起）
    /// 10:46:50 挂起 8 个（msedge×6 + wetype_update + wetype_server），
    /// `suspended.json.bak-184939` 显示它们 `Reason = "手动挂起"`、`ResumeAtUtc = null`。
    ///
    /// 同一分钟里第二批 8 个（10:49:55）`Reason = "租约挂起"`，
    /// 10:50:40 被 `ResumeOrphans("租约挂起")` 全部唤醒。
    ///
    /// 第一批因为 **reason 字符串不相等**，永远进不了任何自动恢复路径——
    /// 它们既没有到期时间（`null`），也不匹配孤儿恢复的精确字符串。
    /// 两批外观完全相同（同一秒挂起、同类进程），只因为一个字符串字段被区别对待。
    ///
    /// ## 新判据：不是「谁挂的」，而是「有没有人负责叫醒它」
    ///
    /// | 记录特征 | 有义务？ | 处理 |
    /// |---|---|---|
    /// | `ResumeAtUtc != null` | 有（到期恢复） | 交给 `ResumeExpiredSuspends`，这里跳过 |
    /// | `Reason` 以租约挂起开头 | 有（租约结束归还） | **恢复** |
    /// | 其余（手动挂起、无到期） | **无** | **不擅自恢复**，计入 `orphaned` 并留证据 |
    ///
    /// 为什么「无义务」的不自动恢复：用户手动挂起可能是故意的（游戏前腾内存），
    /// 重启后擅自唤醒等于否决了用户的意图。但它们必须**可见**——
    /// 旧实现的错误是让它们静默消失。
    ///
    /// 用 `StartsWith` 而非 `==`：重试分支曾把 Reason 改写成
    /// `"租约挂起（恢复失败，5 分钟后重试）"`，精确相等会把它变成孤儿（v0.42.0 已修 A3，
    /// 但历史数据里仍可能有这种后缀，必须兼容）。
    /// </summary>
    public (int restored, int failed, int orphaned) ResumeOrphansOnStartup()
    {
        int restored = 0, failed = 0, orphaned = 0;

        foreach (var r in Suspended.LiveRecords())
        {
            // 有到期时间的归 ResumeExpiredSuspends 管，这里不重复处理
            if (r.ResumeAtUtc != null) continue;

            // v0.45.0：读结构化 Owner，不读 Reason 文本。
            // 旧账本在 SuspendRegistry 加载时已迁移出 Owner（SuspendOwners.Infer），
            // 所以这里不再需要 StartsWith 兼容分支。
            bool hasOwner = string.Equals(r.Owner, SuspendOwners.Lease, StringComparison.Ordinal);

            if (!hasOwner)
            {
                // 无负责人：不唤醒，但必须留证据（旧实现是彻底静默）
                orphaned++;
                _audit.Log(new AuditEntry
                {
                    Action = "L2OrphanNoOwner",
                    Target = $"{r.Name} (PID {r.Pid})",
                    Level = "Resume",
                    Result = $"上次运行遗留的挂起记录，无自动恢复义务（原因：{r.Reason}）；"
                           + "保留在「已挂起」页等你手动恢复"
                });
                continue;
            }

            var res = Resume(r.Pid, r.Name, r.StartTime);
            if (res.Success) restored++; else failed++;
        }

        return (restored, failed, orphaned);
    }

    public ActionResult Resume(int pid, string name, DateTime expectedStartTime = default)
    {
        long before = _procs.GetSystemMemory().AvailablePhysicalBytes;
        string result;
        IntPtr handle = IntPtr.Zero;
        try
        {
            if (expectedStartTime != default)
            {
                // v0.18.0：句柄级验证 + 动作用同一句柄（恢复错进程比不恢复更糟）
                handle = _procs.OpenVerified(pid, NativeMethods.PROCESS_SUSPEND_RESUME, expectedStartTime);
                if (handle == IntPtr.Zero) throw new Exception("进程已退出或 PID 已被复用，无需恢复");
                _procs.ResumeProcessHandle(handle);
            }
            else
            {
                _procs.ResumeProcess(pid);   // UI 明确指定进程的手动恢复
            }
            Suspended.Remove(pid);
            result = "进程已恢复";
        }
        catch (Exception ex) { result = "失败: " + ex.Message; }
        finally { ProcessService.CloseProcessHandle(handle); }
        long after = _procs.GetSystemMemory().AvailablePhysicalBytes;
        _audit.Log(new AuditEntry
        {
            Action = "Resume",
            Target = $"{name} (PID {pid})",
            Level = "Resume",
            Result = result,
            MemoryBeforeBytes = before,
            MemoryAfterBytes = after
        });
        return new ActionResult(!result.StartsWith("失败"), result, false);
    }

    private (bool exited, string message) GracefulClose(ProcessInfo p, int timeoutSec, bool escalateToKill, IntPtr verifiedHandle = default)
    {
        try
        {
            // v0.13.0（四轮复盘）：空句柄快速失败——无窗口进程对 WM_CLOSE 是空操作，
            // 烧满 8 秒超时只会得到必然的失败（实测 4 次全部 Exited:false）。
            if (!_procs.HasVisibleWindows(p.Pid))
                return (false, "进程无可见窗口，无法优雅关闭（WM_CLOSE 无作用对象）；请用回收工作集或手动强制结束");

            _procs.PostCloseToWindows(p.Pid);
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    var proc = Process.GetProcessById(p.Pid);
                    using var _ = proc;
                    if (proc.HasExited) return (true, "已通过窗口消息正常关闭");
                }
                catch
                {
                    // process no longer exists == exited
                    return (true, "已通过窗口消息正常关闭");
                }
                Thread.Sleep(500);
            }
            if (escalateToKill)
            {
                try
                {
                    // v0.18.0：升级强杀优先用已验证的句柄——8 秒后按 PID 重开可能已杀错
                    if (verifiedHandle != IntPtr.Zero) _procs.TerminateProcessHandle(verifiedHandle);
                    else _procs.TerminateProcess(p.Pid);
                    return (true, $"优雅关闭超时（{timeoutSec}s），已升级为强制结束");
                }
                catch (Exception ex)
                {
                    return (false, "优雅关闭超时且强制结束失败: " + ex.Message);
                }
            }
            return (false, $"优雅关闭超时（{timeoutSec}s），进程仍在运行");
        }
        finally
        {
            ProcessService.CloseProcessHandle(verifiedHandle);
        }
    }

    // ---- make-room workflow ----

    public MakeRoomPlan BuildPlan(List<ProcessInfo> processes, SystemMemoryInfo mem, ModeProfile profile,
        MakeRoomRequest req, int foregroundPid, HashSet<int> audioPids,
        IReadOnlyDictionary<string, double>? historyWeights = null)
    {
        const long GB = 1024L * 1024 * 1024;
        var plan = new MakeRoomPlan
        {
            AvailableBeforeBytes = mem.AvailablePhysicalBytes,
            CommitFreeBeforeBytes = mem.TotalCommitLimitBytes - mem.TotalCommittedBytes
        };
        plan.PhysicalGapBytes = Math.Max(0, (long)(req.TargetAvailableGB * GB) - mem.AvailablePhysicalBytes);
        plan.CommitGapBytes = req.EnsureCommitToo
            ? Math.Max(0, (long)(req.TargetCommitFreeGB * GB) - plan.CommitFreeBeforeBytes)
            : 0;

        bool modeAllowsKill = profile.AllowedActions.Contains(CleanupActionLevel.L4ForceKill);
        bool allowKill = req.AllowKill && modeAllowsKill;

        // v0.30.0（P0 修复）：腾内存计划改走单一安全网关。
        //
        // 旧实现手写排除列表，**缺 Game / GameLauncher / AiImageVideo，也不看 Workload 与 ModeKeep**。
        // 用户点「腾内存」时必须切到 MemPilot 窗口，此时 foregroundPid 变成 MemPilot，
        // 游戏不再算前台——唯一挡板失效，游戏本体作为"有窗口进程"被选为 L3 优雅关闭。
        // 这是 2026-11-30 事故的第二条入口。
        bool gameActive = TrimSelection.IsGameActive(processes, foregroundPid);
        var guardCtx = new DisposalContext
        {
            ForegroundPid = foregroundPid,
            AudioPids = new HashSet<int>(audioPids),
            GameActive = gameActive,
            AiActive = TrimSelection.IsAiActive(processes),
            MinAgeSeconds = 60,
            Now = DateTime.Now,
        };

        var pool = new List<(ProcessInfo p, CleanupActionLevel action, long phys, long commit, string why, int risk, int children)>();
        foreach (var p in processes)
        {
            // 统一网关：身份/分类/用途/模式/游戏态/使用中 全部在这一处判定。
            // 用 L3Close 作为判据——腾内存计划最激进的默认动作就是优雅关闭，
            // 比它更轻的 L1 自然也被覆盖（网关对 L1 只会更宽松，这里取最严）。
            var verdict = DisposalGuard.Check(p, DisposalKind.L3Close, guardCtx);
            if (!verdict.Allowed) continue;

            bool modeClean = profile.CleanPatterns.Any(pat =>
                p.Name.Contains(pat, StringComparison.OrdinalIgnoreCase) ||
                p.ExecutablePath.Contains(pat, StringComparison.OrdinalIgnoreCase));
            bool idle = p.IdleMinutes > 0;

            string childNote = p.ChildCount > 0 ? $"（含 {p.ChildCount} 个子进程，关闭将连带影响它们）" : "";
            bool junk = p.Category == ProcessCategory.Bloatware;
            if (p.HasVisibleWindow)
            {
                pool.Add((p, CleanupActionLevel.L3GracefulClose, p.Memory.PrivateWorkingSetBytes, p.Memory.PrivateBytes,
                    (junk ? "垃圾常驻，" : "") + (modeClean ? "模式清理名单 + 有窗口 → 优雅关闭" : idle ? "空闲且有窗口 → 优雅关闭" : "有窗口 → 优雅关闭（会先尝试正常退出）") + childNote,
                    junk || modeClean ? 0 : idle ? 1 : 2, p.ChildCount));
            }
            else if (allowKill)
            {
                pool.Add((p, CleanupActionLevel.L4ForceKill, p.Memory.PrivateWorkingSetBytes, p.Memory.PrivateBytes,
                    (junk ? "垃圾常驻，" : "") + (modeClean ? "模式清理名单 + 无窗口 → 直接结束" : "无窗口无音频 → 结束") + childNote,
                    junk || modeClean ? 0 : 2, p.ChildCount));
            }
            else if (req.IncludeTrim && p.Memory.PrivateWorkingSetBytes > 64 * 1024 * 1024)
            {
                pool.Add((p, CleanupActionLevel.L1Trim, p.Memory.PrivateWorkingSetBytes / 2, 0,
                    "无窗口（未允许结束）→ 仅回收工作集（效果弱）", 0, p.ChildCount));
            }
        }

        // rank: mode-relevant & low risk first, then historical weight (recurring consumers
        // before one-off apps — the "usual sacrifice" ordering), then bigger honest reclaim.
        double Hist(ProcessInfo p) => historyWeights != null && historyWeights.TryGetValue(p.Name, out var w) ? w : 0;
        var chosen = new List<MakeRoomPlanItem>();
        long needPhys = plan.PhysicalGapBytes;
        long needCommit = plan.CommitGapBytes;
        foreach (var c in pool.OrderByDescending(c => c.risk == 0).ThenBy(c => c.risk)
                              .ThenByDescending(c => Hist(c.p))
                              .ThenByDescending(c => Math.Max(c.phys, c.commit / 2)))
        {
            bool stillNeeded = needPhys > 0 || needCommit > 0;
            if (!stillNeeded && req.IncludeTrim && chosen.Count > 0) break;
            if (!stillNeeded) break;
            chosen.Add(new MakeRoomPlanItem
            {
                Process = c.p,
                Action = c.action,
                EstimatedPhysicalReclaimBytes = c.phys,
                EstimatedCommitReclaimBytes = c.commit,
                Rationale = c.why,
                ChildCount = c.children,
                KillIfCloseFails = c.action == CleanupActionLevel.L3GracefulClose && allowKill
            });
            needPhys -= c.phys;
            needCommit -= c.commit;
        }
        plan.Items = chosen;
        return plan;
    }

    public async Task<MakeRoomResult> ExecutePlanAsync(MakeRoomPlan plan, int gracefulTimeoutSec,
        DisposalContext guard, CancellationToken ct)
    {
        var memBefore = _procs.GetSystemMemory();
        var result = new MakeRoomResult
        {
            AvailableBeforeBytes = memBefore.AvailablePhysicalBytes,
            CommitFreeBeforeBytes = memBefore.TotalCommitLimitBytes - memBefore.TotalCommittedBytes
        };
        foreach (var item in plan.Items)
        {
            ct.ThrowIfCancellationRequested();
            bool escalate = item.Action == CleanupActionLevel.L3GracefulClose && item.KillIfCloseFails;
            var r = Execute(item.Process, item.Action, gracefulTimeoutSec, guard, escalate);
            // v0.11.0：逐项回填结果——执行后计划表保留供复查（原来做完就清空，只能去审计页考古）
            item.ResultText = r.Success ? "成功" : (r.Exited ? "已退出" : $"失败：{r.Message}");
            result.Lines.Add($"{item.ActionText}  {item.Process.Name} (PID {item.Process.Pid})  →  {r.Message}");
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        // realize the reclaim: closed processes leave pages in the low-priority standby list
        if (_memCleaner.IsAdmin())
        {
            try
            {
                _memCleaner.CleanAreas(new List<MemoryArea> { MemoryArea.StandbyListLowPriority });
                result.Lines.Add("已清理低优先级备用列表以兑现回收");
            }
            catch { }
        }
        // second measurement after a settle delay — standby list does not drain instantly
        await Task.Delay(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        var memAfter = _procs.GetSystemMemory();
        result.AvailableAfterBytes = memAfter.AvailablePhysicalBytes;
        result.CommitFreeAfterBytes = memAfter.TotalCommitLimitBytes - memAfter.TotalCommittedBytes;
        _audit.Log(new AuditEntry
        {
            Action = "MakeRoom",
            Target = $"{plan.Items.Count} 项计划",
            Level = "Plan",
            Result = result.SummaryText,
            MemoryBeforeBytes = result.AvailableBeforeBytes,
            MemoryAfterBytes = result.AvailableAfterBytes,
            Details = string.Join("; ", result.Lines)
        });
        return result;
    }
}
