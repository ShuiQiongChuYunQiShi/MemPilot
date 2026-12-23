using MemPilot.Node.Cgroup;
using MemPilot.Node.Models;

namespace MemPilot.Node.Policy;

/// <summary>
/// 纯决策函数：不读文件、不写 cgroup，只在给定统计/配置/冻结时间下给出动作，
/// 因此可以在 Windows 上完整单测。
/// </summary>
internal static class PolicyEngine
{
    private const long Mb = 1024L * 1024L;

    public static List<PolicyDecision> Decide(
        IReadOnlyList<ScopeStats> scopes,
        PolicyConfig config,
        long? availableBytes,
        IReadOnlyDictionary<string, DateTime> frozenSince,
        DateTime utcNow,
        string? selfUnit = null)
    {
        var decisions = new List<PolicyDecision>();
        if (scopes.Count == 0) return decisions;

        var resumeAt = (config.MinAvailableMb + config.HysteresisMb) * Mb;
        var minAvailable = config.MinAvailableMb * Mb;
        var pressurized = availableBytes is long availLow && availLow < minAvailable;
        var relieved = availableBytes is long availHigh && availHigh >= resumeAt;

        var maxPriority = config.Groups.Count > 0
            ? config.Groups.Values.Max(g => g.Priority)
            : SystemdRunArgs.DefaultPriority;

        // 1) 已冻结：只处理**本工具拥有**的 scope 的解冻条件（无进程 / 压力解除 / 超过最长冻结时长）。
        // v0.84.0（R-05）：frozenSince 即 _frozenByUs 所有权账本；不在其中的 scope 可能由用户
        // 或别的工具冻结，observe-only 默认不得写 cgroup 替它们解冻。
        foreach (var scope in scopes)
        {
            if (scope.Frozen != true) continue;
            if (!frozenSince.ContainsKey(scope.Unit)) continue;
            var group = SystemdRunArgs.ParseGroupFromUnit(scope.Unit);
            var priority = config.FindGroup(group)?.Priority;
            string? reason = null;
            if (scope.Populated == false) reason = "group has no processes";
            else if (relieved) reason = "memory pressure relieved";
            else if (utcNow - frozenSince[scope.Unit] > TimeSpan.FromMinutes(config.MaxFrozenMinutes))
                reason = "max frozen time reached";
            if (reason != null)
            {
                decisions.Add(new PolicyDecision
                {
                    Action = PolicyAction.Unfreeze,
                    Unit = scope.Unit,
                    Group = group,
                    Priority = priority,
                    Reason = reason
                });
            }
        }

        // 2) 未冻结：只有在显式开启自动冻结且确有内存压力时才考虑。
        if (!config.AutoFreeze || !pressurized) return decisions;

        var candidates = scopes
            .Where(s => s.Frozen != true && !string.Equals(s.Unit, selfUnit, StringComparison.Ordinal))
            .Select(s => (Scope: s, Group: SystemdRunArgs.ParseGroupFromUnit(s.Unit)))
            .Select(x => (x.Scope, x.Group, GroupConfig: config.FindGroup(x.Group)))
            .Where(x => x.GroupConfig is { Freezable: true } && x.GroupConfig.Priority < maxPriority)
            .OrderBy(x => x.GroupConfig!.Priority)
            .ThenByDescending(x => x.Scope.MemoryCurrentBytes ?? 0)
            .Take(Math.Max(0, config.MaxFreezePerTick));

        foreach (var (scope, group, groupConfig) in candidates)
        {
            decisions.Add(new PolicyDecision
            {
                Action = PolicyAction.Freeze,
                Unit = scope.Unit,
                Group = group,
                Priority = groupConfig!.Priority,
                Reason = "memory pressure"
            });
        }
        return decisions;
    }
}
