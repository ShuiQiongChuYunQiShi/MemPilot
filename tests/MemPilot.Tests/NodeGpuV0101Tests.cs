using System.Globalization;
using System.Text.Json;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Cli;
using MemPilot.Node.Config;
using MemPilot.Node.Gpu;
using MemPilot.Node.Jobs;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;
using MemPilot.Node.Web;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.101.0：AMD sysfs 探测 + rocm-smi 可选进程解析。</summary>
public class NodeGpuAmdProbeTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-amd-probe-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string MakeAmdCard(string sysfsRoot, int cardNumber, long totalBytes, long usedBytes,
        string? uniqueId = "ed58b70cfb8d59f3", string? pciSlot = "0000:04:00.0",
        string? productName = null, int? tempMilli = null, long? powerMicro = null, long? capMicro = null,
        int? busyPercent = null, string vendor = "0x1002")
    {
        var dev = Path.Combine(sysfsRoot, "card" + cardNumber.ToString(CultureInfo.InvariantCulture), "device");
        Directory.CreateDirectory(dev);
        File.WriteAllText(Path.Combine(dev, "vendor"), vendor + "\n");
        if (totalBytes >= 0) File.WriteAllText(Path.Combine(dev, "mem_info_vram_total"), totalBytes.ToString(CultureInfo.InvariantCulture) + "\n");
        if (usedBytes >= 0) File.WriteAllText(Path.Combine(dev, "mem_info_vram_used"), usedBytes.ToString(CultureInfo.InvariantCulture) + "\n");
        if (uniqueId != null) File.WriteAllText(Path.Combine(dev, "unique_id"), uniqueId + "\n");
        if (productName != null) File.WriteAllText(Path.Combine(dev, "product_name"), productName + "\n");
        if (pciSlot != null)
            File.WriteAllText(Path.Combine(dev, "uevent"), "DRIVER=amdgpu\nPCI_ID=1002:744C\nPCI_SLOT_NAME=" + pciSlot + "\n");
        if (busyPercent != null) File.WriteAllText(Path.Combine(dev, "gpu_busy_percent"), busyPercent.Value.ToString(CultureInfo.InvariantCulture) + "\n");
        if (tempMilli != null || powerMicro != null || capMicro != null)
        {
            var hw = Path.Combine(dev, "hwmon", "hwmon6");
            Directory.CreateDirectory(hw);
            if (tempMilli != null) File.WriteAllText(Path.Combine(hw, "temp1_input"), tempMilli.Value.ToString(CultureInfo.InvariantCulture) + "\n");
            if (powerMicro != null) File.WriteAllText(Path.Combine(hw, "power1_average"), powerMicro.Value.ToString(CultureInfo.InvariantCulture) + "\n");
            if (capMicro != null) File.WriteAllText(Path.Combine(hw, "power1_cap"), capMicro.Value.ToString(CultureInfo.InvariantCulture) + "\n");
        }
        return dev;
    }

    private static Func<string, IReadOnlyList<string>, (int, string, string)> Runner(
        string? rocmPids = "No KFD PIDs currently running", int rocmExit = 0, int nvidiaExit = 1)
        => (file, args) =>
        {
            if (file == "nvidia-smi") return (nvidiaExit, "", "nvidia-smi: command not found");
            if (file == "rocm-smi") return (rocmExit, rocmPids ?? "", rocmExit == 0 ? "" : "rocm-smi: not found");
            return (1, "", "unexpected: " + file);
        };

    [Fact]
    public void Collect_FallsBackToAmdSysfs_WhenNvidiaUnavailable()
    {
        var root = Path.Combine(_dir, "drm");
        var total = 25753026560L;
        var used = 27947008L;
        MakeAmdCard(root, 1, total, used, uniqueId: "ed58b70cfb8d59f3", pciSlot: "0000:04:00.0",
            tempMilli: 55000, powerMicro: 12_500_000, capMicro: 350_000_000, busyPercent: 7);

        var snap = GpuProbe.Collect(Runner(), null, () => Now, root);

        Assert.True(snap.Available);
        Assert.Equal("amd-sysfs", snap.Tool);
        Assert.Equal("amd", snap.Vendor);
        Assert.Equal(Now, snap.T);
        Assert.Null(snap.Error);
        Assert.Single(snap.Devices);
        var d = snap.Devices[0];
        Assert.Equal(0, d.Index);
        Assert.Equal("AMD GPU (0000:04:00.0)", d.Name);
        Assert.Equal("ed58b70cfb8d59f3", d.Uuid);
        Assert.Equal(total, d.MemoryTotalBytes);
        Assert.Equal(used, d.MemoryUsedBytes);
        Assert.Equal(total - used, d.MemoryFreeBytes);
        Assert.Equal(55, d.TemperatureC);
        Assert.Equal(12.5, d.PowerDrawW);
        Assert.Equal(350.0, d.PowerLimitW);
        Assert.Equal(7, d.UtilizationGpuPercent);
        Assert.Empty(snap.Processes);
        Assert.Contains("no KFD", snap.ProcessNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Collect_OrdersAmdCardsByCardNumber_AndIgnoresNonAmd()
    {
        var root = Path.Combine(_dir, "drm2");
        MakeAmdCard(root, 2, 1024L * 1024 * 1024, 256L * 1024 * 1024, uniqueId: "card2", pciSlot: "0000:0a:00.0");
        MakeAmdCard(root, 1, 2048L * 1024 * 1024, 128L * 1024 * 1024, uniqueId: "card1", pciSlot: "0000:04:00.0");
        MakeAmdCard(root, 0, 4096L * 1024 * 1024, 0, uniqueId: "intel", pciSlot: "0000:00:02.0", vendor: "0x8086");
        Directory.CreateDirectory(Path.Combine(root, "card1-DP-1"));

        var snap = GpuProbe.Collect(Runner(), null, () => Now, root);
        Assert.True(snap.Available);
        Assert.Equal(2, snap.Devices.Length);
        Assert.Equal(0, snap.Devices[0].Index);
        Assert.Equal(1, snap.Devices[0].CardNumber);
        Assert.Equal("card1", snap.Devices[0].Uuid);
        Assert.Equal(1, snap.Devices[1].Index);
        Assert.Equal(2, snap.Devices[1].CardNumber);
        Assert.Equal("card2", snap.Devices[1].Uuid);
    }

    [Fact]
    public void Collect_AmdProcesses_ParsedFromRocmSmi_OrNotedWhenUnavailable()
    {
        var root = Path.Combine(_dir, "drm3");
        MakeAmdCard(root, 0, 8L * 1024 * 1024 * 1024, 0);
        MakeAmdCard(root, 1, 8L * 1024 * 1024 * 1024, 0);

        var pids = "GPU[0] : PID 1234 python 2048 MiB\nGPU[1] : 5678 llama 1.5 GiB\n";
        var snap = GpuProbe.Collect(Runner(pids), null, () => Now, root);
        Assert.True(snap.Available);
        Assert.Equal(2, snap.Processes.Length);
        Assert.Equal(1234, snap.Processes[0].Pid);
        Assert.Equal(0, snap.Processes[0].GpuIndex);
        Assert.Equal(2048L * 1024 * 1024, snap.Processes[0].UsedMemoryBytes);
        Assert.Equal(5678, snap.Processes[1].Pid);
        Assert.Equal(1, snap.Processes[1].GpuIndex);
        Assert.Equal((long)Math.Round(1.5d * 1024 * 1024 * 1024), snap.Processes[1].UsedMemoryBytes);
        Assert.Equal("rocm-smi --showpids", snap.ProcessNote);

        var unavailable = GpuProbe.Collect(Runner(rocmExit: 127), null, () => Now, root);
        Assert.True(unavailable.Available);
        Assert.Empty(unavailable.Processes);
        Assert.Contains("rocm-smi --showpids unavailable", unavailable.ProcessNote);
        Assert.Contains("not found", unavailable.ProcessNote);
    }

    [Fact]
    public void ParseRocmSmiProcesses_SupportsJson()
    {
        var devices = new[] { new GpuDevice { Index = 0, Name = "AMD" }, new GpuDevice { Index = 1, Name = "AMD2" } };
        var json = """{"processes":[{"pid":1234,"gpu":0,"vramUsedMb":2048},{"pid":5678,"gpu":1,"usedMemoryBytes":1048576}]}""";
        var list = GpuProbe.ParseRocmSmiProcesses(json, devices);
        Assert.Equal(2, list.Count);
        Assert.Equal(1234, list[0].Pid);
        Assert.Equal(2048L * 1024 * 1024, list[0].UsedMemoryBytes);
        Assert.Equal(5678, list[1].Pid);
        Assert.Equal(1048576L, list[1].UsedMemoryBytes);
    }

    // v0.106.0（D33）：统计/表头行不得被当成 PID；越界 GPU 索引保留 PID 但映射为 null。
    [Fact]
    public void ParseRocmSmiProcesses_RejectsNumericOrUnitRows_AndOutOfRangeGpu()
    {
        var devices = new[] { new GpuDevice { Index = 0, Name = "AMD" }, new GpuDevice { Index = 1, Name = "AMD2" } };
        var text = "4096 MiB used\n1234 2048 MiB\nGPU[0] 8192 MiB used\nPID GPU Memory\n"
                 + "GPU[9] : 4321 python 100 MiB\nGPU[1] : 7654 llama 256 MiB\n";
        var list = GpuProbe.ParseRocmSmiProcesses(text, devices);
        Assert.DoesNotContain(list, p => p.Pid == 4096 || p.Pid == 1234 || p.Pid == 8192);
        Assert.Equal(new[] { 4321, 7654 }, list.Select(x => x.Pid).ToArray());
        Assert.Null(list[0].GpuIndex);   // GPU[9] 不在设备集合内 → 归因不可信，不填
        Assert.Equal(1, list[1].GpuIndex);
    }

    [Fact]
    public void Collect_AmdMemInfoUnreadable_FallsBackToExplicitUnavailable()
    {
        var root = Path.Combine(_dir, "drm4");
        MakeAmdCard(root, 1, -1, -1);
        var snap = GpuProbe.Collect(Runner(), null, () => Now, root);
        Assert.False(snap.Available);
        Assert.Contains("nvidia-smi", snap.Error);
        Assert.Equal("nvidia", snap.Vendor);
        var (amdSnap, amdErr) = GpuProbe.TryCollectAmd(Runner(), null, Now, root);
        Assert.Null(amdSnap);
        Assert.Contains("vram info unavailable", amdErr);
    }

    [Fact]
    public void Collect_NvidiaStillPreferred_WhenPresent()
    {
        var root = Path.Combine(_dir, "drm5");
        MakeAmdCard(root, 0, 8L * 1024 * 1024 * 1024, 0);
        var call = 0;
        Func<string, IReadOnlyList<string>, (int, string, string)> runner = (file, args) =>
        {
            if (file == "nvidia-smi")
            {
                call++;
                return string.Join(" ", args).Contains("--query-gpu=")
                    ? (0, "0, RTX 4090, GPU-a, 1000, 100, 900, 10, 5, 40, 50, 200\n", "")
                    : (0, "", "");
            }
            return (0, "No KFD PIDs", "");
        };
        var snap = GpuProbe.Collect(runner, null, () => Now, root);
        Assert.True(snap.Available);
        Assert.Equal("nvidia-smi", snap.Tool);
        Assert.Equal("nvidia", snap.Vendor);
        Assert.Equal(2, call);
    }
}

/// <summary>v0.101.0：GpuLeaseStore（shared 项目 max/exclusive 互斥/fail-closed/TTL 过期/释放/并发锁）。</summary>
public class NodeGpuLeaseStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-gpu-lease-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
    private const long MiB = 1024L * 1024L;

    public NodeGpuLeaseStoreTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static GpuSnapshot Snapshot(params GpuDevice[] devices) => new()
    {
        SchemaVersion = 1, Available = true, Tool = "nvidia-smi", Vendor = "nvidia", T = Now,
        Devices = devices, Processes = Array.Empty<GpuProcess>()
    };

    private static GpuDevice Dev(int index, long totalMb, long usedMb) => new()
    {
        Index = index, Name = "GPU" + index.ToString(CultureInfo.InvariantCulture),
        MemoryTotalBytes = totalMb * MiB,
        MemoryUsedBytes = usedMb * MiB,
        MemoryFreeBytes = Math.Max(0, totalMb - usedMb) * MiB
    };

    private static GpuLeaseRequest Req(string? project, string mode, int mb, int? index = 0) => new()
    {
        Project = project, Mode = mode, MemoryMb = mb, GpuIndex = index,
        OwnerKind = "run", OwnerId = "s1", OwnerPid = 123
    };

    private GpuLeaseAcquireResult Acquire(GpuLeaseRequest req, GpuSnapshot snap, DateTime? at = null, int ttl = 3600)
        => GpuLeaseStore.Acquire(_dir, req, snap, at ?? Now, ttl);

    [Fact]
    public void Shared_SameProject_UsesProjectMax_NotSum_AndCrossProjectSums()
    {
        // total 1024 MB - 512 reserve => capacity 512 MB
        var snap = Snapshot(Dev(0, 1024, 0));
        var a = Acquire(Req("demo", "shared", 400), snap);
        Assert.True(a.Ok, a.Error);
        var b = Acquire(Req("demo", "shared", 400), snap);
        Assert.True(b.Ok, b.Error);   // 同项目 max 仍是 400（若求和 800 会超 512）

        var other = Acquire(Req("other", "shared", 200), snap);
        Assert.False(other.Ok);
        Assert.Equal("gpu_exceeded", other.Code);
        Assert.Contains("exceeded", other.Error);

        var otherSmall = Acquire(Req("other", "shared", 100), snap);
        Assert.True(otherSmall.Ok, otherSmall.Error);   // 400 + 100 <= 512
    }

    [Fact]
    public void Exclusive_IsCrossProjectMutex_ButSameProjectCoexists()
    {
        var snap = Snapshot(Dev(0, 2048, 0));
        var a = Acquire(Req("videoai", "exclusive", 500), snap);
        Assert.True(a.Ok, a.Error);

        var b = Acquire(Req("model-hub", "shared", 100), snap);
        Assert.False(b.Ok);
        Assert.Equal("gpu_exclusive_conflict", b.Code);

        var same = Acquire(Req("videoai", "shared", 800), snap);
        Assert.True(same.Ok, same.Error);   // 同项目可共存，项目 max 800

        var c = Acquire(Req("model-hub", "exclusive", 100), snap);
        Assert.False(c.Ok);
        Assert.Equal("gpu_exclusive_conflict", c.Code);

        // 匿名租约不与具名项目共享 max，且与 exclusive 冲突
        var anon = Acquire(Req(null, "shared", 100), snap);
        Assert.False(anon.Ok);
        Assert.Equal("gpu_exclusive_conflict", anon.Code);
    }

    [Fact]
    public void Acquire_FailsClosed_OnProbeUsageIndexAndCapacity()
    {
        var noProbe = Acquire(Req("demo", "shared", 100), new GpuSnapshot { Available = false, Error = "no probe" });
        Assert.False(noProbe.Ok);
        Assert.Equal("gpu_unavailable", noProbe.Code);
        Assert.Contains("GPU admission rejected", noProbe.Error);

        var noUsed = new GpuSnapshot
        {
            Available = true, Devices = new[] { new GpuDevice { Index = 0, Name = "GPU", MemoryTotalBytes = 2048 * MiB, MemoryUsedBytes = null } }
        };
        var usage = Acquire(Req("demo", "shared", 100), noUsed);
        Assert.False(usage.Ok);
        Assert.Equal("gpu_usage_unavailable", usage.Code);

        var multi = Snapshot(Dev(0, 2048, 0), Dev(1, 2048, 0));
        var needIndex = Acquire(Req("demo", "shared", 100, index: null), multi);
        Assert.False(needIndex.Ok);
        Assert.Equal("gpu_index_required", needIndex.Code);

        var badIndex = Acquire(Req("demo", "shared", 100, index: 3), multi);
        Assert.False(badIndex.Ok);
        Assert.Equal("gpu_index_invalid", badIndex.Code);

        var tooBig = Acquire(Req("demo", "shared", 2000), Snapshot(Dev(0, 2048, 0)));
        Assert.False(tooBig.Ok);
        Assert.Equal("gpu_exceeded", tooBig.Code);

        var invalid = Acquire(Req("demo", "bogus", 100), Snapshot(Dev(0, 2048, 0)));
        Assert.False(invalid.Ok);
        Assert.Equal("invalid_gpu_mode", invalid.Code);
    }

    [Fact]
    public void Release_FreesCapacity_AndExpiryMarksTerminal()
    {
        var snap = Snapshot(Dev(0, 1536, 0));   // capacity 1024 MB
        var a = Acquire(Req("demo", "shared", 1024), snap);
        Assert.True(a.Ok, a.Error);
        Assert.False(Acquire(Req("other", "shared", 1), snap).Ok);
        Assert.True(GpuLeaseStore.Release(_dir, a.Lease!.Id, Now.AddSeconds(10), "released"));
        var other = Acquire(Req("other", "shared", 1024), snap);
        Assert.True(other.Ok, other.Error);
        Assert.True(GpuLeaseStore.Release(_dir, other.Lease!.Id, Now.AddSeconds(11), "released"));

        // 过期：ttl=1s，时间推进后不再 active；新的 Acquire 会把过期项写为 expired 终态
        var exp = Acquire(Req("exp", "shared", 100), snap, Now, ttl: 1);
        Assert.True(exp.Ok, exp.Error);
        Assert.Empty(GpuLeaseStore.List(_dir, Now.AddSeconds(2)));
        var count = GpuLeaseStore.ExpireStale(_dir, Now.AddSeconds(2));
        Assert.True(count >= 1);
        var all = GpuLeaseStore.List(_dir, Now.AddSeconds(2), includeInactive: true);
        var expired = all.Single(l => l.Id == exp.Lease!.Id);
        Assert.Equal(GpuLeaseStatus.Expired, expired.Status);
        Assert.Equal("expired", expired.EndReason);
        Assert.Equal(Now.AddSeconds(2), expired.EndUtc);
    }

    [Fact]
    public void RenewIfNeeded_ExtendsExpiryBeforeHalfTtl()
    {
        var snap = Snapshot(Dev(0, 2048, 0));
        var a = Acquire(Req("demo", "shared", 100), snap, Now, ttl: 100);
        Assert.True(a.Ok, a.Error);
        Assert.Equal(Now.AddSeconds(100), a.Lease!.ExpiresUtc);
        Assert.True(GpuLeaseStore.RenewIfNeeded(_dir, a.Lease.Id, Now.AddSeconds(60), 100));
        var renewed = GpuLeaseStore.LoadLatest(_dir)[a.Lease.Id];
        Assert.Equal(Now.AddSeconds(160), renewed.ExpiresUtc);
        Assert.Equal(GpuLeaseStatus.Active, renewed.Status);
        Assert.True(GpuLeaseStore.Release(_dir, a.Lease.Id, Now.AddSeconds(70), "released"));
        Assert.False(GpuLeaseStore.RenewIfNeeded(_dir, a.Lease.Id, Now.AddSeconds(80), 100));
    }

    [Fact]
    public void ConcurrentAcquire_IsSerializedByFileLock()
    {
        var snap = Snapshot(Dev(0, 1536, 0));   // capacity 1024 MB
        int ok = 0;
        Parallel.For(0, 6, i =>
        {
            var r = GpuLeaseStore.Acquire(_dir, new GpuLeaseRequest
            {
                Project = "p" + i.ToString(CultureInfo.InvariantCulture),
                Mode = "shared", GpuIndex = 0, MemoryMb = 400,
                OwnerKind = "run", OwnerId = "p" + i.ToString(CultureInfo.InvariantCulture), OwnerPid = 1
            }, snap, Now);
            if (r.Ok) Interlocked.Increment(ref ok);
        });
        Assert.Equal(2, ok);
        Assert.Equal(2, GpuLeaseStore.List(_dir, Now.AddSeconds(1)).Count);
    }

    [Fact]
    public void CommandFlags_ParseAndValidate()
    {
        var run = RunCommand.Parse(new[]
        {
            "--project", "videoai", "--gpu-memory-mb", "13312", "--gpu-mode", "exclusive",
            "--gpu-index", "1", "--", "true"
        }, out var err);
        Assert.Null(err);
        var policy = RunCommand.ResolvePolicy(run!, null);
        Assert.Equal("exclusive", policy.GpuMode);
        Assert.Equal(1, policy.GpuIndex);
        Assert.Equal(new[] { 1 }, policy.GpuDevices);
        Assert.Null(RunCommand.ValidateGpuOptions(policy));

        var sub = JobCommands.ParseSubmit(new[]
        {
            "--project", "model-hub", "--gpu-memory-mb", "16000", "--gpu-mode", "exclusive",
            "--gpu-index", "0", "--", "true"
        }, out var err2);
        Assert.Null(err2);
        Assert.Equal("exclusive", sub!.GpuMode);
        Assert.Equal(0, sub.GpuIndex);

        // 索引不在 --gpu-devices 内 / 无显存给模式 → 校验拒绝
        var mismatch = RunCommand.ResolvePolicy(new RunCommand.Options
        {
            GpuMemoryMb = 1024, GpuDevices = new[] { 0 }, GpuIndex = 1
        }, null);
        Assert.Contains("--gpu-index", RunCommand.ValidateGpuOptions(mismatch));

        var modeNoMem = RunCommand.ResolvePolicy(new RunCommand.Options { GpuMode = "exclusive" }, null);
        Assert.Contains("--gpu-memory-mb", RunCommand.ValidateGpuOptions(modeNoMem));

        // 解析非法值
        foreach (var args in new[]
        {
            new[] { "--gpu-memory-mb", "100", "--gpu-mode", "bogus", "--", "true" },
            new[] { "--gpu-memory-mb", "100", "--gpu-index", "-1", "--", "true" },
            new[] { "--gpu-memory-mb", "100", "--gpu-index", "64", "--", "true" }
        })
        {
            Assert.Null(RunCommand.Parse(args, out var e1)); Assert.NotNull(e1);
            Assert.Null(JobCommands.ParseSubmit(args, out _));
        }

        // 单卡自动定位；多卡无索引 RequestedGpuIndex 返回 null -> fail-closed
        var single = Snapshot(Dev(0, 2048, 0));
        var multi = Snapshot(Dev(0, 2048, 0), Dev(1, 2048, 0));
        Assert.Equal(0, RunCommand.RequestedGpuIndex(new RunCommand.RunPolicy { GpuMemoryMb = 100 }, single));
        Assert.Null(RunCommand.RequestedGpuIndex(new RunCommand.RunPolicy { GpuMemoryMb = 100 }, multi));
        Assert.Equal(1, RunCommand.RequestedGpuIndex(new RunCommand.RunPolicy { GpuMemoryMb = 100, GpuIndex = 1 }, multi));
    }

    [Fact]
    public void Worker_ReleasesLease_OnTerminalAndReconciler_OnLost()
    {
        var dir = Path.Combine(_dir, "worker");
        Directory.CreateDirectory(dir);
        var snap = Snapshot(Dev(0, 2048, 0));
        var acq = GpuLeaseStore.Acquire(dir, new GpuLeaseRequest
        {
            Project = "demo", Mode = "shared", GpuIndex = 0, MemoryMb = 512,
            OwnerKind = "job", OwnerId = "job1", OwnerPid = 1
        }, snap, Now);
        Assert.True(acq.Ok, acq.Error);
        var argv = OperatingSystem.IsWindows()
            ? new[] { "cmd.exe", "/c", "echo ok" }
            : new[] { "/bin/sh", "-c", "echo ok" };
        var job = new JobRecord
        {
            Id = "job1", Project = "demo", Argv = argv, Cwd = dir, Unit = "mempilot-test.service",
            PolicyGroup = "default", Priority = 5, Status = JobStatus.Queued,
            CreatedUtc = Now, SampleIntervalMs = 100,
            GpuDevices = new[] { 0 }, GpuMemoryMb = 512, GpuMode = "shared", GpuIndex = 0,
            GpuLeaseId = acq.Lease!.Id
        };
        var store = new SessionStore(dir);
        Assert.True(store.TryAppendJob(job, Now.ToLocalTime()));
        Assert.Equal(0, JobWorker.RunJob("job1", dir));
        Assert.Equal(JobStatus.Succeeded, store.FindJob("job1")!.Status);
        var all = GpuLeaseStore.List(dir, DateTime.UtcNow, includeInactive: true);
        var released = all.Single(l => l.Id == acq.Lease.Id);
        Assert.Equal(GpuLeaseStatus.Released, released.Status);
        Assert.Equal("job-succeeded", released.EndReason);

        // 对账 lost 释放租约
        var dir2 = Path.Combine(_dir, "lost");
        Directory.CreateDirectory(dir2);
        var acq2 = GpuLeaseStore.Acquire(dir2, new GpuLeaseRequest
        {
            Project = "lost", Mode = "shared", GpuIndex = 0, MemoryMb = 256,
            OwnerKind = "job", OwnerId = "job2", OwnerPid = 1
        }, snap, Now);
        Assert.True(acq2.Ok, acq2.Error);
        var store2 = new SessionStore(dir2);
        Assert.True(store2.TryAppendJob(new JobRecord
        {
            Id = "job2", Argv = new[] { "true" }, Unit = "mempilot-lost.service",
            Status = JobStatus.Queued, CreatedUtc = Now, SampleIntervalMs = 100,
            GpuLeaseId = acq2.Lease!.Id
        }, Now.ToLocalTime()));
        var lost = JobReconciler.ReconcileLost(store2, Array.Empty<string>(), Now.AddMinutes(5), 15);
        Assert.Single(lost);
        Assert.Equal(JobStatus.Lost, lost[0].Status);
        var rel = GpuLeaseStore.List(dir2, Now.AddMinutes(5), includeInactive: true).Single(l => l.Id == acq2.Lease.Id);
        Assert.Equal(GpuLeaseStatus.Released, rel.Status);
        Assert.Equal("job_lost", rel.EndReason);
    }

    [Fact]
    public void WebGpuLeasesEndpoint_AndCapabilities()
    {
        var dir = Path.Combine(_dir, "web");
        Directory.CreateDirectory(dir);
        var snap = Snapshot(Dev(0, 2048, 0));
        var acq = GpuLeaseStore.Acquire(dir, new GpuLeaseRequest
        {
            Project = "demo", Mode = "exclusive", GpuIndex = 0, MemoryMb = 512,
            OwnerKind = "run", OwnerId = "s1", OwnerPid = 1
        }, snap, Now);
        Assert.True(acq.Ok, acq.Error);
        var ctx = new NodeWebContext
        {
            DataDir = dir,
            Store = new SessionStore(dir),
            UtcNow = () => Now.AddSeconds(5),
            LocalNow = () => Now.AddSeconds(5).ToLocalTime(),
            Version = "0.101.0"
        };
        var (status, _, body) = NodeWebRoutes.Handle(ctx, "GET", "/api/node/gpu/leases", "", null, null);
        Assert.Equal(200, status);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
        var lease = doc.RootElement.GetProperty("leases")[0];
        Assert.Equal("demo", lease.GetProperty("project").GetString());
        Assert.Equal("exclusive", lease.GetProperty("mode").GetString());
        Assert.Equal(512, lease.GetProperty("memoryMb").GetInt32());

        var (mstatus, _, mbody) = NodeWebRoutes.Handle(ctx, "GET", "/api/node/meta", "", null, null);
        Assert.Equal(200, mstatus);
        Assert.Contains("\"gpu-leases\"", mbody);
    }
}
