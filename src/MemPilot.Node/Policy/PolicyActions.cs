using MemPilot.Node.Cgroup;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Policy;

/// <summary>
/// 策略查询与冻结/解冻的核心逻辑，CLI（PolicyCommand）与 Web（NodeWebServer）共用。
/// 不检查平台、不写 Console：调用方负责前置检查与输出。
/// </summary>
internal static class PolicyActions
{
    public static PolicyReport BuildReport(string dataDir, CgroupV2? cgroup, PolicyConfig config, string? note = null)
    {
        var report = new PolicyReport { SchemaVersion = 1, DataDir = dataDir, Config = config, Note = note };
        if (cgroup == null) return report;
        report.Groups = cgroup.ReadScopes().Select(s =>
        {
            var group = SystemdRunArgs.ParseGroupFromUnit(s.Unit);
            return new PolicyGroupState
            {
                Unit = s.Unit,
                Group = group,
                Priority = config.FindGroup(group)?.Priority,
                Frozen = s.Frozen,
                MemoryCurrentBytes = s.MemoryCurrentBytes,
                PidsCurrent = s.PidsCurrent
            };
        }).ToArray();
        return report;
    }

    /// <summary>对匹配的 scope 写 cgroup.freeze；结果与账本事件都在返回的报告里。</summary>
    /// <param name="localNow">账本按本地日期分文件；测试注入固定时间，生产默认 DateTime.Now。</param>
    public static PolicyActionReport Apply(CgroupV2 cgroup, SessionStore store, bool freeze,
        string? group, bool all, string? reason, bool dryRun, DateTime? utcNow = null, DateTime? localNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var report = new PolicyActionReport { Action = freeze ? "freeze" : "unfreeze", Group = group, All = all };
        foreach (var unit in cgroup.ListScopeUnits())
        {
            var unitGroup = SystemdRunArgs.ParseGroupFromUnit(unit);
            if (!all && !string.Equals(unitGroup, group, StringComparison.OrdinalIgnoreCase)) continue;
            if (!cgroup.TryGetScopeDir(unit, out var scopeDir)) continue;
            var stats = CgroupV2.ReadScopeStats(scopeDir, unit);
            var result = new PolicyActionResult { Unit = unit, Group = unitGroup, FrozenBefore = stats?.Frozen };
            if (freeze && stats?.Frozen == true) { result.Result = "skipped: already frozen"; report.Results.Add(result); continue; }
            if (!freeze && stats?.Frozen != true) { result.Result = "skipped: not frozen"; report.Results.Add(result); continue; }
            if (dryRun)
            {
                result.Result = "dry-run";
            }
            else if (CgroupV2.TryWriteFile(Path.Combine(scopeDir, "cgroup.freeze"), freeze ? "1" : "0", out var err))
            {
                result.Result = "ok";
                try
                {
                    store.AppendPolicyEvent(new PolicyEvent
                    {
                        T = now,
                        Action = report.Action,
                        Unit = unit,
                        Group = unitGroup,
                        Reason = reason ?? "manual",
                        Result = "ok"
                    }, localNow);
                }
                catch { }
            }
            else
            {
                result.Result = "error: " + err;
            }
            report.Results.Add(result);
        }
        return report;
    }

    public static bool HasErrors(PolicyActionReport report)
        => report.Results.Any(r => r.Result.StartsWith("error", StringComparison.Ordinal));
}
