using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 垃圾候选的安全过滤（v0.17.0 抽出，**v0.30.0 改为 <see cref="DisposalGuard"/> 的薄封装**）。
///
/// 为什么改：v0.17.0 把这份规则从 JunkSweeper 与 JunkAdvisor 收敛成一份，但**它自己
/// 与 TrimSelection 是两份独立的实现**，且已经开始漂移——TrimSelection 检查 `ModeKeep`、
/// `IsSuspended`，这里没有；TrimSelection 排除 `Game`/`AiImageVideo`/`ContainerVm`，这里也没有。
/// 2026-11-30 的游戏事故就是"同一件事有多份判定，改一份漏三份"的直接后果。
///
/// 现在两份都委托给 <see cref="DisposalGuard.Check"/>：判定只有一处，这里的签名保留
/// 只为兼容既有调用方与测试。
/// </summary>
public static class JunkSafetyFilter
{
    public static bool IsEligible(
        ProcessInfo p,
        int foregroundPid,
        IReadOnlySet<int> audioPids,
        IReadOnlyCollection<string> whitelist,
        int minAgeSeconds,
        DateTime nowLocal)
    {
        var ctx = new DisposalContext
        {
            ForegroundPid = foregroundPid,
            AudioPids = audioPids ?? (IReadOnlySet<int>)new HashSet<int>(),
            Whitelist = whitelist ?? Array.Empty<string>(),
            MinAgeSeconds = minAgeSeconds,
            Now = nowLocal,
        };
        // 垃圾建议/清扫属于"结束或挂起"级别——用 L3Close 作为最保守的判据：
        // 它比 L1 严格（游戏态下直接拒绝，而不是收紧后放行）。
        return DisposalGuard.IsAllowed(p, DisposalKind.L3Close, ctx);
    }
}
