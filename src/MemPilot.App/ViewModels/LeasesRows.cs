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

/// <summary>租约页 · 最近排队记录一行（v0.92.0；内存环形，最多 20 条）。</summary>
public sealed class LeaseRecentRow
{
    public string Id { get; init; } = "";
    /// <summary>granted / timed_out / cancelled / failed（原始值，供测试/筛选）。</summary>
    public string State { get; init; } = "";
    public string StateText { get; init; } = "";
    public string Requester { get; init; } = "";
    public string PriorityText { get; init; } = "";
    public string TargetText { get; init; } = "";
    public string WaitText { get; init; } = "";
    public string TimeText { get; init; } = "";
}
