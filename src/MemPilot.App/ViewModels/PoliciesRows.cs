namespace MemPilot.ViewModels;

/// <summary>策略页 · 策略规则的一行（v0.91.0；policies.json 的只读视图）。</summary>
public sealed class PolicyRuleRow
{
    public Guid Id { get; init; }
    public string TargetKind { get; init; } = "";
    public string TargetKindText { get; init; } = "";
    public string Target { get; init; } = "";
    public string Mode { get; init; } = "";
    public string ModeText { get; init; } = "";
    public string BudgetText { get; init; } = "—";
    public string PriorityText { get; init; } = "—";
    public string PressureAction { get; init; } = "";
    public string PressureActionText { get; init; } = "";
    public string Source { get; init; } = "";
    public string Note { get; init; } = "";
    public string UpdatedText { get; init; } = "";
    public string SearchText { get; init; } = "";
}

/// <summary>策略页 · 「生效与命中」按 exe 聚合的一行（v0.91.0）。</summary>
public sealed class PolicyAppRow
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>表格显示名：「名称 ×N」（多进程时）。</summary>
    public string NameText { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    public string Publisher { get; init; } = "";
    public int ProcessCount { get; init; }
    public string ProcessCountText { get; init; } = "";
    public long TotalWorkingSetBytes { get; init; }
    public string WorkingSetText { get; init; } = "";
    public string CategoryText { get; init; } = "";
    public string WorkloadText { get; init; } = "";
    public string Mode { get; init; } = "";
    public string ModeText { get; init; } = "";
    public string SourceText { get; init; } = "";
    public string ProjectId { get; init; } = "";
    public string ProjectText { get; init; } = "—";
    public string AutoBoundaryText { get; init; } = "";
    public string ManualBoundaryText { get; init; } = "";
    public string BudgetText { get; init; } = "—";
    public string PriorityText { get; init; } = "—";
    public double BudgetPercent { get; init; }
    public bool HasBudget { get; init; }
    public bool BudgetOver { get; init; }
    public bool IsOwnProject { get; init; }
    public bool HasRule { get; init; }
    public bool IsAutoBlocked { get; init; }
    public bool IsUnknownReview { get; init; }
    /// <summary>命中来源（已本地化，逐行）。</summary>
    public IReadOnlyList<string> HitLines { get; init; } = Array.Empty<string>();
    public string HitsText { get; init; } = "";
    /// <summary>自动边界（L1–L4）+ 手动边界（已本地化，逐行）。</summary>
    public IReadOnlyList<string> BoundaryLines { get; init; } = Array.Empty<string>();
    public string SearchText { get; init; } = "";
}

/// <summary>策略页 · 「处置前预览」的一行（v0.91.0；只读，不执行任何动作）。</summary>
public sealed class PolicyPreviewRow
{
    public string SourceKey { get; init; } = "";
    public string SourceText { get; init; } = "";
    public string StateText { get; init; } = "";
    public string TargetText { get; init; } = "";
    public string ActionText { get; init; } = "";
    public string VerdictText { get; init; } = "";
    public string ReasonText { get; init; } = "";
    public bool Allowed { get; init; }
    public string SearchText { get; init; } = "";
}
