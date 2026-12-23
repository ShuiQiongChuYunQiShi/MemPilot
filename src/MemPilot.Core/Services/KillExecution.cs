using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>已确认结束集合的执行结果（v0.84.0）。</summary>
public sealed record KillExecutionResult(int Requested, int Killed, int Failed, int Skipped,
    IReadOnlyList<string> Lines);

/// <summary>
/// 执行「已确认」的结束集合（v0.84.0，R-08）。
///
/// 不变量：确认框展示的集合 = 执行的集合。计划在确认时冻结（PID + 启动时间），
/// 执行时只处理计划内的项，并要求它们仍存在于当前 live 快照且启动时间一致（±2s）；
/// 确认之后新出现的进程（例如同一应用族又启动了新进程）不会被静默纳入。
/// 纯编排：真正的处置由调用方传入的 execute 完成（它仍会走 DisposalGuard/OpenVerified）。
///
/// v0.88.0（R23-03）：<paramref name="liveSnapshot"/> 提供时，live 快照在**执行时刻**重新取
/// （调用方传 <c>ProcessService.EnumerateProcesses</c>）；旧实现用调用时传入的
/// <c>_lastProcs</c>（上一 tick 的旧字段），确认期间 PID 复用/进程变化检测不到。
/// 两层启动时间口径：规划层 <see cref="KillPlan.StartMatches"/> ±2s（容忍跨来源抖动），
/// 执行原语 <c>ProcessService.HandleMatchesStartTime</c> 精确相等（同一句柄 TOCTOU 复检）——
/// 两者都在，不是重复；执行原语更严格，身份不符由它拒绝。
/// </summary>
public static class KillExecution
{
    public static KillExecutionResult Run(
        IReadOnlyList<ProjectKillItem>? planned,
        IReadOnlyList<ProcessInfo>? liveNow,
        Func<ProcessInfo, (bool Success, string Message)> execute,
        Func<IReadOnlyList<ProcessInfo>>? liveSnapshot = null)
    {
        var lines = new List<string>();
        int killed = 0, failed = 0, skipped = 0;
        if (planned == null || planned.Count == 0)
            return new KillExecutionResult(0, 0, 0, 0, lines);

        // v0.88.0（R23-03）：执行时刻重新取 live 快照；取不到时退回调用方传入的快照。
        var effectiveLive = liveNow;
        if (liveSnapshot != null)
        {
            try { effectiveLive = liveSnapshot(); }
            catch { effectiveLive = liveNow; }
        }

        var byPid = new Dictionary<int, ProcessInfo>();
        if (effectiveLive != null)
            foreach (var p in effectiveLive)
                if (p != null && p.Pid > 0) byPid.TryAdd(p.Pid, p);

        foreach (var item in planned)
        {
            if (item?.Process == null)
            {
                skipped++;
                continue;
            }
            if (!byPid.TryGetValue(item.Pid, out var live)
                || !KillPlan.StartMatches(item.Process.StartTime, live.StartTime))
            {
                skipped++;
                lines.Add($"{item.Name} ({item.Pid}): 确认后进程已退出或已变化，已跳过（请重新确认）");
                continue;
            }
            try
            {
                var (ok, message) = execute(live);
                if (ok) killed++; else failed++;
                lines.Add($"{item.Name} ({item.Pid}): {message}");
            }
            catch (Exception ex)
            {
                failed++;
                lines.Add($"{item.Name} ({item.Pid}): {ex.Message}");
            }
        }
        return new KillExecutionResult(planned.Count, killed, failed, skipped, lines);
    }
}
