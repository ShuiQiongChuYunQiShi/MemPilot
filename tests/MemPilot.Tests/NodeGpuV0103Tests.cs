using MemPilot.Node.Gpu;
using MemPilot.Node.Models;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.103.0（D05）：GPU 租约 owner 失联宽限期回收 + List 隐藏孤儿租约。</summary>
public class NodeGpuV0103Tests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-gpu-0103-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
    private const long MiB = 1024L * 1024L;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static GpuSnapshot Snapshot() => new()
    {
        SchemaVersion = 1, Available = true, Tool = "nvidia-smi", Vendor = "nvidia", T = Now,
        Devices = new[]
        {
            new GpuDevice
            {
                Index = 0, Name = "GPU0", MemoryTotalBytes = 4096 * MiB,
                MemoryUsedBytes = 0, MemoryFreeBytes = 4096 * MiB
            }
        },
        Processes = Array.Empty<GpuProcess>()
    };

    private static GpuLeaseRequest Req(string project, int ownerPid = 4242) => new()
    {
        Project = project, Mode = GpuLeaseStore.ModeExclusive, MemoryMb = 1024, GpuIndex = 0,
        OwnerKind = "run", OwnerId = "s1", OwnerPid = ownerPid
    };

    [Fact]
    public void OrphanLease_IsExpiredAfterGrace_AndListHidesIt()
    {
        var snap = Snapshot();
        var a = GpuLeaseStore.Acquire(_dir, Req("p1"), snap, Now, 3600, isAlive: _ => true);
        Assert.True(a.Ok, a.Error);

        // 宽限期内 owner 消失仍不回收（避免交接瞬间抖动）
        var withinGrace = GpuLeaseStore.Acquire(_dir, Req("p2"), snap, Now.AddSeconds(30), 3600, isAlive: _ => false);
        Assert.False(withinGrace.Ok);

        // 超过宽限期：List 默认不再把它当作 active
        Assert.Empty(GpuLeaseStore.List(_dir, Now.AddSeconds(61), includeInactive: false, isAlive: _ => false));

        // 下一次 Acquire 在锁内写 expired(owner_exited) 并允许新项目获取
        var c = GpuLeaseStore.Acquire(_dir, Req("p2"), snap, Now.AddSeconds(61), 3600, isAlive: _ => false);
        Assert.True(c.Ok, c.Error);
        var latest = GpuLeaseStore.LoadLatest(_dir);
        Assert.Equal(GpuLeaseStatus.Expired, latest[a.Lease!.Id].Status);
        Assert.Equal("owner_exited", latest[a.Lease!.Id].EndReason);
        Assert.Equal(GpuLeaseStatus.Active, latest[c.Lease!.Id].Status);
    }

    [Fact]
    public void SessionStore_TryAppendJob_UsesCrossProcessLock()
    {
        var root = TestTmp.RepoRoot;
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Node", "Recording", "SessionStore.cs"));
        Assert.Contains("using var _ = AcquireJobLock();", src);
        Assert.Contains("\"jobs.lock\"", src);
    }

    [Fact]
    public void AliveOwner_IsNotReclaimed()
    {
        var snap = Snapshot();
        var a = GpuLeaseStore.Acquire(_dir, Req("p1"), snap, Now, 3600, isAlive: _ => true);
        Assert.True(a.Ok, a.Error);
        Assert.Single(GpuLeaseStore.List(_dir, Now.AddMinutes(30), includeInactive: false, isAlive: _ => true));
        // 同项目 exclusive 可共存，但 owner 存活时租约不被回收
        var b = GpuLeaseStore.Acquire(_dir, Req("p1"), snap, Now.AddSeconds(120), 3600, isAlive: _ => true);
        Assert.True(b.Ok, b.Error);
        Assert.Equal(GpuLeaseStatus.Active, GpuLeaseStore.LoadLatest(_dir)[a.Lease!.Id].Status);
    }
}
