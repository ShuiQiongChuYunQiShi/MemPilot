using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 有效优先级解析（v0.99.0，纯函数）：
/// - 租约：请求显式 priority 优先；否则项目规则 Priority → 外部清单 priority → 应用规则 Priority → 50；
/// - 进程（TrimSelection / LeaseHardPlanner 排序）：项目规则（归属 PID）→ 应用规则 → 50；
/// - 子进程/影子：同口径。
/// 命名档位：low=20 / normal=50 / high=80。
/// </summary>
public static class LeasePriorityPolicy
{
    public const int Default = 50;
    public const int Low = 20;
    public const int Normal = 50;
    public const int High = 80;

    public static bool TryParseLevel(string? raw, out int value)
    {
        value = Default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim().ToLowerInvariant();
        switch (s)
        {
            case "low": value = Low; return true;
            case "normal": value = Normal; return true;
            case "high": value = High; return true;
        }
        if (int.TryParse(s, out var n) && n >= 0 && n <= 100)
        {
            value = n;
            return true;
        }
        return false;
    }

    public static string LevelName(int value)
        => value <= Low ? "low" : value >= High ? "high" : "normal";

    /// <summary>租约优先级解析：显式 priority 时不覆盖（返回 null）；否则按规则/外部清单回落。</summary>
    public static int? ResolveRequestPriority(LeaseRequest? req, IReadOnlyList<PolicyRule>? rules,
        int? externalPriority, string? requesterName = null, string? requesterPath = null)
    {
        if (req == null || req.PrioritySpecified) return null;
        var projectRule = string.IsNullOrWhiteSpace(req.Project) ? null : PolicyMatcher.MatchProject(rules, req.Project);
        if (projectRule?.Priority is { } pp) return LeaseManager.ClampPriority(pp);
        if (externalPriority is { } ep) return LeaseManager.ClampPriority(ep);
        var appRule = PolicyMatcher.MatchApp(rules, requesterName, requesterPath);
        if (appRule?.Priority is { } ap) return LeaseManager.ClampPriority(ap);
        return null;
    }

    /// <summary>进程有效优先级（供 TrimSelection / LeaseHardPlanner 排序；无策略命中回落 50）。</summary>
    public static int ResolveProcessPriority(ProcessInfo? p, IReadOnlyList<PolicyRule>? rules,
        IReadOnlyDictionary<int, string>? projectByPid = null, int fallback = Default)
    {
        if (p == null) return fallback;
        if (projectByPid != null && projectByPid.TryGetValue(p.Pid, out var projectId))
        {
            var pr = PolicyMatcher.MatchProject(rules, projectId);
            if (pr?.Priority is { } pp) return LeaseManager.ClampPriority(pp);
        }
        var ar = PolicyMatcher.MatchApp(rules, p.Name, p.ExecutablePath);
        if (ar?.Priority is { } ap) return LeaseManager.ClampPriority(ap);
        return fallback;
    }

    /// <summary>把有效优先级 resolver 包装成按进程查询委托（宿主注入相对路径）。</summary>
    public static Func<ProcessInfo, int>? Resolver(IReadOnlyList<PolicyRule>? rules,
        IReadOnlyDictionary<int, string>? projectByPid = null)
    {
        if (rules == null || rules.Count == 0) return null;
        bool any = false;
        foreach (var r in rules)
            if (r?.Priority != null) { any = true; break; }
        if (!any) return null;
        return p => ResolveProcessPriority(p, rules, projectByPid);
    }
}
