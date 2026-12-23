using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>结束计划的候选（v0.76.0，泛化自 ProjectKillPlan）：PID + 名称 + 依据 + 候选时的启动时间。
/// v0.84.0：不再携带 ProcessInfo 引用——身份判定只允许用传入的 live 快照。</summary>
public sealed record KillCandidate(int Pid, string Name, string Basis, DateTime? StartTimeUtc);

/// <summary>一个可被强制结束的归属进程（v0.75.0 / 泛化）</summary>
public sealed record ProjectKillItem(ProcessInfo Process, string Name, int Pid, string Basis);

/// <summary>一个被跳过的归属进程（v0.75.0）；原因是 DisposalGuard 的稳定枚举 + 明细文案。</summary>
public sealed record ProjectKillSkip(int Pid, string Name, string Basis, DisposalReject Reason, string Detail);

/// <summary>强制结束预览（v0.75.0 / 泛化）：killable 与 skipped 的划分；纯数据，不执行动作。</summary>
public sealed record ProjectKillPreview(IReadOnlyList<ProjectKillItem> Killable, IReadOnlyList<ProjectKillSkip> Skipped);

/// <summary>
/// 强制结束规划（v0.76.0，纯函数，无 IO/无 UI/不执行动作）。
///
/// 输入：候选（PID + 名称 + 依据 + 启动时间 UTC + 可选 live 引用）+ 当前进程快照 + 已构建的 DisposalContext
/// （调用方必须传 <c>ManualOverride=true</c> 才能越过偏好性拒绝；硬不变式仍由 Guard 拦截）。
/// 规则（与 v0.75.0 <see cref="ProjectKillPlan"/> 完全一致，只是候选来源从 ExternalProjectProcess 泛化为 KillCandidate）：
/// - 按 PID 去重；在 live 快照里按 PID 匹配；
/// - 用观测到的启动时间（UTC，±2 秒）复核仍是同一进程——缺失/不符/找不到一律跳过（防 PID 复用）；
/// - 每个匹配进程过 <see cref="DisposalGuard.Check(ProcessInfo, DisposalKind, DisposalContext)"/>（L4Kill）；
///   通过 → Killable，否则 → Skipped（保留 Guard 的 Reason/Detail）；
/// - 不修改进程、不写盘；真正执行由调用方逐项通过 CleanupEngine 的 L4 强制结束入口完成。
/// </summary>
public static class KillPlan
{
    public static ProjectKillPreview Build(
        IReadOnlyList<KillCandidate>? candidates,
        IReadOnlyList<ProcessInfo>? live,
        DisposalContext? guard)
    {
        var killable = new List<ProjectKillItem>();
        var skipped = new List<ProjectKillSkip>();
        if (candidates == null || candidates.Count == 0) return new ProjectKillPreview(killable, skipped);

        if (guard == null)
        {
            // 先按 PID 去重（与正常路径一致），再全部列入 skipped。
            var seenNoGuard = new HashSet<int>();
            foreach (var c in candidates)
            {
                if (c == null || c.Pid <= 0) continue;
                if (!seenNoGuard.Add(c.Pid)) continue;
                skipped.Add(new ProjectKillSkip(c.Pid, c.Name ?? "", BasisOf(c), DisposalReject.Invalid, "缺少安全网关上下文"));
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
        foreach (var c in candidates)
        {
            if (c == null) continue;
            if (c.Pid <= 0)
            {
                skipped.Add(new ProjectKillSkip(c.Pid, c.Name ?? "", BasisOf(c), DisposalReject.Invalid, "无效 PID"));
                continue;
            }
            if (!seen.Add(c.Pid)) continue;

            // v0.84.0（R-03）：只信本次传入的 live 快照。候选自带的 ProcessInfo 可能来自
            // 更早的 tick，用它做身份判定等于绕过「执行前按最新快照重算」。
            if (!byPid.TryGetValue(c.Pid, out var lp))
            {
                skipped.Add(new ProjectKillSkip(c.Pid, c.Name ?? "", BasisOf(c), DisposalReject.Invalid,
                    "进程已退出或当前快照中不存在"));
                continue;
            }

            if (!StartMatches(c.StartTimeUtc, lp.StartTime))
            {
                skipped.Add(new ProjectKillSkip(c.Pid, lp.Name ?? "", BasisOf(c), DisposalReject.Invalid,
                    c.StartTimeUtc == null
                        ? "无法确认进程身份（缺少启动时间）"
                        : "目标已不是原进程（PID 可能已复用或已退出）"));
                continue;
            }

            var verdict = DisposalGuard.Check(lp, DisposalKind.L4Kill, guard);
            if (verdict.Allowed)
                killable.Add(new ProjectKillItem(lp, lp.Name ?? "", lp.Pid, BasisOf(c)));
            else
                skipped.Add(new ProjectKillSkip(lp.Pid, lp.Name ?? "", BasisOf(c), verdict.Reason, verdict.Detail ?? ""));
        }
        return new ProjectKillPreview(killable, skipped);
    }

    private static string BasisOf(KillCandidate c)
        => string.IsNullOrWhiteSpace(c.Basis) ? "none" : c.Basis;

    internal static bool StartMatches(DateTime? observedUtc, DateTime liveStart)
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
