using System.IO;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>策略命中项的类型（v0.91.0；UI 按类型 + 参数本地化渲染，Core 不拼界面文案）。</summary>
public enum PolicyHitKind
{
    /// <summary>应用级策略规则命中：Arg1=mode id，Arg2=规则目标。</summary>
    Rule,
    /// <summary>项目级策略规则命中：Arg1=mode id，Arg2=项目 id。</summary>
    ProjectRule,
    /// <summary>自有项目登记（feedback.json）：Arg1=目标路径/名称。</summary>
    OwnProject,
    /// <summary>反馈「保留」（MarkKeep）：Arg1=目标路径/名称。</summary>
    FeedbackKeep,
    /// <summary>反馈「可清理」（MarkCleanable）：Arg1=目标路径/名称。</summary>
    FeedbackCleanable,
    /// <summary>反馈「系统」（MarkSystem）：Arg1=目标路径/名称。</summary>
    FeedbackSystem,
    /// <summary>设置页全局白名单条目命中：Arg1=条目。</summary>
    ConfigWhitelist,
    /// <summary>设置页受保护名单命中（UserProtected）：Arg1=进程名。</summary>
    ConfigProtected,
    /// <summary>设置页黑名单条目命中：Arg1=条目。</summary>
    ConfigBlacklist,
    /// <summary>当前模式 KeepPatterns 命中：Arg1=模式名/模式。</summary>
    ModeKeep,
    /// <summary>当前模式 CleanPatterns 命中：Arg1=模式名/模式。</summary>
    ModeClean,
    /// <summary>未识别分类 → 进入手动复核队列。</summary>
    UnknownReview,
}

/// <summary>一条策略命中记录（v0.91.0）。</summary>
public sealed record PolicyHit(PolicyHitKind Kind, string Arg1 = "", string Arg2 = "");

/// <summary>单进程的策略解析结果（v0.91.0，纯函数）。</summary>
public sealed class ProcessPolicyInfo
{
    public PolicyMode Mode { get; init; } = PolicyMode.Inherit;
    /// <summary>default / rule / project。</summary>
    public string SourceKind { get; init; } = "default";
    public string SourceTarget { get; init; } = "";
    public IReadOnlyList<PolicyHit> Hits { get; init; } = Array.Empty<PolicyHit>();
}

/// <summary>按 exe 聚合的一个应用行（v0.91.0，策略页「生效与命中」列表与「处置前预览」共用）。</summary>
public sealed class PolicyAppGroup
{
    /// <summary>聚合键：exe 路径（忽略大小写）；空路径回退进程名；都没有用 pid:。</summary>
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    public string Publisher { get; init; } = "";
    public IReadOnlyList<ProcessInfo> Processes { get; init; } = Array.Empty<ProcessInfo>();
    public int ProcessCount => Processes.Count;
    public ProcessInfo Representative { get; init; } = new();
    public long TotalWorkingSetBytes { get; init; }
    public ProcessCategory Category { get; init; }
    public WorkloadKind Workload { get; init; }
    public bool IsOwnProject { get; init; }
    public bool HasRule { get; init; }
    public PolicyMode Mode { get; init; } = PolicyMode.Inherit;
    /// <summary>default / rule / project。</summary>
    public string SourceKind { get; init; } = "default";
    public string SourceTarget { get; init; } = "";
    public string ProjectId { get; init; } = "";
    public string ProjectName { get; init; } = "";
    public IReadOnlyList<PolicyHit> Hits { get; init; } = Array.Empty<PolicyHit>();
    /// <summary>app / project / ""（无预算）。</summary>
    public string BudgetScope { get; init; } = "";
    public int? BudgetMb { get; init; }
    public long BudgetUsedBytes { get; init; }
    public double BudgetPercent { get; init; }
    public bool BudgetOver { get; init; }
    public string SearchText { get; init; } = "";
    public bool IsUnknownReview => Category == ProcessCategory.Unknown && !IsOwnProject;
}

/// <summary>
/// 策略评估（v0.91.0，纯函数）：生效策略、命中说明与按应用聚合。
/// 不读系统、不写盘、不处置；匹配与服务端/守卫共用 <see cref="PolicyMatcher"/> 与 <see cref="PolicyModes"/>。
/// 预算只做计算（是否超预算），是否触发任何动作由调用方决定（本版：仅提示，不自动处置）。
/// </summary>
public static class PolicyEvaluator
{
    private const double Mb = 1048576.0;

    /// <summary>解析单进程的生效策略与全部命中来源；未命中规则时 Mode=Inherit、SourceKind=default。</summary>
    public static ProcessPolicyInfo AnalyzeProcess(
        ProcessInfo p, IReadOnlyList<PolicyRule>? rules, AppConfig? cfg, ModeProfile? profile,
        string? projectId = null)
    {
        var hits = new List<PolicyHit>();
        if (p == null) return new ProcessPolicyInfo();

        var name = p.Name ?? "";
        var path = p.ExecutablePath ?? "";
        var appRule = PolicyMatcher.MatchApp(rules, name, path);
        var projectRule = string.IsNullOrWhiteSpace(projectId) ? null : PolicyMatcher.MatchProject(rules, projectId);

        if (appRule != null)
            hits.Add(new PolicyHit(PolicyHitKind.Rule, PolicyModes.IdOf(PolicyModes.ToMode(appRule.Mode)), appRule.Target));
        if (projectRule != null)
            hits.Add(new PolicyHit(PolicyHitKind.ProjectRule, PolicyModes.IdOf(PolicyModes.ToMode(projectRule.Mode)), projectRule.Target));

        PolicyMode mode;
        string sourceKind, sourceTarget;
        if (appRule != null)
        {
            mode = PolicyModes.ToMode(appRule.Mode);
            sourceKind = "rule";
            sourceTarget = appRule.Target;
        }
        else if (projectRule != null)
        {
            mode = PolicyModes.ToMode(projectRule.Mode);
            sourceKind = "project";
            sourceTarget = projectRule.Target;
        }
        else
        {
            mode = PolicyMode.Inherit;
            sourceKind = "default";
            sourceTarget = "";
        }

        var target = path.Length > 0 ? path : name;

        if (p.IsOwnProject)
            hits.Add(new PolicyHit(PolicyHitKind.OwnProject, target));

        var wlEntry = MatchWhitelist(cfg?.Whitelist, name, path);
        if (wlEntry != null)
            hits.Add(new PolicyHit(PolicyHitKind.ConfigWhitelist, wlEntry));
        else if (p.IsWhitelisted)
            hits.Add(new PolicyHit(PolicyHitKind.FeedbackKeep, target));

        if (p.UserProtected)
            hits.Add(new PolicyHit(PolicyHitKind.ConfigProtected, name));

        var blEntry = MatchBlacklist(cfg?.Blacklist, name);
        if (blEntry != null)
            hits.Add(new PolicyHit(PolicyHitKind.ConfigBlacklist, blEntry));
        else if (p.IsBlacklisted)
            hits.Add(new PolicyHit(PolicyHitKind.FeedbackCleanable, target));

        if (p.IsSystemProcess && p.ProtectionBasis == ProtectionBasis.UserMarkedSystem)
            hits.Add(new PolicyHit(PolicyHitKind.FeedbackSystem, target));

        if (p.ModeKeep)
        {
            var keepPat = MatchPattern(profile?.KeepPatterns, name, path);
            hits.Add(new PolicyHit(PolicyHitKind.ModeKeep, keepPat ?? (profile?.Name ?? "")));
        }

        if (profile != null && profile.CleanPatterns.Count > 0)
        {
            var cleanPat = MatchPattern(profile.CleanPatterns, name, path);
            if (cleanPat != null)
                hits.Add(new PolicyHit(PolicyHitKind.ModeClean, cleanPat));
        }

        if (p.Category == ProcessCategory.Unknown && !p.AccessDenied && !p.IsOwnProject)
            hits.Add(new PolicyHit(PolicyHitKind.UnknownReview));

        return new ProcessPolicyInfo
        {
            Mode = mode,
            SourceKind = sourceKind,
            SourceTarget = sourceTarget,
            Hits = Dedupe(hits),
        };
    }

    /// <summary>
    /// 按 exe 路径聚合（空路径回退名称）运行中进程并解析策略/命中/预算。
    /// <paramref name="projectByPid"/>：PID→项目 id（来自外部项目归属）；
    /// <paramref name="projectBudgets"/>：项目 id→生效预算 MB（本地覆盖优先，其次外部清单）；
    /// <paramref name="projectNames"/>：项目 id→显示名（可选）。
    /// </summary>
    public static List<PolicyAppGroup> BuildAppGroups(
        IReadOnlyList<ProcessInfo>? procs,
        IReadOnlyList<PolicyRule>? rules,
        AppConfig? cfg,
        ModeProfile? profile,
        IReadOnlyDictionary<int, string>? projectByPid = null,
        IReadOnlyDictionary<string, int>? projectBudgets = null,
        IReadOnlyDictionary<string, string>? projectNames = null)
    {
        var result = new List<PolicyAppGroup>();
        if (procs == null || procs.Count == 0) return result;

        var groups = new Dictionary<string, List<ProcessInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in procs)
        {
            if (p == null) continue;
            var path = (p.ExecutablePath ?? "").Trim();
            var name = (p.Name ?? "").Trim();
            var key = path.Length > 0 ? path : name.Length > 0 ? name : "pid:" + p.Pid;
            if (!groups.TryGetValue(key, out var list))
                groups[key] = list = new List<ProcessInfo>();
            list.Add(p);
        }

        // 项目总工作集（用于项目预算）；只统计能归属到项目的进程
        var projectWs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (projectByPid != null)
        {
            foreach (var p in procs)
            {
                if (p == null) continue;
                if (projectByPid.TryGetValue(p.Pid, out var pidProj) && !string.IsNullOrWhiteSpace(pidProj))
                    projectWs[pidProj] = projectWs.TryGetValue(pidProj, out var cur) ? cur + Math.Max(0, p.Memory.WorkingSetBytes) : Math.Max(0, p.Memory.WorkingSetBytes);
            }
        }

        foreach (var kv in groups)
        {
            var list = kv.Value
                .OrderByDescending(p => p.Memory.WorkingSetBytes)
                .ThenBy(p => p.Pid)
                .ToList();
            var rep = list[0];
            var key = kv.Key;
            var path = (rep.ExecutablePath ?? "").Trim();
            var name = string.IsNullOrWhiteSpace(rep.Name) ? (path.Length > 0 ? Path.GetFileNameWithoutExtension(path) : key) : rep.Name;
            long ws = list.Sum(p => Math.Max(0L, p.Memory.WorkingSetBytes));
            var publisher = list.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.Company))?.Company
                            ?? list.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.SignatureSubject))?.SignatureSubject ?? "";

            string? projectId = null;
            if (projectByPid != null)
            {
                foreach (var p in list)
                    if (projectByPid.TryGetValue(p.Pid, out var pidProj) && !string.IsNullOrWhiteSpace(pidProj)) { projectId = pidProj; break; }
            }

            var info = AnalyzeProcess(rep, rules, cfg, profile, projectId);
            var hits = new List<PolicyHit>(info.Hits);
            // 组内其它进程可能归属不同项目或命中不同条目：并入其命中（去重），保持说明完整
            for (int i = 1; i < list.Count; i++)
            {
                var more = AnalyzeProcess(list[i], rules, cfg, profile, projectId);
                foreach (var h in more.Hits) if (!hits.Contains(h)) hits.Add(h);
            }

            var appRule = PolicyMatcher.MatchApp(rules, rep.Name, rep.ExecutablePath);
            string budgetScope = "";
            int? budgetMb = null;
            long budgetUsed = 0;
            if (appRule?.BudgetMb is > 0)
            {
                budgetScope = "app";
                budgetMb = appRule.BudgetMb;
                budgetUsed = ws;
            }
            else if (!string.IsNullOrEmpty(projectId) && projectBudgets != null &&
                     projectBudgets.TryGetValue(projectId, out var pb) && pb > 0)
            {
                budgetScope = "project";
                budgetMb = pb;
                budgetUsed = projectWs.TryGetValue(projectId, out var pw) ? pw : ws;
            }

            string projectName = "";
            if (!string.IsNullOrEmpty(projectId) && projectNames != null && projectNames.TryGetValue(projectId, out var pn))
                projectName = pn;

            result.Add(new PolicyAppGroup
            {
                Key = key,
                Name = name,
                ExecutablePath = path,
                Publisher = publisher,
                Processes = list,
                Representative = rep,
                TotalWorkingSetBytes = ws,
                Category = rep.Category,
                Workload = rep.Workload,
                IsOwnProject = list.Any(p => p.IsOwnProject),
                HasRule = appRule != null,
                Mode = info.Mode,
                SourceKind = info.SourceKind,
                SourceTarget = info.SourceTarget,
                ProjectId = projectId ?? "",
                ProjectName = projectName,
                Hits = Dedupe(hits),
                BudgetScope = budgetScope,
                BudgetMb = budgetMb,
                BudgetUsedBytes = budgetUsed,
                BudgetPercent = BudgetPercent(budgetUsed, budgetMb),
                BudgetOver = IsOverBudget(budgetUsed, budgetMb),
                SearchText = $"{name} {path} {publisher} {projectId} {projectName}".ToLowerInvariant(),
            });
        }

        return result
            .OrderByDescending(g => g.TotalWorkingSetBytes)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ================= 预算（纯函数） =================

    public static bool IsOverBudget(long usedBytes, int? budgetMb)
        => budgetMb is > 0 && usedBytes > (long)budgetMb.Value * 1024L * 1024L;

    public static double BudgetPercent(long usedBytes, int? budgetMb)
        => budgetMb is > 0 ? usedBytes / (budgetMb.Value * Mb) * 100.0 : 0;

    // ================= 匹配辅助（与既有判定同口径） =================

    /// <summary>与 `DisposalGuard` / `UnusedDetector` 同口径的白名单子串匹配；返回命中的条目或 null。</summary>
    public static string? MatchWhitelist(IReadOnlyCollection<string>? whitelist, string? name, string? path)
    {
        if (whitelist == null) return null;
        var n = name ?? "";
        var p = path ?? "";
        foreach (var w in whitelist)
        {
            if (string.IsNullOrWhiteSpace(w)) continue;
            if (n.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                p.Contains(w, StringComparison.OrdinalIgnoreCase))
                return w;
        }
        return null;
    }

    /// <summary>与 `UnusedDetector` 同口径的黑名单名称匹配；返回命中的条目或 null。</summary>
    public static string? MatchBlacklist(IReadOnlyCollection<string>? blacklist, string? name)
    {
        if (blacklist == null) return null;
        var n = name ?? "";
        foreach (var b in blacklist)
        {
            if (string.IsNullOrWhiteSpace(b)) continue;
            if (n.Equals(b, StringComparison.OrdinalIgnoreCase) ||
                n.Contains(b, StringComparison.OrdinalIgnoreCase))
                return b;
        }
        return null;
    }

    /// <summary>与 `ModeManager.ShouldKeep` / `AutoCleanup` 同口径的模式子串匹配；返回命中的 pattern 或 null。</summary>
    public static string? MatchPattern(IReadOnlyCollection<string>? patterns, string? name, string? path)
    {
        if (patterns == null) return null;
        var n = (name ?? "").ToLowerInvariant();
        var p = (path ?? "").ToLowerInvariant();
        foreach (var pat in patterns)
        {
            if (string.IsNullOrWhiteSpace(pat)) continue;
            var needle = pat.ToLowerInvariant();
            if (n.Contains(needle) || p.Contains(needle)) return pat;
        }
        return null;
    }

    private static List<PolicyHit> Dedupe(List<PolicyHit> hits)
    {
        var seen = new HashSet<PolicyHit>();
        var result = new List<PolicyHit>(hits.Count);
        foreach (var h in hits)
            if (seen.Add(h)) result.Add(h);
        return result;
    }
}

/// <summary>
/// 模式自动清理的候选判定（v0.91.0，纯函数；ResidentEngine.AutoCleanup 与 PolicyPreview 共用，避免漂移）：
/// 命中 CleanPatterns 或策略 <see cref="PolicyMode.AllowAuto"/> / <see cref="PolicyMode.TrimOnly"/>；
/// 本应 L3 优雅关闭需 <see cref="AppConfig.AutoCloseCleanMatches"/> + 有窗口 + 非 TrimOnly（TrimOnly 降 L1）。
/// </summary>
public static class AutoCleanupPolicy
{
    public static bool Matches(ModeProfile? profile, ProcessInfo p)
    {
        if (p == null) return false;
        if (profile != null && profile.CleanPatterns.Count > 0)
        {
            foreach (var pat in profile.CleanPatterns)
            {
                if (string.IsNullOrWhiteSpace(pat)) continue;
                if ((p.Name ?? "").Contains(pat, StringComparison.OrdinalIgnoreCase) ||
                    (p.ExecutablePath ?? "").Contains(pat, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return p.PolicyMode is PolicyMode.AllowAuto or PolicyMode.TrimOnly;
    }

    public static bool MatchedByPattern(ModeProfile? profile, ProcessInfo p)
    {
        if (p == null || profile == null) return false;
        foreach (var pat in profile.CleanPatterns)
        {
            if (string.IsNullOrWhiteSpace(pat)) continue;
            if ((p.Name ?? "").Contains(pat, StringComparison.OrdinalIgnoreCase) ||
                (p.ExecutablePath ?? "").Contains(pat, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>是否走 L3 优雅关闭；TrimOnly 策略降为 L1，无窗口/未开启时走 L1。</summary>
    public static bool WantClose(AppConfig cfg, ProcessInfo p)
        => cfg != null && p != null && cfg.AutoCloseCleanMatches && p.HasVisibleWindow
           && p.PolicyMode != PolicyMode.TrimOnly;
}
