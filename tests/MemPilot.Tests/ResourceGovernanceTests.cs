using MemPilot.Localization;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.100.0：三域资源治理（ResourceGovernance）、压力动作矩阵与统一规划器
/// （ResourcePolicyReliefPlanner）、应用身份扩展（QQ音乐/网易云等族）、策略拓展
/// （PressureAction/Source）、资源预检（build/apply）与 /api/resources、policy/resources CLI。
/// </summary>
public class ResourceGovernanceTests : IDisposable
{
    private readonly string _dir;

    public ResourceGovernanceTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "resource-v0100-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo P(int pid, string name, long wsMb, long privMb = 0,
        ProcessCategory cat = ProcessCategory.ThirdPartyApp, string path = "", bool system = false,
        bool service = false, WorkloadKind wl = WorkloadKind.Other, bool hasWindow = false,
        bool audio = false, bool prot = false, double cpu = 0)
        => new()
        {
            Pid = pid,
            Name = name,
            ExecutablePath = path,
            Category = cat,
            Workload = wl,
            IsSystemProcess = system,
            IsService = service,
            HasVisibleWindow = hasWindow,
            AudioActive = audio,
            IsProtected = prot,
            StartTime = DateTime.Now.AddMinutes(-60),
            Memory = new MemoryMetrics
            {
                WorkingSetBytes = wsMb * 1048576L,
                PrivateBytes = (privMb > 0 ? privMb : wsMb) * 1048576L,
                PrivateWorkingSetBytes = wsMb * 1048576L,
                CpuPercent = cpu
            }
        };

    [Fact]
    public void ResourceGovernance_SummarizesThreeDomainsAndObjects()
    {
        var procs = new List<ProcessInfo>
        {
            P(1, "System", 200, cat: ProcessCategory.SystemCritical, system: true),
            P(2, "QQMusic", 300, cat: ProcessCategory.ThirdPartyApp, path: @"C:\Apps\QQMusic\QQMusic.exe", cpu: 2.5),
            P(3, "app", 500, cat: ProcessCategory.ThirdPartyApp, path: @"D:\demo\app.exe", cpu: 5),
            P(4, "other", 100, cat: ProcessCategory.ThirdPartyApp)
        };
        var specs = new[]
        {
            new ExternalProjectSpec { Id = "demo", Name = "Demo", Root = @"D:\demo", MemoryBudgetMb = 400, Priority = 60 }
        };
        var rules = new[]
        {
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "qqmusic", Mode = PolicyModes.Inherit, Priority = 40 },
            new PolicyRule { TargetKind = PolicyTargetKinds.Project, Target = "demo", Mode = PolicyModes.Inherit, Priority = 70, BudgetMb = 1024 }
        };
        var leases = new[]
        {
            new LeaseInfo { Id = "L1", State = "active", Domain = ResourceDomain.ThirdParty },
            new LeaseInfo { Id = "L2", State = "active", Domain = ResourceDomain.Project, Project = "demo" },
            new LeaseInfo { Id = "L3", State = "active", Service = true, Domain = ResourceDomain.Project }
        };
        var mem = new SystemMemoryInfo
        {
            TotalPhysicalBytes = (long)(32.0 * 1073741824.0),
            AvailablePhysicalBytes = (long)(10.0 * 1073741824.0),
            TotalCommitLimitBytes = (long)(50.0 * 1073741824.0),
            TotalCommittedBytes = (long)(20.0 * 1073741824.0)
        };
        var now = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        var snap = ResourceGovernance.Build(procs, specs, rules, null, null, null, mem, leases,
            new[] { new ShadowLease { Id = "shadow-project-demo" } }, now, "node-x");

        Assert.Equal(1, snap.SchemaVersion);
        Assert.Equal("node-x", snap.NodeId);
        Assert.Equal(now, snap.CapturedUtc);
        Assert.Equal(4, snap.ProcessCount);
        Assert.Equal(32.0, snap.TotalPhysicalGb);
        Assert.Equal(10.0, snap.AvailablePhysicalGb);
        Assert.Equal(60.0, snap.CommitFreePct);
        Assert.Equal(1, snap.ShadowCount);
        Assert.Equal(3, snap.ActiveLeaseCount);
        Assert.Null(snap.TotalGpuBytes);   // 不可用不伪造 0

        Assert.Equal(3, snap.Domains.Count);
        Assert.Equal(new[] { ResourceDomain.System, ResourceDomain.ThirdParty, ResourceDomain.Project },
            snap.Domains.Select(d => d.Domain).ToArray());
        var sys = snap.Domains.Single(d => d.Domain == ResourceDomain.System);
        var third = snap.Domains.Single(d => d.Domain == ResourceDomain.ThirdParty);
        var proj = snap.Domains.Single(d => d.Domain == ResourceDomain.Project);
        Assert.Equal(1, sys.ProcessCount);
        Assert.Equal(200L * 1048576, sys.WorkingSetBytes);
        Assert.Equal(2, third.ProcessCount);          // QQMusic + other
        Assert.Equal((300L + 100L) * 1048576, third.WorkingSetBytes);
        Assert.Equal(1, proj.ProcessCount);
        Assert.Equal(500L * 1048576, proj.WorkingSetBytes);
        Assert.Equal(snap.TotalWorkingSetBytes,
            sys.WorkingSetBytes + third.WorkingSetBytes + proj.WorkingSetBytes);
        Assert.Equal(100.0, Math.Round(sys.WorkingSetPercent + third.WorkingSetPercent + proj.WorkingSetPercent, 0));
        Assert.Equal(1, third.ActiveLeaseCount);
        Assert.Equal(2, proj.ActiveLeaseCount);       // 两条 project 域租约（含 service）

        var demo = snap.TopObjects.Single(o => o.Key == "project:demo");
        Assert.Equal(ResourceDomain.Project, demo.Domain);
        Assert.Equal(70, demo.Priority);              // 项目规则优先于清单
        Assert.False(demo.OverBudget);                // 500 MB < 1024 MB
        Assert.Equal(1, demo.ActiveLeaseCount);       // L2 归属 demo；L3 service 无 project 不匹配

        var qq = snap.TopObjects.Single(o => o.Key == "app:qqmusic");
        Assert.Equal("QQ音乐 / QQ Music", qq.DisplayName);
        Assert.Equal(40, qq.Priority);
        Assert.False(qq.OverBudget);

        var sysObj = snap.TopObjects.Single(o => o.Key == "system:system");
        Assert.Equal(100, sysObj.Priority);
        Assert.Equal(ResourceDomain.System, sysObj.Domain);
        Assert.True(snap.TopObjects.Zip(snap.TopObjects.Skip(1)).All(x => x.First.WorkingSetBytes >= x.Second.WorkingSetBytes));
    }

    [Fact]
    public void ResourceGovernance_ComputesGpuAndOverBudget()
    {
        var procs = new List<ProcessInfo>
        {
            P(10, "QQMusic", 700, cat: ProcessCategory.ThirdPartyApp, path: @"C:\a\QQMusic.exe")
        };
        var gpu = new GpuMemorySnapshot { ProcessDedicatedAvailable = true };
        gpu.ProcessDedicated[10] = 1024L * 1048576L;
        var rules = new[]
        {
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "qqmusic", Mode = PolicyModes.Inherit, BudgetMb = 512 }
        };
        var snap = ResourceGovernance.Build(procs, null, rules, null, gpu);
        Assert.Equal(1024L * 1048576L, snap.TotalGpuBytes);
        var qq = snap.TopObjects.Single(o => o.Key == "app:qqmusic");
        Assert.True(qq.OverBudget);
        Assert.Equal(1024L * 1048576L, qq.GpuBytes);
    }

    // ================= 应用身份扩展 =================

    [Theory]
    [InlineData("QQMusic.exe", "qqmusic")]
    [InlineData("QQMusicService.exe", "qqmusic")]
    [InlineData("CloudMusic.exe", "netease_music")]
    [InlineData("cloudmusichelper.exe", "netease_music")]
    [InlineData("wemeet.exe", "wemeet")]
    [InlineData("douyin.exe", "douyin")]
    [InlineData("jianying.exe", "jianying")]
    [InlineData("bilibili.exe", "bilibili")]
    public void MultiProcessApps_CoversChineseMediaAndMeetingFamilies(string processName, string family)
    {
        Assert.True(MultiProcessApps.IsMember(processName));
        Assert.Equal(family, MultiProcessApps.FamilyOf(processName));
        var match = AppIdentityCatalog.Resolve(processName, null, DateTime.UtcNow);
        Assert.NotNull(match);
        Assert.Equal(family, match!.FamilyKey);
        Assert.Equal(AppIdentitySource.MultiProcess, match.Source);
    }

    [Fact]
    public void AppIdentityCatalog_DisplaysMediaFamiliesConsistently()
    {
        var qq = AppIdentityCatalog.Resolve("QQMusic.exe", null, DateTime.UtcNow)!;
        Assert.Equal("QQ音乐 / QQ Music", qq.DisplayName);
        var netease = AppIdentityCatalog.Resolve("CloudMusic.exe", null, DateTime.UtcNow)!;
        Assert.Equal("网易云音乐 / NetEase Cloud Music", netease.DisplayName);
        var dg = AppIdentityCatalog.Resolve("cloudmusic.exe", null, DateTime.UtcNow)!;
        Assert.Equal(netease.FamilyKey, dg.FamilyKey);   // DG/MultiProcess 归并到同一族，避免拆行
    }

    // ================= 策略 PressureAction / Source =================

    [Fact]
    public void PolicyStore_RoundTripsPressureActionAndSource()
    {
        var store = new PolicyStore(_dir);
        var r = store.AddOrUpdate(PolicyTargetKinds.App, "qqmusic", PolicyModes.Inherit, null, "n",
            null, 40, PolicyPressureActions.Suspend, PolicySources.Precheck);
        Assert.NotNull(r);
        Assert.Equal(PolicyPressureActions.Suspend, r!.PressureAction);
        Assert.Equal(PolicySources.Precheck, r.Source);
        var loaded = new PolicyStore(_dir).Rules().Single();
        Assert.Equal(PolicyPressureActions.Suspend, loaded.PressureAction);
        Assert.Equal(PolicySources.Precheck, loaded.Source);

        // 更新模式但省略 pressureAction/source → 保留原值
        var updated = store.AddOrUpdate(PolicyTargetKinds.App, "qqmusic", PolicyModes.Trim, null, "n");
        Assert.Equal(PolicyModes.Trim, updated!.Mode);
        Assert.Equal(PolicyPressureActions.Suspend, updated.PressureAction);
        Assert.Equal(PolicySources.Precheck, updated.Source);
        Assert.Equal(40, updated.Priority);
    }

    [Fact]
    public void PolicyStore_RejectsUnknownPressureAction_AndDefaultsOnLoad()
    {
        var store = new PolicyStore(_dir);
        Assert.Null(store.AddOrUpdate(PolicyTargetKinds.App, "x", PolicyModes.Inherit, null, "",
            null, null, "bogus", PolicySources.Manual));
        Assert.Empty(store.Rules());

        // 旧文件（无 PressureAction/Source 字段）→ 默认 inherit/manual
        File.WriteAllText(Path.Combine(_dir, "policies.json"),
            """{"SchemaVersion":1,"Rules":[{"TargetKind":"name","Target":"foo","Mode":"allow"}]}""");
        var old = new PolicyStore(_dir).Rules().Single();
        Assert.Equal(PolicyPressureActions.Inherit, old.PressureAction);
        Assert.Equal(PolicySources.Manual, old.Source);

        // 空白压力动作规范化回落 inherit（不是 none）
        var blank = store.Upsert(new PolicyRule
        {
            TargetKind = PolicyTargetKinds.Name, Target = "bar", Mode = PolicyModes.Allow, PressureAction = ""
        });
        Assert.NotNull(blank);
        Assert.Equal(PolicyPressureActions.Inherit, blank!.PressureAction);
    }

    [Fact]
    public void PressureActionCapabilityMatrix()
    {
        Assert.True(PolicyPressureActions.AllowsTrim(PolicyPressureActions.Inherit));
        Assert.True(PolicyPressureActions.AllowsSuspend(PolicyPressureActions.Inherit));
        Assert.False(PolicyPressureActions.AllowsClose(PolicyPressureActions.Inherit));

        Assert.False(PolicyPressureActions.AllowsTrim(PolicyPressureActions.None));
        Assert.False(PolicyPressureActions.AllowsSuspend(PolicyPressureActions.None));
        Assert.False(PolicyPressureActions.AllowsClose(PolicyPressureActions.None));

        Assert.True(PolicyPressureActions.AllowsTrim(PolicyPressureActions.Trim));
        Assert.False(PolicyPressureActions.AllowsSuspend(PolicyPressureActions.Trim));

        Assert.True(PolicyPressureActions.AllowsTrim(PolicyPressureActions.Suspend));
        Assert.True(PolicyPressureActions.AllowsSuspend(PolicyPressureActions.Suspend));
        Assert.False(PolicyPressureActions.AllowsClose(PolicyPressureActions.Suspend));

        Assert.True(PolicyPressureActions.AllowsTrim(PolicyPressureActions.Close));
        Assert.True(PolicyPressureActions.AllowsSuspend(PolicyPressureActions.Close));
        Assert.True(PolicyPressureActions.AllowsClose(PolicyPressureActions.Close));

        foreach (var a in PolicyPressureActions.All)
        {
            Assert.True(PolicyPressureActions.IsValid(a));
            Assert.NotEmpty(UiStrings.Get(PolicyPressureActions.TextKey(a)));
        }
        Assert.False(PolicyPressureActions.IsValid("bogus"));
    }

    [Fact]
    public void DisposalGuard_EnforcesPressureActionMatrix_OnAutomaticPaths()
    {
        var ctx = new DisposalContext
        {
            ForegroundPid = 0,
            AudioPids = new HashSet<int>(),
            Whitelist = Array.Empty<string>(),
            MinAgeSeconds = 0,
            Now = DateTime.Now
        };
        var none = P(10, "app", 100);
        none.PolicyPressureAction = PolicyPressureActions.None;
        Assert.Equal(DisposalReject.Policy, DisposalGuard.Check(none, DisposalKind.L1Trim, ctx).Reason);
        Assert.Equal(DisposalReject.Policy, DisposalGuard.Check(none, DisposalKind.L2Suspend, ctx).Reason);

        var trim = P(11, "app", 100);
        trim.PolicyPressureAction = PolicyPressureActions.Trim;
        Assert.True(DisposalGuard.Check(trim, DisposalKind.L1Trim, ctx).Allowed);
        Assert.Equal(DisposalReject.Policy, DisposalGuard.Check(trim, DisposalKind.L2Suspend, ctx).Reason);

        var suspend = P(12, "app", 100);
        suspend.PolicyPressureAction = PolicyPressureActions.Suspend;
        Assert.True(DisposalGuard.Check(suspend, DisposalKind.L2Suspend, ctx).Allowed);
        Assert.Equal(DisposalReject.Policy, DisposalGuard.Check(suspend, DisposalKind.L3Close, ctx).Reason);

        var close = P(13, "app", 100);
        close.PolicyPressureAction = PolicyPressureActions.Close;
        Assert.True(DisposalGuard.Check(close, DisposalKind.L3Close, ctx).Allowed);
    }

    // ================= 统一压力规划器 =================

    [Fact]
    public void Planner_DefaultExclusions_SystemUnknownProtectedForegroundLeaseRootAudioProxy()
    {
        var rules = Array.Empty<PolicyRule>();
        var sys = P(1, "svchost", 100, cat: ProcessCategory.SystemService, system: true);
        var unknown = P(2, "mystery", 100, cat: ProcessCategory.Unknown);
        var prot = P(3, "prot", 100, prot: true);
        var fg = P(4, "fg", 100);
        var leaseRoot = P(5, "task", 100);
        var audio = P(6, "music", 100, audio: true);
        var proxy = P(7, "clash", 100);
        var normal = P(8, "normal", 100);

        Assert.True(ResourcePolicyReliefPlanner.Resolve(sys, rules).DefaultExcluded);
        Assert.Equal("system-domain", ResourcePolicyReliefPlanner.Resolve(sys, rules).ExcludedReason);
        Assert.Equal("unknown", ResourcePolicyReliefPlanner.Resolve(unknown, rules).ExcludedReason);
        Assert.Equal("protected", ResourcePolicyReliefPlanner.Resolve(prot, rules).ExcludedReason);
        Assert.Equal("foreground", ResourcePolicyReliefPlanner.Resolve(fg, rules, foregroundPid: 4).ExcludedReason);
        Assert.Equal("lease-root", ResourcePolicyReliefPlanner.Resolve(leaseRoot, rules,
            leaseExcludedPids: new HashSet<int> { 5 }).ExcludedReason);
        Assert.Equal("audio", ResourcePolicyReliefPlanner.Resolve(audio, rules).ExcludedReason);
        var proxyD = ResourcePolicyReliefPlanner.Resolve(proxy, rules);
        Assert.False(proxyD.DefaultExcluded);
        Assert.True(proxyD.ProxyExcluded);
        Assert.False(proxyD.AllowTrim);
        Assert.False(proxyD.AllowSuspend);
        Assert.False(proxyD.AllowClose);

        var normalD = ResourcePolicyReliefPlanner.Resolve(normal, rules);
        Assert.False(normalD.DefaultExcluded);
        Assert.Equal(PolicyPressureActions.Inherit, normalD.Action);
        Assert.True(normalD.AllowTrim);
        Assert.True(normalD.AllowSuspend);
        Assert.False(normalD.AllowClose);   // L3 需显式 close 或 legacy 开关
        Assert.True(ResourcePolicyReliefPlanner.Resolve(normal, rules, legacyCloseEnabled: true).AllowClose);
    }

    [Fact]
    public void Planner_RuleActionsAndPriority_AppOverProject()
    {
        var procs = new List<ProcessInfo>
        {
            P(10, "chrome", 100),
            P(11, "app", 100, path: @"D:\proj\app.exe"),
            P(13, "shared", 100, path: @"D:\proj\shared.exe")
        };
        var rules = new[]
        {
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "chrome", Mode = PolicyModes.Inherit,
                Priority = 70, PressureAction = PolicyPressureActions.Suspend },
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "shared", Mode = PolicyModes.Inherit,
                Priority = 80, PressureAction = PolicyPressureActions.Suspend },
            new PolicyRule { TargetKind = PolicyTargetKinds.Project, Target = "proj", Mode = PolicyModes.Inherit,
                Priority = 30, PressureAction = PolicyPressureActions.None }
        };
        var map = new Dictionary<int, string> { [11] = "proj", [13] = "proj" };
        var chrome = ResourcePolicyReliefPlanner.Resolve(procs[0], rules, map);
        Assert.Equal("third_party", chrome.Domain);
        Assert.Equal(PolicyPressureActions.Suspend, chrome.Action);
        Assert.True(chrome.ExplicitAction);
        Assert.Equal(70, chrome.Priority);
        Assert.True(chrome.AllowTrim);
        Assert.True(chrome.AllowSuspend);
        Assert.False(chrome.AllowClose);

        var proj = ResourcePolicyReliefPlanner.Resolve(procs[1], rules, map);
        Assert.Equal("project", proj.Domain);
        Assert.Equal(PolicyPressureActions.None, proj.Action);
        Assert.Equal(30, proj.Priority);
        Assert.False(proj.AllowTrim);
        Assert.False(proj.AllowSuspend);

        // 同进程同时命中 app 与 project 规则：app 动作/优先级覆盖 project
        var shared = ResourcePolicyReliefPlanner.Resolve(procs[2], rules, map);
        Assert.Equal("project", shared.Domain);
        Assert.Equal(PolicyPressureActions.Suspend, shared.Action);
        Assert.Equal(80, shared.Priority);
        Assert.Equal("app", shared.SourceKind);
        Assert.True(shared.AllowSuspend);
        Assert.False(shared.AllowClose);

        // 系统域即使有显式规则也不越过默认排除
        var sysProc = P(12, "svchost", 100, cat: ProcessCategory.SystemService, system: true);
        var sysRule = new[] { new PolicyRule { TargetKind = PolicyTargetKinds.Name, Target = "svchost",
            Mode = PolicyModes.Inherit, PressureAction = PolicyPressureActions.Close } };
        var sysD = ResourcePolicyReliefPlanner.Resolve(sysProc, sysRule);
        Assert.True(sysD.DefaultExcluded);
        Assert.False(sysD.AllowTrim);
        Assert.False(sysD.AllowSuspend);
        Assert.False(sysD.AllowClose);
    }

    [Fact]
    public void LeaseHardPlanner_UsesUnifiedPlanner_NoneAndTrimExcluded_SuspendAndCloseAllowed()
    {
        var now = DateTime.Now;
        var procs = new List<ProcessInfo>
        {
            P(1, "noneapp", 300),
            P(2, "trimapp", 300),
            P(3, "suspendapp", 300),
            P(4, "closeapp", 300)
        };
        var rules = new[]
        {
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "noneapp", Mode = PolicyModes.Inherit, PressureAction = PolicyPressureActions.None },
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "trimapp", Mode = PolicyModes.Inherit, PressureAction = PolicyPressureActions.Trim },
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "suspendapp", Mode = PolicyModes.Inherit, PressureAction = PolicyPressureActions.Suspend },
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "closeapp", Mode = PolicyModes.Inherit, PressureAction = PolicyPressureActions.Close }
        };
        var picked = LeaseHardPlanner.PickSuspendCandidates(procs, 0, new HashSet<int>(), now,
            pressureRules: rules);
        Assert.Equal(new[] { "closeapp", "suspendapp" }, picked.Select(p => p.Name).OrderBy(x => x).ToArray());
    }

    // ================= 预检 =================

    [Fact]
    public void ResourcePrecheck_BuildsSuggestions_AndApplyDoesNotOverwriteExisting()
    {
        var procs = new List<ProcessInfo>
        {
            P(1, "QQMusic", 300, path: @"C:\a\QQMusic.exe"),
            P(2, "qq", 50, cat: ProcessCategory.BackgroundService, path: @"C:\a\qq.exe"),
            P(3, "svchost", 100, cat: ProcessCategory.SystemService, system: true),
            P(4, "app", 200, path: @"D:\demo\app.exe")
        };
        var specs = new[]
        {
            new ExternalProjectSpec { Id = "demo", Name = "Demo", Root = @"D:\demo", Kind = "service", MemoryBudgetMb = 1024 },
            new ExternalProjectSpec { Id = "job1", Name = "Job One", Kind = "job" }
        };
        var existing = new PolicyRule
        {
            TargetKind = PolicyTargetKinds.Project, Target = "demo", Mode = PolicyModes.Allow,
            Priority = 90, BudgetMb = 2048, Note = "manual", Source = PolicySources.Manual
        };
        var report = ResourcePrecheck.Build(procs, specs, null, new[] { existing }, DateTime.UtcNow);
        Assert.True(report.AddCount >= 3);
        Assert.Equal(1, report.KeepCount);

        var demo = report.Suggestions.Single(s => s.Kind == "project" && s.Target == "demo");
        Assert.Equal("keep", demo.Action);
        Assert.Equal("existing-rule", demo.ReasonCode);
        Assert.Equal(90, demo.SuggestedPriority);

        var job = report.Suggestions.Single(s => s.Kind == "project" && s.Target == "job1");
        Assert.Equal("add", job.Action);
        Assert.Equal("project-job", job.ReasonCode);
        Assert.Equal(50, job.SuggestedPriority);
        Assert.Equal(PolicyPressureActions.Inherit, job.SuggestedPressureAction);

        var music = report.Suggestions.Single(s => s.Kind == "app" && s.Target == "qqmusic");
        Assert.Equal("add", music.Action);
        Assert.Equal(40, music.SuggestedPriority);
        Assert.Equal(ResourceDomain.ThirdParty, music.Domain);
        Assert.Equal("app-family", music.ReasonCode);

        var bg = report.Suggestions.Single(s => s.Kind == "app" && s.Target == "qq");
        Assert.Equal(30, bg.SuggestedPriority);
        Assert.Equal(PolicyPressureActions.Trim, bg.SuggestedPressureAction);
        Assert.Equal("app-background", bg.ReasonCode);

        Assert.DoesNotContain(report.Suggestions, s => s.Kind == "app" && s.Target.Contains("svchost", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(report.Suggestions, s => s.Kind == "project" && s.Target == "system");

        // Apply：只新增，不覆盖既有规则
        var store = new PolicyStore(_dir);
        store.Upsert(existing);
        int applied = ResourcePrecheck.Apply(store, report);
        Assert.Equal(report.AddCount, applied);
        var rules = store.Rules();
        var demoAfter = rules.Single(r => r.TargetKind == PolicyTargetKinds.Project && r.Target == "demo");
        Assert.Equal(PolicyModes.Allow, demoAfter.Mode);
        Assert.Equal(90, demoAfter.Priority);
        Assert.Equal(2048, demoAfter.BudgetMb);
        Assert.Equal("manual", demoAfter.Note);
        Assert.Equal(PolicySources.Manual, demoAfter.Source);

        var jobRule = rules.Single(r => r.TargetKind == PolicyTargetKinds.Project && r.Target == "job1");
        Assert.Equal(PolicyModes.Inherit, jobRule.Mode);
        Assert.Equal(50, jobRule.Priority);
        Assert.Equal(PolicyPressureActions.Inherit, jobRule.PressureAction);
        Assert.Equal(PolicySources.Precheck, jobRule.Source);

        var qqRule = rules.Single(r => r.TargetKind == PolicyTargetKinds.App && r.Target == "qq");
        Assert.Equal(30, qqRule.Priority);
        Assert.Equal(PolicyPressureActions.Trim, qqRule.PressureAction);
        Assert.Equal(PolicySources.Precheck, qqRule.Source);

        // 再 apply 幂等（全部变 keep → 0 新增）
        var report2 = ResourcePrecheck.Build(procs, specs, null, store.Rules(), DateTime.UtcNow);
        Assert.Equal(0, report2.AddCount);
        Assert.Equal(0, ResourcePrecheck.Apply(store, report2));
    }

    // ================= CLI =================

    [Fact]
    public void PolicyCli_SetListAndPreserve()
    {
        using var out1 = new StringWriter();
        using var err1 = new StringWriter();
        Assert.Equal(0, PriorityCliBridge(out1, err1,
            "policy", "set", "project", "videoai", "--mode", "allow", "--priority", "70",
            "--pressure-action", "suspend", "--source", "precheck", "--budget-mb", "2048",
            "--note", "hello", "--data-dir", _dir));
        Assert.Contains("policy set: project videoai mode=allow priority=70 pressureAction=suspend source=precheck", out1.ToString());
        var rule = new PolicyStore(_dir).Rules().Single();
        Assert.Equal(70, rule.Priority);
        Assert.Equal(PolicyPressureActions.Suspend, rule.PressureAction);
        Assert.Equal(PolicySources.Precheck, rule.Source);
        Assert.Equal(2048, rule.BudgetMb);
        Assert.Equal("hello", rule.Note);

        // 只改 priority，保留其它字段
        out1.GetStringBuilder().Clear();
        Assert.Equal(0, PriorityCliBridge(out1, err1,
            "policy", "set", "project", "videoai", "--priority", "20", "--data-dir", _dir));
        var after = new PolicyStore(_dir).Rules().Single();
        Assert.Equal(20, after.Priority);
        Assert.Equal(PolicyModes.Allow, after.Mode);
        Assert.Equal(PolicyPressureActions.Suspend, after.PressureAction);
        Assert.Equal(PolicySources.Precheck, after.Source);
        Assert.Equal(2048, after.BudgetMb);
        Assert.Equal("hello", after.Note);

        // 清空预算
        Assert.Equal(0, PriorityCliBridge(out1, err1,
            "policy", "set", "project", "videoai", "--budget-mb", "0", "--data-dir", _dir));
        Assert.Null(new PolicyStore(_dir).Rules().Single().BudgetMb);

        // 新增 app 规则
        Assert.Equal(0, PriorityCliBridge(out1, err1,
            "policy", "set", "app", "QQMusic.exe", "--priority", "40", "--data-dir", _dir));
        var appRule = new PolicyStore(_dir).Rules().Single(r => r.TargetKind == PolicyTargetKinds.App);
        Assert.Equal("QQMusic", appRule.Target);
        Assert.Equal(PolicyModes.Inherit, appRule.Mode);
        Assert.Equal(40, appRule.Priority);

        // list --json
        out1.GetStringBuilder().Clear();
        Assert.Equal(0, PriorityCliBridge(out1, err1, "policy", "list", "--json", "--data-dir", _dir));
        using var doc = System.Text.Json.JsonDocument.Parse(out1.ToString());
        Assert.Equal(2, doc.RootElement.GetArrayLength());

        // bad args
        Assert.Equal(2, PriorityCliBridge(out1, err1, "policy", "set", "bogus", "x", "--data-dir", _dir));
        Assert.Equal(2, PriorityCliBridge(out1, err1, "policy", "set", "project", "x", "--pressure-action", "bogus", "--data-dir", _dir));
        Assert.Equal(2, PriorityCliBridge(out1, err1, "policy", "set", "project", "x", "--mode", "bogus", "--data-dir", _dir));
        Assert.Equal(2, PriorityCliBridge(out1, err1, "policy", "set", "project", "x", "--priority", "101", "--data-dir", _dir));
    }

    private static int PriorityCliBridge(TextWriter stdout, TextWriter stderr, params string[] args)
        => MemPilot.App.Cli.PolicyCommand.RunWithIO(args, stdout, stderr);

    [Fact]
    public void ResourcesCli_PrecheckJsonApplyAndReadOnlyDefault()
    {
        var procs = new List<ProcessInfo>
        {
            P(1, "QQMusic", 300, path: @"C:\a\QQMusic.exe"),
            P(2, "app", 200, path: @"D:\demo\app.exe")
        };
        var specs = new[]
        {
            new ExternalProjectSpec { Id = "demo", Name = "Demo", Root = @"D:\demo", Kind = "service", MemoryBudgetMb = 1024 }
        };
        MemPilot.App.Cli.ResourcesCommand.PrecheckInput Collector(string? _, string? __)
            => new() { Procs = procs, Specs = specs, SourcePath = "memory", SourceOk = true };

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        // 默认只读：不创建 policies.json
        int code = MemPilot.App.Cli.ResourcesCommand.RunWithIO(
            new[] { "resources", "precheck", "--json", "--data-dir", _dir }, stdout, stderr, Collector);
        Assert.Equal(0, code);
        Assert.False(File.Exists(Path.Combine(_dir, "policies.json")));
        using (var doc = System.Text.Json.JsonDocument.Parse(stdout.ToString()))
        {
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.True(root.GetProperty("addCount").GetInt32() >= 2);
            Assert.True(root.GetProperty("keepCount").GetInt32() == 0);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, root.GetProperty("applied").ValueKind);
            var suggestions = root.GetProperty("suggestions");
            var demo = suggestions.EnumerateArray().Single(e => e.GetProperty("kind").GetString() == "project"
                                                                 && e.GetProperty("target").GetString() == "demo");
            Assert.Equal(60, demo.GetProperty("suggestedPriority").GetInt32());
            Assert.Equal("project-service", demo.GetProperty("reasonCode").GetString());
        }

        // --apply 写 policies.json（只新增）
        stdout.GetStringBuilder().Clear();
        int code2 = MemPilot.App.Cli.ResourcesCommand.RunWithIO(
            new[] { "resources", "precheck", "--json", "--apply", "--data-dir", _dir }, stdout, stderr, Collector);
        Assert.Equal(0, code2);
        Assert.True(File.Exists(Path.Combine(_dir, "policies.json")));
        using (var doc = System.Text.Json.JsonDocument.Parse(stdout.ToString()))
            Assert.Equal(2, doc.RootElement.GetProperty("applied").GetInt32());
        var saved = new PolicyStore(_dir).Rules();
        Assert.Equal(2, saved.Count);
        Assert.All(saved, r => Assert.Equal(PolicySources.Precheck, r.Source));
        Assert.Contains(saved, r => r.TargetKind == PolicyTargetKinds.Project && r.Target == "demo" && r.Priority == 60);
        Assert.Contains(saved, r => r.TargetKind == PolicyTargetKinds.App && r.Target == "qqmusic" && r.Priority == 40);

        // 再次 apply → 0
        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, MemPilot.App.Cli.ResourcesCommand.RunWithIO(
            new[] { "resources", "precheck", "--json", "--apply", "--data-dir", _dir }, stdout, stderr, Collector));
        using (var doc = System.Text.Json.JsonDocument.Parse(stdout.ToString()))
            Assert.Equal(0, doc.RootElement.GetProperty("applied").GetInt32());

        // 文本输出
        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, MemPilot.App.Cli.ResourcesCommand.RunWithIO(
            new[] { "resources", "precheck", "--data-dir", _dir }, stdout, stderr, Collector));
        Assert.Contains("resources precheck:", stdout.ToString());
        Assert.Contains("keep", stdout.ToString());

        // 坏参数
        Assert.Equal(2, MemPilot.App.Cli.ResourcesCommand.RunWithIO(
            new[] { "resources", "nope" }, stdout, stderr, Collector));
        Assert.Equal(2, MemPilot.App.Cli.ResourcesCommand.RunWithIO(
            new[] { "resources", "precheck", "--bogus" }, stdout, stderr, Collector));
    }

    // v0.106.0（D31）：自有项目默认排除——注释承诺了但旧实现没做，显式 close 也不得越过。
    [Fact]
    public void Planner_OwnProject_DefaultExcluded_EvenWithExplicitCloseRule()
    {
        var own = P(9, "myproj", 100, path: @"D:\proj\myproj.exe");
        own.IsOwnProject = true;
        var rules = new[]
        {
            new PolicyRule
            {
                TargetKind = PolicyTargetKinds.Path, Target = @"D:\proj\myproj.exe",
                Mode = PolicyModes.Allow, PressureAction = PolicyPressureActions.Close
            }
        };
        var d = ResourcePolicyReliefPlanner.Resolve(own, rules);
        Assert.True(d.DefaultExcluded);
        Assert.Equal("own-project", d.ExcludedReason);
        Assert.False(d.AllowTrim);
        Assert.False(d.AllowSuspend);
        Assert.False(d.AllowClose);
    }
}
