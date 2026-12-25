using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>处置前预览的输入（v0.91.0，纯数据；守卫上下文由调用方构建，保证与真实执行同口径）。</summary>
public sealed class PolicyPreviewInput
{
    public IReadOnlyList<ProcessInfo>? Processes { get; init; }
    public AppConfig Config { get; init; } = new();
    public ModeProfile? Profile { get; init; }
    public int ForegroundPid { get; init; }
    /// <summary>自动清理上下文（PolicyOptIn=true）：模式自动清理 / 开机清理用。</summary>
    public DisposalContext AutoContext { get; init; } = new();
    /// <summary>严格自动上下文（PolicyOptIn=false）：垃圾清扫（计划门禁 JunkSafetyFilter 同口径）/ 未用候选（批量处置同口径）。</summary>
    public DisposalContext StrictContext { get; init; } = new();
    /// <summary>归属到启动项的运行进程（PID→启动项）；仅开机清理启用时使用。</summary>
    public IReadOnlyDictionary<int, StartupEntry>? StartupByPid { get; init; }
    public IReadOnlyList<UnusedCandidate>? UnusedCandidates { get; init; }
    /// <summary>每个来源最多列出的条数（超出时 Truncated=true）。</summary>
    public int PerSourceCap { get; init; } = 20;
}

/// <summary>处置前预览的一行（v0.91.0；稳定 id + 判定，文案由 VM 本地化）。</summary>
public sealed class PolicyPreviewItem
{
    /// <summary>autoclean / junksweep / startupjunk / unused。</summary>
    public string SourceKey { get; init; } = "";
    public string Target { get; init; } = "";
    public string ProcessName { get; init; } = "";
    public int Pid { get; init; }
    public CleanupActionLevel Action { get; init; } = CleanupActionLevel.L1Trim;
    public bool Allowed { get; init; }
    public DisposalReject Reject { get; init; } = DisposalReject.None;
    /// <summary>""=可执行；guard=守卫拒绝；suspend_never=开机清理永不自动挂起；kill_disabled=未放开 Kill。</summary>
    public string BlockId { get; init; } = "";
    /// <summary>开机清理影子模式（只记录不执行）。</summary>
    public bool Shadow { get; init; }
    /// <summary>autoclean：pattern 或策略 mode id；junksweep：evidence id；其余为空。</summary>
    public string ReasonId { get; init; } = "";
    /// <summary>开机清理证据分（仅 startupjunk）。</summary>
    public int EvidenceScore { get; init; }
}

/// <summary>处置前预览结果（v0.91.0）。</summary>
public sealed class PolicyPreviewResult
{
    public List<PolicyPreviewItem> Items { get; init; } = new();
    public bool Truncated { get; init; }
    public int Total { get; init; }
}

/// <summary>
/// 处置前预览（v0.91.0，纯函数）：合并四条自动/复核路径，逐条经 <see cref="DisposalGuard.Check"/> 给出判定；
/// **只计算不执行**。各路径与真实执行处同一门禁/同一上下文口径：
/// - 模式自动清理：CleanPatterns 或策略 AllowAuto/TrimOnly 命中；L3 需 AutoCloseCleanMatches 且有窗口（TrimOnly 降 L1）；
/// - 垃圾常驻清扫：JunkSweeper.BuildPlan（JunkSafetyFilter 门禁）+ 严格上下文复查；
/// - 开机垃圾清理：StartupJunkPolicy.Decide（开关/影子/AllowKill/Suspend 规则同 ExecutableActions）；
/// - 未用候选：UnusedDetector 输出 + 严格上下文（批量处置同口径）。
/// </summary>
public static class PolicyPreview
{
    public static PolicyPreviewResult Build(PolicyPreviewInput input)
    {
        var items = new List<PolicyPreviewItem>();
        bool truncated = false;
        int total = 0;
        var procs = input.Processes ?? Array.Empty<ProcessInfo>();
        var cfg = input.Config;
        var cap = Math.Max(1, input.PerSourceCap);

        // 1) 模式自动清理（与 ResidentEngine.AutoCleanup 同口径）
        bool autoCleanOn = cfg.AutoCleanupEnabled
                           && cfg.CurrentMode is AppMode.Development or AppMode.Game or AppMode.AiGeneration;
        if (autoCleanOn && input.Profile != null)
        {
            int shown = 0;
            foreach (var p in procs)
            {
                if (p == null) continue;
                if (!AutoCleanupPolicy.Matches(input.Profile, p)) continue;
                bool matches = AutoCleanupPolicy.MatchedByPattern(input.Profile, p);
                total++;
                if (shown >= cap) { truncated = true; continue; }
                shown++;
                bool wantClose = AutoCleanupPolicy.WantClose(cfg, p);
                var kind = wantClose ? DisposalKind.L3Close : DisposalKind.L1Trim;
                var v = DisposalGuard.Check(p, kind, input.AutoContext);
                items.Add(new PolicyPreviewItem
                {
                    SourceKey = "autoclean",
                    Target = $"{p.Name} (PID {p.Pid})",
                    ProcessName = p.Name,
                    Pid = p.Pid,
                    Action = wantClose ? CleanupActionLevel.L3GracefulClose : CleanupActionLevel.L1Trim,
                    Allowed = v.Allowed,
                    Reject = v.Reason,
                    BlockId = v.Allowed ? "" : "guard",
                    ReasonId = matches ? "pattern" : PolicyModes.IdOf(p.PolicyMode),
                });
            }
        }

        // 2) 垃圾常驻清扫（与 ResidentEngine.AutoJunkSweep 同口径：BuildPlan 门禁 + 严格上下文复查）
        if (cfg.AutoJunkSweepEnabled)
        {
            var audio = new HashSet<int>(procs.Where(p => p != null && p.AudioActive).Select(p => p.Pid));
            var plan = JunkSweeper.BuildPlan(procs.ToList(), input.ForegroundPid, audio,
                cfg.Whitelist, cfg.MinProcessAgeSeconds, cfg.AutoJunkSweepOrphansOnly);
            int shown = 0;
            foreach (var item in plan)
            {
                total++;
                if (shown >= cap) { truncated = true; continue; }
                shown++;
                var kind = GuardKindOf(item.Action);
                var v = DisposalGuard.Check(item.Process, kind, input.StrictContext);
                items.Add(new PolicyPreviewItem
                {
                    SourceKey = "junksweep",
                    Target = $"{item.Process.Name} (PID {item.Process.Pid})",
                    ProcessName = item.Process.Name,
                    Pid = item.Process.Pid,
                    Action = item.Action,
                    Allowed = v.Allowed,
                    Reject = v.Reason,
                    BlockId = v.Allowed ? "" : "guard",
                    ReasonId = item.Evidence,
                });
            }
        }

        // 3) 开机垃圾清理（与 StartupJunkPolicy.ExecutableActions 同口径：影子不执行、永不自动挂起、Kill 需放开）
        if (cfg.StartupJunkPolicyEnabled && input.StartupByPid is { Count: > 0 } startupByPid)
        {
            var actions = StartupJunkPolicy.Decide(procs.ToList(), startupByPid, (p, tier) =>
            {
                var v = DisposalGuard.Check(p, GuardKind(tier), input.AutoContext);
                return (v.Allowed, v.Allowed ? "" : v.Reason.ToString());
            });
            var byPid = new Dictionary<int, ProcessInfo>();
            foreach (var p in procs) if (p != null) byPid.TryAdd(p.Pid, p);
            int shown = 0;
            foreach (var a in actions)
            {
                total++;
                if (shown >= cap) { truncated = true; continue; }
                shown++;
                if (!byPid.TryGetValue(a.Pid, out var proc)) continue;
                var kind = GuardKind(a.Tier);
                var v = DisposalGuard.Check(proc, kind, input.AutoContext);
                string block = "";
                if (!v.Allowed) block = "guard";
                else if (a.Tier == StartupJunkTier.Suspend) block = "suspend_never";
                else if (a.Tier == StartupJunkTier.Kill && !cfg.StartupJunkAllowKill) block = "kill_disabled";
                items.Add(new PolicyPreviewItem
                {
                    SourceKey = "startupjunk",
                    Target = $"{a.Name} (PID {a.Pid})",
                    ProcessName = a.Name,
                    Pid = a.Pid,
                    Action = ActionOfTier(a.Tier),
                    Allowed = block.Length == 0,
                    Reject = v.Reason,
                    BlockId = block,
                    Shadow = cfg.StartupJunkShadowMode,
                    EvidenceScore = a.EvidenceScore,
                });
            }
        }

        // 4) 未用候选（要手动触发；与批量处置同口径：手动=false、PolicyOptIn=false）
        if (input.UnusedCandidates != null)
        {
            int shown = 0;
            foreach (var c in input.UnusedCandidates)
            {
                if (c?.Process == null) continue;
                total++;
                if (shown >= cap) { truncated = true; continue; }
                shown++;
                var kind = GuardKindOf(c.SuggestedLevel);
                var v = DisposalGuard.Check(c.Process, kind, input.StrictContext);
                items.Add(new PolicyPreviewItem
                {
                    SourceKey = "unused",
                    Target = $"{c.Process.Name} (PID {c.Process.Pid})",
                    ProcessName = c.Process.Name,
                    Pid = c.Process.Pid,
                    Action = c.SuggestedLevel,
                    Allowed = v.Allowed,
                    Reject = v.Reason,
                    BlockId = v.Allowed ? "" : "guard",
                });
            }
        }

        return new PolicyPreviewResult { Items = items, Truncated = truncated, Total = total };
    }

    private static DisposalKind GuardKind(StartupJunkTier t) => t switch
    {
        StartupJunkTier.Trim => DisposalKind.L1Trim,
        StartupJunkTier.Suspend => DisposalKind.L2Suspend,
        StartupJunkTier.Close => DisposalKind.L3Close,
        _ => DisposalKind.L4Kill,
    };

    private static CleanupActionLevel ActionOfTier(StartupJunkTier t) => t switch
    {
        StartupJunkTier.Trim => CleanupActionLevel.L1Trim,
        StartupJunkTier.Suspend => CleanupActionLevel.L2Suspend,
        StartupJunkTier.Close => CleanupActionLevel.L3GracefulClose,
        _ => CleanupActionLevel.L4ForceKill,
    };

    internal static DisposalKind GuardKindOf(CleanupActionLevel level) => level switch
    {
        CleanupActionLevel.L2Suspend => DisposalKind.L2Suspend,
        CleanupActionLevel.L3GracefulClose => DisposalKind.L3Close,
        CleanupActionLevel.L4ForceKill => DisposalKind.L4Kill,
        _ => DisposalKind.L1Trim,
    };
}
