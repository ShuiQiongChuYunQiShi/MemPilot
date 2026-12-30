using System.IO;
using System.Text.Json;
using MemPilot.Helpers;

namespace MemPilot.Services;

/// <summary>
/// 生效策略模式（v0.91.0）。与 <see cref="PolicyRule.Mode"/> 的稳定字符串 id 一一对应：
/// allow → AllowAuto / trim → TrimOnly / whitelist → Whitelist / protect → Protect。
/// </summary>
public enum PolicyMode
{
    /// <summary>没有命中策略规则：跟随既有全局规则（默认）。</summary>
    Inherit = 0,
    /// <summary>允许自动清理：自动清理视为命中 CleanPatterns；自动清理/垃圾清扫/开机清理上下文放宽 Workload/RecentlyActive 偏好；安全不变式不放宽。</summary>
    AllowAuto = 1,
    /// <summary>自动仅压缩：同允许自动，但自动路径最多 L1 压缩（L2/L3/L4 自动拒绝）。</summary>
    TrimOnly = 2,
    /// <summary>白名单：自动路径全部排除（含租约/批量压缩）；手动正常。</summary>
    Whitelist = 3,
    /// <summary>保护：自动路径全部排除；手动确认框标注「策略保护」。</summary>
    Protect = 4,
}

/// <summary>策略规则目标类型的稳定字符串 id（v0.91.0）。</summary>
public static class PolicyTargetKinds
{
    public const string Path = "path";
    public const string Directory = "directory";
    public const string Name = "name";
    public const string Project = "project";
    /// <summary>v0.99.0：应用族（AppIdentityCatalog 族键/显示名；优先级/预检用）。</summary>
    public const string App = "app";

    public static bool IsValid(string? kind) => kind is Path or Directory or Name or Project or App;
}

/// <summary>策略模式稳定字符串 id（v0.91.0；写盘与 UI Tag 共用，不随语言变）。</summary>
public static class PolicyModes
{
    public const string Allow = "allow";
    public const string Trim = "trim";
    public const string Whitelist = "whitelist";
    public const string Protect = "protect";
    /// <summary>v0.99.0：中性规则模式（仅设优先级/预算等，不改变自动处置档位）。</summary>
    public const string Inherit = "inherit";

    public static bool IsValid(string? mode) => mode is Allow or Trim or Whitelist or Protect or Inherit;

    public static string IdOf(PolicyMode mode) => mode switch
    {
        PolicyMode.AllowAuto => Allow,
        PolicyMode.TrimOnly => Trim,
        PolicyMode.Whitelist => Whitelist,
        PolicyMode.Protect => Protect,
        _ => "",
    };   // 保持既有语义：Inherit → ""（中性 inherit 规则在评估层按 Inherit 处理）

    public static PolicyMode ToMode(string? id) => id switch
    {
        Allow => PolicyMode.AllowAuto,
        Trim => PolicyMode.TrimOnly,
        Whitelist => PolicyMode.Whitelist,
        Protect => PolicyMode.Protect,
        _ => PolicyMode.Inherit,
    };

    /// <summary>本地化 key（`Policy_Mode_allow` 等；Inherit 回 `Policy_Mode_inherit`）。</summary>
    public static string TextKey(string? id)
    {
        var m = ToMode(id);
        return m switch
        {
            PolicyMode.AllowAuto => "Policy_Mode_allow",
            PolicyMode.TrimOnly => "Policy_Mode_trim",
            PolicyMode.Whitelist => "Policy_Mode_whitelist",
            PolicyMode.Protect => "Policy_Mode_protect",
            _ => "Policy_Mode_inherit",
        };
    }
}

/// <summary>
/// 压力动作（v0.100.0）：策略规则对自动内存压力路径的处置权限矩阵。
/// - inherit：沿用默认行为（安全网关 + 既有阈值）；
/// - none：任何自动压力动作都排除（手动操作不受影响）；
/// - trim：只允许 L1 压缩；
/// - suspend：允许 L1 压缩 + L2 挂起（可恢复）；
/// - close：允许 L1/L2 + L3 优雅关闭（**必须显式配置**）；L4 强杀永不自动，保留双确认。
/// </summary>
public static class PolicyPressureActions
{
    public const string Inherit = "inherit";
    public const string None = "none";
    public const string Trim = "trim";
    public const string Suspend = "suspend";
    public const string Close = "close";

    public static readonly string[] All = { Inherit, None, Trim, Suspend, Close };

    public static bool IsValid(string? action) => action is Inherit or None or Trim or Suspend or Close;

    public static string TextKey(string? action) => action switch
    {
        None => "Policy_PressureAction_none",
        Trim => "Policy_PressureAction_trim",
        Suspend => "Policy_PressureAction_suspend",
        Close => "Policy_PressureAction_close",
        _ => "Policy_PressureAction_inherit",
    };

    /// <summary>是否允许自动 L1 压缩。</summary>
    public static bool AllowsTrim(string? action)
        => action is null or "" or Inherit or Trim or Suspend or Close;

    /// <summary>是否允许自动 L2 挂起（inherit 仍受安全网关与"足够闲"约束）。</summary>
    public static bool AllowsSuspend(string? action)
        => action is null or "" or Inherit or Suspend or Close;

    /// <summary>是否允许自动 L3 优雅关闭：仅显式 close（inherit 的旧全局路径由调用方 legacy 开关决定）。</summary>
    public static bool AllowsClose(string? action) => action == Close;
}

/// <summary>策略规则来源（v0.100.0，审计/追溯用）：manual / precheck / priority / import。</summary>
public static class PolicySources
{
    public const string Manual = "manual";
    public const string Precheck = "precheck";
    public const string Priority = "priority";
    public const string Import = "import";

    public static string Normalize(string? source)
    {
        var s = (source ?? "").Trim().ToLowerInvariant();
        return s.Length == 0 ? Manual : s;
    }
}

/// <summary>
/// 一条按应用/项目的策略规则（v0.91.0 / v0.100.0）。
/// - TargetKind=path：可执行文件路径精确匹配；
/// - TargetKind=directory：目录前缀（带路径边界，不误伤兄弟目录）；
/// - TargetKind=name：进程名（忽略大小写与 .exe 后缀）；
/// - TargetKind=app：应用族（AppIdentityCatalog 族键/显示名，v0.99.0）；
/// - TargetKind=project：外部项目清单的项目 id（忽略大小写），作用于归属进程并作为项目预算覆盖。
/// BudgetMb 对 path/directory/name/app 是应用内存预算（提示用，不自动处置）；对 project 是本地预算覆盖。
/// PressureAction/Source 为 v0.100.0 增：压力动作矩阵与规则来源（manual/precheck/...）。
/// </summary>
public sealed class PolicyRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TargetKind { get; set; } = PolicyTargetKinds.Path;
    public string Target { get; set; } = "";
    public string Mode { get; set; } = PolicyModes.Whitelist;
    /// <summary>内存预算 MB（null/≤0 = 无预算）。</summary>
    public int? BudgetMb { get; set; }
    /// <summary>有效优先级（v0.99.0，0–100；null = 未设，回落默认 50）。</summary>
    public int? Priority { get; set; }
    /// <summary>压力动作（v0.100.0）：inherit/none/trim/suspend/close；缺省 inherit。</summary>
    public string PressureAction { get; set; } = PolicyPressureActions.Inherit;
    /// <summary>规则来源（v0.100.0）：manual/precheck/priority/import；缺省 manual。</summary>
    public string Source { get; set; } = PolicySources.Manual;
    public string Note { get; set; } = "";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// 策略存储（v0.91.0）：`policies.json`，SchemaVersion=1。
///
/// 设计沿用 <see cref="FeedbackStore"/>：读走 volatile 快照（分类线程每 tick 无锁读），
/// 写加锁重建快照 + 原子落盘（JsonFileStore）；同 `TargetKind + Target` 去重（后写覆盖前写）。
///
/// v0.106.0（D30）：`policies.json` 损坏不再静默变空表——保存前保留上一版好副本 `.bak`，
/// 损坏时自动回退并从诊断留痕；主/备都坏时置 <see cref="LoadDegraded"/>，调用方（ResidentEngine）
/// 保守暂停自动处置，直到用户修复/重启。
/// </summary>
public sealed class PolicyStore
{
    public const int SchemaVersion = 1;
    public const string BackupSuffix = ".bak";

    private sealed class State
    {
        public int SchemaVersion { get; set; } = PolicyStore.SchemaVersion;
        public List<PolicyRule> Rules { get; set; } = new();
        public DateTime UpdatedUtc { get; set; }
    }

    private readonly string _path;
    private readonly object _gate = new();
    private PolicyRule[] _snapshot = Array.Empty<PolicyRule>();

    /// <summary>v0.106.0（D30）：主文件与备份都无法解析 → 策略表降级；调用方应暂停自动处置。</summary>
    public bool LoadDegraded { get; private set; }
    /// <summary>v0.106.0（D30）：本次加载靠 `.bak` 恢复（主文件已修回）。</summary>
    public bool RecoveredFromBackup { get; private set; }
    /// <summary>v0.106.0（D30）：加载失败/损坏的短原因（诊断用）。</summary>
    public string? LoadError { get; private set; }
    /// <summary>v0.106.0：最近一次 Save 是否成功把旧文件备份到 `.bak`（测试/诊断用）。</summary>
    internal bool SavedBackupFromDisk { get; private set; }

    public PolicyStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "policies.json");
        Load();
    }

    private void Load()
    {
        LoadDegraded = false;
        RecoveredFromBackup = false;
        LoadError = null;
        SavedBackupFromDisk = false;
        State? st = null;
        bool mainCorrupt = false;
        try
        {
            if (File.Exists(_path))
            {
                st = TryReadState(_path, out mainCorrupt);
                if (st == null && mainCorrupt)
                {
                    LoadError = "policies.json corrupt";
                    var backup = _path + BackupSuffix;
                    if (File.Exists(backup))
                    {
                        var bak = TryReadState(backup, out var bakCorrupt);
                        if (bak != null && !bakCorrupt)
                        {
                            st = bak;
                            RecoveredFromBackup = true;
                            Helpers.Diag.Record("policy:recovered_from_backup",
                                new InvalidDataException("policies.json corrupt; restored rules from " + Path.GetFileName(backup)));
                        }
                    }
                    if (st == null)
                    {
                        LoadDegraded = true;
                        Helpers.Diag.Record("policy:load_degraded",
                            new InvalidDataException("policies.json and backup are corrupt; automatic disposal paused"));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LoadDegraded = true;
            LoadError = ex.GetType().Name;
            Helpers.Diag.Record("policy:load_failed", ex);
        }

        var list = new List<PolicyRule>();
        if (st?.Rules != null)
        {
            foreach (var r in st.Rules)
            {
                var n = Normalize(r);
                if (n == null) continue;
                list.RemoveAll(x => SameKey(x, n));
                list.Add(n);
            }
        }
        System.Threading.Volatile.Write(ref _snapshot, list.ToArray());
        if (RecoveredFromBackup) SaveLocked(list);   // 用备份把主文件修回合法内容
    }

    private static State? TryReadState(string path, out bool corrupt)
    {
        corrupt = false;
        try
        {
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) { corrupt = true; return null; }
            var st = JsonSerializer.Deserialize<State>(text);
            if (st == null) { corrupt = true; return null; }
            return st;
        }
        catch (Exception ex)
        {
            corrupt = true;
            Helpers.Diag.Record("policy:parse:" + Path.GetFileName(path), ex);
            return null;
        }
    }

    private void Publish(List<PolicyRule> list)
        => System.Threading.Volatile.Write(ref _snapshot, list.ToArray());

    /// <summary>规则快照副本（按写入顺序；UI/评估读取用）。</summary>
    public List<PolicyRule> Rules() => _snapshot.ToList();

    public PolicyRule? FindById(Guid id)
        => _snapshot.FirstOrDefault(r => r.Id == id);

    /// <summary>
    /// 新增或更新一条规则（同 TargetKind+Target 视为同一目标，后写覆盖；带已有 Id 时按 Id 更新）。
    /// 返回落盘后的规则；无效输入（空目标/未知类型/未知模式）或落盘失败返回 null 且快照保持原样。
    /// </summary>
    public PolicyRule? Upsert(PolicyRule? rule)
    {
        var n = Normalize(rule);
        if (n == null) return null;
        lock (_gate)
        {
            var previous = _snapshot;
            var list = previous.ToList();
            list.RemoveAll(x => SameKey(x, n) || x.Id == n.Id);
            n.UpdatedUtc = DateTime.UtcNow;
            list.Add(n);
            Publish(list);
            if (!SaveLocked(list))
            {
                System.Threading.Volatile.Write(ref _snapshot, previous);
                return null;
            }
            return n;
        }
    }

    /// <summary>按目标新建/更新规则（UI 表单/CLI 入口）。无效输入返回 null。</summary>
    public PolicyRule? AddOrUpdate(string? targetKind, string? target, string? mode, int? budgetMb,
        string? note = "", Guid? id = null, int? priority = null, string? pressureAction = null, string? source = null)
    {
        int? effectivePriority = priority;
        string? effectivePressure = string.IsNullOrWhiteSpace(pressureAction) ? null : pressureAction;
        string? effectiveSource = string.IsNullOrWhiteSpace(source) ? null : source;
        if (effectivePriority == null || effectivePressure == null || effectiveSource == null)
        {
            // 保留既有规则的优先级/压力动作/来源（仅改模式/预算/备注时不清空）。
            var probe = Normalize(new PolicyRule
            {
                TargetKind = targetKind ?? "", Target = target ?? "", Mode = mode ?? ""
            });
            var existing = id is { } i
                ? _snapshot.FirstOrDefault(r => r.Id == i)
                : probe == null ? null : _snapshot.FirstOrDefault(r => SameKey(r, probe));
            if (existing != null)
            {
                effectivePriority ??= existing.Priority;
                effectivePressure ??= existing.PressureAction;
                effectiveSource ??= existing.Source;
            }
        }
        return Upsert(new PolicyRule
        {
            Id = id ?? Guid.NewGuid(),
            TargetKind = targetKind ?? "",
            Target = target ?? "",
            Mode = mode ?? "",
            BudgetMb = budgetMb,
            Priority = effectivePriority,
            PressureAction = effectivePressure ?? PolicyPressureActions.Inherit,
            Source = effectiveSource ?? PolicySources.Manual,
            Note = note ?? "",
        });
    }

    /// <summary>删除一条规则；返回是否命中并落盘（落盘失败时回滚快照并返回 false）。</summary>
    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            var previous = _snapshot;
            var list = previous.ToList();
            if (list.RemoveAll(x => x.Id == id) <= 0) return false;
            Publish(list);
            if (!SaveLocked(list))
            {
                System.Threading.Volatile.Write(ref _snapshot, previous);
                return false;
            }
            return true;
        }
    }

    public bool Save()
    {
        lock (_gate) return SaveLocked(_snapshot.ToList());
    }

    /// <summary>项目预算本地覆盖（TargetKind=project 且 BudgetMb&gt;0）：项目 id → MB（忽略大小写）。</summary>
    public Dictionary<string, int> ProjectBudgetOverrides()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _snapshot)
        {
            if (r.TargetKind != PolicyTargetKinds.Project || r.BudgetMb is not > 0) continue;
            var id = (r.Target ?? "").Trim();
            if (id.Length > 0) map[id] = r.BudgetMb!.Value;
        }
        return map;
    }

    private bool SaveLocked(List<PolicyRule> list)
    {
        BackupCurrentLocked();
        return JsonFileStore.Save(_path, new State
        {
            SchemaVersion = SchemaVersion,
            Rules = list,
            UpdatedUtc = DateTime.UtcNow,
        }, JsonFileStore.Pretty);
    }

    /// <summary>v0.106.0（D30）：写新内容前把当前可读的旧文件复制为 `.bak`（损坏/不存在则跳过）。</summary>
    private void BackupCurrentLocked()
    {
        SavedBackupFromDisk = false;
        try
        {
            if (!File.Exists(_path)) return;
            var current = TryReadState(_path, out var corrupt);
            if (current == null || corrupt) return;
            File.Copy(_path, _path + BackupSuffix, overwrite: true);
            SavedBackupFromDisk = true;
        }
        catch { }
    }

    // ================= 校验与规范化（纯函数） =================

    internal static PolicyRule? Normalize(PolicyRule? rule)
    {
        if (rule == null) return null;
        var kind = (rule.TargetKind ?? "").Trim().ToLowerInvariant();
        if (!PolicyTargetKinds.IsValid(kind)) return null;
        var mode = (rule.Mode ?? "").Trim().ToLowerInvariant();
        if (!PolicyModes.IsValid(mode)) return null;
        var pressure = (rule.PressureAction ?? "").Trim().ToLowerInvariant();
        if (pressure.Length == 0) pressure = PolicyPressureActions.Inherit;
        if (!PolicyPressureActions.IsValid(pressure)) return null;

        string target;
        if (kind == PolicyTargetKinds.Name || kind == PolicyTargetKinds.App)
            target = NormalizeName(rule.Target);
        else if (kind == PolicyTargetKinds.Project)
            target = (rule.Target ?? "").Trim();   // 项目 id 不是路径：不得把 '/' 改成 '\'
        else
            target = NormalizePath(rule.Target);
        if (target.Length == 0) return null;

        int? budget = rule.BudgetMb is > 0 ? rule.BudgetMb : null;
        int? priority = rule.Priority is { } p ? Math.Clamp(p, 0, 100) : null;
        return new PolicyRule
        {
            Id = rule.Id == Guid.Empty ? Guid.NewGuid() : rule.Id,
            TargetKind = kind,
            Target = target,
            Mode = mode,
            BudgetMb = budget,
            Priority = priority,
            PressureAction = pressure,
            Source = PolicySources.Normalize(rule.Source),
            Note = (rule.Note ?? "").Trim(),
            UpdatedUtc = rule.UpdatedUtc == default ? DateTime.UtcNow : rule.UpdatedUtc,
        };
    }

    private static bool SameKey(PolicyRule a, PolicyRule b)
        => string.Equals(a.TargetKind, b.TargetKind, StringComparison.OrdinalIgnoreCase)
           && string.Equals(a.Target, b.Target, StringComparison.OrdinalIgnoreCase);

    public static string NormalizePath(string? path)
    {
        var p = (path ?? "").Trim().Replace('/', '\\');
        while (p.Length > 3 && p.EndsWith('\\')) p = p[..^1];
        // 保留 "C:\"：长度 3 且形如 "X:\" 不裁尾
        if (p.Length == 3 && p[1] == ':' && p[2] == '\\') return p;
        while (p.Length > 1 && p.EndsWith('\\')) p = p[..^1];
        return p;
    }

    public static string NormalizeName(string? name)
    {
        var n = (name ?? "").Trim();
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        return n.Trim();
    }

    /// <summary>目录前缀匹配（带路径边界；大小写不敏感）。空目录或空路径返回 false。</summary>
    public static bool IsUnderDirectory(string? path, string? directory)
    {
        var dir = NormalizePath(directory);
        var p = NormalizePath(path);
        if (dir.Length == 0 || p.Length == 0) return false;
        if (string.Equals(p, dir, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = dir.EndsWith('\\') ? dir : dir + "\\";
        return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 策略匹配（v0.91.0，纯函数）：精确路径 &gt; 目录前缀（最长优先）&gt; 进程名；项目按 id。
/// 与 <see cref="PolicyEvaluator"/> 一起构成「命中说明」的单一匹配实现。
/// </summary>
public static class PolicyMatcher
{
    /// <summary>应用级命中（忽略 project 规则）；无命中返回 null。目录规则取最长（最具体）目标。</summary>
    public static PolicyRule? MatchApp(IReadOnlyList<PolicyRule>? rules, string? name, string? path)
    {
        if (rules == null || rules.Count == 0) return null;
        var p = PolicyStore.NormalizePath(path);
        var n = PolicyStore.NormalizeName(name);

        PolicyRule? best = null;
        int bestRank = 0;      // 1=name 2=directory 3=path
        int bestDirLen = -1;
        foreach (var r in rules)
        {
            if (r == null || string.IsNullOrWhiteSpace(r.Target)) continue;
            int rank = 0;
            int dirLen = -1;
            switch (r.TargetKind)
            {
                case PolicyTargetKinds.Path:
                    if (p.Length > 0 && string.Equals(PolicyStore.NormalizePath(r.Target), p, StringComparison.OrdinalIgnoreCase))
                    {
                        rank = 3;
                    }
                    break;
                case PolicyTargetKinds.Directory:
                    if (p.Length > 0 && PolicyStore.IsUnderDirectory(p, r.Target))
                    {
                        rank = 2;
                        dirLen = PolicyStore.NormalizePath(r.Target).Length;
                    }
                    break;
                case PolicyTargetKinds.Name:
                case PolicyTargetKinds.App:
                    if (n.Length > 0)
                    {
                        if (string.Equals(PolicyStore.NormalizeName(r.Target), n, StringComparison.OrdinalIgnoreCase))
                            rank = 1;
                        else if (r.TargetKind == PolicyTargetKinds.App && n.Length > 0)
                        {
                            // v0.99.0：app 规则按应用族键/显示名匹配（忽略大小写与 .exe）。
                            var match = AppIdentityCatalog.Resolve(name, null, DateTime.UtcNow, false);
                            if (match != null &&
                                (string.Equals(match.FamilyKey, r.Target, StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(match.DisplayName, PolicyStore.NormalizeName(r.Target),
                                     StringComparison.OrdinalIgnoreCase)))
                                rank = 1;
                        }
                    }
                    break;
            }
            if (rank == 0) continue;
            bool better = rank > bestRank
                          || (rank == bestRank && rank == 2 && dirLen > bestDirLen)
                          || (rank == bestRank && rank != 2 && best != null && r.UpdatedUtc > best.UpdatedUtc);
            if (better)
            {
                best = r;
                bestRank = rank;
                bestDirLen = dirLen;
            }
        }
        return best;
    }

    /// <summary>项目级命中（按项目 id，忽略大小写）；无命中返回 null。</summary>
    public static PolicyRule? MatchProject(IReadOnlyList<PolicyRule>? rules, string? projectId)
    {
        var id = (projectId ?? "").Trim();
        if (rules == null || rules.Count == 0 || id.Length == 0) return null;
        foreach (var r in rules)
        {
            if (r == null || r.TargetKind != PolicyTargetKinds.Project) continue;
            if (string.Equals((r.Target ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase)) return r;
        }
        return null;
    }
}
