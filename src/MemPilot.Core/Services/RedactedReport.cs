using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>脱敏报告（v0.69.0 / A06）：按字段白名单生成，可外带。
/// 只含固定枚举/数字/时间，不含进程名、路径、用户名、命令行、令牌、自由文本或客户素材。</summary>
public sealed class RedactedReportDto
{
    public int SchemaVersion { get; set; } = 1;
    public string Tool { get; set; } = "MemPilot";
    public string ToolVersion { get; set; } = "";
    public string GeneratedUtc { get; set; } = "";
    public RedactedTimeRange TimeRange { get; set; } = new();
    public RedactedCounts Counts { get; set; } = new();
    public RedactedResourceRange ResourceRange { get; set; } = new();
    public bool EventsTruncated { get; set; }
    public List<RedactedEvent> Events { get; set; } = new();
}

public sealed class RedactedTimeRange
{
    public string? FromUtc { get; set; }
    public string? ToUtc { get; set; }
    public int? WindowDays { get; set; }
}

public sealed class RedactedCounts
{
    public int Decisions { get; set; }
    public int Audits { get; set; }
    public Dictionary<string, int> DecisionsByCategory { get; set; } = new();
    public Dictionary<string, int> DecisionsByOutcome { get; set; } = new();
    public Dictionary<string, int> AuditsByAction { get; set; } = new();
    public Dictionary<string, int> AuditsByOutcome { get; set; } = new();
}

public sealed class RedactedResourceRange
{
    public int Samples { get; set; }
    public long? MinAvailableBytes { get; set; }
    public long? MaxAvailableBytes { get; set; }
    public string? FromUtc { get; set; }
    public string? ToUtc { get; set; }
}

public sealed class RedactedEvent
{
    public string TimeUtc { get; set; } = "";
    public string Source { get; set; } = "";     // decision / audit
    public string Category { get; set; } = "";   // 固定枚举之一
    public string Outcome { get; set; } = "";    // executed / skipped / failed / observed / retry / unknown
    public long? AvailableBeforeBytes { get; set; }
    public long? AvailableAfterBytes { get; set; }
}

/// <summary>
/// 主动脱敏导出（v0.69.0 / A06-C2）。输入是原始决策/审计条目，输出只经由**硬编码白名单映射**
/// 产生枚举与数字——不复制任何原始自由文本字段（Target/Reason/Details/Code/Args/Decision/Result）。
/// 因此即使原始记录在路径、备注、嵌套 JSON、命令、令牌里被注入标记值，输出也不会出现。
/// </summary>
public static class RedactedReport
{
    private const int MaxEvents = 200;

    private static readonly Dictionary<string, string> KindCategory = new(StringComparer.Ordinal)
    {
        ["Lease"] = "lease",
        ["LeasePlan"] = "lease",
        ["JunkAdvice"] = "advice",
        ["JunkSweep"] = "cleanup",
        ["PriorityAction"] = "advice",
        ["CommitRelief"] = "cleanup",
        ["AutoOptimize"] = "cleanup",
        ["AutoCleanup"] = "cleanup",
        ["ModeSwitch"] = "mode",
        ["ModeSwitchStorm"] = "mode",
        ["ModeSwitchSuppressed"] = "mode",
        ["Diag"] = "diagnostic",
        ["AiSession"] = "observation",
        ["CommitWatch"] = "observation",
        ["GrowthWatch"] = "observation",
        ["HabitHint"] = "observation",
        ["GameGuard"] = "guard",
        ["StartupJunk"] = "cleanup",
        ["WslHint"] = "observation",
        ["NetIncident"] = "network",
        ["ProjectKill"] = "cleanup",
        ["OccupancyKill"] = "cleanup",
        ["ProjectBudget"] = "observation",
    };

    private static readonly Dictionary<string, string> KnownAction = new(StringComparer.Ordinal)
    {
        ["CommitRelief"] = "relief",
        ["L0Purge"] = "purge",
        ["L1TrimAll"] = "trim",
        ["L1Trim"] = "trim",
        ["L2OrphanNoOwner"] = "resume",
        ["L2ResumeBlocked"] = "resume",
        ["L2ResumeGaveUp"] = "resume",
        ["L2ResumeRetry"] = "resume",
        ["L2ResumeSettleFailed"] = "resume",
        ["L2ResumeCancelled"] = "resume",
        ["L2Suspend"] = "suspend",
        ["L3Close"] = "close",
        ["L4ForceKill"] = "kill",
        ["MakeRoom"] = "relief",
        ["ModeSwitch"] = "mode",
        ["Resume"] = "resume",
        ["SessionBaseline"] = "observation",
        ["FloorTrim"] = "trim",
    };

    private static readonly Dictionary<string, string> KnownDecision = new(StringComparer.Ordinal)
    {
        ["执行"] = "executed",
        ["温和执行"] = "executed",
        ["自动恢复"] = "executed",
        ["已处置"] = "executed",
        ["开始"] = "executed",
        ["归还"] = "executed",
        ["恢复"] = "executed",
        ["继续压缩"] = "executed",
        ["跳过"] = "skipped",
        ["忽略"] = "skipped",
        ["待人工核对"] = "skipped",
        ["恢复暂停"] = "skipped",
        ["无候选"] = "skipped",
        ["恢复重试"] = "retry",
        ["建议"] = "observed",
        ["仅观察"] = "observed",
        ["拒绝"] = "failed",
        ["失败"] = "failed",
        ["恢复取消"] = "failed",
        ["恢复成功（结清落盘失败）"] = "failed",
    };

    public static RedactedReportDto Build(IEnumerable<DecisionEntry>? decisions, IEnumerable<AuditEntry>? audits,
        string toolVersion, DateTime nowUtc, int? days = null)
    {
        var dList = decisions?.ToList() ?? new List<DecisionEntry>();
        var aList = audits?.ToList() ?? new List<AuditEntry>();
        if (days is { } window && window > 0)
        {
            var cutoff = nowUtc.AddDays(-window);
            dList = dList.Where(d => d.TimestampUtc >= cutoff).ToList();
            aList = aList.Where(a => a.TimestampUtc >= cutoff).ToList();
        }

        var report = new RedactedReportDto
        {
            ToolVersion = toolVersion ?? "",
            GeneratedUtc = nowUtc.ToUniversalTime().ToString("O"),
            TimeRange = new RedactedTimeRange { WindowDays = days is > 0 ? days : null },
        };

        report.Counts.Decisions = dList.Count;
        report.Counts.Audits = aList.Count;

        var events = new List<RedactedEvent>(dList.Count + aList.Count);
        DateTime? from = null, to = null;
        void Touch(DateTime t)
        {
            var u = t.ToUniversalTime();
            if (from == null || u < from) from = u;
            if (to == null || u > to) to = u;
        }

        foreach (var d in dList)
        {
            Touch(d.TimestampUtc);
            var category = KindCategory.TryGetValue(d.Kind ?? "", out var c) ? c : "other";
            var outcome = OutcomeOf(d.Decision, d.Code);
            Inc(report.Counts.DecisionsByCategory, category);
            Inc(report.Counts.DecisionsByOutcome, outcome);
            events.Add(new RedactedEvent
            {
                TimeUtc = d.TimestampUtc.ToUniversalTime().ToString("O"),
                Source = "decision",
                Category = category,
                Outcome = outcome,
            });
        }

        long? minBytes = null, maxBytes = null;
        DateTime? resFrom = null, resTo = null;
        int resSamples = 0;
        foreach (var a in aList)
        {
            Touch(a.TimestampUtc);
            var action = KnownAction.TryGetValue(a.Action ?? "", out var act) ? act : "other";
            var outcome = OutcomeOfAudit(a);
            Inc(report.Counts.AuditsByAction, action);
            Inc(report.Counts.AuditsByOutcome, outcome);
            long? before = a.MemoryBeforeBytes > 0 ? a.MemoryBeforeBytes : null;
            long? after = a.MemoryAfterBytes > 0 ? a.MemoryAfterBytes : null;
            if (before is { } b && after is { } af)
            {
                resSamples++;
                long low = Math.Min(b, af), high = Math.Max(b, af);
                if (minBytes == null || low < minBytes) minBytes = low;
                if (maxBytes == null || high > maxBytes) maxBytes = high;
                var u = a.TimestampUtc.ToUniversalTime();
                if (resFrom == null || u < resFrom) resFrom = u;
                if (resTo == null || u > resTo) resTo = u;
            }
            events.Add(new RedactedEvent
            {
                TimeUtc = a.TimestampUtc.ToUniversalTime().ToString("O"),
                Source = "audit",
                Category = action,
                Outcome = outcome,
                AvailableBeforeBytes = before,
                AvailableAfterBytes = after,
            });
        }

        report.TimeRange.FromUtc = from?.ToString("O");
        report.TimeRange.ToUtc = to?.ToString("O");
        report.ResourceRange = new RedactedResourceRange
        {
            Samples = resSamples,
            MinAvailableBytes = minBytes,
            MaxAvailableBytes = maxBytes,
            FromUtc = resFrom?.ToString("O"),
            ToUtc = resTo?.ToString("O"),
        };

        // 只保留最近的若干事件（计数与区间覆盖全部条目；事件列表用于形状展示）
        var ordered = events.OrderBy(e => e.TimeUtc, StringComparer.Ordinal).ToList();
        if (ordered.Count > MaxEvents)
        {
            report.EventsTruncated = true;
            ordered = ordered.Skip(ordered.Count - MaxEvents).ToList();
        }
        report.Events = ordered;
        return report;
    }

    /// <summary>从决策条目的已知文案/代码后缀映射到固定结果枚举（未知 → unknown），从不输出原文。</summary>
    private static string OutcomeOf(string? decision, string? code)
    {
        if (!string.IsNullOrEmpty(decision) && KnownDecision.TryGetValue(decision!, out var known))
            return known;
        var c = code ?? "";
        if (c.Contains("failed", StringComparison.OrdinalIgnoreCase) || c.Contains("_fail", StringComparison.OrdinalIgnoreCase)
            || c.Contains("blocked", StringComparison.OrdinalIgnoreCase) || c.Contains("gaveup", StringComparison.OrdinalIgnoreCase)
            || c.Contains("shortfall", StringComparison.OrdinalIgnoreCase))
            return "failed";
        if (c.Contains("skipped", StringComparison.OrdinalIgnoreCase) || c.Contains("_skip", StringComparison.OrdinalIgnoreCase))
            return "skipped";
        if (c.Contains("retry", StringComparison.OrdinalIgnoreCase))
            return "retry";
        if (c.EndsWith("_ok", StringComparison.OrdinalIgnoreCase) || c.EndsWith("_done", StringComparison.OrdinalIgnoreCase)
            || c.Contains("executed", StringComparison.OrdinalIgnoreCase))
            return "executed";
        if (c.Contains("suggest", StringComparison.OrdinalIgnoreCase) || c.Contains("plan", StringComparison.OrdinalIgnoreCase)
            || c.Contains("observed", StringComparison.OrdinalIgnoreCase))
            return "observed";
        return "unknown";
    }

    /// <summary>
    /// 审计结果 → 固定枚举（未知 → unknown），不复制原文。
    /// v0.83.0：优先按稳定 <c>Code</c> 映射（不再依赖中文文本），无 code 的旧记录回退文本判定。
    /// </summary>
    private static string OutcomeOfAudit(AuditEntry entry)
        => OutcomeOfAuditCode(entry.Code) ?? OutcomeOfAuditText(entry.Result);

    private static string? OutcomeOfAuditCode(string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        if (code.StartsWith("guard.rejected", StringComparison.Ordinal)) return "failed";
        if (code.EndsWith("_failed", StringComparison.Ordinal)) return "failed";
        if (code.StartsWith("cleanup.skip", StringComparison.Ordinal)) return "skipped";
        if (code is "cleanup.resume_skipped" or "resume.cancelled" or "resume.blocked") return "skipped";
        // v0.85.0（R-09）：重试/放弃不是「已执行」——恢复并未成功。
        if (code is "resume.retry" or "resume.gave_up") return "failed";
        if (code.StartsWith("cleanup.", StringComparison.Ordinal)
            || code.StartsWith("commit.", StringComparison.Ordinal)
            || code.StartsWith("resume.", StringComparison.Ordinal)) return "executed";
        if (code is "session.baseline" or "mode.switch") return "observed";
        return null;
    }

    private static string OutcomeOfAuditText(string? result)
    {
        if (string.IsNullOrEmpty(result)) return "unknown";
        var s = result!;
        if (s.StartsWith("失败", StringComparison.Ordinal) || s.StartsWith("拒绝", StringComparison.Ordinal)
            || s.Contains("失败", StringComparison.Ordinal))
            return "failed";
        if (s.StartsWith("跳过", StringComparison.Ordinal)) return "skipped";
        if (s.StartsWith("已", StringComparison.Ordinal) || s.StartsWith("进程已", StringComparison.Ordinal)
            || s.StartsWith("压缩", StringComparison.Ordinal) || s.StartsWith("恢复", StringComparison.Ordinal)
            || s.StartsWith("挂起", StringComparison.Ordinal) || s.StartsWith("清理", StringComparison.Ordinal))
            return "executed";
        return "unknown";
    }

    private static void Inc(Dictionary<string, int> map, string key)
        => map[key] = map.TryGetValue(key, out var n) ? n + 1 : 1;
}
