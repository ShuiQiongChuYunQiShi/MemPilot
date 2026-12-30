using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>单个进程的压力策略解析结果（v0.100.0，纯数据）。</summary>
public sealed class ResourcePressureDecision
{
    public ProcessInfo Process { get; init; } = new();
    /// <summary>system / third_party / project。</summary>
    public string Domain { get; init; } = ResourceDomain.ThirdParty;
    /// <summary>生效压力动作：inherit / none / trim / suspend / close。</summary>
    public string Action { get; init; } = PolicyPressureActions.Inherit;
    public bool ExplicitAction { get; init; }
    /// <summary>动作/优先级来源：app / project / ""。</summary>
    public string SourceKind { get; init; } = "";
    public string SourceTarget { get; init; } = "";
    public int Priority { get; init; } = LeasePriorityPolicy.Default;
    /// <summary>默认排除（系统域 / Unknown / 保护 / 前台 / 活跃租约根 / 音频 / 策略白名单）。</summary>
    public bool DefaultExcluded { get; init; }
    public string ExcludedReason { get; init; } = "";
    /// <summary>代理/VPN 类默认排除（挂起/关闭；压缩仍由 DisposalGuard 的 NetworkInfra 规则把关）。</summary>
    public bool ProxyExcluded { get; init; }
    public bool AllowTrim { get; init; }
    public bool AllowSuspend { get; init; }
    public bool AllowClose { get; init; }
}

/// <summary>
/// 三域压力策略统一规划器（v0.100.0，纯函数）：供 <see cref="ResidentEngine"/> 的压力路径
/// （CommitRelief / FloorTrim）与 <see cref="LeaseHardPlanner"/> 共用。
///
/// 纪律：
/// - 系统域、Unknown、受保护/白名单/策略保护、前台、活跃租约根、正在发声、自有项目 → 默认排除
///   （显式策略也不能越过这些安全不变式）；
/// - 代理/VPN 名单（<see cref="LeaseHardPlanner.DefaultDenyNames"/>）默认不挂起/不关闭；
/// - 动作矩阵：none=全排除；trim=L1；suspend=L1+L2；close=L1+L2+L3（需显式配置）；
///   inherit=沿用默认（L1+L2；L3 仅在旧全局显式开关开启时允许）；
/// - **L4 强杀永不自动**，保留手动双确认。
/// </summary>
public static class ResourcePolicyReliefPlanner
{
    private static readonly HashSet<string> ProxyNames = new(
        LeaseHardPlanner.DefaultDenyNames, StringComparer.OrdinalIgnoreCase);

    public static bool IsProxyName(string? name)
        => !string.IsNullOrWhiteSpace(name) && ProxyNames.Contains(name.Trim());

    public static ResourcePressureDecision Resolve(
        ProcessInfo p,
        IReadOnlyList<PolicyRule>? rules,
        IReadOnlyDictionary<int, string>? projectByPid = null,
        int foregroundPid = 0,
        IReadOnlySet<int>? leaseExcludedPids = null,
        bool legacyCloseEnabled = false)
    {
        if (p == null) return new ResourcePressureDecision();
        string? projectId = null;
        if (projectByPid != null && p.Pid > 0) projectByPid.TryGetValue(p.Pid, out projectId);
        var domain = ResourceGovernance.DomainOf(p, projectId);

        var appRule = PolicyMatcher.MatchApp(rules, p.Name, p.ExecutablePath);
        var projectRule = string.IsNullOrWhiteSpace(projectId) ? null : PolicyMatcher.MatchProject(rules, projectId);

        string action = PolicyPressureActions.Inherit;
        bool explicitAction = false;
        string sourceKind = "", sourceTarget = "";
        int? priority = null;
        if (appRule != null)
        {
            if (appRule.Priority is { } ap) { priority = Math.Clamp(ap, 0, 100); sourceKind = "app"; sourceTarget = appRule.Target; }
            if (appRule.PressureAction != PolicyPressureActions.Inherit
                && PolicyPressureActions.IsValid(appRule.PressureAction))
            {
                action = appRule.PressureAction;
                explicitAction = true;
                sourceKind = "app";
                sourceTarget = appRule.Target;
            }
        }
        if (projectRule != null)
        {
            if (priority == null && projectRule.Priority is { } pp)
            {
                priority = Math.Clamp(pp, 0, 100);
                sourceKind = sourceKind.Length == 0 ? "project" : sourceKind;
                sourceTarget = sourceTarget.Length == 0 ? projectRule.Target : sourceTarget;
            }
            if (!explicitAction && projectRule.PressureAction != PolicyPressureActions.Inherit
                && PolicyPressureActions.IsValid(projectRule.PressureAction))
            {
                action = projectRule.PressureAction;
                explicitAction = true;
                sourceKind = "project";
                sourceTarget = projectRule.Target;
            }
        }

        string excludedReason = "";
        if (domain == ResourceDomain.System) excludedReason = "system-domain";
        else if (p.Category == ProcessCategory.Unknown) excludedReason = "unknown";
        else if (p.IsOwnProject) excludedReason = "own-project";   // v0.106.0（D31）：兑现文档承诺，显式策略也不能越过
        else if (p.IsProtected || p.UserProtected || p.IsWhitelisted || p.IsSuspended || p.ModeKeep)
            excludedReason = "protected";
        else if (p.PolicyMode is PolicyMode.Protect or PolicyMode.Whitelist) excludedReason = "policy";
        else if (foregroundPid > 0 && p.Pid == foregroundPid) excludedReason = "foreground";
        else if (leaseExcludedPids != null && leaseExcludedPids.Contains(p.Pid)) excludedReason = "lease-root";
        else if (p.AudioActive) excludedReason = "audio";
        bool defaultExcluded = excludedReason.Length > 0;
        bool proxy = IsProxyName(p.Name);

        bool allowTrim = !defaultExcluded && !proxy && PolicyPressureActions.AllowsTrim(action);
        bool allowSuspend = !defaultExcluded && !proxy && PolicyPressureActions.AllowsSuspend(action);
        bool allowClose = !defaultExcluded && !proxy
            && (PolicyPressureActions.AllowsClose(action)
                || (legacyCloseEnabled && action == PolicyPressureActions.Inherit));

        return new ResourcePressureDecision
        {
            Process = p,
            Domain = domain,
            Action = action,
            ExplicitAction = explicitAction,
            SourceKind = sourceKind,
            SourceTarget = sourceTarget,
            Priority = priority ?? LeasePriorityPolicy.Default,
            DefaultExcluded = defaultExcluded,
            ExcludedReason = excludedReason,
            ProxyExcluded = proxy,
            AllowTrim = allowTrim,
            AllowSuspend = allowSuspend,
            AllowClose = allowClose
        };
    }

    /// <summary>解析一组进程（按 PID 建表，供调用方过滤与按优先级排序）。</summary>
    public static Dictionary<int, ResourcePressureDecision> ResolveMap(
        IEnumerable<ProcessInfo>? procs,
        IReadOnlyList<PolicyRule>? rules,
        IReadOnlyDictionary<int, string>? projectByPid = null,
        int foregroundPid = 0,
        IReadOnlySet<int>? leaseExcludedPids = null,
        bool legacyCloseEnabled = false)
    {
        var map = new Dictionary<int, ResourcePressureDecision>();
        if (procs == null) return map;
        foreach (var p in procs)
        {
            if (p == null) continue;
            map[p.Pid] = Resolve(p, rules, projectByPid, foregroundPid, leaseExcludedPids, legacyCloseEnabled);
        }
        return map;
    }

    /// <summary>按动作类型过滤候选（保留顺序；用于 Trim/Suspend/Close 统一过滤）。</summary>
    public static List<ProcessInfo> Filter(
        IEnumerable<ProcessInfo>? candidates,
        IReadOnlyList<PolicyRule>? rules,
        IReadOnlyDictionary<int, string>? projectByPid,
        int foregroundPid,
        IReadOnlySet<int>? leaseExcludedPids,
        Func<ResourcePressureDecision, bool> predicate,
        bool legacyCloseEnabled = false)
    {
        var result = new List<ProcessInfo>();
        if (candidates == null) return result;
        foreach (var p in candidates)
        {
            if (p == null) continue;
            var d = Resolve(p, rules, projectByPid, foregroundPid, leaseExcludedPids, legacyCloseEnabled);
            if (predicate(d)) result.Add(p);
        }
        return result;
    }

    /// <summary>从解析表得到优先级解析委托（未命中默认 50）。</summary>
    public static Func<ProcessInfo, int> PriorityResolver(Dictionary<int, ResourcePressureDecision>? decisions)
        => p => decisions != null && decisions.TryGetValue(p.Pid, out var d)
            ? d.Priority
            : LeasePriorityPolicy.Default;
}
