using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.99.0：影子租约（外部项目/策略应用观测）——构建观测、登记/超预算/清除事件、
/// 预算覆盖/优先级/建议、事件存储与实体 kind=shadow。
/// </summary>
public class ShadowLeaseTests : IDisposable
{
    private readonly string _dir;

    public ShadowLeaseTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "shadow-lease-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo P(int pid, string name, long wsMb = 100, string path = "")
        => new()
        {
            Pid = pid,
            Name = name,
            ExecutablePath = path,
            SignatureSubject = "",
            SignatureVerified = false,
            Memory = new MemoryMetrics
            {
                WorkingSetBytes = wsMb * 1048576L,
                PrivateBytes = wsMb * 1048576L,
                CpuPercent = 1.5
            }
        };

    private static ExternalProjectObservation Obs(string id, bool running = true,
        long? wsMb = 2048, long? gpuMb = 1024, double? memBudget = null, double? vramBudget = null,
        params int[] pids)
        => new()
        {
            Id = id,
            Name = id,
            Running = running,
            ProcessCount = pids.Length > 0 ? pids.Length : (running ? 1 : 0),
            WorkingSetBytes = wsMb is { } w ? w * 1048576L : null,
            PrivateBytes = wsMb is { } w2 ? w2 * 1048576L : null,
            GpuBytes = gpuMb is { } g ? g * 1048576L : null,
            CpuPercent = running ? 12.5 : null,
            MemoryBudgetMb = memBudget,
            VramBudgetMb = vramBudget,
            Pids = pids.ToList()
        };

    [Fact]
    public void BuildObservations_ExternalProjects_RuleOverridesBudgetAndPriority()
    {
        var obs = new[] { Obs("videoai", wsMb: 3072, pids: new[] { 100 }), Obs("stopped", running: false, pids: new[] { 101 }) };
        var specs = new[]
        {
            new ExternalProjectSpec { Id = "videoai", MemoryBudgetMb = 4096, Priority = 60 }
        };
        var rules = new[]
        {
            new PolicyRule { TargetKind = PolicyTargetKinds.Project, Target = "videoai", Mode = PolicyModes.Inherit, BudgetMb = 2048, Priority = 70 }
        };
        var list = ShadowLeaseManager.BuildObservations(obs, specs, rules, Array.Empty<ProcessInfo>(), null);
        var s = Assert.Single(list);
        Assert.Equal("project", s.Kind);
        Assert.Equal("videoai", s.Target);
        Assert.Equal(ResourceDomain.Project, s.Domain);
        Assert.Equal(2048, s.BudgetMb);
        Assert.Equal(70, s.Priority);
        Assert.Equal(3072 * 1048576L, s.WorkingSetBytes);
        Assert.Equal(1, s.ProcessCount);
    }

    [Fact]
    public void BuildObservations_PolicyApps_MatchRules_AndExcludeExternalProjectPids()
    {
        var procs = new[]
        {
            P(1, "weixin"), P(2, "weixin"), P(3, "chrome"), P(4, "weixin")
        };
        var obs = new[] { Obs("sometool", pids: new[] { 4 }) };   // pid 4 belongs to external project -> excluded
        var rules = new[]
        {
            new PolicyRule { TargetKind = PolicyTargetKinds.Name, Target = "weixin", Mode = PolicyModes.Inherit, BudgetMb = 512, Priority = 30 },
            new PolicyRule { TargetKind = PolicyTargetKinds.App, Target = "chrome", Mode = PolicyModes.Inherit, Priority = 65 },
            new PolicyRule { TargetKind = PolicyTargetKinds.Project, Target = "sometool", Mode = PolicyModes.Inherit, Priority = 10 }
        };
        var gpuMem = new GpuMemorySnapshot { ProcessDedicatedAvailable = true };
        gpuMem.ProcessDedicated[2] = 100L * 1048576L;
        var list = ShadowLeaseManager.BuildObservations(obs, null, rules, procs, gpuMem);
        var weixin = Assert.Single(list, x => x.Kind == "app" && x.Target == "weixin");
        Assert.Equal(ResourceDomain.ThirdParty, weixin.Domain);
        Assert.Equal(2, weixin.ProcessCount);               // pid 4 excluded (external project)
        Assert.Equal(512, weixin.BudgetMb);
        Assert.Equal(30, weixin.Priority);
        Assert.Equal(200L * 1048576L, weixin.WorkingSetBytes);
        Assert.Equal(100L * 1048576L, weixin.GpuBytes);

        var chrome = Assert.Single(list, x => x.Kind == "app" && x.Target == "chrome");
        Assert.Equal(65, chrome.Priority);
        Assert.Null(chrome.BudgetMb);
        Assert.Equal(1, chrome.ProcessCount);
    }

    [Fact]
    public void BuildObservations_SkipsStoppedProjectsAndUnmatchedRules()
    {
        var rules = new[]
        {
            new PolicyRule { TargetKind = PolicyTargetKinds.Name, Target = "notrunning", Mode = PolicyModes.Inherit, Priority = 40 }
        };
        var list = ShadowLeaseManager.BuildObservations(
            new[] { Obs("stopped", running: false) }, null, rules, new[] { P(1, "chrome") }, null);
        Assert.Empty(list);
    }

    [Fact]
    public void Observe_RegistersExceedsAndClears_WithEvents()
    {
        var store = new LeaseEventStore(_dir) { NodeId = "n" };
        var mgr = new ShadowLeaseManager { Events = store };
        var t0 = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);

        var registered = mgr.Observe(new[]
        {
            new ShadowObservation
            {
                Kind = "project", Target = "demo", Domain = ResourceDomain.Project, Project = "demo",
                BudgetMb = 1000, WorkingSetBytes = 500L * 1048576L, ProcessCount = 3, Priority = 40
            }
        }, t0);
        var ev0 = Assert.Single(registered);
        Assert.Equal(LeaseEventTypes.ShadowRegistered, ev0.Type);
        Assert.Equal("shadow", ev0.Entity.Kind);
        Assert.Equal("shadow-project-demo", ev0.Entity.Id);
        Assert.Equal("project", ev0.Domain);
        Assert.Equal(40, ev0.Priority);

        var s = mgr.FindById("shadow-project-demo")!;
        Assert.Equal("shadow-project-demo", s.Id);
        Assert.Equal(0.5, s.MemoryRatio);
        Assert.Equal(0.5, s.Ratio);
        Assert.False(s.OverBudget);
        Assert.Equal("ok", s.Advice);
        Assert.Equal(t0, s.FirstSeenUtc);

        // Same ratio range → no new events, FirstSeen preserved.
        var t1 = t0.AddSeconds(5);
        var quiet = mgr.Observe(new[]
        {
            new ShadowObservation
            {
                Kind = "project", Target = "demo", Domain = ResourceDomain.Project, Project = "demo",
                BudgetMb = 1000, WorkingSetBytes = 700L * 1048576L, ProcessCount = 3, Priority = 40
            }
        }, t1);
        Assert.Empty(quiet);
        var updated = mgr.FindById("shadow-project-demo")!;
        Assert.Equal(t0, updated.FirstSeenUtc);
        Assert.Equal(t1, updated.LastSeenUtc);

        // Cross over budget → shadow.exceeded once.
        var exceeded = mgr.Observe(new[]
        {
            new ShadowObservation
            {
                Kind = "project", Target = "demo", Domain = ResourceDomain.Project, Project = "demo",
                BudgetMb = 1000, WorkingSetBytes = 1200L * 1048576L, ProcessCount = 5, Priority = 40
            }
        }, t1.AddSeconds(5));
        var evOver = Assert.Single(exceeded);
        Assert.Equal(LeaseEventTypes.ShadowExceeded, evOver.Type);
        Assert.Equal("shadow-project-demo", evOver.Entity.Id);
        var hit = mgr.FindById("shadow-project-demo")!;
        Assert.True(hit.OverBudget);
        Assert.Equal(1.2, hit.Ratio);
        Assert.Equal("over-budget", hit.Advice);

        // Still over → no duplicate exceeded event.
        var stillOver = mgr.Observe(new[]
        {
            new ShadowObservation
            {
                Kind = "project", Target = "demo", Domain = ResourceDomain.Project, Project = "demo",
                BudgetMb = 1000, WorkingSetBytes = 1300L * 1048576L, ProcessCount = 5, Priority = 40
            }
        }, t1.AddSeconds(10));
        Assert.Empty(stillOver);

        // Disappears → shadow.cleared and list empty.
        var cleared = mgr.Observe(Array.Empty<ShadowObservation>(), t1.AddSeconds(15));
        var evClear = Assert.Single(cleared);
        Assert.Equal(LeaseEventTypes.ShadowCleared, evClear.Type);
        Assert.Equal("shadow-project-demo", evClear.Entity.Id);
        Assert.Empty(mgr.List());
        Assert.Null(mgr.FindById("shadow-project-demo"));

        var stored = store.Query(0, 50).Select(e => e.Type).ToArray();
        Assert.Equal(new[]
        {
            LeaseEventTypes.ShadowRegistered, LeaseEventTypes.ShadowExceeded, LeaseEventTypes.ShadowCleared
        }, stored);
        Assert.All(store.Query(0, 50), e => Assert.Equal("shadow", e.Entity.Kind));
    }

    [Fact]
    public void Observe_FirstRegistrationOverBudget_EmitsRegisteredAndExceeded()
    {
        var mgr = new ShadowLeaseManager();
        var events = mgr.Observe(new[]
        {
            new ShadowObservation
            {
                Kind = "app", Target = "chrome", Domain = ResourceDomain.ThirdParty,
                BudgetMb = 1024, WorkingSetBytes = 2048L * 1048576L, ProcessCount = 1, Priority = 50
            }
        }, DateTime.UtcNow);
        Assert.Equal(new[] { LeaseEventTypes.ShadowRegistered, LeaseEventTypes.ShadowExceeded },
            events.Select(e => e.Type).ToArray());
        var s = mgr.List().Single();
        Assert.Equal("shadow-app-chrome", s.Id);
        Assert.Equal(ResourceDomain.ThirdParty, s.Domain);
        Assert.True(s.OverBudget);
        Assert.Equal("over-budget", s.Advice);
    }

    [Fact]
    public void Observe_UnbudgetedShadow_IsNotOverBudget_AndSuggestsUnbudgeted()
    {
        var mgr = new ShadowLeaseManager();
        mgr.Observe(new[]
        {
            new ShadowObservation
            {
                Kind = "project", Target = "nobudget", Domain = ResourceDomain.Project,
                BudgetMb = null, WorkingSetBytes = 999L * 1048576L, ProcessCount = 1, Priority = 50
            }
        }, DateTime.UtcNow);
        var s = mgr.List().Single();
        Assert.Null(s.BudgetMb);
        Assert.Null(s.Ratio);
        Assert.False(s.OverBudget);
        Assert.Equal("unbudgeted", s.Advice);
    }

    [Fact]
    public void Observe_UsesGpuRatio_WhenVramBudgetSet()
    {
        var mgr = new ShadowLeaseManager();
        mgr.Observe(new[]
        {
            new ShadowObservation
            {
                Kind = "project", Target = "gpu-proj", Domain = ResourceDomain.Project,
                BudgetMb = 8192, WorkingSetBytes = 1024L * 1048576L,
                VramBudgetMb = 1024, GpuBytes = 2048L * 1048576L, ProcessCount = 1, Priority = 50
            }
        }, DateTime.UtcNow);
        var s = mgr.List().Single();
        Assert.Equal(0.125, s.MemoryRatio);
        Assert.Equal(2.0, s.GpuRatio);
        Assert.Equal(2.0, s.Ratio);
        Assert.True(s.OverBudget);
    }

    [Fact]
    public void List_OrdersOverBudgetFirst_ThenRatio()
    {
        var mgr = new ShadowLeaseManager();
        mgr.Observe(new[]
        {
            new ShadowObservation { Kind = "project", Target = "a", BudgetMb = 1000, WorkingSetBytes = 500L * 1048576L },
            new ShadowObservation { Kind = "project", Target = "b", BudgetMb = 1000, WorkingSetBytes = 1500L * 1048576L },
            new ShadowObservation { Kind = "project", Target = "c", BudgetMb = 1000, WorkingSetBytes = 900L * 1048576L }
        }, DateTime.UtcNow);
        Assert.Equal(new[] { "shadow-project-b", "shadow-project-c", "shadow-project-a" },
            mgr.List().Select(s => s.Id).ToArray());
    }
}
