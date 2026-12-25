using System.Reflection;
using MemPilot.Helpers;
using MemPilot.Localization;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.91.0（程序管理 III）：策略页 VM——规则编辑校验/保存/删除/预填、应用行构建与筛选/选择保持/空态、
/// 项目策略应用与预算覆盖、处置前预览与状态行。不触真实注册表/服务。
/// </summary>
public class PoliciesPageTests : IDisposable
{
    private readonly string _dir;
    private readonly FeedbackStore _feedback;
    private readonly MainViewModel _vm;

    public PoliciesPageTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "policies-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _feedback = new FeedbackStore(_dir);
        _vm = new MainViewModel(new ConfigStore(_dir), new AuditLogger(_dir), _feedback, backgroundScan: false);
    }

    public void Dispose()
    {
        try { _vm.Shutdown(); } catch { }
        try { _vm.Audit.Flush(); } catch { }
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static void SetField(object target, string name, object value)
    {
        var fi = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(fi);
        fi!.SetValue(target, value);
    }

    private static void InvokePrivate(object target, string name)
    {
        var mi = target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(mi);
        mi!.Invoke(target, null);
    }

    private static ProcessInfo P(int pid, string name, string path, long wsMb = 50,
        ProcessCategory cat = ProcessCategory.ThirdPartyApp)
        => new()
        {
            Pid = pid,
            Name = name,
            ExecutablePath = path,
            StartTime = DateTime.Now.AddMinutes(-30),
            Category = cat,
            Workload = WorkloadKind.Unknown,
            Memory = new MemoryMetrics
            {
                WorkingSetBytes = wsMb * 1024 * 1024,
                PrivateWorkingSetBytes = wsMb * 1024 * 1024,
                PrivateBytes = wsMb * 1024 * 1024,
                CommitBytes = wsMb * 1024 * 1024,
            },
        };

    [Fact]
    public void SavePolicyRule_Validates_SavesNormalized_UpdatesAndDeletes()
    {
        InvokePrivate(_vm, "RebuildPoliciesPage");
        Assert.Empty(_vm.PolicyRules);
        Assert.True(_vm.HasNoPolicyRules);
        Assert.False(_vm.HasSelectedPolicyRule);

        // 校验失败：不落盘、内联提示
        Assert.Equal(UiStrings.Get("Policy_Error_Kind"),
            _vm.SavePolicyRule("bogus", "x", "whitelist", "", ""));
        Assert.Equal(UiStrings.Get("Policy_Error_Target"),
            _vm.SavePolicyRule("path", "   ", "whitelist", "", ""));
        Assert.Equal(UiStrings.Get("Policy_Error_Mode"),
            _vm.SavePolicyRule("path", @"C:\apps\a.exe", "bogus", "", ""));
        Assert.Equal(UiStrings.Get("Policy_Error_Budget"),
            _vm.SavePolicyRule("path", @"C:\apps\a.exe", "whitelist", "abc", ""));
        Assert.Equal(UiStrings.Get("Policy_Error_Budget"),
            _vm.SavePolicyRule("path", @"C:\apps\a.exe", "whitelist", "-5", ""));
        Assert.Empty(_vm.Policies.Rules());
        Assert.Equal(UiStrings.Get("Policy_Error_Budget"), _vm.PolicyFormHint);

        // 保存合法规则（路径 + 预算）
        var saved = _vm.SavePolicyRule("path", @"C:\Apps\Foo\foo.exe", "whitelist", "512", "备注");
        Assert.Equal(UiStrings.F("Policy_RuleSaved", UiStrings.Get("Policy_Target_path"),
            @"C:\Apps\Foo\foo.exe", UiStrings.Get("Policy_Mode_whitelist")), saved);
        Assert.False(_vm.HasNoPolicyRules);
        var row = Assert.Single(_vm.PolicyRules);
        Assert.Equal(PolicyTargetKinds.Path, row.TargetKind);
        Assert.Equal(@"C:\Apps\Foo\foo.exe", row.Target);
        Assert.Equal(PolicyModes.Whitelist, row.Mode);
        Assert.Equal("512 MB", row.BudgetText);
        Assert.Equal("备注", row.Note);
        Assert.True(_vm.HasSelectedPolicyRule);   // 保存后选中新规则
        Assert.NotNull(_vm.SelectedPolicyRule);
        Assert.Equal(row.Id, _vm.SelectedPolicyRule!.Id);
        Assert.Single(_vm.Policies.Rules());

        // 同目标再次保存（更新为保护 + 清空预算）→ 仍 1 条
        var id = row.Id;
        _vm.SelectedPolicyRule = row;
        _vm.SavePolicyRule("path", @"C:\Apps\Foo\foo.exe", "protect", "", "改保护", id);
        var updated = Assert.Single(_vm.Policies.Rules());
        Assert.Equal(PolicyModes.Protect, updated.Mode);
        Assert.Null(updated.BudgetMb);
        Assert.Equal(id, updated.Id);

        // 再加一条名称规则
        _vm.SavePolicyRule("name", "Chrome.EXE", "allow", "", "");
        Assert.Equal(2, _vm.Policies.Rules().Count);

        // 删除选中：先选定第一条再删
        _vm.SelectedPolicyRule = _vm.PolicyRules.First(r => r.TargetKind == PolicyTargetKinds.Path);
        var deleted = _vm.DeleteSelectedPolicyRule();
        Assert.Equal(UiStrings.F("Policy_RuleDeleted", @"C:\Apps\Foo\foo.exe"), deleted);
        Assert.Single(_vm.Policies.Rules());
        Assert.Null(_vm.SelectedPolicyRule);

        // 未选中时删除 → 提示
        Assert.Equal(UiStrings.Get("Policy_SelectRuleFirst"), _vm.DeleteSelectedPolicyRule());
    }

    [Fact]
    public void AppRows_BuildWithModeBoundaryBudget_FiltersSearch_SelectionKept_EmptyState()
    {
        _vm.ConfigStore.Config.ModeProfiles[AppMode.Resident] = new ModeProfile
        {
            Mode = AppMode.Resident, Name = "常驻", CleanPatterns = new List<string> { "bar" },
        };
        _vm.Policies.AddOrUpdate(PolicyTargetKinds.Path, @"C:\apps\foo\foo.exe", PolicyModes.Whitelist, 100);
        _vm.Policies.AddOrUpdate(PolicyTargetKinds.Name, "bar", PolicyModes.Allow, null);
        _feedback.SetOwnProject("baz", @"C:\work\baz\baz.exe");

        var baz = P(3, "baz", @"C:\work\baz\baz.exe", 80);
        baz.IsOwnProject = true;
        var foo1 = P(1, "foo", @"C:\apps\foo\foo.exe", 300);
        foo1.PolicyMode = PolicyMode.Whitelist;
        foo1.PolicySource = @"C:\apps\foo\foo.exe";
        var foo2 = P(2, "foo", @"C:\apps\foo\foo.exe", 200);
        foo2.PolicyMode = PolicyMode.Whitelist;
        foo2.PolicySource = @"C:\apps\foo\foo.exe";
        var barProc = P(4, "bar", @"C:\apps\bar\bar.exe", 40);
        barProc.PolicyMode = PolicyMode.AllowAuto;
        barProc.PolicySource = "bar";
        SetField(_vm, "_lastProcs", new List<ProcessInfo> { foo1, foo2, barProc, baz });

        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        InvokePrivate(_vm, "RebuildPoliciesPage");
        Assert.Equal(3, _vm.PolicyAppRows.Count);
        Assert.False(_vm.HasNoPolicyAppRows);
        Assert.Contains(nameof(MainViewModel.HasNoPolicyAppRows), changed);
        Assert.NotEqual("", _vm.PolicySummaryText);

        var foo = _vm.PolicyAppRows.Single(r => r.Name == "foo");
        Assert.Equal(2, foo.ProcessCount);
        Assert.True(foo.HasRule);
        Assert.Equal(PolicyModes.Whitelist, foo.Mode);
        Assert.Equal(UiStrings.Get("Policy_Mode_whitelist"), foo.ModeText);
        Assert.True(foo.IsAutoBlocked);
        Assert.True(foo.BudgetOver);
        Assert.NotEqual("", foo.AutoBoundaryText);
        Assert.Equal(UiStrings.F("Policy_Hit_rule", UiStrings.Get("Policy_Mode_whitelist"), @"C:\apps\foo\foo.exe"),
            foo.HitLines.Single());
        // 边界行 4 档 + 手动 1 行
        Assert.Equal(5, foo.BoundaryLines.Count);
        Assert.All(foo.BoundaryLines, l => Assert.NotEqual("", l));

        var bar = _vm.PolicyAppRows.Single(r => r.Name == "bar");
        Assert.False(bar.IsAutoBlocked);
        Assert.Equal(PolicyModes.Allow, bar.Mode);
        Assert.False(bar.HasBudget);
        Assert.Equal("—", bar.BudgetText);
        Assert.Contains(bar.HitLines, l => l == UiStrings.F("Policy_Hit_modeClean", "bar"));   // 模式 CleanPattern 命中

        var bazRow = _vm.PolicyAppRows.Single(r => r.Name == "baz");
        Assert.True(bazRow.IsOwnProject);
        Assert.Equal(UiStrings.Get("Policy_Mode_ownProject"), bazRow.ModeText);
        Assert.Equal(UiStrings.F("Policy_Hit_ownProject", baz.ExecutablePath), bazRow.HitLines.Single());

        // 筛选
        _vm.PolicyFilter = "ruled";
        Assert.Equal(2, _vm.PolicyAppRows.Count);
        _vm.PolicyFilter = "blocked";
        Assert.Equal(2, _vm.PolicyAppRows.Count);   // foo（策略白名单）+ baz（自有项目）
        Assert.DoesNotContain(_vm.PolicyAppRows, r => r.Name == "bar");
        _vm.PolicyFilter = "over";
        Assert.Equal("foo", Assert.Single(_vm.PolicyAppRows).Name);
        _vm.PolicyFilter = "own";
        Assert.Equal("baz", Assert.Single(_vm.PolicyAppRows).Name);

        // 搜索
        _vm.PolicyFilter = "all";
        _vm.PolicySearchText = "bar";
        Assert.Equal("bar", Assert.Single(_vm.PolicyAppRows).Name);

        // 选中保持（筛选变化后仍按 Key 找回）
        _vm.PolicySearchText = "";
        var fooSelected = _vm.PolicyAppRows.First(r => r.Name == "foo");
        _vm.SelectedPolicyApp = fooSelected;
        Assert.True(_vm.HasSelectedPolicyApp);
        Assert.False(_vm.HasNoSelectedPolicyApp);
        _vm.PolicyFilter = "ruled";
        Assert.Equal(fooSelected.Key, _vm.SelectedPolicyApp!.Key);

        // 空态：无匹配 → 空 + filtered 文案；无进程 → NoProcs 文案
        _vm.PolicyFilter = "all";
        _vm.PolicySearchText = "no-such-app-zzz";
        Assert.Empty(_vm.PolicyAppRows);
        Assert.True(_vm.HasNoPolicyAppRows);
        Assert.Equal(UiStrings.Get("Policy_EmptyFiltered"), _vm.PolicyEmptyText);
        Assert.Null(_vm.SelectedPolicyApp);

        _vm.PolicySearchText = "";
        SetField(_vm, "_lastProcs", new List<ProcessInfo>());
        InvokePrivate(_vm, "RebuildPoliciesPage");
        Assert.True(_vm.HasNoPolicyAppRows);
        Assert.Equal(UiStrings.Get("Policy_EmptyNoProcs"), _vm.PolicyEmptyText);
    }

    [Fact]
    public void PrefillPolicyTarget_UsesSelectedAppRow()
    {
        Assert.Null(_vm.PrefillPolicyTarget());
        SetField(_vm, "_lastProcs", new List<ProcessInfo>
        {
            P(1, "foo", @"C:\apps\foo\foo.exe", 10),
            P(2, "noname", "", 5),
        });
        InvokePrivate(_vm, "RebuildPoliciesPage");

        _vm.SelectedPolicyApp = _vm.PolicyAppRows.Single(r => r.Name == "foo");
        var pre = _vm.PrefillPolicyTarget();
        Assert.NotNull(pre);
        Assert.Equal(PolicyTargetKinds.Path, pre!.Value.Kind);
        Assert.Equal(@"C:\apps\foo\foo.exe", pre.Value.Target);
        Assert.Equal(PolicyModes.Whitelist, pre.Value.Mode);

        _vm.SelectedPolicyApp = _vm.PolicyAppRows.Single(r => r.Name == "noname");
        var pre2 = _vm.PrefillPolicyTarget();
        Assert.NotNull(pre2);
        Assert.Equal(PolicyTargetKinds.Name, pre2!.Value.Kind);
        Assert.Equal("noname", pre2.Value.Target);
    }

    [Fact]
    public void ApplyProjectPolicies_AppliesOnlyToInherit_AndProjectBudgetOverridesFlowToRows()
    {
        _vm.Policies.AddOrUpdate(PolicyTargetKinds.Project, "guiyi", PolicyModes.Allow, 300);
        _vm.Policies.AddOrUpdate(PolicyTargetKinds.Path, @"C:\apps\foo\foo.exe", PolicyModes.Whitelist, null);

        var p1 = P(1, "python", @"D:\work\guiyi\python.exe", 400);
        var p2 = P(2, "foo", @"C:\apps\foo\foo.exe", 50);
        p2.PolicyMode = PolicyMode.Whitelist;   // 应用规则已写入
        p2.PolicySource = @"C:\apps\foo\foo.exe";
        var p3 = P(3, "other", @"C:\apps\other\other.exe", 20);
        SetField(_vm, "_lastProcs", new List<ProcessInfo> { p1, p2, p3 });

        var obs = new ExternalProjectObservation
        {
            Id = "guiyi", Name = "归忆", Running = true, ProcessCount = 1,
            WorkingSetBytes = 400L * 1024 * 1024, MemoryBudgetMb = 300,
            Pids = new List<int> { 1 },
        };
        SetField(_vm, "_lastExternalObservations", new List<ExternalProjectObservation> { obs });

        InvokePrivate(_vm, "ApplyProjectPolicies");
        Assert.Equal(PolicyMode.AllowAuto, p1.PolicyMode);
        Assert.Equal("guiyi", p1.PolicySource);
        Assert.Equal(PolicyMode.Whitelist, p2.PolicyMode);   // 应用规则不被项目规则覆盖
        Assert.Equal(PolicyMode.Inherit, p3.PolicyMode);

        var overrides = _vm.ProjectBudgetOverrides();
        Assert.Single(overrides);
        Assert.Equal(300, overrides["guiyi"]);

        InvokePrivate(_vm, "RebuildPoliciesPage");
        var row = _vm.PolicyAppRows.Single(r => r.Name == "python");
        Assert.Equal("guiyi", row.ProjectId);
        Assert.Contains("归忆", row.ProjectText);
        Assert.True(row.BudgetOver);
        Assert.NotEqual("—", row.BudgetText);
        Assert.Equal(PolicyModes.Allow, row.Mode);
        Assert.NotEmpty(row.HitLines);
    }

    [Fact]
    public void Preview_BuildsAutoCleanAndUnusedRows_ThenEmpty_AndRefreshSetsStatus()
    {
        var profile = new ModeProfile
        {
            Mode = AppMode.Development, Name = "开发模式",
            CleanPatterns = new List<string> { "junkapp" },
        };
        _vm.ConfigStore.Config.CurrentMode = AppMode.Development;
        _vm.ConfigStore.Config.ModeProfiles[AppMode.Development] = profile;
        _vm.ConfigStore.Config.AutoCleanupEnabled = true;
        _vm.ConfigStore.Config.AutoCloseCleanMatches = true;

        var idle = P(1, "junkapp", @"C:\apps\junkapp\junkapp.exe", 100, ProcessCategory.BackgroundService);
        SetField(_vm, "_lastProcs", new List<ProcessInfo> { idle });
        SetField(_vm, "_lastUnused", new List<UnusedCandidate>
        {
            new() { Process = P(2, "unusedbg", @"C:\apps\unusedbg\unusedbg.exe", 30, ProcessCategory.BackgroundService),
                    SuggestedLevel = CleanupActionLevel.L1Trim },
        });

        InvokePrivate(_vm, "RebuildPolicyPreview");
        Assert.False(_vm.HasNoPolicyPreviewRows);
        Assert.Contains(_vm.PolicyPreviewRows, r => r.SourceKey == "autoclean" && r.TargetText.Contains("junkapp"));
        Assert.Contains(_vm.PolicyPreviewRows, r => r.SourceKey == "unused" && r.TargetText.Contains("unusedbg"));
        var autoRow = _vm.PolicyPreviewRows.First(r => r.SourceKey == "autoclean");
        Assert.Equal(UiStrings.Get("Policy_Source_autoclean"), autoRow.SourceText);
        Assert.Equal(UiStrings.Get("Policy_Preview_WillRun"), autoRow.VerdictText);
        Assert.Equal(UiStrings.Get("Policy_Preview_ReasonPattern"), autoRow.ReasonText);
        Assert.True(autoRow.Allowed);
        var unusedRow = _vm.PolicyPreviewRows.First(r => r.SourceKey == "unused");
        Assert.Equal(UiStrings.Get("Policy_Preview_CandidateOk"), unusedRow.VerdictText);
        Assert.NotEqual("", _vm.PolicyPreviewSummaryText);
        Assert.NotEqual("", _vm.PolicyPreviewStateText);

        // 刷新按钮（只读）：写状态栏文案
        _vm.RefreshPolicyPreview();
        Assert.Equal(UiStrings.Get("Policy_PreviewRefreshed"), _vm.Status);

        // 关闭所有自动路径 + 无未用候选 → 空态
        _vm.ConfigStore.Config.AutoCleanupEnabled = false;
        _vm.ConfigStore.Config.AutoJunkSweepEnabled = false;
        _vm.ConfigStore.Config.StartupJunkPolicyEnabled = false;
        SetField(_vm, "_lastUnused", new List<UnusedCandidate>());
        InvokePrivate(_vm, "RebuildPolicyPreview");
        Assert.Empty(_vm.PolicyPreviewRows);
        Assert.True(_vm.HasNoPolicyPreviewRows);
    }
}
