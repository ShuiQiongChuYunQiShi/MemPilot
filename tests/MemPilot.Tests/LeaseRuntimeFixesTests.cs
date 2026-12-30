using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.103.0（D17/D18）：LeaseManager 返回快照/隔离订阅方异常；LeaseApiService 断连回收/SSE 槽/常量时间 token 的源码守卫。
/// </summary>
public class LeaseRuntimeFixesTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc);
    private static LeaseReliefResult Relief(double afterGb) => new(2, afterGb, "test");
    private static LeaseRequest Req(double gb = 8, int ttl = 3600)
        => new() { TargetAvailableGb = gb, TtlSeconds = ttl, Requester = "ai-script" };

    [Fact]
    public void Acquire_ReturnsSnapshot_NotInternalMutableLease()
    {
        var m = new LeaseManager();
        var lease = m.Acquire(Req(), Relief(7), Now)!;
        lease.State = "released";   // 改返回的快照不得影响内部状态
        Assert.Equal("active", m.FindById(lease.Id)!.State);
    }

    [Fact]
    public void Acquire_SubscriberException_IsIsolated_AndLeaseStillCreated()
    {
        var m = new LeaseManager();
        m.LeaseEvent += (_, _) => throw new InvalidOperationException("boom");
        var lease = m.Acquire(Req(), Relief(7), Now);
        Assert.NotNull(lease);
        Assert.Equal("active", m.FindById(lease!.Id)!.State);
    }

    [Fact]
    public void LeaseRuntimeFixes_CodeGuards()
    {
        var root = TestTmp.RepoRoot;
        var api = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Core", "Services", "LeaseApiService.cs"));
        Assert.Contains("AbandonClientLease", api);
        Assert.Contains("AbandonClientLease(leaseId, \"client_disconnected\")", api);
        Assert.Contains("BearerAuth.IsAuthorized", api);
        var auth = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Contracts", "BearerAuth.cs"));
        Assert.Contains("FixedTimeEquals", auth);
        Assert.Contains("slotHeld = false;", api);
        Assert.DoesNotContain("authHeader != \"Bearer \" + _token()", api);
        var mgr = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Core", "Services", "LeaseManager.cs"));
        Assert.Contains("ReadGpuDevices()", mgr);
        Assert.Contains("InvokeLeaseEvent(copy, \"开始\")", mgr);
        // v0.106.0（D35）：Ctrl+C handler 必须成对注册/解绑
        var run = File.ReadAllText(Path.Combine(root, "src", "MemPilot.App", "Cli", "LeaseRun.cs"));
        Assert.Contains("Console.CancelKeyPress += cancelHandler;", run);
        Assert.Contains("Console.CancelKeyPress -= cancelHandler;", run);
    }
}
