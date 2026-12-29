using MemPilot.Node.Cgroup;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Policy;

/// <summary>
/// 把 <see cref="PolicyEngine"/> 的决策落到 cgroup（写 <c>cgroup.freeze</c>），
/// 维护本实例冻结的 unit 集合，并把每次动作写入 <c>history/policy-*.jsonl</c>。
/// 写失败只记录原因，不抛异常。
/// </summary>
internal sealed class PolicyRunner
{
    private readonly CgroupV2 _cgroup;
    private readonly SessionStore _store;
    private readonly Dictionary<string, DateTime> _frozenByUs = new(StringComparer.Ordinal);

    public PolicyRunner(CgroupV2 cgroup, SessionStore store)
    {
        _cgroup = cgroup;
        _store = store;
    }

    public IReadOnlyDictionary<string, DateTime> FrozenByUs => _frozenByUs;

    /// <summary>读一次 slice/主机状态并执行一轮策略；返回本轮动作（dry-run 时只读不写）。</summary>
    public List<PolicyEvent> Tick(PolicyConfig config, bool dryRun, DateTime utcNow, DateTime localNow,
        long? availableBytes, string? selfUnit = null)
    {
        var scopes = _cgroup.ReadScopes();
        var decisions = PolicyEngine.Decide(scopes, config, availableBytes, _frozenByUs, utcNow, selfUnit);
        var events = new List<PolicyEvent>();
        foreach (var d in decisions)
        {
            var ev = new PolicyEvent
            {
                T = utcNow,
                Action = d.Action.ToString().ToLowerInvariant(),
                Unit = d.Unit,
                Group = d.Group,
                Priority = d.Priority,
                Reason = d.Reason,
                AvailableMb = availableBytes is long a ? a / (1024L * 1024L) : null
            };
            if (dryRun)
            {
                ev.Result = "dry-run";
            }
            else if (!_cgroup.TryGetScopeDir(d.Unit, out var scopeDir))
            {
                ev.Result = "error: scope dir not found";
            }
            else
            {
                var value = d.Action == PolicyAction.Freeze ? "1" : "0";
                if (CgroupV2.TryWriteFile(Path.Combine(scopeDir, "cgroup.freeze"), value, out var err))
                {
                    ev.Result = "ok";
                    if (d.Action == PolicyAction.Freeze) _frozenByUs[d.Unit] = utcNow;
                    else _frozenByUs.Remove(d.Unit);
                }
                else
                {
                    ev.Result = "error: " + err;
                }
            }
            events.Add(ev);
        }
        if (!dryRun)
        {
            foreach (var ev in events)
            {
                if (TryRecord(ev, localNow)) continue;
                // v0.103.0（D20）：冻结成功但账本写失败 → 回滚冻结并移除所有权，避免重启后无账本永久冻结。
                if (ev.Action == "freeze" && ev.Result == "ok")
                {
                    try
                    {
                        if (_cgroup.TryGetScopeDir(ev.Unit, out var scopeDir) &&
                            CgroupV2.TryWriteFile(Path.Combine(scopeDir, "cgroup.freeze"), "0", out _))
                        {
                            _frozenByUs.Remove(ev.Unit);
                            ev.Result = "error: ledger_write_failed";
                        }
                    }
                    catch { }
                }
            }
        }
        return events;
    }

    /// <summary>解冻本实例冻结的全部 unit（daemon 正常退出时调用）。</summary>
    public int UnfreezeAll(DateTime utcNow, DateTime localNow)
    {
        var count = 0;
        foreach (var unit in _frozenByUs.Keys.ToArray())
        {
            if (_cgroup.TryGetScopeDir(unit, out var scopeDir) &&
                CgroupV2.TryWriteFile(Path.Combine(scopeDir, "cgroup.freeze"), "0", out _))
            {
                TryRecord(new PolicyEvent
                {
                    T = utcNow, Action = "unfreeze", Unit = unit, Reason = "daemon exit", Result = "ok"
                }, localNow);
                count++;
                // v0.84.0（R-05）：只有真正解冻成功才放弃所有权；写失败保留，下次可重试。
                _frozenByUs.Remove(unit);
            }
        }
        return count;
    }

    /// <summary>
    /// 启动恢复：读账本里每个 unit 的最后一条事件，若仍是本工具冻结的，且压力已解除或已超时，则解冻。
    /// <paramref name="restoreOrphans"/> 为 true 时连账本之外仍处于冻结的 scope 也一并解冻。
    /// </summary>
    public List<PolicyEvent> RestoreFromLedger(PolicyConfig config, bool dryRun, bool restoreOrphans,
        DateTime utcNow, DateTime localNow, long? availableBytes)
    {
        var events = new List<PolicyEvent>();
        var resumeAt = (config.MinAvailableMb + config.HysteresisMb) * 1024L * 1024L;
        var relieved = availableBytes is long a && a >= resumeAt;

        var last = new Dictionary<string, PolicyEvent>(StringComparer.Ordinal);
        // v0.88.0（R23-05）：全量读账本文件（不再受 7 天窗口限制），旧冻结也能重建所有权。
        foreach (var ev in _store.ReadAllPolicyEvents())
        {
            if (string.IsNullOrWhiteSpace(ev.Unit)) continue;
            // v0.88.0：失败/错误事件不改变所有权状态（否则一次写失败会把「我们冻结的」盖掉）。
            if (ev.Result != "ok") continue;
            if (!last.TryGetValue(ev.Unit, out var prev) || ev.T >= prev.T) last[ev.Unit] = ev;
        }

        foreach (var scopeUnit in _cgroup.ListScopeUnits())
        {
            var stats = _cgroup.ReadScope(scopeUnit);
            if (stats?.Frozen != true) continue;

            last.TryGetValue(scopeUnit, out var ledger);
            var ours = ledger != null && ledger.Action == "freeze" && ledger.Result == "ok";
            var timedOut = ledger != null && utcNow - ledger.T > TimeSpan.FromMinutes(config.MaxFrozenMinutes);
            if (!restoreOrphans && !(ours && (relieved || timedOut)))
            {
                // v0.84.0（R-05）：仍冻结、属本工具、但未到解冻条件时，按账本时间重建所有权。
                // 否则重启后 _frozenByUs 为空，maxFrozenMinutes 永远不再生效，冻结会一直持续。
                if (ours) _frozenByUs[scopeUnit] = ledger!.T;
                continue;
            }

            var ev = new PolicyEvent
            {
                T = utcNow,
                Action = "restore",
                Unit = scopeUnit,
                Group = SystemdRunArgs.ParseGroupFromUnit(scopeUnit),
                Reason = restoreOrphans && !ours ? "restore-orphans" : (timedOut ? "max frozen time reached" : "memory pressure relieved"),
                AvailableMb = availableBytes is long avail ? avail / (1024L * 1024L) : null
            };
            if (dryRun)
            {
                ev.Result = "dry-run";
            }
            else if (_cgroup.TryGetScopeDir(scopeUnit, out var scopeDir) &&
                     CgroupV2.TryWriteFile(Path.Combine(scopeDir, "cgroup.freeze"), "0", out var err))
            {
                ev.Result = "ok";
                _frozenByUs.Remove(scopeUnit);
            }
            else
            {
                ev.Result = "error: cannot write cgroup.freeze";
                // v0.88.0（R23-05）：写失败保留所有权（仅对我们冻结的 scope），
                // 否则重启恢复失败一次就永久失去解冻义务，冻结会一直持续。
                if (ours && ledger != null) _frozenByUs[scopeUnit] = ledger.T;
            }
            events.Add(ev);
            if (!dryRun) TryRecord(ev, localNow);
        }
        return events;
    }

    private bool TryRecord(PolicyEvent ev, DateTime localNow)
    {
        try { _store.AppendPolicyEvent(ev, localNow); return true; }
        catch { return false; }
    }

    /// <summary>从 /proc/self/cgroup 取当前进程所在的 scope 名，用于避免 daemon 冻结自己。</summary>
    public static string? SelfScopeFromProc(string? procRoot = null)
    {
        var path = Path.Combine(procRoot ?? CgroupV2.DefaultProcRoot, "self", "cgroup");
        try
        {
            if (!File.Exists(path)) return null;
            foreach (var raw in File.ReadLines(path))
            {
                var idx = raw.IndexOf("::", StringComparison.Ordinal);
                if (idx < 0) continue;
                var cgroupPath = raw[(idx + 2)..].Trim();
                var name = cgroupPath.Split('/').LastOrDefault(x => x.Length > 0);
                if (name != null && name.EndsWith(".scope", StringComparison.Ordinal)) return name;
            }
        }
        catch { }
        return null;
    }
}
