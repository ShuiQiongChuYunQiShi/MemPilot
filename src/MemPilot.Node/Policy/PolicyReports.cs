using MemPilot.Node.Cgroup;
using MemPilot.Node.Models;

namespace MemPilot.Node.Policy;

/// <summary>`policy --json` 与 Web `/api/node/policy` 的报告形状（schemaVersion 1）。</summary>
internal sealed class PolicyReport
{
    public int SchemaVersion { get; set; } = 1;
    public string DataDir { get; set; } = "";
    public PolicyConfig Config { get; set; } = new();
    public PolicyGroupState[] Groups { get; set; } = Array.Empty<PolicyGroupState>();
    public string? Note { get; set; }
}

internal sealed class PolicyGroupState
{
    public string Unit { get; set; } = "";
    public string Group { get; set; } = SystemdRunArgs.DefaultGroup;
    public int? Priority { get; set; }
    public bool? Frozen { get; set; }
    public long? MemoryCurrentBytes { get; set; }
    public long? PidsCurrent { get; set; }
}

/// <summary>`freeze`/`unfreeze --json` 与 Web POST 的结果报告。</summary>
internal sealed class PolicyActionReport
{
    public int SchemaVersion { get; set; } = 1;
    public string Action { get; set; } = "";
    public string? Group { get; set; }
    public bool All { get; set; }
    public List<PolicyActionResult> Results { get; set; } = new();
}

internal sealed class PolicyActionResult
{
    public string Unit { get; set; } = "";
    public string? Group { get; set; }
    public bool? FrozenBefore { get; set; }
    public string Result { get; set; } = "";
}
