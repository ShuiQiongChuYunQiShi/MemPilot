using System.Text.Json.Serialization;

namespace MemPilot.Services;

/// <summary>一个租约预算作用域（v0.93.0）：project（项目）或 app（按申请方进程映像匹配的策略规则）。</summary>
public sealed class LeaseBudgetScope
{
    public string Kind { get; set; } = "project";
    public string Target { get; set; } = "";
    public int BudgetMb { get; set; }
    /// <summary>预算来源（policy / external-manifest 等，审计用；可空）。</summary>
    public string? Source { get; set; }

    [JsonIgnore]
    public string Key => NormalizeKey(Kind, Target);

    public static string NormalizeKey(string? kind, string? target)
        => (kind ?? "").Trim().ToLowerInvariant() + ":" + (target ?? "").Trim().ToLowerInvariant();
}

/// <summary>单个预算作用域的评估快照（v0.93.0，对外 JSON）。</summary>
public sealed class LeaseBudgetScopeUsage
{
    public string Kind { get; set; } = "project";
    public string Target { get; set; } = "";
    public int BudgetMb { get; set; }
    /// <summary>本次请求之前的在途承诺（同 scope 的 active + reserving + 未超时 queued 的 target 之和）。</summary>
    public double CommittedBeforeGb { get; set; }
    public double RequestedGb { get; set; }
    /// <summary>假设本次请求被授予后的在途合计（before + requested）。</summary>
    public double CommittedAfterGb { get; set; }
    /// <summary>本次请求之前还剩多少可用预算（max(0, budget - committedBefore)）。</summary>
    public double AvailableBeforeGb { get; set; }
    /// <summary>授予后还剩多少（max(0, budget - committedAfter)）。</summary>
    public double RemainingAfterGb { get; set; }
    public bool Exceeded { get; set; }
}

/// <summary>一次请求的预算评估（无预算配置时为 null，不写进响应/账本）。</summary>
public sealed class LeaseBudgetEvaluation
{
    public List<LeaseBudgetScopeUsage> Scopes { get; set; } = new();
    public bool Exceeded { get; set; }
}

/// <summary>
/// 租约项目/应用级预算（v0.93.0，纯函数）。
///
/// 语义：budget 是**同 scope 在途租约 targetAvailableGb 之和**的上限（不是整机预留承诺）。
/// 只统计 active / reserving / 未超时 queued；归还/过期/失败/取消后自动释放。
/// 未配置预算的请求不评估、不拒绝（行为与旧版完全一致）。
/// </summary>
public static class LeaseBudgetPolicy
{
    private const double GbPerMb = 1.0 / 1024.0;
    private const double Epsilon = 1e-9;

    /// <summary>规范化作用域：去空白、只接受 project/app、预算须 &gt; 0；同 key 取更严格（更小）预算。</summary>
    public static IReadOnlyList<LeaseBudgetScope> NormalizeScopes(IEnumerable<LeaseBudgetScope>? scopes)
    {
        var result = new List<LeaseBudgetScope>();
        if (scopes == null) return result;
        var byKey = new Dictionary<string, LeaseBudgetScope>(StringComparer.Ordinal);
        foreach (var raw in scopes)
        {
            if (raw == null) continue;
            var kind = (raw.Kind ?? "").Trim().ToLowerInvariant();
            if (kind != "project" && kind != "app") continue;
            var target = (raw.Target ?? "").Trim();
            if (target.Length == 0 || raw.BudgetMb <= 0) continue;
            var key = LeaseBudgetScope.NormalizeKey(kind, target);
            if (byKey.TryGetValue(key, out var existing))
            {
                if (raw.BudgetMb < existing.BudgetMb) existing.BudgetMb = raw.BudgetMb;
                continue;
            }
            var copy = new LeaseBudgetScope
            {
                Kind = kind, Target = target, BudgetMb = raw.BudgetMb, Source = raw.Source
            };
            byKey[key] = copy;
            result.Add(copy);
        }
        return result;
    }

    /// <summary>
    /// 评估预算：liveLeases 为当前在途租约（调用方保证只传 active/reserving/未超时 queued；
    /// 这里仍会过滤掉 queued 已超过 QueueDeadlineUtc 的项，作为防御）。
    /// </summary>
    public static LeaseBudgetEvaluation? Evaluate(IReadOnlyList<LeaseBudgetScope>? scopes,
        IEnumerable<LeaseInfo>? liveLeases, double requestedGb, DateTime? nowUtc = null)
    {
        var normalized = NormalizeScopes(scopes);
        if (normalized.Count == 0) return null;

        var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
        var live = (liveLeases ?? Array.Empty<LeaseInfo>())
            .Where(l => l != null && IsLive(l, now))
            .ToList();
        double requested = Math.Max(0, requestedGb);
        var eval = new LeaseBudgetEvaluation();
        foreach (var scope in normalized)
        {
            var key = scope.Key;
            double committed = 0;
            foreach (var lease in live)
            {
                // v0.99.0：服务租约（附着已有进程的 observe-only 租约）不计入任务预算。
                if (lease.Service) continue;
                if (lease.Budget?.Scopes == null || lease.Budget.Scopes.Count == 0) continue;
                if (lease.Budget.Scopes.Any(s => s != null && LeaseBudgetScope.NormalizeKey(s.Kind, s.Target) == key))
                    committed += Math.Max(0, lease.TargetAvailableGb);
            }
            double budgetGb = scope.BudgetMb * GbPerMb;
            double after = committed + requested;
            bool exceeded = after > budgetGb + Epsilon;
            eval.Scopes.Add(new LeaseBudgetScopeUsage
            {
                Kind = scope.Kind,
                Target = scope.Target,
                BudgetMb = scope.BudgetMb,
                CommittedBeforeGb = Math.Round(committed, 2),
                RequestedGb = Math.Round(requested, 2),
                CommittedAfterGb = Math.Round(after, 2),
                AvailableBeforeGb = Math.Round(Math.Max(0, budgetGb - committed), 2),
                RemainingAfterGb = Math.Round(Math.Max(0, budgetGb - after), 2),
                Exceeded = exceeded
            });
            if (exceeded) eval.Exceeded = true;
        }
        return eval;
    }

    private static bool IsLive(LeaseInfo l, DateTime nowUtc)
    {
        if (l.State is "active" or "reserving") return true;
        if (l.State != "queued") return false;
        return l.QueueDeadlineUtc is null || nowUtc < l.QueueDeadlineUtc.Value;
    }

    /// <summary>
    /// 宿主侧解析预算作用域（v0.93.0，纯函数）：
    /// - 项目：policy 项目规则 BudgetMb 优先于外部清单 memoryBudgetMb；空/无预算不产生作用域；
    /// - 应用：requester 进程名/路径命中 path &gt; directory &gt; name 策略规则且 BudgetMb &gt; 0。
    /// </summary>
    public static IReadOnlyList<LeaseBudgetScope> ResolveScopes(
        string? project, IReadOnlyList<PolicyRule>? rules, double? externalProjectBudgetMb,
        string? requesterName, string? requesterPath)
    {
        var scopes = new List<LeaseBudgetScope>();
        var projectId = (project ?? "").Trim();
        if (projectId.Length > 0)
        {
            int projectedMb = 0;
            string source = "policy";
            var rule = PolicyMatcher.MatchProject(rules, projectId);
            if (rule?.BudgetMb is > 0)
            {
                projectedMb = rule.BudgetMb.Value;
            }
            else if (externalProjectBudgetMb is { } mb && mb > 0)
            {
                projectedMb = (int)Math.Min(int.MaxValue, Math.Round(mb));
                source = "external-manifest";
            }
            if (projectedMb > 0)
                scopes.Add(new LeaseBudgetScope
                {
                    Kind = "project", Target = projectId, BudgetMb = projectedMb, Source = source
                });
        }
        if (rules != null && (!string.IsNullOrWhiteSpace(requesterName) || !string.IsNullOrWhiteSpace(requesterPath)))
        {
            var appRule = PolicyMatcher.MatchApp(rules, requesterName, requesterPath);
            if (appRule?.BudgetMb is > 0)
                scopes.Add(new LeaseBudgetScope
                {
                    Kind = "app", Target = appRule.Target, BudgetMb = appRule.BudgetMb.Value,
                    Source = "policy:" + appRule.TargetKind
                });
        }
        return scopes;
    }

    public static LeaseBudgetEvaluation CloneEvaluation(LeaseBudgetEvaluation src) => new()
    {
        Exceeded = src.Exceeded,
        Scopes = src.Scopes?.Select(s => new LeaseBudgetScopeUsage
        {
            Kind = s.Kind, Target = s.Target, BudgetMb = s.BudgetMb,
            CommittedBeforeGb = s.CommittedBeforeGb, RequestedGb = s.RequestedGb,
            CommittedAfterGb = s.CommittedAfterGb, AvailableBeforeGb = s.AvailableBeforeGb,
            RemainingAfterGb = s.RemainingAfterGb, Exceeded = s.Exceeded
        }).ToList() ?? new List<LeaseBudgetScopeUsage>()
    };
}
