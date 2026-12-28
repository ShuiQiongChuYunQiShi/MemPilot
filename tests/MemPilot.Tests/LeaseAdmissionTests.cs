using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.99.0：租约核心改革——三域、CPU/GPU 多维准入（同项目 max / exclusive / fail-closed）、
/// 锁内原子校验与队列晋升复检、服务租约（observe-only/不占预算/自动续期/失活释放）、
/// 证据/事件/CSV/Schema/指纹同步。
/// </summary>
public class LeaseAdmissionTests : IDisposable
{
    private readonly string _dir;

    public LeaseAdmissionTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-admission-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private const long MiB = 1024L * 1024L;

    private static LeaseRequest Req(double gb = 1, string? project = "demo", int? cpu = null,
        int? gpuMb = null, string? gpuMode = null, int? gpuIndex = null, int? maxMem = null,
        string? domain = null, bool service = false, int pid = 0, int ttl = 600)
        => new()
        {
            TargetAvailableGb = gb,
            Project = project,
            Requester = "tester",
            RequesterPid = pid,
            CpuPercent = cpu,
            GpuVramMb = gpuMb,
            GpuMode = gpuMode,
            GpuIndex = gpuIndex,
            MaxMemoryMb = maxMem,
            Domain = domain,
            Service = service,
            TtlSeconds = ttl
        };

    private static LeaseInfo Live(string? project, string id, string state = "active", int? cpu = null,
        int? gpuMb = null, string? gpuMode = null, int? gpuIndex = null)
        => new()
        {
            Id = id,
            State = state,
            Project = project,
            CpuPercent = cpu,
            GpuVramMb = gpuMb,
            GpuMode = gpuMb != null ? LeaseResourceAdmission.NormalizeGpuMode(gpuMode) : null,
            GpuIndex = gpuIndex
        };

    private static LeaseGpuDevice Gpu(long totalMb, long? usedMb, int index = 0, string name = "Test GPU")
        => new(index, name, totalMb * MiB, usedMb is { } u ? u * MiB : null);

    private static LeaseReliefResult Relief(double before = 2, double after = 8)
        => new(before, after, "fake relief");

    // ================= 三域/校验 =================

    [Fact]
    public void ResourceDomain_NormalizesAndValidates()
    {
        Assert.Equal("project", ResourceDomain.Normalize(null));
        Assert.Equal("project", ResourceDomain.Normalize("  "));
        Assert.Equal("project", ResourceDomain.Normalize("PROJECT"));
        Assert.Equal("third_party", ResourceDomain.Normalize(" Third_Party "));
        Assert.Equal("system", ResourceDomain.Normalize("system"));
        Assert.Null(ResourceDomain.Normalize("bogus"));
        Assert.Equal(3, ResourceDomain.All.Length);
        Assert.True(ResourceDomain.IsValid("system"));
        Assert.False(ResourceDomain.IsValid("other"));
    }

    [Theory]
    [InlineData("bogus", null, null, null, null, null, "invalid_domain")]
    [InlineData(null, 0, null, null, null, null, "invalid_cpu_percent")]
    [InlineData(null, 101, null, null, null, null, "invalid_cpu_percent")]
    [InlineData(null, null, 0, null, null, null, "invalid_gpu_vram_mb")]
    [InlineData(null, null, 512, "bogus", null, null, "invalid_gpu_mode")]
    [InlineData(null, null, null, "exclusive", null, null, "gpu_vram_mb_required")]
    [InlineData(null, null, 512, "shared", -1, null, "invalid_gpu_index")]
    [InlineData(null, null, null, null, null, 0, "invalid_max_memory_mb")]
    public void Validate_RejectsInvalidResourceFields(string? domain, int? cpu, int? gpuMb, string? mode,
        int? gpuIndex, int? maxMem, string expected)
    {
        var req = Req(cpu: cpu, gpuMb: gpuMb, gpuMode: mode, gpuIndex: gpuIndex, maxMem: maxMem, domain: domain);
        Assert.Equal(expected, LeaseResourceAdmission.Validate(req));
    }

    [Fact]
    public void Validate_AcceptsValidResourceFields_AndDefaults()
    {
        Assert.Null(LeaseResourceAdmission.Validate(Req()));
        Assert.Null(LeaseResourceAdmission.Validate(Req(cpu: 1, gpuMb: 512, gpuMode: "exclusive", gpuIndex: 0, maxMem: 256)));
        Assert.Null(LeaseResourceAdmission.Validate(Req(cpu: 100)));
        Assert.Null(LeaseResourceAdmission.Validate(Req(gpuMb: 512, gpuMode: "SHARED")));
        Assert.Equal("shared", LeaseResourceAdmission.NormalizeGpuMode(null));
        Assert.Equal("exclusive", LeaseResourceAdmission.NormalizeGpuMode("EXCLUSIVE"));
    }

    // ================= CPU 准入 =================

    [Fact]
    public void Cpu_SumMustStayAtOrBelow100()
    {
        var live = new[] { Live("a", "1", cpu: 60), Live("b", "2", state: "queued", cpu: 20) };
        var ok = LeaseResourceAdmission.Evaluate(Req(cpu: 20), live, null);
        Assert.True(ok.Ok);
        Assert.NotNull(ok.Cpu);
        Assert.Equal(80, ok.Cpu!.CommittedBeforePercent);
        Assert.Equal(100, ok.Cpu.CommittedAfterPercent);
        Assert.False(ok.Cpu.Exceeded);

        var reject = LeaseResourceAdmission.Evaluate(Req(cpu: 21), live, null);
        Assert.False(reject.Ok);
        Assert.Equal("cpu_exceeded", reject.Code);
        Assert.Equal(101, reject.Cpu!.CommittedAfterPercent);
        Assert.True(reject.Cpu.Exceeded);
        Assert.Contains("100", reject.Detail);
    }

    [Fact]
    public void Cpu_NoRequestedCpu_ProducesNoCpuBlock()
    {
        var eval = LeaseResourceAdmission.Evaluate(Req(), new[] { Live("a", "1", cpu: 80) }, null);
        Assert.True(eval.Ok);
        Assert.Null(eval.Cpu);
    }

    // ================= GPU 准入 =================

    [Fact]
    public void Gpu_FailClosed_WhenProbeUnavailableOrUsageUnknown()
    {
        var req = Req(gpuMb: 1024);
        var none = LeaseResourceAdmission.Evaluate(req, null, null);
        Assert.False(none.Ok);
        Assert.Equal("gpu_unavailable", none.Code);
        Assert.True(none.Gpu!.Exceeded);

        var empty = LeaseResourceAdmission.Evaluate(req, null, Array.Empty<LeaseGpuDevice>());
        Assert.Equal("gpu_unavailable", empty.Code);

        var unknownUsage = LeaseResourceAdmission.Evaluate(req, null, new[] { Gpu(8192, null) });
        Assert.False(unknownUsage.Ok);
        Assert.Equal("gpu_usage_unavailable", unknownUsage.Code);
        Assert.Null(unknownUsage.Gpu!.UsedMb);

        var zeroTotal = LeaseResourceAdmission.Evaluate(req, null, new[] { new LeaseGpuDevice(0, "x", 0, 0) });
        Assert.Equal("gpu_unavailable", zeroTotal.Code);
    }

    [Fact]
    public void Gpu_SingleDeviceIsResolvedAutomatically()
    {
        var eval = LeaseResourceAdmission.Evaluate(Req(gpuMb: 1024), null, new[] { Gpu(8192, 1024) });
        Assert.True(eval.Ok);
        Assert.Equal(0, eval.Gpu!.GpuIndex);
        Assert.Equal("shared", eval.Gpu.Mode);
        Assert.Equal(512, eval.Gpu.ReserveMb);
        Assert.Equal(8192, eval.Gpu.TotalMb);
        Assert.Equal(1024, eval.Gpu.UsedMb);
        Assert.Equal(7680, eval.Gpu.CapacityMb);
        Assert.Equal(6656, eval.Gpu.FreeMb);
    }

    [Fact]
    public void Gpu_MultipleDevicesRequireExplicitIndex_AndIndexMustExist()
    {
        var devices = new[] { Gpu(8192, 0, 0, "A"), Gpu(16384, 0, 1, "B") };
        var noIndex = LeaseResourceAdmission.Evaluate(Req(gpuMb: 1024), null, devices);
        Assert.False(noIndex.Ok);
        Assert.Equal("gpu_index_required", noIndex.Code);

        var badIndex = LeaseResourceAdmission.Evaluate(Req(gpuMb: 1024, gpuIndex: 5), null, devices);
        Assert.False(badIndex.Ok);
        Assert.Equal("gpu_index_invalid", badIndex.Code);

        var ok = LeaseResourceAdmission.Evaluate(Req(gpuMb: 1024, gpuIndex: 1), null, devices);
        Assert.True(ok.Ok);
        Assert.Equal(1, ok.Gpu!.GpuIndex);
        Assert.Equal("B", ok.Gpu.GpuName);
    }

    [Fact]
    public void Gpu_Shared_UsesUsedPlusCommittedPlusReq_With512MbReserve()
    {
        // total 8192, reserve 512 => capacity 7680; used 1024 => free 6656
        var devices = new[] { Gpu(8192, 1024) };
        var exact = LeaseResourceAdmission.Evaluate(Req(gpuMb: 6656), null, devices);
        Assert.True(exact.Ok);
        Assert.Equal(6656, exact.Gpu!.CommittedAfterMb);

        var over = LeaseResourceAdmission.Evaluate(Req(gpuMb: 6657), null, devices);
        Assert.False(over.Ok);
        Assert.Equal("gpu_exceeded", over.Code);
        Assert.True(over.Gpu!.Exceeded);
        Assert.Equal(6657, over.Gpu.CommittedAfterMb);
    }

    [Fact]
    public void Gpu_SameProject_CommitsByProjectMax_NotSum()
    {
        // capacity = 16384 - 512 = 15872
        var devices = new[] { Gpu(16384, 0) };
        var live = new[]
        {
            Live("videoai", "l1", gpuMb: 4096, gpuMode: "shared", gpuIndex: 0),
            Live("videoai", "l2", gpuMb: 2048, gpuMode: "shared", gpuIndex: 0),
        };
        // Same project: existing max 4096; request 8192 => new project max 8192 (not 4096+8192+2048).
        var same = LeaseResourceAdmission.Evaluate(
            Req(project: "videoai", gpuMb: 8192, gpuIndex: 0), live, devices);
        Assert.True(same.Ok);
        Assert.Equal(4096, same.Gpu!.ProjectCommittedBeforeMb);
        Assert.Equal(8192, same.Gpu.ProjectCommittedAfterMb);
        Assert.Equal(4096, same.Gpu.CommittedBeforeMb);
        Assert.Equal(8192, same.Gpu.CommittedAfterMb);

        // Another project adds on top of project maxes: 4096 + 8192 = 12288 <= 15872.
        var other = LeaseResourceAdmission.Evaluate(
            Req(project: "other", gpuMb: 8192, gpuIndex: 0), live, devices);
        Assert.True(other.Ok);
        Assert.Equal(12288, other.Gpu!.CommittedAfterMb);

        // A third project pushing past capacity is rejected.
        var third = LeaseResourceAdmission.Evaluate(
            Req(project: "third", gpuMb: 4000, gpuIndex: 0),
            live.Concat(new[] { Live("other", "l3", gpuMb: 8192, gpuMode: "shared", gpuIndex: 0) }), devices);
        Assert.False(third.Ok);
        Assert.Equal("gpu_exceeded", third.Code);
    }

    [Fact]
    public void Gpu_AnonymousProjects_DoNotShareMax()
    {
        var devices = new[] { Gpu(16384, 0) };
        var live = new[] { Live(null, "l1", gpuMb: 8192, gpuMode: "shared", gpuIndex: 0) };
        var same = LeaseResourceAdmission.Evaluate(Req(project: null, gpuMb: 8192, gpuIndex: 0), live, devices);
        Assert.False(same.Ok);   // 8192 + 8192 > 15872 => sum, not max across anonymous leases
        Assert.Equal("gpu_exceeded", same.Code);
    }

    [Fact]
    public void Gpu_Exclusive_IsCrossProjectMutex_ButSameProjectAllowed()
    {
        var devices = new[] { Gpu(16384, 0) };
        var sharedA = new[] { Live("a", "l1", gpuMb: 1024, gpuMode: "shared", gpuIndex: 0) };

        var bExclusive = LeaseResourceAdmission.Evaluate(
            Req(project: "b", gpuMb: 1024, gpuMode: "exclusive", gpuIndex: 0), sharedA, devices);
        Assert.False(bExclusive.Ok);
        Assert.Equal("gpu_exclusive_conflict", bExclusive.Code);

        var aExclusive = LeaseResourceAdmission.Evaluate(
            Req(project: "a", gpuMb: 1024, gpuMode: "exclusive", gpuIndex: 0), sharedA, devices);
        Assert.True(aExclusive.Ok);

        var exclusiveA = new[] { Live("a", "l1", gpuMb: 4096, gpuMode: "exclusive", gpuIndex: 0) };
        var bShared = LeaseResourceAdmission.Evaluate(
            Req(project: "b", gpuMb: 512, gpuMode: "shared", gpuIndex: 0), exclusiveA, devices);
        Assert.False(bShared.Ok);
        Assert.Equal("gpu_exclusive_conflict", bShared.Code);

        var aShared = LeaseResourceAdmission.Evaluate(
            Req(project: "a", gpuMb: 512, gpuMode: "shared", gpuIndex: 0), exclusiveA, devices);
        Assert.True(aShared.Ok);
    }

    [Fact]
    public void Gpu_OtherGpuIndex_DoesNotConflict()
    {
        var devices = new[] { Gpu(8192, 0, 0, "A"), Gpu(8192, 0, 1, "B") };
        var live = new[] { Live("a", "l1", gpuMb: 4096, gpuMode: "exclusive", gpuIndex: 0) };
        var eval = LeaseResourceAdmission.Evaluate(
            Req(project: "b", gpuMb: 4096, gpuMode: "exclusive", gpuIndex: 1), live, devices);
        Assert.True(eval.Ok);
        Assert.Equal(1, eval.Gpu!.GpuIndex);
        Assert.Equal(0, eval.Gpu.CommittedBeforeMb);
    }

    // ================= LeaseManager 原子校验 / 晋升 / 服务租约 =================

    [Fact]
    public void Manager_TryReserve_AtomicallyRejectsCpuOverLimit()
    {
        var manager = new LeaseManager();
        var now = DateTime.UtcNow;
        var first = manager.TryReserve(Req(cpu: 60), now, out var budget1, out var adm1);
        Assert.NotNull(first);
        Assert.Null(budget1);
        Assert.Null(adm1);
        manager.CompleteReservation(first!.Id, Relief(), now, LeasePolicy.Soft, null);

        var second = manager.TryReserve(Req(cpu: 50), now.AddSeconds(1), out var budget2, out var adm2);
        Assert.Null(second);
        Assert.Null(budget2);
        Assert.NotNull(adm2);
        Assert.Equal("cpu_exceeded", adm2!.Code);
        Assert.Single(manager.List(now.AddSeconds(1)));
    }

    [Fact]
    public void Manager_TryEnqueue_CountsQueuedLeasesAgainstCpuCommitment()
    {
        var manager = new LeaseManager();
        var now = DateTime.UtcNow;
        var first = manager.TryEnqueue(Req(cpu: 60), now, out _, out var adm1);
        Assert.NotNull(first);
        Assert.Null(adm1);
        Assert.Equal("queued", first!.State);

        var second = manager.TryEnqueue(Req(cpu: 50), now, out _, out var adm2);
        Assert.Null(second);
        Assert.NotNull(adm2);
        Assert.Equal("cpu_exceeded", adm2!.Code);
    }

    [Fact]
    public void Manager_PromotionRechecksAdmission_AndFailsQueuedItem()
    {
        var events = new LeaseEventStore(_dir) { NodeId = "n" };
        var manager = new LeaseManager { Events = events };
        var now = DateTime.UtcNow;
        var devices = new[] { Gpu(8192, 0) };
        manager.GpuDevicesProvider = () => devices;

        var queued = manager.TryEnqueue(Req(gpuMb: 4096), now, out _, out var enqueueAdm);
        Assert.NotNull(queued);
        Assert.Null(enqueueAdm);

        // While queued, GPU usage rises so the queued commitment no longer fits.
        devices = new[] { Gpu(8192, 5000) };
        var promo = manager.TryPromoteQueued(queued!.Id, now.AddMilliseconds(500));
        Assert.Null(promo);
        Assert.Null(manager.FindById(queued.Id));
        var result = manager.FindQueueResult(queued.Id);
        Assert.NotNull(result);
        Assert.Equal("failed", result!.State);
        Assert.Contains("admission_rejected", result.Details);
        Assert.Contains("gpu_exceeded", result.Details);
        Assert.Empty(manager.QueueSnapshot(now.AddSeconds(2)));
        Assert.Contains(events.Query(0, 50), e => e.Type == LeaseEventTypes.QueuedFailed);
    }

    [Fact]
    public void Manager_ConcurrentServiceAttach_EnforcesCpuLimitAtomically()
    {
        var manager = new LeaseManager();
        var now = DateTime.UtcNow;
        int successes = 0;
        Parallel.For(0, 10, i =>
        {
            var lease = manager.TryAttachService(Req(cpu: 30, service: true, pid: 4242), 8, now, out _);
            if (lease != null) Interlocked.Increment(ref successes);
        });
        Assert.Equal(3, successes);
        var total = manager.List(now).Sum(l => l.CpuPercent ?? 0);
        Assert.True(total <= 100, $"total cpu commitment {total} exceeded 100");
    }

    [Fact]
    public void BudgetPolicy_SkipsServiceLeases()
    {
        var scope = new LeaseBudgetScope { Kind = "project", Target = "demo", BudgetMb = 8192 };
        var scopes = new IReadOnlyList<LeaseBudgetScope>[] { new[] { scope } }[0];
        var evalService = new LeaseBudgetEvaluation
        {
            Scopes = new List<LeaseBudgetScopeUsage>
            {
                new() { Kind = "project", Target = "demo", BudgetMb = 8192 }
            }
        };
        var serviceLease = new LeaseInfo
        {
            Id = "s1", State = "active", Service = true, TargetAvailableGb = 10, Budget = evalService
        };
        var ok = LeaseBudgetPolicy.Evaluate(scopes, new[] { serviceLease }, 0);
        Assert.NotNull(ok);
        Assert.False(ok!.Exceeded);
        Assert.Equal(0, ok.Scopes[0].CommittedBeforeGb);

        var normalLease = new LeaseInfo
        {
            Id = "n1", State = "active", Service = false, TargetAvailableGb = 10, Budget = evalService
        };
        var over = LeaseBudgetPolicy.Evaluate(scopes, new[] { normalLease }, 0);
        Assert.True(over!.Exceeded);
        Assert.Equal(10, over.Scopes[0].CommittedBeforeGb);
    }

    [Fact]
    public void ServiceLease_Attach_ObserveOnly_AndAutoRenew_AndReleaseOnRootExit()
    {
        var events = new LeaseEventStore(_dir) { NodeId = "n" };
        var ledger = new LeaseLedgerStore(_dir);
        var manager = new LeaseManager { Events = events, Ledger = ledger };
        bool alive = true;
        manager.RequesterAlive = (pid, _) => alive && pid == 4242;
        manager.GpuDevicesProvider = () => new[] { Gpu(8192, 1024) };
        var now = DateTime.UtcNow;

        var missingPid = manager.TryAttachService(Req(service: true, pid: 0), 8, now, out var rej0);
        Assert.Null(missingPid);
        Assert.Equal("service_requires_pid", rej0!.Code);

        var lease = manager.TryAttachService(Req(gb: 4, service: true, pid: 4242, ttl: 30, gpuMb: 2048), 8.0, now, out var rej);
        Assert.NotNull(lease);
        Assert.Null(rej);
        Assert.Equal("active", lease!.State);
        Assert.True(lease.Service);
        Assert.True(lease.AutoRenew);
        Assert.Equal("observe-only", lease.Relief!.Action);
        Assert.Equal("service-attach", lease.Relief.ObserveReason);
        Assert.Equal(0, lease.GpuIndex);

        // At 20s (remaining 10s <= ttl/2 15s), alive root -> auto-renew.
        var (released0, renewed) = manager.MaintainServiceLeases(now.AddSeconds(20));
        Assert.Equal(0, released0);
        Assert.Equal(1, renewed);
        var after = manager.FindById(lease.Id)!;
        Assert.Equal(1, after.RenewCount);
        Assert.Equal(now.AddSeconds(50), after.ExpiresUtc);
        Assert.Contains(events.Query(0, 50), e => e.Type == LeaseEventTypes.Renewed && e.Detail == "service_auto_renew");

        // Root exits -> released with 服务退出.
        alive = false;
        var (released1, renewed1) = manager.MaintainServiceLeases(now.AddSeconds(25));
        Assert.Equal(1, released1);
        Assert.Equal(0, renewed1);
        Assert.Null(manager.FindById(lease.Id));
        var entry = ledger.Find(lease.Id);
        Assert.NotNull(entry);
        Assert.Equal("released", entry!.Outcome);
        Assert.Equal("服务退出", entry.EndReason);
        Assert.True(entry.Service);
    }

    [Fact]
    public void ServiceLease_ExpiresNormally()
    {
        var manager = new LeaseManager();
        var now = DateTime.UtcNow;
        var lease = manager.TryAttachService(Req(service: true, pid: 4242, ttl: 30), 8, now, out _)!;
        Assert.NotNull(lease);
        Assert.Null(manager.Current(now.AddSeconds(31)));
        Assert.Null(manager.FindById(lease.Id));
    }

    // ================= 指纹与证据/事件/CSV/Schema =================

    [Fact]
    public void Fingerprint_IncludesResourceDomainAndServiceFields()
    {
        var baseReq = Req();
        var f0 = LeaseQueuePolicy.Fingerprint(baseReq);
        Assert.NotEqual(f0, LeaseQueuePolicy.Fingerprint(Req(cpu: 50)));
        Assert.NotEqual(f0, LeaseQueuePolicy.Fingerprint(Req(gpuMb: 1024)));
        Assert.NotEqual(f0, LeaseQueuePolicy.Fingerprint(Req(gpuMb: 1024, gpuMode: "exclusive")));
        Assert.NotEqual(f0, LeaseQueuePolicy.Fingerprint(Req(maxMem: 512)));
        Assert.NotEqual(f0, LeaseQueuePolicy.Fingerprint(Req(domain: "third_party")));
        Assert.NotEqual(f0, LeaseQueuePolicy.Fingerprint(Req(service: true, pid: 1)));
        // 相同请求指纹稳定
        Assert.Equal(f0, LeaseQueuePolicy.Fingerprint(Req()));
    }

    [Fact]
    public void EvidenceEventsSchemaAndCsv_CarryV099Fields()
    {
        var manager = new LeaseManager();
        var now = DateTime.UtcNow;
        var req = Req(gb: 4, project: "demo", cpu: 40, maxMem: 1024, domain: "third_party");
        req.AutoRenew = true;
        var lease = manager.Acquire(req, Relief(), now, LeasePolicy.Soft)!;
        Assert.Equal("third_party", lease.Domain);
        Assert.Equal(40, lease.CpuPercent);
        Assert.Equal(1024, lease.MaxMemoryMb);
        Assert.True(lease.AutoRenew);

        var entry = LeaseVerification.ToEntry(lease, "lease", "released", "released", now);
        Assert.Equal("third_party", entry.Domain);
        Assert.Equal(40, entry.CpuPercent);
        Assert.Equal(1024, entry.MaxMemoryMb);
        Assert.True(entry.AutoRenew);
        Assert.False(entry.Service);

        var ev = LeaseEvents.FromLease(LeaseEventTypes.Started, lease, "started", now);
        Assert.Equal("third_party", ev.Domain);
        Assert.Equal(40, ev.CpuPercent);
        Assert.Equal(1024, ev.MaxMemoryMb);
        Assert.True(ev.AutoRenew);

        var unified = UnifiedSchema.FromLease(lease, "n1");
        Assert.Equal("third_party", unified.Domain);
        Assert.Equal(40, unified.CpuPercent);
        Assert.Equal(1024, unified.MaxMemoryMb);

        var ledger = new LeaseLedgerStore(_dir);
        ledger.Append(entry, now);
        var csv = ledger.ExportCsv();
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(",domain,cpuPercent,gpuVramMb,gpuMode,gpuIndex,maxMemoryMb,autoRenew,service", lines[0]);
        Assert.EndsWith(",third_party,40,,,,1024,true,false", lines[1]);
    }
}
