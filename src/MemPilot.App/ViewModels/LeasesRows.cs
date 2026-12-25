using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>租约页 · 活跃/占位租约一行（v0.92.0；只读快照）。</summary>
public sealed class LeaseActiveRow
{
    public string Id { get; init; } = "";
    public string Requester { get; init; } = "";
    public string ProjectText { get; init; } = "—";
    public string PriorityText { get; init; } = "";
    public bool Preemptible { get; init; }
    public string PreemptibleText { get; init; } = "";
    public string PolicyText { get; init; } = "";
    public string MemoryText { get; init; } = "";
    public string StateText { get; init; } = "";
    public string ExpiresText { get; init; } = "";
    public string SuspendedText { get; init; } = "";
    public string RenewText { get; init; } = "";
}

/// <summary>租约页 · 排队项一行（v0.92.0；只读快照 + 可选中取消）。</summary>
public sealed class LeaseQueueRow
{
    public string Id { get; init; } = "";
    public string PositionText { get; init; } = "";
    public string StateText { get; init; } = "";
    public string Requester { get; init; } = "";
    public string ProjectText { get; init; } = "—";
    public string PriorityText { get; init; } = "";
    public bool Preemptible { get; init; }
    public string PreemptibleText { get; init; } = "";
    public string PolicyText { get; init; } = "";
    public string TargetText { get; init; } = "";
    public string WaitText { get; init; } = "";
    public string DeadlineText { get; init; } = "";
}

/// <summary>租约页 · 租约账本一行（v0.93.0：终态租约 + 排队终态，含验证结论与证据条目）。</summary>
public sealed class LeaseLedgerRow
{
    public string Id { get; init; } = "";
    /// <summary>lease / queue。</summary>
    public string Kind { get; init; } = "lease";
    /// <summary>released / expired / failed / cancelled / timed_out（原始值，供测试/筛选）。</summary>
    public string Outcome { get; init; } = "";
    public string OutcomeText { get; init; } = "";
    /// <summary>verified / shortfall / restore_incomplete / observed_only / failed / cancelled / timed_out。</summary>
    public string Verdict { get; init; } = "";
    public string VerdictText { get; init; } = "";
    public string Requester { get; init; } = "";
    public string ProjectText { get; init; } = "—";
    public string TargetText { get; init; } = "";
    public string RestoreText { get; init; } = "";
    public string TimeText { get; init; } = "";
    public LeaseEvidenceEntry? Entry { get; init; }
}

/// <summary>租约页 · 详情面板里的挂起进程一行（v0.93.0）。</summary>
public sealed class LeaseSuspendedRow
{
    public string PidText { get; init; } = "";
    public string Name { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string Outcome { get; init; } = "pending";
    public string OutcomeText { get; init; } = "";
    public string Note { get; init; } = "";
}
