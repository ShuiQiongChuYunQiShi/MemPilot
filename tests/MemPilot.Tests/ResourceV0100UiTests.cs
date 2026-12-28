using MemPilot.Localization;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.100.0：三域资源治理/预检 UI 绑定与策略 PressureAction/Source 表单守卫 + VM 保存保留。</summary>
public class ResourceV0100UiTests : IDisposable
{
    private readonly string _dir;
    private readonly FeedbackStore _feedback;
    private readonly MainViewModel _vm;

    public ResourceV0100UiTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "resource-ui-" + Guid.NewGuid().ToString("N"));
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

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { TestTmp.RepoRoot }.Concat(parts).ToArray()));

    [Fact]
    public void PoliciesPage_HasPressureActionFormAndColumns()
    {
        var xaml = Read("src", "MemPilot.App", "MainWindow.xaml");
        Assert.Contains("x:Name=\"PolicyPressureActionCombo\"", xaml);
        Assert.Contains("Tag=\"inherit\"", xaml);
        Assert.Contains("Tag=\"none\"", xaml);
        Assert.Contains("Tag=\"trim\"", xaml);
        Assert.Contains("Tag=\"suspend\"", xaml);
        Assert.Contains("Tag=\"close\"", xaml);
        Assert.Contains("Binding=\"{Binding PressureActionText}\"", xaml);
        Assert.Contains("Binding=\"{Binding Source}\"", xaml);

        var cs = Read("src", "MemPilot.App", "MainWindow.PoliciesPage.cs");
        Assert.Contains("PolicyComboTag(PolicyPressureActionCombo)", cs);
        Assert.Contains("SelectPolicyComboByTag(PolicyPressureActionCombo", cs);
    }

    [Fact]
    public void ProjectsPage_HasResourcePrecheckCard_AndConfirmOnlyApply()
    {
        var xaml = Read("src", "MemPilot.App", "MainWindow.xaml");
        Assert.Contains("x:Name=\"ResourcePrecheckCard\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding ResourcePrecheckRows}\"", xaml);
        Assert.Contains("Click=\"ResourcePrecheckApply_Click\"", xaml);
        Assert.Contains("Click=\"ResourcePrecheckRefresh_Click\"", xaml);
        Assert.Contains("Text=\"{Binding ResourcePrecheckSummaryText}\"", xaml);

        var cs = Read("src", "MemPilot.App", "MainWindow.ProjectsPage.cs");
        Assert.Contains("ApplyResourcePrecheck()", cs);
        Assert.Contains("RefreshResourcePrecheck()", cs);

        var vm = Read("src", "MemPilot.App", "ViewModels", "MainViewModel.Resources.cs");
        Assert.Contains("ResourcePrecheck.Apply(Policies, _lastResourcePrecheck)", vm);
        // 刷新建议路径只读：不写 policies.json / 不调用 Apply
        var start = vm.IndexOf("public string RefreshResourcePrecheck()", StringComparison.Ordinal);
        var end = vm.IndexOf("public string ApplyResourcePrecheck()", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var refreshBody = vm[start..end];
        Assert.DoesNotContain("Upsert", refreshBody);
        Assert.DoesNotContain("ResourcePrecheck.Apply", refreshBody);
        Assert.DoesNotContain("Policies.Save", refreshBody);
    }

    [Fact]
    public void SavePolicyRule_PersistsAndPreservesPressureAction()
    {
        var msg = _vm.SavePolicyRule("app", "qqmusic", PolicyModes.Inherit, "", "note", null,
            PolicyPressureActions.Trim);
        var saved = _vm.Policies.Rules().Single();
        Assert.Equal(PolicyTargetKinds.App, saved.TargetKind);
        Assert.Equal("qqmusic", saved.Target);
        Assert.Equal(PolicyPressureActions.Trim, saved.PressureAction);
        Assert.Equal(PolicySources.Manual, saved.Source);

        Assert.Equal(UiStrings.Get("Policy_Error_PressureAction"),
            _vm.SavePolicyRule("app", "qqmusic", PolicyModes.Inherit, "", "note", null, "bogus"));

        // 省略 pressureAction（旧调用）时保留既有动作
        _vm.SavePolicyRule("app", "qqmusic", PolicyModes.Allow, "512", "note2", saved.Id);
        var updated = _vm.Policies.Rules().Single();
        Assert.Equal(PolicyModes.Allow, updated.Mode);
        Assert.Equal(PolicyPressureActions.Trim, updated.PressureAction);
        Assert.Equal(512, updated.BudgetMb);
    }
}
