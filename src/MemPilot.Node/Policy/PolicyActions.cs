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
    /// <param name="includeOrphans">
    /// v0.88.0（R23-05）：仅用于 <c>unfreeze --all</c>。默认只解冻本工具自有（账本最后一条为
    /// freeze/ok）的 scope；显式 <c>--include-orphans</c> / <c>includeOrphans:true</c> 才动账本外的 scope。
    /// </param>
    public static PolicyActionReport Apply(CgroupV2 cgroup, SessionStore store, bool freeze,
        string? group, bool all, string? reason, bool dryRun, DateTime? utcNow = null, DateTime? localNow = null,
        bool includeOrphans = false)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var report = new PolicyActionReport { Action = freeze ? "freeze" : "unfreeze", Group = group, All = all };

        HashSet<string>? owned = null;
        if (!freeze && all && !includeOrphans)
        {
            owned = new HashSet<string>(StringComparer.Ordinal);
            var last = new Dictionary<string, PolicyEvent>(StringComparer.Ordinal);
            foreach (var ev in store.ReadAllPolicyEvents())
            {
                if (string.IsNullOrWhiteSpace(ev.Unit)) continue;
                if (ev.Result != "ok") continue;
                if (!last.TryGetValue(ev.Unit, out var prev) || ev.T >= prev.T) last[ev.Unit] = ev;
            }
            foreach (var kv in last)
                if (kv.Value.Action == "freeze" && kv.Value.Result == "ok") owned.Add(kv.Key);
        }

        foreach (var unit in cgroup.ListScopeUnits())
        {
            var unitGroup = SystemdRunArgs.ParseGroupFromUnit(unit);
            if (!all && !string.Equals(unitGroup, group, StringComparison.OrdinalIgnoreCase)) continue;
            if (!cgroup.TryGetScopeDir(unit, out var scopeDir)) continue;
            var stats = CgroupV2.ReadScopeStats(scopeDir, unit);
            var result = new PolicyActionResult { Unit = unit, Group = unitGroup, FrozenBefore = stats?.Frozen };
            if (freeze && stats?.Frozen == true) { result.Result = "skipped: already frozen"; report.Results.Add(result); continue; }
            if (!freeze && stats?.Frozen != true) { result.Result = "skipped: not frozen"; report.Results.Add(result); continue; }
            if (owned != null && !owned.Contains(unit))
            {
                // 账本之外仍冻结的 scope：默认不替用户或别的工具解冻。
                result.Result = "skipped: not owned (use --include-orphans)";
                report.Results.Add(result);
                continue;
            }
            if (dryRun)
            {
                result.Result = "dry-run";
            }
            else if (CgroupV2.TryWriteFile(Path.Combine(scopeDir, "cgroup.freeze"), freeze ? "1" : "0", out var err))
            {
                result.Result = "ok";
                // v0.88.0（R23-05）：账本写失败不再吞掉——没有账本记录就无法重建所有权/超时解冻；
                // 报告带 error，Web 走 409、CLI 返回非零退出码。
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
                catch
                {
                    // v0.103.0（D20）：冻结已成功但账本写失败时必须回滚 cgroup.freeze；
                    // 否则重启后无账本所有权的冻结会永久挂起（RestoreFromLedger 默认不动非自有 scope）。
                    if (freeze)
                    {
                        try { CgroupV2.TryWriteFile(Path.Combine(scopeDir, "cgroup.freeze"), "0", out _); } catch { }
                    }
                    result.Result = "error: ledger_write_failed";
                }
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
