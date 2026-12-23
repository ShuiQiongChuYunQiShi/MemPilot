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
/// </summary>
public static class KillExecution
{
    public static KillExecutionResult Run(
        IReadOnlyList<ProjectKillItem>? planned,
        IReadOnlyList<ProcessInfo>? liveNow,
        Func<ProcessInfo, (bool Success, string Message)> execute)
    {
        var lines = new List<string>();
        int killed = 0, failed = 0, skipped = 0;
        if (planned == null || planned.Count == 0)
            return new KillExecutionResult(0, 0, 0, 0, lines);

        var byPid = new Dictionary<int, ProcessInfo>();
        if (liveNow != null)
            foreach (var p in liveNow)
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
                lines.Add($"{item.Name} ({item.Pid}): 确认后进程已退出或已变化，已跳过");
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
