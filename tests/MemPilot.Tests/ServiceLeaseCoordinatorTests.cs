using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.99.0：服务自动附着协调器——按导出端口找监听 pid 建 Service=true 租约、
/// 去重、进程变化/项目失活/数据源不可用时释放、规则预算与优先级生效。
/// </summary>
public class ServiceLeaseCoordinatorTests : IDisposable
{
    private readonly string _dir;

    public ServiceLeaseCoordinatorTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "svc-lease-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo P(int pid, string name = "node", DateTime? start = null)
        => new() { Pid = pid, Name = name, StartTime = start ?? DateTime.Now.AddMinutes(-30) };

    private static ExternalProjectSpec Spec(string id = "alpha", bool attach = true, int budgetMb = 2048, int? priority = 65, params int[] ports)
        => new()
        {
            Id = id,
            Name = id,
            MemoryBudgetMb = budgetMb,
            Priority = priority,
            ServiceAttach = attach,
            Ports = ports.Length > 0 ? ports.ToList() : new List<int> { 8080 }
        };

    private static ExternalProjectObservation Obs(string id = "alpha", bool running = true, params int[] pids)
        => new()
        {
            Id = id, Name = id, Running = running,
            ProcessCount = pids.Length, Pids = pids.ToList()
        };

    private static Dictionary<int, HashSet<int>> Listening(int port, int pid)
        => new() { [port] = new HashSet<int> { pid } };

    [Fact]
    public void Sync_AttachesServiceLease_ByPort_AndDeduplicates()
    {
        var events = new LeaseEventStore(_dir) { NodeId = "n" };
        var manager = new LeaseManager { Events = events };
        manager.RequesterAlive = (_, _) => true;
        var coord = new ServiceLeaseCoordinator(manager);
        var now = DateTime.UtcNow;
        var specs = new[] { Spec() };
        var obs = new[] { Obs(pids: new[] { 42 }) };
        var procs = new[] { P(42) };
        var listening = Listening(8080, 42);

        coord.Sync(specs, obs, listening, procs, Array.Empty<PolicyRule>(), () => 8.0, now);

        Assert.True(coord.Tracked.TryGetValue("alpha", out var leaseId));
        var lease = manager.FindById(leaseId!)!;
        Assert.Equal("active", lease.State);
        Assert.True(lease.Service);
        Assert.True(lease.AutoRenew);
        Assert.Equal("alpha", lease.Project);
        Assert.Equal(ResourceDomain.Project, lease.Domain);
        Assert.Equal(42, lease.RequesterPid);
        Assert.Equal("service:alpha", lease.Requester);
        Assert.Equal(65, lease.Priority);
        Assert.Equal(2.0, lease.TargetAvailableGb);
        Assert.Equal("observe-only", lease.Relief!.Action);
        Assert.Equal("service-attach", lease.Relief.ObserveReason);
        Assert.Null(lease.Budget);   // 不计任务预算

        // Dedupe: same root, same project → no second lease.
        coord.Sync(specs, obs, listening, procs, Array.Empty<PolicyRule>(), () => 8.0, now.AddSeconds(2));
        Assert.Single(manager.List(now.AddSeconds(3)));
        Assert.Equal(leaseId, coord.Tracked["alpha"]);
    }

    [Fact]
    public void Sync_ReleasesOldLease_WhenListeningPidChanges()
    {
        var manager = new LeaseManager();
        manager.RequesterAlive = (_, _) => true;
        var coord = new ServiceLeaseCoordinator(manager);
        var now = DateTime.UtcNow;
        var specs = new[] { Spec() };

        coord.Sync(specs, new[] { Obs(pids: new[] { 42 }) }, Listening(8080, 42),
            new[] { P(42) }, Array.Empty<PolicyRule>(), () => 8.0, now);
        var firstId = coord.Tracked["alpha"];

        // New process owns the port (restart).
        var procs = new[] { P(43) };
        coord.Sync(specs, new[] { Obs(pids: new[] { 43 }) }, Listening(8080, 43),
            procs, Array.Empty<PolicyRule>(), () => 8.0, now.AddSeconds(5));

        Assert.Null(manager.FindById(firstId));
        var secondId = coord.Tracked["alpha"];
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(43, manager.FindById(secondId)!.RequesterPid);
    }

    [Fact]
    public void Sync_Releases_WhenProjectStopsOrAttachDisabled_AndClearReleasesAll()
    {
        var manager = new LeaseManager();
        manager.RequesterAlive = (_, _) => true;
        var coord = new ServiceLeaseCoordinator(manager);
        var now = DateTime.UtcNow;
        var specs = new[] { Spec("alpha"), Spec("beta", ports: new[] { 8081 }) };
        var obs = new[] { Obs("alpha", pids: new[] { 42 }), Obs("beta", pids: new[] { 43 }) };
        var listening = new Dictionary<int, HashSet<int>>
        {
            [8080] = new HashSet<int> { 42 },
            [8081] = new HashSet<int> { 43 }
        };
        var procs = new[] { P(42), P(43) };

        coord.Sync(specs, obs, listening, procs, Array.Empty<PolicyRule>(), () => 8.0, now);
        Assert.Equal(2, coord.Tracked.Count);

        // alpha stopped → released; beta still active.
        coord.Sync(specs, new[] { Obs("alpha", running: false), Obs("beta", pids: new[] { 43 }) },
            listening, procs, Array.Empty<PolicyRule>(), () => 8.0, now.AddSeconds(2));
        Assert.False(coord.Tracked.ContainsKey("alpha"));
        Assert.True(coord.Tracked.ContainsKey("beta"));

        // attach disabled on beta → released.
        var specs2 = new[] { Spec("beta", attach: false, ports: new[] { 8081 }) };
        coord.Sync(specs2, new[] { Obs("beta", pids: new[] { 43 }) }, listening, procs,
            Array.Empty<PolicyRule>(), () => 8.0, now.AddSeconds(4));
        Assert.Empty(coord.Tracked);
        Assert.Empty(manager.List(now.AddSeconds(5)));

        // Re-attach both (specs still enabled) then Clear releases all.
        coord.Sync(specs, obs, listening, procs, Array.Empty<PolicyRule>(), () => 8.0, now.AddSeconds(6));
        Assert.Equal(2, coord.Tracked.Count);
        coord.Clear(now.AddSeconds(7));
        Assert.Empty(coord.Tracked);
        Assert.Empty(manager.List(now.AddSeconds(8)));
    }

    [Fact]
    public void Sync_ProjectPolicyRule_OverridesBudgetAndPriority()
    {
        var manager = new LeaseManager();
        manager.RequesterAlive = (_, _) => true;
        var coord = new ServiceLeaseCoordinator(manager);
        var rules = new[]
        {
            new PolicyRule
            {
                TargetKind = PolicyTargetKinds.Project, Target = "alpha", Mode = PolicyModes.Inherit,
                BudgetMb = 4096, Priority = 20
            }
        };
        var now = DateTime.UtcNow;
        coord.Sync(new[] { Spec(budgetMb: 2048, priority: 90) }, new[] { Obs(pids: new[] { 42 }) },
            Listening(8080, 42), new[] { P(42) }, rules, () => 8.0, now);
        var lease = manager.FindById(coord.Tracked["alpha"])!;
        Assert.Equal(20, lease.Priority);
        Assert.Equal(4.0, lease.TargetAvailableGb);   // 4096 MB
    }

    [Fact]
    public void Sync_NoListeningPid_DoesNotAttach()
    {
        var manager = new LeaseManager();
        var coord = new ServiceLeaseCoordinator(manager);
        coord.Sync(new[] { Spec() }, new[] { Obs(pids: new[] { 42 }) },
            new Dictionary<int, HashSet<int>>(), new[] { P(42) }, Array.Empty<PolicyRule>(),
            () => 8.0, DateTime.UtcNow);
        Assert.Empty(coord.Tracked);
        Assert.Empty(manager.List(DateTime.UtcNow));
    }

    // v0.106.0（D34）：无项目观测 PID 时不得回退到任意监听该端口的进程。
    [Fact]
    public void Sync_WithoutObservedPids_DoesNotAttach_EvenIfPortIsListening()
    {
        var manager = new LeaseManager();
        manager.RequesterAlive = (_, _) => true;
        var coord = new ServiceLeaseCoordinator(manager);
        coord.Sync(new[] { Spec() }, new[] { Obs(pids: Array.Empty<int>()) }, Listening(8080, 42),
            new[] { P(42) }, Array.Empty<PolicyRule>(), () => 8.0, DateTime.UtcNow);
        Assert.Empty(coord.Tracked);
        Assert.Empty(manager.List(DateTime.UtcNow));
    }

    // v0.106.0（D34）：端口监听 PID 不在项目观测 PID 集合内（被无关进程占用）→ 不附着。
    [Fact]
    public void Sync_ListeningPidOutsideObservedPids_DoesNotAttach()
    {
        var manager = new LeaseManager();
        manager.RequesterAlive = (_, _) => true;
        var coord = new ServiceLeaseCoordinator(manager);
        coord.Sync(new[] { Spec() }, new[] { Obs(pids: new[] { 99 }) }, Listening(8080, 42),
            new[] { P(42), P(99) }, Array.Empty<PolicyRule>(), () => 8.0, DateTime.UtcNow);
        Assert.Empty(coord.Tracked);
        Assert.Empty(manager.List(DateTime.UtcNow));
    }

    // v0.106.0（D34）：监听者启动时间不可验证（MinValue）→ fail-closed 不附着。
    [Fact]
    public void Sync_UnverifiedStartTime_DoesNotAttach()
    {
        var manager = new LeaseManager();
        manager.RequesterAlive = (_, _) => true;
        var coord = new ServiceLeaseCoordinator(manager);
        var proc = P(42, start: DateTime.MinValue);
        coord.Sync(new[] { Spec() }, new[] { Obs(pids: new[] { 42 }) }, Listening(8080, 42),
            new[] { proc }, Array.Empty<PolicyRule>(), () => 8.0, DateTime.UtcNow);
        Assert.Empty(coord.Tracked);
        Assert.Empty(manager.List(DateTime.UtcNow));
    }

    // v0.106.0（D34）：同 PID 但启动时间变化（PID 复用）→ 不视为同根，释放旧租约并重建。
    [Fact]
    public void Sync_SamePidDifferentStartTime_RebuildsLease()
    {
        var manager = new LeaseManager();
        manager.RequesterAlive = (_, _) => true;
        var coord = new ServiceLeaseCoordinator(manager);
        var now = DateTime.UtcNow;
        var t1 = now.AddMinutes(-60);
        var t2 = now.AddMinutes(-1);
        coord.Sync(new[] { Spec() }, new[] { Obs(pids: new[] { 42 }) }, Listening(8080, 42),
            new[] { P(42, start: t1) }, Array.Empty<PolicyRule>(), () => 8.0, now);
        var firstId = coord.Tracked["alpha"];
        Assert.Equal(t1.ToUniversalTime(), manager.FindById(firstId)!.RequesterStartTime);

        coord.Sync(new[] { Spec() }, new[] { Obs(pids: new[] { 42 }) }, Listening(8080, 42),
            new[] { P(42, start: t2) }, Array.Empty<PolicyRule>(), () => 8.0, now.AddSeconds(5));
        Assert.Null(manager.FindById(firstId));
        var secondId = coord.Tracked["alpha"];
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(t2.ToUniversalTime(), manager.FindById(secondId)!.RequesterStartTime);
    }
}
