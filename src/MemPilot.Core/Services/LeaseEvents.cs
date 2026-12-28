using System.Globalization;

namespace MemPilot.Services;

/// <summary>
/// 租约生命周期事件类型（v0.94.0）。
///
/// 与账本（<see cref="LeaseEvidenceEntry"/>，只记终态证据）分工：
/// 事件流覆盖 queued → promoted → started → renewed → released/expired/failed 的每一次迁移，
/// 以及守护告警、排队终态与预算拒绝，供 agent（长轮询/SSE/CLI/MCP/SDK）与 UI 时间线消费。
/// </summary>
public static class LeaseEventTypes
{
    public const string Queued = "lease.queued";
    public const string Promoted = "lease.promoted";
    public const string Started = "lease.started";
    public const string Renewed = "lease.renewed";
    public const string Released = "lease.released";
    public const string Expired = "lease.expired";
    public const string Failed = "lease.failed";
    public const string RestoreIncomplete = "lease.restore_incomplete";
    public const string GuardAlert = "lease.guard_alert";
    public const string QueuedTimeout = "lease.queued_timeout";
    public const string QueuedCancelled = "lease.queued_cancelled";
    public const string QueuedFailed = "lease.queued_failed";
    public const string BudgetRejected = "lease.budget_rejected";
    // v0.99.0：影子租约（外部项目/策略应用观测）生命周期事件
    public const string ShadowRegistered = "shadow.registered";
    public const string ShadowExceeded = "shadow.exceeded";
    public const string ShadowCleared = "shadow.cleared";

    public static readonly string[] All =
    {
        Queued, Promoted, Started, Renewed, Released, Expired, Failed, RestoreIncomplete,
        GuardAlert, QueuedTimeout, QueuedCancelled, QueuedFailed, BudgetRejected,
        ShadowRegistered, ShadowExceeded, ShadowCleared
    };

    public static bool IsKnown(string? type)
        => !string.IsNullOrEmpty(type) && Array.IndexOf(All, type) >= 0;
}

/// <summary>事件指向的统一实体（v0.94.0：lease | task；跨机预留 node 字段）。</summary>
public sealed class LeaseEventEntity
{
    public string Kind { get; set; } = "lease";
    public string Id { get; set; } = "";
}

/// <summary>事件来源节点标识（v0.94.0：本机 machineName + 版本；跨机聚合时用于区分来源）。</summary>
public sealed class LeaseEventNode
{
    public string Id { get; set; } = "";
    public string? Version { get; set; }
}

/// <summary>
/// 一条租约生命周期事件（v0.94.0，schemaVersion 1）。
/// 游标为不透明字符串（`evt-` + 12 位 seq），客户端原样回传 `after` / `Last-Event-ID` 即可续订。
/// </summary>
public sealed class LeaseEventEntry
{
    public int SchemaVersion { get; set; } = 1;
    /// <summary>单调递增序号（持久化接续；重启后从现有最大 seq + 1 继续）。</summary>
    public long Seq { get; set; }
    public string Cursor { get; set; } = "";
    public string Type { get; set; } = "";
    public DateTime TimeUtc { get; set; }
    public LeaseEventEntity Entity { get; set; } = new();
    public string? TaskId { get; set; }
    public string? LeaseId { get; set; }
    public string? QueueId { get; set; }
    public string Requester { get; set; } = "";
    public string? Project { get; set; }
    /// <summary>资源域（v0.99.0）：system / third_party / project。</summary>
    public string Domain { get; set; } = ResourceDomain.Project;
    public int? CpuPercent { get; set; }
    public int? GpuVramMb { get; set; }
    public string? GpuMode { get; set; }
    public int? GpuIndex { get; set; }
    public int? MaxMemoryMb { get; set; }
    public bool? AutoRenew { get; set; }
    public bool? Service { get; set; }
    public int Priority { get; set; } = 50;
    public string Policy { get; set; } = "soft";
    public string State { get; set; } = "";
    public string? Verdict { get; set; }
    public double TargetAvailableGb { get; set; }
    public double AchievedAvailableGb { get; set; }
    public double? ShortfallGb { get; set; }
    public DateTime? ExpiresUtc { get; set; }
    public double? WaitedSeconds { get; set; }
    public int? RenewCount { get; set; }
    public string? PlanId { get; set; }
    public LeaseRestoreSummary? Restore { get; set; }
    public LeaseBudgetEvaluation? Budget { get; set; }
    public string? Detail { get; set; }
    public LeaseEventNode? Node { get; set; }
}

/// <summary>事件游标与事件条目构造（v0.94.0 纯函数）。</summary>
public static class LeaseEvents
{
    public const string CursorPrefix = "evt-";
    public const int CursorDigits = 12;

    /// <summary>seq → 不透明游标字符串（`evt-000000000042`）。</summary>
    public static string CursorOf(long seq) => CursorPrefix + Math.Max(0, seq).ToString("D" + CursorDigits, CultureInfo.InvariantCulture);

    /// <summary>游标 → seq：接受 `evt-000000000042` 或纯数字；负数/非法返回 false。</summary>
    public static bool TryParseCursor(string? cursor, out long seq)
    {
        seq = 0;
        if (string.IsNullOrWhiteSpace(cursor)) return false;
        var s = cursor.Trim();
        if (s.StartsWith(CursorPrefix, StringComparison.OrdinalIgnoreCase)) s = s[CursorPrefix.Length..];
        if (s.Length == 0) return false;
        foreach (var ch in s)
            if (ch < '0' || ch > '9') return false;
        return long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out seq);
    }

    internal static bool IsQueueType(string? type)
        => type is LeaseEventTypes.Queued or LeaseEventTypes.QueuedTimeout
            or LeaseEventTypes.QueuedCancelled or LeaseEventTypes.QueuedFailed;

    /// <summary>由租约快照构造事件条目（seq/cursor/time/node 由 LeaseEventStore.Append 补齐）。</summary>
    public static LeaseEventEntry FromLease(string type, LeaseInfo lease, string? detail = null, DateTime? timeUtc = null)
    {
        var id = lease?.Id ?? "";
        var state = lease?.State ?? "";
        var terminal = state is "released" or "expired" or "failed" or "cancelled" or "timed_out";
        var queuedOnly = state is "queued" or "cancelled" or "timed_out" && lease?.EnqueuedUtc != null;
        var entry = new LeaseEventEntry
        {
            Type = type ?? "",
            TimeUtc = (timeUtc ?? DateTime.UtcNow).ToUniversalTime(),
            Entity = new LeaseEventEntity { Kind = "lease", Id = id },
            LeaseId = id,
            TaskId = lease?.TaskId,
            Requester = lease?.Requester ?? "",
            Project = lease?.Project,
            Domain = string.IsNullOrWhiteSpace(lease?.Domain) ? ResourceDomain.Project : lease!.Domain!,
            CpuPercent = lease?.CpuPercent,
            GpuVramMb = lease?.GpuVramMb,
            GpuMode = lease?.GpuMode,
            GpuIndex = lease?.GpuIndex,
            MaxMemoryMb = lease?.MaxMemoryMb,
            AutoRenew = lease == null ? null : lease.AutoRenew,
            Service = lease == null ? null : lease.Service,
            Priority = lease?.Priority ?? 50,
            Policy = lease?.Policy ?? "soft",
            State = state,
            Verdict = lease == null ? null : LeaseVerification.VerdictOf(lease),
            TargetAvailableGb = Math.Round(lease?.TargetAvailableGb ?? 0, 3),
            AchievedAvailableGb = Math.Round(lease?.AchievedAvailableGb ?? 0, 3),
            ShortfallGb = lease == null || state is "queued" ? null : Math.Round(lease.ShortfallGb, 3),
            ExpiresUtc = lease == null || queuedOnly || state is "queued" or "reserving" ? null : lease.ExpiresUtc,
            WaitedSeconds = lease?.EnqueuedUtc != null ? Math.Round(Math.Max(0, lease.WaitedSeconds), 1) : null,
            RenewCount = lease?.RenewCount,
            PlanId = lease?.Plan?.PlanId,
            Restore = lease != null && terminal ? lease.RestoreSummary : null,
            Detail = detail
        };
        if (IsQueueType(type)) entry.QueueId = id;
        return entry;
    }

    /// <summary>
    /// 预算拒绝事件（v0.94.0）：没有创建租约，实体按 task 记录（taskId 优先，否则 requester）。
    /// </summary>
    public static LeaseEventEntry BudgetRejected(LeaseRequest req, LeaseBudgetEvaluation? eval,
        DateTime? timeUtc = null)
    {
        var taskId = LeaseManager.NormalizeTaskId(req?.TaskId);
        var entityId = taskId ?? (req?.Requester ?? "").Trim();
        if (entityId.Length > 64) entityId = entityId[..64];
        return new LeaseEventEntry
        {
            Type = LeaseEventTypes.BudgetRejected,
            TimeUtc = (timeUtc ?? DateTime.UtcNow).ToUniversalTime(),
            Entity = new LeaseEventEntity { Kind = "task", Id = entityId },
            TaskId = taskId,
            Requester = req?.Requester ?? "",
            Project = LeaseManager.NormalizeProject(req?.Project),
            Domain = ResourceDomain.Normalize(req?.Domain) ?? ResourceDomain.Project,
            CpuPercent = req?.CpuPercent,
            GpuVramMb = req?.GpuVramMb,
            GpuMode = req?.GpuVramMb is > 0 ? LeaseResourceAdmission.NormalizeGpuMode(req?.GpuMode) : null,
            GpuIndex = req?.GpuIndex,
            MaxMemoryMb = req?.MaxMemoryMb,
            AutoRenew = req?.AutoRenew,
            Service = req?.Service,
            Priority = LeaseManager.ClampPriority(req?.Priority ?? 50),
            Policy = string.Equals(req?.Policy, "hard", StringComparison.OrdinalIgnoreCase) ? "hard" : "soft",
            State = "rejected",
            TargetAvailableGb = Math.Round(req?.TargetAvailableGb ?? 0, 3),
            Budget = eval == null ? null : LeaseBudgetPolicy.CloneEvaluation(eval),
            Detail = BudgetDetail(eval)
        };
    }

    /// <summary>影子租约事件（v0.99.0）：实体 kind=shadow，id=shadow-&lt;kind&gt;-&lt;target&gt;。</summary>
    public static LeaseEventEntry FromShadow(string type, ShadowLease shadow, string? detail = null,
        DateTime? timeUtc = null)
    {
        var id = shadow?.Id ?? "";
        return new LeaseEventEntry
        {
            Type = type ?? "",
            TimeUtc = (timeUtc ?? DateTime.UtcNow).ToUniversalTime(),
            Entity = new LeaseEventEntity { Kind = "shadow", Id = id },
            Requester = shadow?.Target ?? "",
            Project = shadow?.Kind == "project" ? shadow.Target : null,
            Domain = string.IsNullOrWhiteSpace(shadow?.Domain) ? ResourceDomain.Project : shadow!.Domain!,
            Priority = shadow?.Priority ?? 50,
            Policy = "shadow",
            State = type == LeaseEventTypes.ShadowCleared ? "cleared"
                : (shadow?.OverBudget == true ? "exceeded" : "active"),
            TargetAvailableGb = 0,
            AchievedAvailableGb = 0,
            Detail = detail
        };
    }

    private static string BudgetDetail(LeaseBudgetEvaluation? eval)
    {
        if (eval == null || eval.Scopes == null || eval.Scopes.Count == 0)
            return "lease_budget_exceeded";
        var bad = eval.Scopes.FirstOrDefault(s => s.Exceeded) ?? eval.Scopes[0];
        return $"lease_budget_exceeded: {bad.Kind}:{bad.Target} budget {bad.BudgetMb} MB, " +
               $"committed {bad.CommittedAfterGb:0.##} GB after request";
    }
}
