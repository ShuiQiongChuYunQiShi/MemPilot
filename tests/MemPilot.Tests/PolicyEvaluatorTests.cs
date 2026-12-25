using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.91.0（程序管理 III）：策略评估——生效策略来源、命中说明（规则/反馈/全局名单/模式/复核队列）、
/// 应用聚合与预算（应用预算/项目预算）计算。纯函数，不读系统。
/// </summary>
public class PolicyEvaluatorTests
{
    private static ProcessInfo P(int pid, string name, string path, long wsMb = 100,
        ProcessCategory cat = ProcessCategory.ThirdPartyApp, WorkloadKind wl = WorkloadKind.Unknown)
        => new()
        {
            Pid = pid,
            Name = name,
            ExecutablePath = path,
            StartTime = DateTime.Now.AddMinutes(-30),
            Category = cat,
            Workload = wl,
            Memory = new MemoryMetrics
            {
                WorkingSetBytes = wsMb * 1024 * 1024,
                PrivateWorkingSetBytes = wsMb * 1024 * 1024,
                PrivateBytes = wsMb * 1024 * 1024,
                CommitBytes = wsMb * 1024 * 1024,
            },
        };

    private static PolicyRule Rule(string kind, string target, string mode, int? budget = null)
        => new() { TargetKind = kind, Target = target, Mode = mode, BudgetMb = budget };

    [Fact]
    public void AnalyzeProcess_NoRule_IsInheritDefault_WithNoRuleHits()
    {
        var info = PolicyEvaluator.AnalyzeProcess(P(1, "foo", @"C:\apps\foo\foo.exe"),
            Array.Empty<PolicyRule>(), new AppConfig(), null);
        Assert.Equal(PolicyMode.Inherit, info.Mode);
        Assert.Equal("default", info.SourceKind);
        Assert.Equal("", info.SourceTarget);
        Assert.Equal(0, info.Hits.Count(h => h.Kind is PolicyHitKind.Rule or PolicyHitKind.ProjectRule));
    }

    [Fact]
    public void AnalyzeProcess_AppRuleMatches_ByPathThenDirThenName_AndBeatsProjectRule()
    {
        var rules = new List<PolicyRule>
        {
            Rule(PolicyTargetKinds.Name, "foo", PolicyModes.Trim),
            Rule(PolicyTargetKinds.Directory, @"C:\apps\foo", PolicyModes.Allow),
            Rule(PolicyTargetKinds.Project, "guiyi", PolicyModes.Protect),
        };
        var proc = P(1, "foo", @"C:\apps\foo\foo.exe");

        // 目录规则胜名称规则；应用规则胜项目规则（来源=rule）
        var info = PolicyEvaluator.AnalyzeProcess(proc, rules, new AppConfig(), null, projectId: "guiyi");
        Assert.Equal(PolicyMode.AllowAuto, info.Mode);
        Assert.Equal("rule", info.SourceKind);
        Assert.Equal(@"C:\apps\foo", info.SourceTarget);
        Assert.Contains(info.Hits, h => h.Kind == PolicyHitKind.Rule && h.Arg1 == PolicyModes.Allow);
        Assert.Contains(info.Hits, h => h.Kind == PolicyHitKind.ProjectRule && h.Arg1 == PolicyModes.Protect);

        // 去掉目录规则 → 名称规则（TrimOnly）
        var nameOnly = PolicyEvaluator.AnalyzeProcess(proc,
            new List<PolicyRule> { rules[0] }, new AppConfig(), null);
        Assert.Equal(PolicyMode.TrimOnly, nameOnly.Mode);
        Assert.Equal("rule", nameOnly.SourceKind);

        // 只有项目规则 → 项目来源
        var projOnly = PolicyEvaluator.AnalyzeProcess(proc,
            new List<PolicyRule> { rules[2] }, new AppConfig(), null, projectId: "GUIYI");
        Assert.Equal(PolicyMode.Protect, projOnly.Mode);
        Assert.Equal("project", projOnly.SourceKind);
        Assert.Equal("guiyi", projOnly.SourceTarget);
        Assert.Contains(projOnly.Hits, h => h.Kind == PolicyHitKind.ProjectRule);
    }

    [Fact]
    public void AnalyzeProcess_EmitsAllHitSources_FeedbackConfigModeReview()
    {
        var cfg = new AppConfig
        {
            Whitelist = new List<string> { "keepme" },
            Blacklist = new List<string> { "cleanme" },
        };
        var profile = new ModeProfile
        {
            Name = "开发模式",
            KeepPatterns = new List<string> { "code" },
            CleanPatterns = new List<string> { "steam" },
        };

        // 配置白名单命中
        var wl = P(1, "keepme", @"C:\apps\keepme\keepme.exe");
        wl.IsWhitelisted = true;
        var a = PolicyEvaluator.AnalyzeProcess(wl, null, cfg, profile);
        var hit = Assert.Single(a.Hits, h => h.Kind == PolicyHitKind.ConfigWhitelist);
        Assert.Equal("keepme", hit.Arg1);
        Assert.DoesNotContain(a.Hits, h => h.Kind == PolicyHitKind.FeedbackKeep);

        // 反馈保留（不在配置白名单里）
        var keep = P(2, "mykeep", @"C:\apps\mykeep\mykeep.exe");
        keep.IsWhitelisted = true;
        var b = PolicyEvaluator.AnalyzeProcess(keep, null, cfg, profile);
        Assert.Contains(b.Hits, h => h.Kind == PolicyHitKind.FeedbackKeep);

        // 配置黑名单 / 反馈可清理
        var bl = P(3, "cleanme", @"C:\apps\cleanme\cleanme.exe");
        bl.IsBlacklisted = true;
        var c = PolicyEvaluator.AnalyzeProcess(bl, null, cfg, profile);
        Assert.Contains(c.Hits, h => h.Kind == PolicyHitKind.ConfigBlacklist);
        var clean = P(4, "myclean", @"C:\apps\myclean\myclean.exe");
        clean.IsBlacklisted = true;
        var d = PolicyEvaluator.AnalyzeProcess(clean, null, cfg, profile);
        Assert.Contains(d.Hits, h => h.Kind == PolicyHitKind.FeedbackCleanable);

        // 用户保护名单 / 反馈系统 / 自有项目
        var prot = P(5, "prot", @"C:\apps\prot\prot.exe");
        prot.UserProtected = true;
        Assert.Contains(PolicyEvaluator.AnalyzeProcess(prot, null, cfg, profile).Hits,
            h => h.Kind == PolicyHitKind.ConfigProtected);

        var sys = P(6, "sysme", @"C:\apps\sysme\sysme.exe");
        sys.IsSystemProcess = true;
        sys.ProtectionBasis = ProtectionBasis.UserMarkedSystem;
        Assert.Contains(PolicyEvaluator.AnalyzeProcess(sys, null, cfg, profile).Hits,
            h => h.Kind == PolicyHitKind.FeedbackSystem);

        var own = P(7, "ownme", @"C:\work\ownme\ownme.exe");
        own.IsOwnProject = true;
        Assert.Contains(PolicyEvaluator.AnalyzeProcess(own, null, cfg, profile).Hits,
            h => h.Kind == PolicyHitKind.OwnProject);

        // 模式保留 / 清理 / 未识别复核
        var kept = P(8, "code", @"C:\apps\code\code.exe");
        kept.ModeKeep = true;
        Assert.Contains(PolicyEvaluator.AnalyzeProcess(kept, null, cfg, profile).Hits,
            h => h.Kind == PolicyHitKind.ModeKeep && h.Arg1 == "code");

        var steam = P(9, "steam", @"C:\apps\steam\steam.exe");
        Assert.Contains(PolicyEvaluator.AnalyzeProcess(steam, null, cfg, profile).Hits,
            h => h.Kind == PolicyHitKind.ModeClean && h.Arg1 == "steam");

        var unk = P(10, "mystery", @"C:\apps\mystery\mystery.exe", cat: ProcessCategory.Unknown);
        Assert.Contains(PolicyEvaluator.AnalyzeProcess(unk, null, cfg, profile).Hits,
            h => h.Kind == PolicyHitKind.UnknownReview);
    }

    [Fact]
    public void BuildAppGroups_AggregatesByExe_AndComputesAppBudget()
    {
        var procs = new List<ProcessInfo>
        {
            P(1, "foo", @"C:\apps\foo\foo.exe", 300),
            P(2, "foo", @"C:\apps\foo\foo.exe", 200),
            P(3, "bar", @"C:\apps\bar\bar.exe", 50),
        };
        var rules = new List<PolicyRule>
        {
            Rule(PolicyTargetKinds.Path, @"C:\apps\foo\foo.exe", PolicyModes.Allow, budget: 400),
        };
        var groups = PolicyEvaluator.BuildAppGroups(procs, rules, new AppConfig(), null);

        Assert.Equal(2, groups.Count);
        var foo = groups.Single(g => g.Name == "foo");
        Assert.Equal(2, foo.ProcessCount);
        Assert.Equal(500L * 1024 * 1024, foo.TotalWorkingSetBytes);
        Assert.Equal("app", foo.BudgetScope);
        Assert.Equal(400, foo.BudgetMb);
        Assert.Equal(500L * 1024 * 1024, foo.BudgetUsedBytes);
        Assert.True(foo.BudgetOver);
        Assert.True(foo.HasRule);
        Assert.Equal(PolicyMode.AllowAuto, foo.Mode);
        Assert.True(foo.BudgetPercent > 100);

        var bar = groups.Single(g => g.Name == "bar");
        Assert.False(bar.HasRule);
        Assert.Equal("", bar.BudgetScope);
        Assert.False(bar.BudgetOver);
        Assert.Equal(50, bar.TotalWorkingSetBytes / 1024 / 1024);
    }

    [Fact]
    public void BuildAppGroups_ProjectBudget_UsesProjectTotalAndLocalOverride()
    {
        var procs = new List<ProcessInfo>
        {
            P(1, "python", @"D:\work\guiyi\python.exe", 600),
            P(2, "node", @"D:\work\guiyi\node.exe", 500),
            P(3, "other", @"C:\apps\other\other.exe", 100),
        };
        var pidToProject = new Dictionary<int, string> { [1] = "guiyi", [2] = "guiyi" };
        var budgets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["guiyi"] = 1024 };
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["guiyi"] = "归忆" };
        var rules = new List<PolicyRule>
        {
            Rule(PolicyTargetKinds.Project, "guiyi", PolicyModes.Allow, budget: 1024),
        };

        var groups = PolicyEvaluator.BuildAppGroups(procs, rules, new AppConfig(), null, pidToProject, budgets, names);
        var py = groups.Single(g => g.Name == "python");
        Assert.Equal("guiyi", py.ProjectId);
        Assert.Equal("归忆", py.ProjectName);
        Assert.Equal("project", py.BudgetScope);
        // 项目预算用整个项目工作集合计（600 + 500 = 1100 MB > 1024）
        Assert.Equal(1100L * 1024 * 1024, py.BudgetUsedBytes);
        Assert.True(py.BudgetOver);
        Assert.Equal(PolicyMode.AllowAuto, py.Mode);
        Assert.Equal("project", py.SourceKind);

        var other = groups.Single(g => g.Name == "other");
        Assert.Equal("", other.ProjectId);
        Assert.Equal("", other.BudgetScope);
    }

    [Fact]
    public void ExternalProjectLedger_Observe_AppliesLocalBudgetOverride_BeforeRating()
    {
        var procs = new List<ProcessInfo>
        {
            P(1, "python", @"D:\work\guiyi\python.exe", 600),
            P(2, "node", @"D:\work\guiyi\node.exe", 500),
        };
        var specs = new List<ExternalProjectSpec>
        {
            new() { Id = "guiyi", Name = "归忆", Root = @"D:\work\guiyi", MemoryBudgetMb = 2048 },
        };

        // 无本地覆盖：1100 MB / 2048 MB ≈ 54% → ok
        var noOverride = ExternalProjectLedger.Observe(procs, specs);
        var a = Assert.Single(noOverride);
        Assert.Equal(2048, a.MemoryBudgetMb);
        Assert.Equal(ProjectRatingLevel.Ok, a.Rating.Level);

        // 本地覆盖 1024 MB → 1100 > 1024 → over（评级/告警/趋势同口径）
        var overrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["guiyi"] = 1024 };
        var over = ExternalProjectLedger.Observe(procs, specs, null, null, true, overrides);
        var b = Assert.Single(over);
        Assert.Equal(1024, b.MemoryBudgetMb);
        Assert.Equal(ProjectRatingLevel.Over, b.Rating.Level);
        Assert.NotNull(b.Rating.MemoryRatio);
        Assert.True(b.Rating.MemoryRatio > 1.0);

        // 覆盖 id 不匹配 / 预算非法 → 保持外部清单预算
        var unrelated = ExternalProjectLedger.Observe(procs, specs, null, null, true,
            new Dictionary<string, int> { ["other"] = 512 });
        Assert.Equal(2048, unrelated[0].MemoryBudgetMb);
    }

    [Fact]
    public void BudgetHelpers_HandleBoundariesAndMissingBudget()
    {
        long mb = 1024L * 1024L;
        Assert.False(PolicyEvaluator.IsOverBudget(100 * mb, null));
        Assert.False(PolicyEvaluator.IsOverBudget(100 * mb, 0));
        Assert.False(PolicyEvaluator.IsOverBudget(100 * mb, 100));
        Assert.True(PolicyEvaluator.IsOverBudget(100 * mb + 1, 100));
        Assert.Equal(0, PolicyEvaluator.BudgetPercent(100 * mb, null));
        Assert.Equal(50, PolicyEvaluator.BudgetPercent(50 * mb, 100), 3);
    }

    [Fact]
    public void BudgetHelpers_FormattingUsesF0FormatInResourceTemplates()
    {
        // 模板含 {2:F0}：F 格式化必须由 string.Format 正常处理（F 格式对 double 有效）
        var s = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} / {1} MB · {2:F0}%", "512 MB", 1024, 50.4);
        Assert.Contains("50%", s);
    }
}
