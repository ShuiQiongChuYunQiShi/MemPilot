using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 项目强制结束规划（v0.75.0；v0.76.0 泛化为 <see cref="KillPlan"/>，本类保留向后兼容的门面）。
///
/// 输入：项目观测的归属进程明细（含 StartTimeUtc）+ 当前进程快照 + 已构建的 DisposalContext。
/// 规则见 <see cref="KillPlan.Build"/>（PID 去重、启动时间 ±2s 复核、DisposalGuard L4Kill 校验）。
/// </summary>
public static class ProjectKillPlan
{
    public static ProjectKillPreview Build(
        IReadOnlyList<ExternalProjectProcess>? observed,
        IReadOnlyList<ProcessInfo>? live,
        DisposalContext? guard)
    {
        if (observed == null || observed.Count == 0)
            return new ProjectKillPreview(Array.Empty<ProjectKillItem>(), Array.Empty<ProjectKillSkip>());
        var candidates = new List<KillCandidate>(observed.Count);
        foreach (var op in observed)
        {
            if (op == null) continue;
            candidates.Add(new KillCandidate(op.Pid, op.Name ?? "", string.IsNullOrWhiteSpace(op.Basis) ? "none" : op.Basis,
                op.StartTimeUtc));
        }
        return KillPlan.Build(candidates, live, guard);
    }
}
