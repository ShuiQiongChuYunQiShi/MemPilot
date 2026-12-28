using System.Text.Json.Serialization;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>租约恢复结果汇总（v0.93.0）。</summary>
public sealed class LeaseRestoreSummary
{
    public int Total { get; set; }
    public int Restored { get; set; }
    public int Exited { get; set; }
    public int Failed { get; set; }
    public int Pending { get; set; }
    /// <summary>ok / incomplete / pending / not-required。</summary>
    public string Verdict { get; set; } = "not-required";
}

/// <summary>租约与 /api/plan 的关联记录（v0.93.0；只在 planId 匹配成功后写入）。</summary>
public sealed class LeasePlanLink
{
    public string PlanId { get; set; } = "";
    /// <summary>matched（不匹配/未知的 planId 已在 API 层以 400 拒绝，不会进入租约）。</summary>
    public string Status { get; set; } = "matched";
    public bool Feasible { get; set; }
    public double ProjectedAvailableGb { get; set; }
    public double ShortfallGb { get; set; }
    public string ProjectionBasis { get; set; } = "";
    public int WouldSuspendCount { get; set; }
    public int ExcludedTotal { get; set; }
    public DateTime GeneratedUtc { get; set; }
}

/// <summary>
/// 租约账本的一条终态证据（v0.93.0）。kind=lease 表示进入过租约状态机（授予后归还/过期/失败）；
/// kind=queue 表示排队阶段就结束（超时/取消/失败），没有创建租约。
/// </summary>
public sealed class LeaseEvidenceEntry
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    /// <summary>lease / queue。</summary>
    public string Kind { get; set; } = "lease";
    /// <summary>released / expired / failed / cancelled / timed_out。</summary>
    public string Outcome { get; set; } = "";
    /// <summary>verified / shortfall / restore_incomplete / observed_only / failed / cancelled / timed_out。</summary>
    public string Verdict { get; set; } = "";
    public string Requester { get; set; } = "";
    public string? Project { get; set; }
    /// <summary>资源域（v0.99.0）：system / third_party / project。</summary>
    public string Domain { get; set; } = ResourceDomain.Project;
    public int? CpuPercent { get; set; }
    public int? GpuVramMb { get; set; }
    public string? GpuMode { get; set; }
    public int? GpuIndex { get; set; }
    public int? MaxMemoryMb { get; set; }
    public bool AutoRenew { get; set; }
    public bool Service { get; set; }
    /// <summary>任务 id（v0.94.0，可选）：跨事件/证据/租约的工作负载标识。</summary>
    public string? TaskId { get; set; }
    public int RequesterPid { get; set; }
    public int Priority { get; set; }
    public bool Preemptible { get; set; }
    public string Policy { get; set; } = "soft";
    public double TargetAvailableGb { get; set; }
    public double BeforeAvailableGb { get; set; }
    public double AfterAvailableGb { get; set; }
    public double AchievedAvailableGb { get; set; }
    public double ShortfallGb { get; set; }
    public DateTime RequestedUtc { get; set; }
    public DateTime? EnqueuedUtc { get; set; }
    public DateTime? StartUtc { get; set; }
    public DateTime? ExpiresUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public int QueueTimeoutSeconds { get; set; }
    public double WaitedSeconds { get; set; }
    public int RenewCount { get; set; }
    public bool GuardAlerted { get; set; }
    public string EndReason { get; set; } = "";
    public string? Detail { get; set; }
    public LeasePlanLink? Plan { get; set; }
    public LeaseBudgetEvaluation? Budget { get; set; }
    public LeaseReliefResult? Relief { get; set; }
    public List<LeaseSuspendedProcess> Suspended { get; set; } = new();
    public LeaseRestoreSummary Restore { get; set; } = new();
    public DateTime RecordedUtc { get; set; }
}

/// <summary>
/// 租约验证链（v0.93.0，纯函数）：恢复分类/汇总、终态 verdict 与账本条目构造。
/// 结论优先级（终态）：failed &gt; restore_incomplete &gt; observed_only &gt; shortfall &gt; verified。
/// 活跃租约返回 active（是否缺口另由 shortfallGb 表达）；排队/占位返回各自状态。
/// </summary>
public static class LeaseVerification
{
    public const double ShortfallToleranceGb = 0.05;

    /// <summary>把挂起进程的恢复结果归一化为稳定字符串：pending / restored / exited / failed。</summary>
    public static string OutcomeOf(LeaseSuspendedProcess s)
    {
        if (s == null) return "pending";
        var o = (s.Outcome ?? "").Trim().ToLowerInvariant();
        if (o is "restored" or "exited" or "failed") return o;
        // 兼容旧数据/测试钩子：没有 Outcome 但 Restored=true 视为已恢复。
        if (s.Restored) return "restored";
        return "pending";
    }

    /// <summary>
    /// 恢复汇总：exited（进程已退出，无需恢复）是中性结果，不算失败；
    /// 仅 failed 或终态下仍 pending 才判 incomplete。
    /// </summary>
    public static LeaseRestoreSummary SummarizeRestore(IEnumerable<LeaseSuspendedProcess>? suspended, bool terminal)
    {
        var list = suspended?.Where(x => x != null).ToList() ?? new List<LeaseSuspendedProcess>();
        var summary = new LeaseRestoreSummary { Total = list.Count };
        if (list.Count == 0)
        {
            summary.Verdict = "not-required";
            return summary;
        }
        foreach (var s in list)
        {
            switch (OutcomeOf(s))
            {
                case "restored": summary.Restored++; break;
                case "exited": summary.Exited++; break;
                case "failed": summary.Failed++; break;
                default: summary.Pending++; break;
            }
        }
        if (summary.Failed > 0) summary.Verdict = "incomplete";
        else if (summary.Pending > 0) summary.Verdict = terminal ? "incomplete" : "pending";
        else summary.Verdict = "ok";
        return summary;
    }

    public static bool IsObserveOnly(LeaseInfo lease)
        => lease?.Relief != null
           && string.Equals(lease.Relief.Action, "observe-only", StringComparison.Ordinal);

    public static bool MeetsTarget(LeaseInfo lease)
        => lease != null && lease.ShortfallGb <= ShortfallToleranceGb;

    /// <summary>终态/活跃 verdict（稳定字符串，供 API/账本/UI 展示）。</summary>
    public static string VerdictOf(LeaseInfo lease)
    {
        if (lease == null) return "failed";
        switch (lease.State)
        {
            case "queued": return "queued";
            case "reserving": return "reserving";
            case "active": return "active";
            case "timed_out": return "timed_out";
            case "cancelled": return "cancelled";
            case "failed": return "failed";
        }
        if (IsObserveOnly(lease)) return "observed_only";
        if (SummarizeRestore(lease.Suspended, terminal: true).Verdict == "incomplete")
            return "restore_incomplete";
        if (lease.ShortfallGb > ShortfallToleranceGb) return "shortfall";
        return "verified";
    }

    /// <summary>把租约快照转换为账本/证据条目（深拷贝挂起列表与预算作用域，避免共享可变对象）。</summary>
    public static LeaseEvidenceEntry ToEntry(LeaseInfo lease, string kind, string outcome, string? endReason, DateTime recordedUtc)
    {
        var entry = new LeaseEvidenceEntry
        {
            SchemaVersion = 1,
            Id = lease.Id,
            Kind = string.IsNullOrEmpty(kind) ? "lease" : kind,
            Outcome = outcome ?? lease.State,
            Verdict = VerdictOf(lease),
            Requester = lease.Requester ?? "",
            Project = lease.Project,
            Domain = string.IsNullOrWhiteSpace(lease.Domain) ? ResourceDomain.Project : lease.Domain,
            CpuPercent = lease.CpuPercent,
            GpuVramMb = lease.GpuVramMb,
            GpuMode = lease.GpuMode,
            GpuIndex = lease.GpuIndex,
            MaxMemoryMb = lease.MaxMemoryMb,
            AutoRenew = lease.AutoRenew,
            Service = lease.Service,
            TaskId = lease.TaskId,
            RequesterPid = lease.RequesterPid,
            Priority = lease.Priority,
            Preemptible = lease.Preemptible,
            Policy = lease.Policy,
            TargetAvailableGb = lease.TargetAvailableGb,
            BeforeAvailableGb = lease.BeforeAvailableGb,
            AfterAvailableGb = lease.AfterAvailableGb,
            AchievedAvailableGb = lease.AchievedAvailableGb,
            ShortfallGb = lease.ShortfallGb,
            RequestedUtc = lease.EnqueuedUtc ?? lease.StartUtc,
            EnqueuedUtc = lease.EnqueuedUtc,
            StartUtc = string.Equals(kind, "queue", StringComparison.Ordinal)
                       || lease.State == "queued"
                       || (lease.EnqueuedUtc != null && lease.State is "cancelled" or "timed_out")
                ? null
                : lease.StartUtc,
            ExpiresUtc = string.Equals(kind, "queue", StringComparison.Ordinal)
                         || lease.State is "queued" or "cancelled" or "timed_out"
                ? null
                : lease.ExpiresUtc,
            EndUtc = lease.EndUtc,
            QueueTimeoutSeconds = lease.QueueTimeoutSeconds,
            WaitedSeconds = lease.WaitedSeconds,
            RenewCount = lease.RenewCount,
            GuardAlerted = lease.GuardAlerted,
            EndReason = endReason ?? "",
            Detail = string.IsNullOrWhiteSpace(lease.Details) ? null : lease.Details,
            Plan = lease.Plan == null ? null : new LeasePlanLink
            {
                PlanId = lease.Plan.PlanId,
                Status = lease.Plan.Status,
                Feasible = lease.Plan.Feasible,
                ProjectedAvailableGb = lease.Plan.ProjectedAvailableGb,
                ShortfallGb = lease.Plan.ShortfallGb,
                ProjectionBasis = lease.Plan.ProjectionBasis,
                WouldSuspendCount = lease.Plan.WouldSuspendCount,
                ExcludedTotal = lease.Plan.ExcludedTotal,
                GeneratedUtc = lease.Plan.GeneratedUtc
            },
            Budget = lease.Budget == null ? null : LeaseBudgetPolicy.CloneEvaluation(lease.Budget),
            Relief = lease.Relief,
            Suspended = LeaseEvidenceCopy.CloneSuspended(lease.Suspended),
            Restore = SummarizeRestore(lease.Suspended, terminal: !string.Equals(lease.State, "active", StringComparison.Ordinal)),
            RecordedUtc = recordedUtc
        };
        return entry;
    }

    /// <summary>活跃/排队租约的实时证据（不落盘，供 GET /api/lease/{id}/evidence 与 UI 详情）。</summary>
    public static LeaseEvidenceEntry ToLiveEntry(LeaseInfo lease, DateTime nowUtc)
    {
        var isQueueOnly = lease.State == "queued"
                          || (lease.StartUtc == default && lease.State is "cancelled" or "timed_out");
        var kind = isQueueOnly ? "queue" : "lease";
        return ToEntry(lease, kind, lease.State, null, nowUtc);
    }
}

/// <summary>证据相关对象的深拷贝工具（避免账本/响应共享可变列表）。</summary>
public static class LeaseEvidenceCopy
{
    public static List<LeaseSuspendedProcess> CloneSuspended(IEnumerable<LeaseSuspendedProcess>? list)
    {
        if (list == null) return new List<LeaseSuspendedProcess>();
        return list.Where(x => x != null).Select(x => new LeaseSuspendedProcess
        {
            Pid = x.Pid,
            StartTime = x.StartTime,
            Name = x.Name,
            PrivateBytes = x.PrivateBytes,
            Restored = x.Restored,
            RestoreNote = x.RestoreNote,
            Outcome = x.Outcome
        }).ToList();
    }
}
