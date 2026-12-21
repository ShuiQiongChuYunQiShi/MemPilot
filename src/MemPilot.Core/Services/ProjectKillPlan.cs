using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>一个可被强制结束的项目归属进程（v0.75.0）。</summary>
public sealed record ProjectKillItem(ProcessInfo Process, string Name, int Pid, string Basis);

/// <summary>一个被跳过的归属进程（v0.75.0）；原因是 DisposalGuard 的稳定枚举 + 明细文案。</summary>
public sealed record ProjectKillSkip(int Pid, string Name, string Basis, DisposalReject Reason, string Detail);

/// <summary>项目强制结束预览（v0.75.0）：killable 与 skipped 的划分；纯数据，不执行动作。</summary>
public sealed record ProjectKillPreview(IReadOnlyList<ProjectKillItem> Killable, IReadOnlyList<ProjectKillSkip> Skipped);

/// <summary>
/// 项目强制结束规划（v0.75.0，纯函数，无 IO/无 UI/不执行动作）。
///
/// 输入：项目观测的归属进程明细（含 StartTimeUtc）+ 当前进程快照 + 已构建的 DisposalContext
/// （调用方必须传 <c>ManualOverride=true</c> 才能越过偏好性拒绝；硬不变式仍由 Guard 拦截）。
/// 规则：
/// - 按 PID 去重；在 live 快照里按 PID 匹配；
/// - 用观测到的启动时间（UTC，±2 秒）复核仍是同一进程——缺失/不符/找不到一律跳过（防 PID 复用）；
/// - 每个匹配进程过 <see cref="DisposalGuard.Check(ProcessInfo, DisposalKind, DisposalContext)"/>（L4Kill）；
///   通过 → Killable，否则 → Skipped（保留 Guard 的 Reason/Detail）；
/// - 不修改进程、不写盘；真正执行由调用方逐项通过 CleanupEngine 的 L4 强制结束入口完成。
/// </summary>
public static class ProjectKillPlan
{
    public static ProjectKillPreview Build(
        IReadOnlyList<ExternalProjectProcess>? observed,
        IReadOnlyList<ProcessInfo>? live,
        DisposalContext? guard)
    {
        var killable = new List<ProjectKillItem>();
        var skipped = new List<ProjectKillSkip>();
        if (observed == null || observed.Count == 0) return new ProjectKillPreview(killable, skipped);

        if (guard == null)
        {
            foreach (var op in observed)
            {
                if (op == null || op.Pid <= 0) continue;
                skipped.Add(new ProjectKillSkip(op.Pid, op.Name ?? "", BasisOf(op), DisposalReject.Invalid, "缺少安全网关上下文"));
            }
            return new ProjectKillPreview(killable, skipped);
        }

        var byPid = new Dictionary<int, ProcessInfo>();
        if (live != null)
        {
            foreach (var p in live)
                if (p != null && p.Pid > 0) byPid.TryAdd(p.Pid, p);
        }

        var seen = new HashSet<int>();
        foreach (var op in observed)
        {
            if (op == null) continue;
            if (op.Pid <= 0)
            {
                skipped.Add(new ProjectKillSkip(op.Pid, op.Name ?? "", BasisOf(op), DisposalReject.Invalid, "无效 PID"));
                continue;
            }
            if (!seen.Add(op.Pid)) continue;

            if (!byPid.TryGetValue(op.Pid, out var lp))
            {
                skipped.Add(new ProjectKillSkip(op.Pid, op.Name ?? "", BasisOf(op), DisposalReject.Invalid,
                    "进程已退出或当前快照中不存在"));
                continue;
            }

            if (!StartMatches(op.StartTimeUtc, lp.StartTime))
            {
                skipped.Add(new ProjectKillSkip(op.Pid, lp.Name ?? "", BasisOf(op), DisposalReject.Invalid,
                    op.StartTimeUtc == null
                        ? "无法确认进程身份（缺少启动时间）"
                        : "目标已不是原进程（PID 可能已复用或已退出）"));
                continue;
            }

            var verdict = DisposalGuard.Check(lp, DisposalKind.L4Kill, guard);
            if (verdict.Allowed)
                killable.Add(new ProjectKillItem(lp, lp.Name ?? "", lp.Pid, BasisOf(op)));
            else
                skipped.Add(new ProjectKillSkip(lp.Pid, lp.Name ?? "", BasisOf(op), verdict.Reason, verdict.Detail ?? ""));
        }
        return new ProjectKillPreview(killable, skipped);
    }

    private static string BasisOf(ExternalProjectProcess op)
        => string.IsNullOrWhiteSpace(op.Basis) ? "none" : op.Basis;

    private static bool StartMatches(DateTime? observedUtc, DateTime liveStart)
    {
        if (observedUtc is not { } observed || liveStart == DateTime.MinValue) return false;
        try
        {
            var o = observed.Kind == DateTimeKind.Utc ? observed : observed.ToUniversalTime();
            var l = liveStart.Kind == DateTimeKind.Utc ? liveStart : liveStart.ToUniversalTime();
            return Math.Abs((o - l).TotalSeconds) <= 2.0;
        }
        catch { return false; }
    }
}
