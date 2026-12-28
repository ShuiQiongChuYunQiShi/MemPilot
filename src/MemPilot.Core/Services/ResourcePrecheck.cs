using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>预检建议的一条（v0.100.0，只读建议；只有用户确认/--apply 才落盘）。</summary>
public sealed class ResourcePrecheckSuggestion
{
    /// <summary>project / app。</summary>
    public string Kind { get; set; } = "project";
    public string Target { get; set; } = "";
    public string DisplayName { get; set; } = "";
    /// <summary>system / third_party / project。</summary>
    public string Domain { get; set; } = ResourceDomain.Project;
    public bool Running { get; set; }
    public long? WorkingSetBytes { get; set; }
    public string SuggestedMode { get; set; } = PolicyModes.Inherit;
    public int SuggestedPriority { get; set; } = LeasePriorityPolicy.Default;
    public string SuggestedPressureAction { get; set; } = PolicyPressureActions.Inherit;
    /// <summary>稳定建议码：existing-rule / project-service / project-job / project / app-family / app-background。</summary>
    public string ReasonCode { get; set; } = "";
    /// <summary>add（新建规则）/ keep（已存在，不覆盖）。</summary>
    public string Action { get; set; } = "add";
    public Guid? ExistingRuleId { get; set; }
}

/// <summary>资源预检报告（v0.100.0）。</summary>
public sealed class ResourcePrecheckReport
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime GeneratedUtc { get; set; }
    public int AddCount { get; set; }
    public int KeepCount { get; set; }
    /// <summary>仅 --apply 时写入：本次实际新增的规则数（未 apply 为 null）。</summary>
    public int? Applied { get; set; }
    public List<ResourcePrecheckSuggestion> Suggestions { get; set; } = new();
}

/// <summary>
/// 三域资源预检（v0.100.0，纯函数 Build + 显式 Apply）：
/// 对已知项目（外部清单）与运行中的第三方应用族给自动分类/优先级/动作建议；
/// 不修改任何进程、不写盘——只有显式调用 <see cref="Apply"/>（CLI --apply 或 UI 确认按钮）才写入 policies.json，
/// 且只新增缺失规则、**绝不覆盖**已存在的规则（Action=keep）。
/// 默认规则（见 docs/RESOURCE-METHODOLOGY.md）：
/// - 系统域 / Unknown 不生成规则建议（默认排除）；
/// - 项目：service 建议 P60、job/其他 P50（清单 priority 优先）；默认动作 inherit；
/// - 第三方应用族：媒体娱乐（qqmusic/netease_music/bilibili/douyin/jianying）P40；
///   DevTool/Game/AI/开发协作 P60；BackgroundService/Bloatware P30 + trim；其余 P50；
/// - 所有建议 Mode=inherit（不改变既有自动清理档位）；新规则 Source=precheck。
/// </summary>
/// <summary>资源预检建议码常量（v0.100.0；与 UI/测试共用的稳定 id，故意不以 Code= 字面量出现）。</summary>
public static class ResourcePrecheckReasons
{
    public const string ExistingRule = "existing-rule";
    public const string ProjectService = "project-service";
    public const string ProjectJob = "project-job";
    public const string Project = "project";
    public const string AppFamily = "app-family";
    public const string AppBackground = "app-background";
}

public static class ResourcePrecheck
{
    private static readonly HashSet<string> MediaFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "qqmusic", "netease_music", "bilibili", "douyin", "jianying", "vlc"
    };

    private static readonly HashSet<string> WorkFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "vscode", "cursor", "zcode", "obs", "obsidian", "everything", "sharex", "msedge", "chrome", "firefox"
    };

    public static int SuggestAppPriority(string familyKey, ProcessInfo? representative)
    {
        if (MediaFamilies.Contains(familyKey)) return 40;
        if (WorkFamilies.Contains(familyKey)) return 60;
        if (representative != null)
        {
            if (representative.Category is ProcessCategory.DevTool or ProcessCategory.Game
                or ProcessCategory.GameLauncher or ProcessCategory.AiImageVideo) return 60;
            if (representative.Category is ProcessCategory.BackgroundService or ProcessCategory.Bloatware) return 30;
        }
        return LeasePriorityPolicy.Default;
    }

    public static ResourcePrecheckReport Build(
        IReadOnlyList<ProcessInfo>? procs,
        IReadOnlyList<ExternalProjectSpec>? specs,
        IReadOnlyList<ExternalProjectObservation>? observations,
        IReadOnlyList<PolicyRule>? rules,
        DateTime? nowUtc = null)
    {
        var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
        var list = procs ?? Array.Empty<ProcessInfo>();
        var specList = specs ?? Array.Empty<ExternalProjectSpec>();
        var obsList = observations ?? (specList.Count > 0 && list.Count > 0
            ? ExternalProjectLedger.Observe(list, specList, null, null, cpuMeasured: true)
            : (IReadOnlyList<ExternalProjectObservation>)Array.Empty<ExternalProjectObservation>());
        var report = new ResourcePrecheckReport { GeneratedUtc = now };
        var projectPids = new HashSet<int>();

        // 1) 外部项目（清单内全部项目，标注 running）
        foreach (var spec in specList.OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(spec.Id)) continue;
            var obs = obsList.FirstOrDefault(o => string.Equals(o.Id, spec.Id, StringComparison.OrdinalIgnoreCase));
            if (obs != null) foreach (var pid in obs.Pids) projectPids.Add(pid);
            var existing = PolicyMatcher.MatchProject(rules, spec.Id);
            string reason = existing != null ? ResourcePrecheckReasons.ExistingRule
                : string.Equals(spec.Kind, "service", StringComparison.OrdinalIgnoreCase) ? ResourcePrecheckReasons.ProjectService
                : string.Equals(spec.Kind, "job", StringComparison.OrdinalIgnoreCase) ? ResourcePrecheckReasons.ProjectJob
                : ResourcePrecheckReasons.Project;
            int priority = existing?.Priority is { } ep ? Math.Clamp(ep, 0, 100)
                : spec.Priority is { } sp ? Math.Clamp(sp, 0, 100)
                : string.Equals(spec.Kind, "service", StringComparison.OrdinalIgnoreCase) ? 60
                : LeasePriorityPolicy.Default;
            report.Suggestions.Add(new ResourcePrecheckSuggestion
            {
                Kind = "project",
                Target = spec.Id,
                DisplayName = string.IsNullOrWhiteSpace(spec.Name) ? spec.Id : spec.Name,
                Domain = ResourceDomain.Project,
                Running = obs?.Running == true,
                WorkingSetBytes = obs?.WorkingSetBytes,
                SuggestedMode = existing?.Mode ?? PolicyModes.Inherit,
                SuggestedPriority = priority,
                SuggestedPressureAction = existing?.PressureAction ?? PolicyPressureActions.Inherit,
                ReasonCode = reason,
                Action = existing != null ? "keep" : "add",
                ExistingRuleId = existing?.Id
            });
        }

        // 2) 第三方应用族（未归属项目、非系统域）
        var appBuckets = new Dictionary<string, List<(ProcessInfo P, AppIdentityMatch M)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in list)
        {
            if (p == null || p.Pid <= 0) continue;
            if (projectPids.Contains(p.Pid)) continue;
            if (ResourceGovernance.IsSystemDomain(p)) continue;
            var match = AppIdentityCatalog.Resolve(p.Name, p.SignatureSubject, now, p.SignatureVerified);
            if (match == null) continue;
            if (!appBuckets.TryGetValue(match.FamilyKey, out var bucket))
                appBuckets[match.FamilyKey] = bucket = new List<(ProcessInfo, AppIdentityMatch)>();
            bucket.Add((p, match));
        }
        foreach (var (family, bucket) in appBuckets.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var repEntry = bucket.OrderByDescending(x => x.P.Memory.WorkingSetBytes).ThenBy(x => x.P.Pid).First();
            var rep = repEntry.P;
            var display = repEntry.M.DisplayName;
            var existing = FindAppRule(rules, family, display, rep);
            long ws = bucket.Sum(x => Math.Max(0L, x.P.Memory.WorkingSetBytes));
            int priority = existing?.Priority is { } ep ? Math.Clamp(ep, 0, 100)
                : SuggestAppPriority(family, rep);
            bool background = rep.Category is ProcessCategory.BackgroundService or ProcessCategory.Bloatware;
            string action = existing?.PressureAction
                ?? (background ? PolicyPressureActions.Trim : PolicyPressureActions.Inherit);
            report.Suggestions.Add(new ResourcePrecheckSuggestion
            {
                Kind = "app",
                Target = family,
                DisplayName = display,
                Domain = ResourceDomain.ThirdParty,
                Running = true,
                WorkingSetBytes = ws,
                SuggestedMode = existing?.Mode ?? PolicyModes.Inherit,
                SuggestedPriority = priority,
                SuggestedPressureAction = action,
                ReasonCode = existing != null ? ResourcePrecheckReasons.ExistingRule
                    : background ? ResourcePrecheckReasons.AppBackground : ResourcePrecheckReasons.AppFamily,
                Action = existing != null ? "keep" : "add",
                ExistingRuleId = existing?.Id
            });
        }

        report.AddCount = report.Suggestions.Count(s => s.Action == "add");
        report.KeepCount = report.Suggestions.Count(s => s.Action == "keep");
        return report;
    }

    private static PolicyRule? FindAppRule(IReadOnlyList<PolicyRule>? rules, string family, string display,
        ProcessInfo rep)
    {
        if (rules == null) return null;
        var famNorm = PolicyStore.NormalizeName(family);
        var dispNorm = PolicyStore.NormalizeName(display);
        foreach (var r in rules)
        {
            if (r == null || r.TargetKind != PolicyTargetKinds.App) continue;
            var rt = PolicyStore.NormalizeName(r.Target);
            if (string.Equals(rt, famNorm, StringComparison.OrdinalIgnoreCase)
                || string.Equals(rt, dispNorm, StringComparison.OrdinalIgnoreCase)
                || string.Equals(rt, PolicyStore.NormalizeName(rep.Name), StringComparison.OrdinalIgnoreCase))
                return r;
        }
        return PolicyMatcher.MatchApp(rules, rep.Name, rep.ExecutablePath);
    }

    /// <summary>把报告中 Action=add 的建议写入策略存储（保留已存在规则，不覆盖）；返回新增条数。</summary>
    public static int Apply(PolicyStore store, ResourcePrecheckReport? report)
    {
        if (store == null || report == null) return 0;
        int applied = 0;
        foreach (var s in report.Suggestions)
        {
            if (s.Action != "add") continue;
            bool isProject = s.Kind == "project";
            var saved = store.AddOrUpdate(
                isProject ? PolicyTargetKinds.Project : PolicyTargetKinds.App,
                s.Target,
                s.SuggestedMode,
                null,
                "precheck",
                null,
                s.SuggestedPriority,
                s.SuggestedPressureAction,
                PolicySources.Precheck);
            if (saved != null) applied++;
        }
        return applied;
    }
}
