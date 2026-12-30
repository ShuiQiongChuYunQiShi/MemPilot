using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.91.0（程序管理 III）：策略存储（policies.json）与匹配（精确路径 &gt; 目录 &gt; 名称；项目按 id）。
/// 覆盖读写往返、损坏回退、校验/去重、预算覆盖读取与路径边界。
/// </summary>
public class PolicyStoreTests : IDisposable
{
    private readonly string _dir;

    public PolicyStoreTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "policy-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Upsert_RoundTripsThroughPoliciesJson_WithNormalizedTargets()
    {
        var store = new PolicyStore(_dir);
        Assert.Empty(store.Rules());

        var pathRule = store.AddOrUpdate(PolicyTargetKinds.Path, @"C:\Apps\Foo\foo.exe",
            PolicyModes.Whitelist, null, "我的工具");
        var dirRule = store.AddOrUpdate(PolicyTargetKinds.Directory, @"D:\Work\Guiyi\",
            PolicyModes.Protect, 2048, "自有项目保护");
        var nameRule = store.AddOrUpdate(PolicyTargetKinds.Name, "Chrome.EXE",
            PolicyModes.Trim, null, "");
        var projRule = store.AddOrUpdate(PolicyTargetKinds.Project, "guiyi",
            PolicyModes.Allow, 4096, "项目预算覆盖");

        Assert.NotNull(pathRule);
        Assert.NotNull(dirRule);
        Assert.NotNull(nameRule);
        Assert.NotNull(projRule);
        Assert.Equal(4, store.Rules().Count);
        Assert.True(File.Exists(Path.Combine(_dir, "policies.json")));

        // 重新构造读回：规范化落在盘上（目录去尾斜杠、进程名去 .exe）
        var reloaded = new PolicyStore(_dir);
        Assert.Equal(4, reloaded.Rules().Count);
        var d = reloaded.Rules().Single(r => r.TargetKind == PolicyTargetKinds.Directory);
        Assert.Equal(@"D:\Work\Guiyi", d.Target);
        Assert.Equal(2048, d.BudgetMb);
        var n = reloaded.Rules().Single(r => r.TargetKind == PolicyTargetKinds.Name);
        Assert.Equal("Chrome", n.Target);
        Assert.Equal(PolicyModes.Trim, n.Mode);
        var p = reloaded.Rules().Single(r => r.TargetKind == PolicyTargetKinds.Project);
        Assert.Equal("guiyi", p.Target);
        Assert.Equal(4096, p.BudgetMb);
    }

    [Fact]
    public void AddOrUpdate_SameTargetReplaces_NotDuplicates()
    {
        var store = new PolicyStore(_dir);
        var a = store.AddOrUpdate(PolicyTargetKinds.Name, "chrome", PolicyModes.Whitelist, null, "");
        var b = store.AddOrUpdate(PolicyTargetKinds.Name, "CHROME.EXE", PolicyModes.Protect, 512, "改保护");
        Assert.NotNull(a);
        Assert.NotNull(b);
        var only = Assert.Single(store.Rules());
        Assert.Equal(PolicyModes.Protect, only.Mode);
        Assert.Equal(512, only.BudgetMb);
        Assert.Equal("改保护", only.Note);
    }

    [Fact]
    public void AddOrUpdate_SameIdWithNewTarget_UpdatesInPlace()
    {
        var store = new PolicyStore(_dir);
        var first = store.AddOrUpdate(PolicyTargetKinds.Path, @"C:\apps\a.exe", PolicyModes.Whitelist, null, "");
        Assert.NotNull(first);
        var updated = store.AddOrUpdate(PolicyTargetKinds.Path, @"C:\apps\b.exe", PolicyModes.Allow,
            null, "", first!.Id);
        Assert.NotNull(updated);
        var only = Assert.Single(store.Rules());
        Assert.Equal(first.Id, only.Id);
        Assert.Equal(@"C:\apps\b.exe", only.Target);
    }

    [Fact]
    public void AddOrUpdate_RejectsInvalidKindModeTargetAndNegativeBudget()
    {
        var store = new PolicyStore(_dir);
        Assert.Null(store.AddOrUpdate("nonsense", @"C:\a.exe", PolicyModes.Whitelist, null));
        Assert.Null(store.AddOrUpdate(PolicyTargetKinds.Path, @"C:\a.exe", "bogus", null));
        Assert.Null(store.AddOrUpdate(PolicyTargetKinds.Path, "   ", PolicyModes.Whitelist, null));
        Assert.Null(store.AddOrUpdate(PolicyTargetKinds.Name, ".exe", PolicyModes.Whitelist, null));
        Assert.Empty(store.Rules());
        Assert.False(File.Exists(Path.Combine(_dir, "policies.json")));

        // 非正预算按无预算处理（不拒绝整条规则）
        var ok = store.AddOrUpdate(PolicyTargetKinds.Path, @"C:\apps\a.exe", PolicyModes.Whitelist, 0);
        Assert.NotNull(ok);
        Assert.Null(store.Rules().Single().BudgetMb);
    }

    [Fact]
    public void Remove_ExistingAndMissing()
    {
        var store = new PolicyStore(_dir);
        var rule = store.AddOrUpdate(PolicyTargetKinds.Name, "foo", PolicyModes.Whitelist, null);
        Assert.NotNull(rule);
        Assert.True(store.Remove(rule!.Id));
        Assert.Empty(store.Rules());
        Assert.False(store.Remove(rule.Id));
    }

    [Fact]
    public void CorruptFile_FallsBackToEmpty_WithoutThrowing()
    {
        File.WriteAllText(Path.Combine(_dir, "policies.json"), "{ not json !!!");
        var store = new PolicyStore(_dir);
        Assert.Empty(store.Rules());
        Assert.NotNull(store.AddOrUpdate(PolicyTargetKinds.Name, "foo", PolicyModes.Whitelist, null));
    }

    [Fact]
    public void ProjectBudgetOverrides_OnlyReturnsProjectRulesWithPositiveBudget()
    {
        var store = new PolicyStore(_dir);
        store.AddOrUpdate(PolicyTargetKinds.Project, "guiyi", PolicyModes.Whitelist, 3072);
        store.AddOrUpdate(PolicyTargetKinds.Project, "nobudget", PolicyModes.Allow, null);
        store.AddOrUpdate(PolicyTargetKinds.Path, @"C:\apps\a.exe", PolicyModes.Whitelist, 1024);

        var map = store.ProjectBudgetOverrides();
        Assert.Single(map);
        Assert.Equal(3072, map["guiyi"]);
        Assert.Equal(3072, store.Rules().Single(r => r.Target == "guiyi").BudgetMb);
    }

    [Fact]
    public void MatchApp_PathBeatsDirectoryBeatsName_AndLongestDirectoryWins()
    {
        var name = new PolicyRule { TargetKind = PolicyTargetKinds.Name, Target = "foo", Mode = PolicyModes.Trim };
        var dirShort = new PolicyRule { TargetKind = PolicyTargetKinds.Directory, Target = @"C:\apps", Mode = PolicyModes.Allow };
        var dirLong = new PolicyRule { TargetKind = PolicyTargetKinds.Directory, Target = @"C:\apps\foo", Mode = PolicyModes.Protect };
        var path = new PolicyRule { TargetKind = PolicyTargetKinds.Path, Target = @"C:\apps\foo\foo.exe", Mode = PolicyModes.Whitelist };
        var rules = new List<PolicyRule> { name, dirShort, dirLong, path };

        // 精确路径优先
        var hitPath = PolicyMatcher.MatchApp(rules, "foo", @"C:\apps\foo\foo.exe");
        Assert.NotNull(hitPath);
        Assert.Equal(PolicyModes.Whitelist, hitPath!.Mode);

        // 去掉 path 后：最长目录规则胜出
        var noPath = rules.Where(r => r != path).ToList();
        var hitDir = PolicyMatcher.MatchApp(noPath, "foo", @"C:\apps\foo\sub\foo.exe");
        Assert.NotNull(hitDir);
        Assert.Equal(PolicyModes.Protect, hitDir!.Mode);

        // 只剩 name 规则时按进程名命中（.exe 与大小写忽略）
        var hitName = PolicyMatcher.MatchApp(new List<PolicyRule> { name }, "FOO.EXE", @"D:\other\foo.exe");
        Assert.NotNull(hitName);
        Assert.Equal(PolicyModes.Trim, hitName!.Mode);

        // 目录前缀带边界：C:\apps\foobar 不属于 C:\apps\foo
        Assert.Null(PolicyMatcher.MatchApp(new List<PolicyRule> { dirLong }, "bar", @"C:\apps\foobar\bar.exe"));
        // 大小写不敏感
        Assert.NotNull(PolicyMatcher.MatchApp(new List<PolicyRule> { dirLong }, "bar", @"c:\APPS\FOO\bar.exe"));
    }

    [Fact]
    public void MatchProject_IsCaseInsensitive_AndIgnoresNonProjectRules()
    {
        var rules = new List<PolicyRule>
        {
            new() { TargetKind = PolicyTargetKinds.Path, Target = "guiyi", Mode = PolicyModes.Protect },
            new() { TargetKind = PolicyTargetKinds.Project, Target = "GuiYi", Mode = PolicyModes.Whitelist, BudgetMb = 1024 },
        };
        var hit = PolicyMatcher.MatchProject(rules, " guiyi ");
        Assert.NotNull(hit);
        Assert.Equal(PolicyModes.Whitelist, hit!.Mode);
        Assert.Null(PolicyMatcher.MatchProject(rules, "other"));
        Assert.Null(PolicyMatcher.MatchProject(rules, ""));
    }

    [Fact]
    public void IsUnderDirectory_RespectsPathBoundary()
    {
        Assert.True(PolicyStore.IsUnderDirectory(@"C:\apps\foo\a.exe", @"C:\apps\foo"));
        Assert.True(PolicyStore.IsUnderDirectory(@"C:\apps\foo\sub\a.exe", @"C:\apps\foo\"));
        Assert.True(PolicyStore.IsUnderDirectory(@"C:\apps\foo", @"C:\apps\foo"));
        Assert.False(PolicyStore.IsUnderDirectory(@"C:\apps\foobar\a.exe", @"C:\apps\foo"));
        Assert.False(PolicyStore.IsUnderDirectory(@"C:\apps\foo.exe", @"C:\apps\foo"));
        Assert.False(PolicyStore.IsUnderDirectory("", @"C:\apps\foo"));
    }

    // v0.103.0（D11）：project id 不是路径，含 '/' 的 id 不得被 NormalizePath 改成 '\'，否则规则永不命中。
    [Fact]
    public void ProjectRule_WithSlashInId_RoundTripsAndMatches()
    {
        var store = new PolicyStore(_dir);
        var saved = store.AddOrUpdate(PolicyTargetKinds.Project, " org/repo ", PolicyModes.Protect, 1024, "");
        Assert.NotNull(saved);
        Assert.Equal("org/repo", saved!.Target);
        Assert.Equal("org/repo", store.Rules().Single().Target);
        Assert.NotNull(PolicyMatcher.MatchProject(store.Rules(), "ORG/REPO"));
        Assert.NotNull(PolicyMatcher.MatchProject(new PolicyStore(_dir).Rules(), "org/repo"));
        Assert.Equal(1024, store.ProjectBudgetOverrides()["org/repo"]);
    }

    // v0.103.0（D12）：写盘失败时内存快照必须回滚、调用方拿不到成功（旧实现先发布再忽略 Save 失败）。
    [Fact]
    public void Upsert_AndRemove_SaveFailure_RollBackSnapshot()
    {
        var store = new PolicyStore(_dir);
        var first = store.AddOrUpdate(PolicyTargetKinds.Name, "chrome", PolicyModes.Trim, null, "");
        Assert.NotNull(first);
        Assert.Single(store.Rules());

        // 把 policies.json 换成目录，令下一次 Save 必然失败（重试后仍失败）。
        var policyPath = Path.Combine(_dir, "policies.json");
        File.Delete(policyPath);
        Directory.CreateDirectory(policyPath);
        try
        {
            var failedUpsert = store.AddOrUpdate(PolicyTargetKinds.Name, "firefox", PolicyModes.Protect, null, "");
            Assert.Null(failedUpsert);
            var only = Assert.Single(store.Rules());
            Assert.Equal("chrome", only.Target);
            Assert.Equal(PolicyModes.Trim, only.Mode);

            Assert.False(store.Remove(first!.Id));
            Assert.Single(store.Rules());
        }
        finally
        {
            try { Directory.Delete(policyPath, true); } catch { }
        }
    }

    // v0.106.0（D30）：主文件损坏时从 .bak 恢复并修回主文件；两者都坏时降级并显式标记。
    [Fact]
    public void CorruptMainFile_RecoversFromBackup_AndRepairsMain()
    {
        var store = new PolicyStore(_dir);
        Assert.NotNull(store.AddOrUpdate(PolicyTargetKinds.Name, "chrome", PolicyModes.Protect, null, "first"));
        Assert.NotNull(store.AddOrUpdate(PolicyTargetKinds.Name, "firefox", PolicyModes.Whitelist, null, "second"));
        var path = Path.Combine(_dir, "policies.json");
        var bak = path + PolicyStore.BackupSuffix;
        Assert.True(File.Exists(bak));   // 第二次保存前把上一版好文件备份

        File.WriteAllText(path, "{ definitely not json");

        var recovered = new PolicyStore(_dir);
        Assert.True(recovered.RecoveredFromBackup);
        Assert.False(recovered.LoadDegraded);
        Assert.Contains(recovered.Rules(), r => r.Target == "chrome");
        var again = new PolicyStore(_dir);
        Assert.False(again.LoadDegraded);
        Assert.False(again.RecoveredFromBackup);
        Assert.Contains(again.Rules(), r => r.Target == "chrome");
    }

    [Fact]
    public void CorruptMainAndBackup_DegradesToEmpty_ButFlagsDegraded()
    {
        var store = new PolicyStore(_dir);
        Assert.NotNull(store.AddOrUpdate(PolicyTargetKinds.Name, "chrome", PolicyModes.Protect, null, ""));
        var path = Path.Combine(_dir, "policies.json");
        File.WriteAllText(path, "{bad");
        File.WriteAllText(path + PolicyStore.BackupSuffix, "also bad");

        var degraded = new PolicyStore(_dir);
        Assert.True(degraded.LoadDegraded);
        Assert.False(degraded.RecoveredFromBackup);
        Assert.Empty(degraded.Rules());
        // 降级时保存新规则：不能把损坏主文件当备份；规则可写入
        Assert.NotNull(degraded.AddOrUpdate(PolicyTargetKinds.Name, "firefox", PolicyModes.Trim, null, ""));
        Assert.Single(degraded.Rules());
    }

    [Fact]
    public void MissingFile_IsNotDegraded()
    {
        var store = new PolicyStore(_dir);
        Assert.False(store.LoadDegraded);
        Assert.False(store.RecoveredFromBackup);
        Assert.Empty(store.Rules());
    }
}
