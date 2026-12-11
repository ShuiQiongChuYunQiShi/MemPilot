using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>开机清理的分级（v0.52.0）。数值越大越激进。</summary>
public enum StartupJunkTier
{
    None = 0,
    Trim = 1,
    Suspend = 2,
    Close = 3,
    Kill = 4,
}

/// <summary>
/// 一条开机清理判定（v0.52.0）。<see cref="Allowed"/> 是安全网关的结论；
/// 影子模式会把它连同 <see cref="BlockedBy"/> 一起写进日志而不执行。
/// </summary>
public sealed record StartupJunkAction(
    int Pid,
    string Name,
    StartupJunkTier Tier,
    bool Allowed,
    string BlockedBy,
    IReadOnlyList<string> Reasons,
    string? StartupId,
    string? StartupSource,
    int EvidenceScore,
    AxisVerdict EvidenceGrade);

/// <summary>
/// 开机垃圾清理的判定（v0.52.0）。**纯函数**：不读注册表、不碰进程，
/// 安全网关以委托传入（App 层用 DisposalGuard 实现）。
///
/// ## 为什么需要
/// 开机时一批垃圾已经在跑，而现有路径只有：可选的 AutoJunkSweep（不看证据）、
/// 每天 19 点后的建议卡、或用户手动。证据引擎的结论从未进入自动处置。
///
/// ## 宁可漏杀（用户 2026-12-09 决定）
/// - 只有"有启动项来源"的进程才参与：这是开机场景的定义，也天然排除用户临时启动的程序。
/// - 有可见窗口时最高只到 Close（优雅关闭），绝不 Kill。
/// - Kill 需要强证据：证据引擎判红（≥2 独立轴 + 强结构身份）且分数达标，
///   或分类通道给出已知垃圾（junk_name / junk_vendor / publisher 规则）。
/// - 最终仍必须过安全网关；网关拒绝时只记录，不执行。
/// </summary>
public static class StartupJunkPolicy
{
    /// <summary>Kill 需要的最低证据分。直接引用判红阈值，避免两个常量各自漂移。</summary>
    public const int MinScoreForKill = JunkEvidenceEngine.RedThreshold;
    /// <summary>进入压缩的最低证据分。</summary>
    public const int MinScoreForTrim = 40;

    public static List<StartupJunkAction> Decide(
        IReadOnlyList<ProcessInfo> procs,
        IReadOnlyDictionary<int, StartupEntry> startupByPid,
        Func<ProcessInfo, StartupJunkTier, (bool Allowed, string Why)> guard)
    {
        var actions = new List<StartupJunkAction>();
        if (procs == null || startupByPid == null || guard == null) return actions;

        foreach (var p in procs)
        {
            if (!startupByPid.TryGetValue(p.Pid, out var entry)) continue;

            var tier = BaseTier(p);
            if (tier == StartupJunkTier.None) continue;

            var (allowed, why) = guard(p, tier);
            actions.Add(new StartupJunkAction(
                Pid: p.Pid,
                Name: p.Name,
                Tier: tier,
                Allowed: allowed,
                BlockedBy: allowed ? "" : why,
                Reasons: BuildReasons(p),
                StartupId: entry.Id,
                StartupSource: entry.SourceLabel,
                EvidenceScore: p.JunkEvidenceScore,
                EvidenceGrade: p.JunkGrade));
        }
        return actions;
    }

    /// <summary>
    /// 实际可执行的动作（v0.56.0）：影子模式**恒为空**；未放开 Kill 时排除 Kill；
    /// 永不自动 L2（无到期时间的挂起会成为孤儿）。纯函数，测试直接钉住这些约束。
    /// </summary>
    public static List<StartupJunkAction> ExecutableActions(
        IEnumerable<StartupJunkAction> actions, bool shadow, bool allowKill)
    {
        if (shadow) return new List<StartupJunkAction>();
        return actions.Where(a => a.Allowed
                                  && a.Tier is not (StartupJunkTier.None or StartupJunkTier.Suspend)
                                  && (a.Tier != StartupJunkTier.Kill || allowKill))
                      .ToList();
    }

    private static StartupJunkTier BaseTier(ProcessInfo p)
    {
        bool strong = p.JunkGrade == AxisVerdict.Fail
                      && p.JunkEvidenceScore >= MinScoreForKill
                      && p.JunkTier <= EvidenceTier.B;
        bool knownBloat = p.Category == ProcessCategory.Bloatware
                          && (p.CategoryReason is "junk_name" or "junk_vendor"
                              || p.CategoryReason.StartsWith("publisher:", StringComparison.Ordinal)
                              || p.CategoryReason.StartsWith("program_catalog:", StringComparison.Ordinal));

        if (strong || knownBloat)
            return p.HasVisibleWindow ? StartupJunkTier.Close : StartupJunkTier.Kill;
        if (!p.HasVisibleWindow && p.JunkEvidenceScore >= MinScoreForTrim)
            return StartupJunkTier.Trim;
        return StartupJunkTier.None;
    }

    private static List<string> BuildReasons(ProcessInfo p)
    {
        var r = new List<string>
        {
            $"证据 {p.JunkGrade}/{p.JunkEvidenceScore}",
            $"分类 {p.Category}:{p.CategoryReason}",
        };
        if (p.HasVisibleWindow) r.Add("有可见窗口（最高只到优雅关闭）");
        if (!string.IsNullOrEmpty(p.JunkBasis)) r.Add(p.JunkBasis);
        return r;
    }
}
