using System.Globalization;
using System.Text.Json;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Cli;
using MemPilot.Node.Config;
using MemPilot.Node.Gpu;
using MemPilot.Node.Jobs;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;
using MemPilot.Node.Web;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.98.0：GPU 探测（nvidia-smi CSV 解析、[N/A]、单位换算、进程归属、不可用诚实语义）。</summary>
public class NodeGpuProbeTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-gpu-probe-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private const string TwoDevicesCsv =
        "0, NVIDIA GeForce RTX 4090, GPU-aaaa-bbbb, 24564, 18211, 6353, 43, 12, 55, 120.5, 450.0\n" +
        "1, NVIDIA GeForce RTX 3060, GPU-cccc-dddd, 12288, 1024, 11264, 0, [N/A], [Not Supported], [N/A], [N/A]\n";

    [Fact]
    public void ParseDevices_ConvertsMiB_AndHandlesNaValues()
    {
        var devices = GpuProbe.ParseDevices(TwoDevicesCsv);
        Assert.Equal(2, devices.Count);
        var a = devices[0];
        Assert.Equal(0, a.Index);
        Assert.Equal("NVIDIA GeForce RTX 4090", a.Name);
        Assert.Equal("GPU-aaaa-bbbb", a.Uuid);
        Assert.Equal(24564L * 1024 * 1024, a.MemoryTotalBytes);
        Assert.Equal(18211L * 1024 * 1024, a.MemoryUsedBytes);
        Assert.Equal(6353L * 1024 * 1024, a.MemoryFreeBytes);
        Assert.Equal(43, a.UtilizationGpuPercent!.Value);
        Assert.Equal(12, a.UtilizationMemoryPercent!.Value);
        Assert.Equal(55, a.TemperatureC!.Value);
        Assert.Equal(120.5, a.PowerDrawW!.Value);
        Assert.Equal(450.0, a.PowerLimitW!.Value);

        var b = devices[1];
        Assert.Equal(1, b.Index);
        Assert.Equal(12288L * 1024 * 1024, b.MemoryTotalBytes);
        Assert.Equal(0, b.UtilizationGpuPercent!.Value);
        Assert.Null(b.UtilizationMemoryPercent);
        Assert.Null(b.TemperatureC);
        Assert.Null(b.PowerDrawW);
        Assert.Null(b.PowerLimitW);
    }

    private CgroupV2 MakeCgroup(params (string Unit, int[] Pids)[] units)
    {
        var root = Path.Combine(_dir, "cgroup");
        var manager = "/user.slice/user-1000.slice/user@1000.service";
        var slice = Path.Combine(root, "user.slice", "user-1000.slice", "user@1000.service", "mempilot.slice");
        Directory.CreateDirectory(slice);
        foreach (var (unit, pids) in units)
        {
            var d = Path.Combine(slice, unit);
            Directory.CreateDirectory(d);
            File.WriteAllLines(Path.Combine(d, "cgroup.procs"),
                pids.Select(p => p.ToString(CultureInfo.InvariantCulture)));
        }
        return new CgroupV2(root, manager);
    }

    [Fact]
    public void Collect_ParsesDevicesProcesses_AndAttributesCgroupUnits()
    {
        var cgroup = MakeCgroup(
            ("mempilot-low-20261227120000-100-aaaa1111.scope", new[] { 1234 }),
            ("mempilot-ai-20261227120001-101-bbbb2222.service", new[] { 5678 }));
        var calls = new List<string>();
        Func<string, IReadOnlyList<string>, (int, string, string)> runner = (file, args) =>
        {
            Assert.Equal("nvidia-smi", file);
            var joined = string.Join(" ", args);
            calls.Add(joined);
            if (joined.Contains("--query-gpu=", StringComparison.Ordinal))
                return (0, TwoDevicesCsv, "");
            if (joined.Contains("--query-compute-apps=", StringComparison.Ordinal))
                return (0,
                    "1234, GPU-aaaa-bbbb, 4096\n"
                    + "5678, GPU-cccc-dddd, 512\n"
                    + "9999, GPU-aaaa-bbbb, 128\n"
                    + "bad, GPU-aaaa-bbbb, 64\n", "");
            return (1, "", "unexpected query");
        };

        var snap = GpuProbe.Collect(runner, cgroup, () => Now);

        Assert.True(snap.Available);
        Assert.Equal(1, snap.SchemaVersion);
        Assert.Equal("nvidia-smi", snap.Tool);
        Assert.Equal("nvidia", snap.Vendor);
        Assert.Equal(Now, snap.T);
        Assert.Null(snap.Error);
        Assert.Equal(2, snap.Devices.Length);
        Assert.Equal(3, snap.Processes.Length);
        Assert.Contains(calls, c => c.Contains("--query-gpu=", StringComparison.Ordinal) && c.Contains("--format=csv,noheader,nounits", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.Contains("--query-compute-apps=", StringComparison.Ordinal));

        var p1234 = snap.Processes.Single(p => p.Pid == 1234);
        Assert.Equal(0, p1234.GpuIndex!.Value);
        Assert.Equal("GPU-aaaa-bbbb", p1234.GpuUuid);
        Assert.Equal(4096L * 1024 * 1024, p1234.UsedMemoryBytes);
        Assert.Equal("mempilot-low-20261227120000-100-aaaa1111.scope", p1234.Unit);

        var p5678 = snap.Processes.Single(p => p.Pid == 5678);
        Assert.Equal(1, p5678.GpuIndex!.Value);
        Assert.Equal("mempilot-ai-20261227120001-101-bbbb2222.service", p5678.Unit);

        var p9999 = snap.Processes.Single(p => p.Pid == 9999);
        Assert.Equal(0, p9999.GpuIndex!.Value);
        Assert.Null(p9999.Unit);
    }

    [Fact]
    public void Collect_RunnerFailureThrowOrEmpty_ReportsUnavailableWithError()
    {
        var failed = GpuProbe.Collect((_, _) => (-1, "", "nvidia-smi: command not found"), null, () => Now);
        Assert.False(failed.Available);
        Assert.Contains("command not found", failed.Error);
        Assert.Empty(failed.Devices);
        Assert.Empty(failed.Processes);
        Assert.Equal(Now, failed.T);
        Assert.Equal("nvidia-smi", failed.Tool);

        var thrown = GpuProbe.Collect((_, _) => throw new InvalidOperationException("boom"), null, () => Now);
        Assert.False(thrown.Available);
        Assert.Contains("boom", thrown.Error);

        var empty = GpuProbe.Collect((_, _) => (0, "", ""), null, () => Now);
        Assert.False(empty.Available);
        Assert.Contains("no GPU devices", empty.Error);
    }

    [Fact]
    public void Collect_ProcessQueryFailure_KeepsDevicesAndAvailable()
    {
        Func<string, IReadOnlyList<string>, (int, string, string)> runner = (_, args) =>
            string.Join(" ", args).Contains("--query-gpu=", StringComparison.Ordinal)
                ? (0, "0, RTX 4090, GPU-a, 1000, 100, 900, 10, 5, 40, 50, 200\n", "")
                : (1, "", "compute apps not supported");
        var snap = GpuProbe.Collect(runner, null, () => Now);
        Assert.True(snap.Available);
        Assert.Single(snap.Devices);
        Assert.Empty(snap.Processes);
        Assert.Null(snap.Error);
    }
}

/// <summary>v0.98.0：提交时 GPU 准入（设备存在性 + 显存余量 + 不可用 fail-closed）。</summary>
public class NodeGpuAdmissionTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

    private static GpuSnapshot Snap(params GpuDevice[] devices) => new()
    {
        SchemaVersion = 1, Available = true, Tool = "nvidia-smi", Vendor = "nvidia", T = Now,
        Devices = devices, Processes = Array.Empty<GpuProcess>()
    };

    private static GpuDevice Dev(int index, long? freeMb) => new()
    {
        Index = index, Name = "GPU" + index.ToString(CultureInfo.InvariantCulture),
        MemoryFreeBytes = freeMb is long mb ? mb * 1024L * 1024L : null
    };

    [Fact]
    public void Check_NoRequest_PassesEvenWithoutProbe()
    {
        var r = GpuAdmission.Check(null, null, null);
        Assert.True(r.Ok);
        Assert.Null(r.Error);
    }

    [Fact]
    public void Check_DevicesOnly_ValidatesIndices_AndFailsClosedWhenProbeUnavailable()
    {
        var snap = Snap(Dev(0, 1000), Dev(1, 2000));
        Assert.True(GpuAdmission.Check(snap, new[] { 1 }, null).Ok);

        var missing = GpuAdmission.Check(snap, new[] { 2 }, null);
        Assert.False(missing.Ok);
        Assert.Contains("device 2 not found", missing.Error);

        var noProbe = GpuAdmission.Check(new GpuSnapshot { Available = false, Error = "nvidia-smi missing" }, new[] { 0 }, null);
        Assert.False(noProbe.Ok);
        Assert.Contains("nvidia-smi missing", noProbe.Error);

        Assert.False(GpuAdmission.Check(null, new[] { 0 }, null).Ok);
    }

    [Fact]
    public void Check_Memory_SumsSelectedDevices_AndRejectsInsufficient()
    {
        var snap = Snap(Dev(0, 1000), Dev(1, 2000));
        Assert.True(GpuAdmission.Check(snap, null, 2500).Ok);

        var insufficient = GpuAdmission.Check(snap, null, 3500);
        Assert.False(insufficient.Ok);
        Assert.Contains("3500", insufficient.Error);
        Assert.Contains("3000", insufficient.Error);

        var single = GpuAdmission.Check(snap, new[] { 0 }, 1500);
        Assert.False(single.Ok);
        Assert.Contains("1000", single.Error);
        Assert.True(GpuAdmission.Check(snap, new[] { 0 }, 500).Ok);

        var unknownFree = GpuAdmission.Check(Snap(Dev(0, null)), null, 100);
        Assert.False(unknownFree.Ok);
        Assert.Contains("free memory unknown", unknownFree.Error);

        var unavailable = GpuAdmission.Check(new GpuSnapshot { Available = false, Error = "nvidia-smi missing" }, null, 100);
        Assert.False(unavailable.Ok);
        Assert.Contains("nvidia-smi missing", unavailable.Error);
    }
}

/// <summary>v0.98.0：资源列表规范化、policy 组默认、CLI 解析、systemd 参数、深层 cgroup 读取与记录。</summary>
public class NodeResourceLimitTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-limits-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void ResourceLimits_Cpuset_NormalizesAndRejectsInvalid()
    {
        Assert.True(ResourceLimits.TryNormalizeCpus("2,0-1", out var n));
        Assert.Equal("0-2", n);
        Assert.True(ResourceLimits.TryNormalizeCpus("3,1,2", out n));
        Assert.Equal("1-3", n);
        Assert.True(ResourceLimits.TryNormalizeCpus("0-3,8", out n));
        Assert.Equal("0-3,8", n);
        Assert.True(ResourceLimits.TryNormalizeCpus("  ", out n));
        Assert.Null(n);

        foreach (var bad in new[] { "a", "1-", "3-1", "0,,1", "-1", "1-2-3", "0-5000" })
        {
            Assert.False(ResourceLimits.TryNormalizeCpus(bad, out _), bad);
        }
    }

    [Fact]
    public void ResourceLimits_GpuDevices_ParsesNormalizesAndFormats()
    {
        Assert.True(ResourceLimits.TryParseGpuDevices("1,0", out var d));
        Assert.Equal(new[] { 0, 1 }, d);
        Assert.True(ResourceLimits.TryParseGpuDevices("0,0", out d));
        Assert.Equal(new[] { 0 }, d);
        Assert.True(ResourceLimits.TryParseGpuDevices(null, out d));
        Assert.Null(d);
        foreach (var bad in new[] { "a", "64", "0,,1", "-1" })
            Assert.False(ResourceLimits.TryParseGpuDevices(bad, out _), bad);
        var many = string.Join(",", Enumerable.Repeat("0", 17));
        Assert.False(ResourceLimits.TryParseGpuDevices(many, out _));

        Assert.True(ResourceLimits.TryNormalizeGpuDevices(new[] { 2, 1 }, out var norm));
        Assert.Equal(new[] { 1, 2 }, norm);
        Assert.False(ResourceLimits.TryNormalizeGpuDevices(new[] { -1 }, out _));
        Assert.False(ResourceLimits.TryNormalizeGpuDevices(new[] { 64 }, out _));
        Assert.False(ResourceLimits.TryNormalizeGpuDevices(Array.Empty<int>(), out _));
        Assert.Equal("0,1", ResourceLimits.FormatGpuDevices(new[] { 0, 1 }));
        Assert.Equal("", ResourceLimits.FormatGpuDevices(null));
    }

    [Fact]
    public void PolicyConfig_NormalizesNewGroupDefaults()
    {
        var cfg = PolicyConfigFile.Parse("""
            {"groups":{
              "g":{"priority":5,"freezable":true,"memoryMinMb":128,"cpus":"2,0-1","ioWeight":500,"gpuDevices":[1,0],"gpuMemoryMb":2048},
              "bad":{"priority":5,"cpus":"nope","ioWeight":99999,"gpuDevices":[-1],"memoryMinMb":99999999,"gpuMemoryMb":0}
            }}
            """);
        var g = cfg.FindGroup("g")!;
        Assert.Equal(128, g.MemoryMinMb);
        Assert.Equal("0-2", g.Cpus);
        Assert.Equal(500, g.IoWeight);
        Assert.Equal(new[] { 0, 1 }, g.GpuDevices);
        Assert.Equal(2048, g.GpuMemoryMb);

        var bad = cfg.FindGroup("bad")!;
        Assert.Null(bad.Cpus);
        Assert.Null(bad.GpuDevices);
        Assert.Equal(ResourceLimits.MaxIoWeight, bad.IoWeight);
        Assert.Equal(SystemdRunArgs.MaxMemoryMb, bad.MemoryMinMb);
        Assert.Equal(1, bad.GpuMemoryMb);
    }

    [Fact]
    public void ResolvePolicy_CliOverridesGroup_ForDeepIsolationAndGpu()
    {
        var cfg = PolicyConfigFile.Parse("""
            {"groups":{"g":{"priority":3,"memoryMinMb":64,"cpus":"0-1","ioWeight":200,"gpuDevices":[0],"gpuMemoryMb":1000}}}
            """);
        var fromGroup = RunCommand.ResolvePolicy(new RunCommand.Options { Group = "g" }, cfg);
        Assert.Equal(64L * 1024 * 1024, fromGroup.MemoryMinBytes);
        Assert.Equal("0-1", fromGroup.Cpus);
        Assert.Equal(200, fromGroup.IoWeight);
        Assert.Equal(new[] { 0 }, fromGroup.GpuDevices);
        Assert.Equal(1000, fromGroup.GpuMemoryMb);

        var cli = RunCommand.Parse(new[]
        {
            "--group", "g", "--memory-min-mb", "32", "--cpus", "2-3", "--io-weight", "300",
            "--gpu-devices", "1,0", "--gpu-memory-mb", "500", "--", "true"
        }, out var err);
        Assert.Null(err);
        var fromCli = RunCommand.ResolvePolicy(cli!, cfg);
        Assert.Equal(32L * 1024 * 1024, fromCli.MemoryMinBytes);
        Assert.Equal("2-3", fromCli.Cpus);
        Assert.Equal(300, fromCli.IoWeight);
        Assert.Equal(new[] { 0, 1 }, fromCli.GpuDevices);
        Assert.Equal(500, fromCli.GpuMemoryMb);

        var defaults = RunCommand.ResolvePolicy(new RunCommand.Options(), null);
        Assert.Null(defaults.MemoryMinBytes);
        Assert.Null(defaults.Cpus);
        Assert.Null(defaults.IoWeight);
        Assert.Null(defaults.GpuDevices);
        Assert.Null(defaults.GpuMemoryMb);
    }

    [Fact]
    public void ParseCommands_NewFlags_ValidAndInvalid()
    {
        var o = RunCommand.Parse(new[]
        {
            "--cpus", "2,0-1", "--memory-min-mb", "64", "--io-weight", "500",
            "--gpu-devices", "1,0", "--gpu-memory-mb", "2048", "--", "echo", "hi"
        }, out var err);
        Assert.Null(err);
        Assert.Equal("0-2", o!.Cpus);
        Assert.Equal(64, o.MemoryMinMb);
        Assert.Equal(500, o.IoWeight);
        Assert.Equal(new[] { 0, 1 }, o.GpuDevices);
        Assert.Equal(2048, o.GpuMemoryMb);

        var sub = JobCommands.ParseSubmit(new[]
        {
            "--cpus", "1-2", "--memory-min-mb", "32", "--io-weight", "300",
            "--gpu-devices", "0", "--gpu-memory-mb", "1024", "--", "echo", "hi"
        }, out var err2);
        Assert.Null(err2);
        Assert.Equal("1-2", sub!.Cpus);
        Assert.Equal(32, sub.MemoryMinMb);
        Assert.Equal(300, sub.IoWeight);
        Assert.Equal(new[] { 0 }, sub.GpuDevices);
        Assert.Equal(1024, sub.GpuMemoryMb);

        foreach (var args in new[]
        {
            new[] { "--cpus", "3-1", "--", "true" },
            new[] { "--memory-min-mb", "0", "--", "true" },
            new[] { "--io-weight", "0", "--", "true" },
            new[] { "--io-weight", "10001", "--", "true" },
            new[] { "--gpu-devices", "x", "--", "true" },
            new[] { "--gpu-memory-mb", "0", "--", "true" }
        })
        {
            Assert.Null(RunCommand.Parse(args, out var e));
            Assert.NotNull(e);
            Assert.Null(JobCommands.ParseSubmit(args, out _));
        }
    }

    [Fact]
    public void BuildArgs_AddsDeepIsolationAndGpuEnv_OnScopeAndService()
    {
        const string scope = "mempilot-low-20261227120000-1-abcd1234.scope";
        const string service = "mempilot-low-20261227120000-1-abcd1235.service";
        var scopeArgs = SystemdRunArgs.BuildArgs(scope, CgroupV2.DefaultSlice, "echo", new[] { "hi" }, 1024L,
            memoryMinBytes: 2048L, cpus: "0-1", ioWeight: 500, gpuDevices: new[] { 0, 1 });
        Assert.Contains("--property=MemoryMin=2048", scopeArgs);
        Assert.Contains("--property=AllowedCPUs=0-1", scopeArgs);
        Assert.Contains("--property=IOWeight=500", scopeArgs);
        Assert.Contains("--setenv=CUDA_VISIBLE_DEVICES=0,1", scopeArgs);

        var serviceArgs = SystemdRunArgs.BuildServiceArgs(service, CgroupV2.DefaultSlice, "echo", new[] { "hi" }, 1024L,
            memoryMinBytes: 2048L, cpus: "0-1", ioWeight: 500, gpuDevices: new[] { 0, 1 });
        Assert.Contains("--property=MemoryMin=2048", serviceArgs);
        Assert.Contains("--property=AllowedCPUs=0-1", serviceArgs);
        Assert.Contains("--property=IOWeight=500", serviceArgs);
        Assert.Contains("--setenv=CUDA_VISIBLE_DEVICES=0,1", serviceArgs);

        var plain = SystemdRunArgs.BuildArgs(scope, CgroupV2.DefaultSlice, "echo", new[] { "hi" }, null);
        Assert.DoesNotContain(plain, a => a.Contains("MemoryMin=", StringComparison.Ordinal)
            || a.Contains("AllowedCPUs=", StringComparison.Ordinal)
            || a.Contains("IOWeight=", StringComparison.Ordinal)
            || a.Contains("CUDA_VISIBLE_DEVICES=", StringComparison.Ordinal));
    }

    [Fact]
    public void JobSubmitter_CarriesNewLimits_AndAdmissionBlocksBeforeRecording()
    {
        var cfg = PolicyConfigFile.Parse("""
            {"groups":{"g":{"priority":3,"cpus":"2,0-1","memoryMinMb":64,"ioWeight":500,"gpuDevices":[1,0],"gpuMemoryMb":1024}}}
            """);
        var policy = RunCommand.ResolvePolicy(new RunCommand.Options { Group = "g" }, cfg);
        var o = new JobSubmitOptions { Group = "g", Project = "demo", Command = new List<string> { "echo", "hi" }, GpuIndex = 0 };
        var rec = JobSubmitter.BuildRecord(o, policy, NodeConfigFile.Defaults(), "job1",
            "mempilot-g-20261227120000-1-abcd1234.service", Now);
        Assert.Equal(64L * 1024 * 1024, rec.MemoryMinBytes);
        Assert.Equal("0-2", rec.Cpus);
        Assert.Equal(500, rec.IoWeight);
        Assert.Equal(new[] { 0, 1 }, rec.GpuDevices);
        Assert.Equal(1024, rec.GpuMemoryMb);
        Assert.Equal("shared", rec.GpuMode);
        Assert.Null(rec.GpuIndex);   // 组配置无 gpuIndex；提交时 o.GpuIndex=0 决定实际目标

        var args = JobSubmitter.BuildSubmitArgs(rec, "mempilot", "/data");
        Assert.Contains("--property=MemoryMin=67108864", args);
        Assert.Contains("--property=AllowedCPUs=0-2", args);
        Assert.Contains("--property=IOWeight=500", args);
        Assert.Contains("--setenv=CUDA_VISIBLE_DEVICES=0,1", args);

        // 准入拒绝：不写 job、不调 systemd-run
        var blockedDir = Path.Combine(_dir, "blocked");
        Directory.CreateDirectory(blockedDir);
        var calls = 0;
        Func<string, IReadOnlyList<string>, (int, string, string)> runner = (_, _) => { calls++; return (0, "", ""); };
        var low = new GpuSnapshot
        {
            SchemaVersion = 1, Available = true, Tool = "nvidia-smi", Vendor = "nvidia", T = Now,
            Devices = new[] { new GpuDevice { Index = 0, Name = "RTX",
                MemoryTotalBytes = 512L * 1024 * 1024, MemoryUsedBytes = 400L * 1024 * 1024,
                MemoryFreeBytes = 100L * 1024 * 1024 } },
            Processes = Array.Empty<GpuProcess>()
        };
        var denied = JobSubmitter.Submit(o, blockedDir, NodeConfigFile.Defaults(), cfg, "mempilot", "systemd-run",
            runner, utcNow: () => Now, pidProvider: () => 123, localNow: () => Now, gpuProbe: () => low);
        Assert.False(denied.Ok);
        Assert.Contains("GPU admission rejected", denied.Error);
        Assert.Equal(0, calls);
        Assert.Empty(Directory.GetFiles(blockedDir, "jobs-*.jsonl"));
        Assert.False(File.Exists(Path.Combine(blockedDir, "gpu-leases.jsonl")));

        // 准入通过：记录与参数带新字段
        var okDir = Path.Combine(_dir, "ok");
        Directory.CreateDirectory(okDir);
        var rich = new GpuSnapshot
        {
            SchemaVersion = 1, Available = true, Tool = "nvidia-smi", Vendor = "nvidia", T = Now,
            Devices = new[]
            {
                new GpuDevice { Index = 0, Name = "GPU0",
                    MemoryTotalBytes = 4096L * 1024 * 1024, MemoryUsedBytes = 2048L * 1024 * 1024,
                    MemoryFreeBytes = 2048L * 1024 * 1024 },
                new GpuDevice { Index = 1, Name = "GPU1",
                    MemoryTotalBytes = 4096L * 1024 * 1024, MemoryUsedBytes = 2048L * 1024 * 1024,
                    MemoryFreeBytes = 2048L * 1024 * 1024 }
            },
            Processes = Array.Empty<GpuProcess>()
        };
        var ok = JobSubmitter.Submit(o, okDir, NodeConfigFile.Defaults(), cfg, "mempilot", "systemd-run",
            runner, utcNow: () => Now, pidProvider: () => 123, localNow: () => Now, gpuProbe: () => rich);
        Assert.True(ok.Ok, ok.Error);
        Assert.Equal(1, calls);
        var stored = new SessionStore(okDir).FindJob(ok.Job!.Id)!;
        Assert.Equal("0-2", stored.Cpus);
        Assert.Equal(64L * 1024 * 1024, stored.MemoryMinBytes);
        Assert.Equal(500, stored.IoWeight);
        Assert.Equal(new[] { 0, 1 }, stored.GpuDevices);
        Assert.Equal(1024, stored.GpuMemoryMb);
        Assert.Equal("shared", stored.GpuMode);
        Assert.Equal(0, stored.GpuIndex);
        Assert.StartsWith("gl-", stored.GpuLeaseId);
        var active = GpuLeaseStore.List(okDir, Now.AddMinutes(1));
        Assert.Single(active);
        Assert.Equal("demo", active[0].Project);
        Assert.Equal(1024, active[0].MemoryMb);
        Assert.Equal("job", active[0].OwnerKind);
        Assert.Equal(stored.Id, active[0].OwnerId);
    }

    [Fact]
    public void ScopeStats_ReadsDeepControllers_AndAggregatorTracksMaxima()
    {
        var unit = "mempilot-low-20261227120000-1-abcd1234.scope";
        var scopeDir = Path.Combine(_dir, "scope");
        Directory.CreateDirectory(scopeDir);
        File.WriteAllText(Path.Combine(scopeDir, "memory.min"), "1048576");
        File.WriteAllText(Path.Combine(scopeDir, "cpuset.cpus"), "0-3");
        File.WriteAllText(Path.Combine(scopeDir, "io.weight"), "default 300\n8:0 500\n");
        File.WriteAllText(Path.Combine(scopeDir, "cpu.stat"),
            "usage_usec 1000\nnr_periods 10\nnr_throttled 2\nthrottled_usec 500\n");
        File.WriteAllText(Path.Combine(scopeDir, "memory.events"),
            "low 0\nhigh 1\nmax 3\noom 2\noom_kill 1\n");
        File.WriteAllText(Path.Combine(scopeDir, "memory.current"), "2048");

        var stats = CgroupV2.ReadScopeStats(scopeDir, unit)!;
        Assert.Equal(1048576, stats.MemoryMinBytes);
        Assert.Equal("0-3", stats.Cpus);
        Assert.Equal(300, stats.IoWeight);
        Assert.Equal(1000, stats.CpuUsageUsec);
        Assert.Equal(500, stats.CpuThrottledUsec);
        Assert.Equal(2, stats.CpuThrottledCount);
        Assert.Equal(1, stats.OomKills);
        Assert.Equal(3, stats.MemoryMaxEvents);

        var agg = new SessionAggregator();
        agg.Observe(stats);
        agg.Observe(new ScopeStats
        {
            CpuUsageUsec = 2000, CpuThrottledUsec = 900, OomKills = 2, MemoryMaxEvents = 5, MemoryCurrentBytes = 4096
        });
        Assert.Equal(900, agg.CpuThrottledUsec);
        Assert.Equal(2, agg.OomKills);
        Assert.Equal(5, agg.MemoryMaxEvents);
        Assert.Equal(2000, agg.CpuUsageUsec);
    }

    [Fact]
    public void Worker_SetsCudaVisibleDevices_ForChildProcess()
    {
        var dir = Path.Combine(_dir, "worker");
        Directory.CreateDirectory(dir);
        var argv = OperatingSystem.IsWindows()
            ? new[] { "cmd.exe", "/c", "echo CUDA=%CUDA_VISIBLE_DEVICES%" }
            : new[] { "/bin/sh", "-c", "echo CUDA=$CUDA_VISIBLE_DEVICES" };
        var job = new JobRecord
        {
            Id = "gpu1", Argv = argv, Cwd = dir, Unit = "mempilot-gpu.service",
            PolicyGroup = "default", Priority = 5, Status = JobStatus.Queued,
            CreatedUtc = DateTime.UtcNow, SampleIntervalMs = 100,
            GpuDevices = new[] { 0, 1 }, GpuMemoryMb = 512
        };
        var store = new SessionStore(dir);
        Assert.True(store.TryAppendJob(job));

        Assert.Equal(0, JobWorker.RunJob("gpu1", dir));
        var log = File.ReadAllText(SessionStore.JobLogPathFor(dir, "gpu1"));
        Assert.Contains("CUDA=0,1", log);
        var stored = store.FindJob("gpu1")!;
        Assert.Equal(JobStatus.Succeeded, stored.Status);
        Assert.Equal(new[] { 0, 1 }, stored.GpuDevices);
        Assert.Equal(512, stored.GpuMemoryMb);
    }
}

/// <summary>v0.98.0：GPU CLI 输出（真实环境可能可用或不可用，但 JSON 契约与退出码必须一致）。</summary>
[Collection("node-cli-env")]
public class NodeGpuCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-gpu-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldDataDir = Environment.GetEnvironmentVariable("MEMPILOT_DATA_DIR");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", _oldDataDir);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static (int Code, string Out, string Err) Capture(Func<int> action)
    {
        var oldOut = Console.Out;
        var oldErr = Console.Error;
        var swOut = new StringWriter();
        var swErr = new StringWriter();
        try
        {
            Console.SetOut(swOut);
            Console.SetError(swErr);
            var code = action();
            return (code, swOut.ToString(), swErr.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
    }

    [Fact]
    public void GpuCommand_JsonShape_ExitMatchesAvailability()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", _dir);
        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "gpu", "--json" }));
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        var available = root.GetProperty("available").GetBoolean();
        Assert.Equal(available ? 0 : 1, code);
        Assert.Equal("nvidia-smi", root.GetProperty("tool").GetString());
        Assert.Equal("nvidia", root.GetProperty("vendor").GetString());
        Assert.True(root.TryGetProperty("devices", out _));
        Assert.True(root.TryGetProperty("processes", out _));
        if (!available) Assert.True(root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String);

        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "gpu", "--help" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "gpu", "--bogus" })).Code);
    }

    [Fact]
    public void ConfigCommand_ShowsNewPolicyGroupFields_InTextAndJson()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", _dir);
        File.WriteAllText(PolicyConfigFile.PathFor(_dir), """
            {"groups":{"g":{"priority":5,"freezable":true,"memoryMinMb":128,"cpus":"2,0-1","ioWeight":500,"gpuDevices":[1,0],"gpuMemoryMb":2048}}}
            """);
        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "config", "--json" }));
        Assert.Equal(0, code);
        using (var doc = JsonDocument.Parse(output))
        {
            var g = doc.RootElement.GetProperty("policy").GetProperty("groups").GetProperty("g");
            Assert.Equal("0-2", g.GetProperty("cpus").GetString());
            Assert.Equal(128, g.GetProperty("memoryMinMb").GetInt32());
            Assert.Equal(500, g.GetProperty("ioWeight").GetInt32());
            Assert.Equal(new[] { 0, 1 }, g.GetProperty("gpuDevices").EnumerateArray().Select(x => x.GetInt32()).ToArray());
            Assert.Equal(2048, g.GetProperty("gpuMemoryMb").GetInt32());
        }
        var (hcode, human, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "config" }));
        Assert.Equal(0, hcode);
        Assert.Contains("group g:", human);
        Assert.Contains("cpus 0-2", human);
        Assert.Contains("gpuDevices 0,1", human);
        Assert.Contains("gpuMemory 2048 MB", human);
    }
}

/// <summary>v0.98.0：节点 Web 的 GPU 端点、meta gpu 能力/controllers、深层 scope 字段与 doctor gpu 检查。</summary>
public class NodeGpuWebTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-gpu-web-" + Guid.NewGuid().ToString("N"));
    private const string Manager = "/user.slice/user-1000.slice/user@1000.service";
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Root => Path.Combine(_dir, "cgroup");
    private string SliceDir => Path.Combine(Root, "user.slice", "user-1000.slice", "user@1000.service", "mempilot.slice");

    private NodeWebContext Ctx(Func<GpuSnapshot>? gpu = null, Func<string[]>? controllers = null, string? token = null)
    {
        var dataDir = Path.Combine(_dir, "data-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Root);
        var controllersPath = Path.Combine(Root, "cgroup.controllers");
        if (!File.Exists(controllersPath)) File.WriteAllText(controllersPath, "memory pids cpu io cpuset\n");
        return new NodeWebContext
        {
            Cgroup = new CgroupV2(Root, Manager),
            Store = new SessionStore(dataDir),
            DataDir = dataDir,
            Token = token,
            IsLinux = true,
            Version = "0.98.0",
            UtcNow = () => Now,
            LocalNow = () => Now,
            NodeName = "edge",
            NodeId = "n-0123456789abcdef",
            GpuSnapshotProvider = gpu,
            CgroupControllersProvider = controllers
        };
    }

    private static (int Status, string ContentType, string Body) Call(NodeWebContext ctx, string method, string path,
        string query = "", string? body = null, string? auth = null)
        => NodeWebRoutes.Handle(ctx, method, path, query, body, auth);

    [Fact]
    public void Meta_IncludesGpuCapability_AndSortedControllers()
    {
        var r = Call(Ctx(), "GET", "/api/node/meta");
        Assert.Equal(200, r.Status);
        using var doc = JsonDocument.Parse(r.Body);
        var root = doc.RootElement;
        Assert.Equal(2, root.GetProperty("protocolVersion").GetInt32());
        var caps = root.GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("gpu", caps);
        Assert.Contains("job-logs", caps);
        var ctrls = root.GetProperty("controllers").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(new[] { "cpu", "cpuset", "io", "memory", "pids" }, ctrls);

        var custom = Call(Ctx(controllers: () => new[] { "pids", "cpu", "pids", " " }), "GET", "/api/node/meta");
        using var doc2 = JsonDocument.Parse(custom.Body);
        var ctrls2 = doc2.RootElement.GetProperty("controllers").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(new[] { "cpu", "pids" }, ctrls2);
    }

    [Fact]
    public void GpuEndpoint_ReturnsSnapshot_UnavailableAndErrors()
    {
        var snapshot = new GpuSnapshot
        {
            SchemaVersion = 1, Available = true, Tool = "nvidia-smi", Vendor = "nvidia", T = Now,
            Devices = new[]
            {
                new GpuDevice
                {
                    Index = 0, Name = "RTX 4090", Uuid = "GPU-a",
                    MemoryTotalBytes = 4096, MemoryUsedBytes = 1024, MemoryFreeBytes = 3072,
                    UtilizationGpuPercent = 42, TemperatureC = 55, PowerDrawW = 120.5, PowerLimitW = 450
                }
            },
            Processes = new[]
            {
                new GpuProcess { Pid = 123, GpuIndex = 0, GpuUuid = "GPU-a", UsedMemoryBytes = 512, Unit = "mempilot-x.scope" }
            }
        };
        var r = Call(Ctx(gpu: () => snapshot), "GET", "/api/node/gpu");
        Assert.Equal(200, r.Status);
        using (var doc = JsonDocument.Parse(r.Body))
        {
            var root = doc.RootElement;
            Assert.True(root.GetProperty("available").GetBoolean());
            Assert.Equal("nvidia-smi", root.GetProperty("tool").GetString());
            Assert.Equal(4096, root.GetProperty("devices")[0].GetProperty("memoryTotalBytes").GetInt64());
            Assert.Equal("mempilot-x.scope", root.GetProperty("processes")[0].GetProperty("unit").GetString());
        }

        var unavailable = Call(Ctx(gpu: () => new GpuSnapshot
        {
            SchemaVersion = 1, Available = false, Tool = "nvidia-smi", Vendor = "nvidia", T = Now,
            Error = "nvidia-smi missing", Devices = Array.Empty<GpuDevice>(), Processes = Array.Empty<GpuProcess>()
        }), "GET", "/api/node/gpu");
        Assert.Equal(200, unavailable.Status);
        using (var doc = JsonDocument.Parse(unavailable.Body))
        {
            Assert.False(doc.RootElement.GetProperty("available").GetBoolean());
            Assert.Contains("nvidia-smi missing", doc.RootElement.GetProperty("error").GetString());
        }

        var thrown = Call(Ctx(gpu: () => throw new InvalidOperationException("boom")), "GET", "/api/node/gpu");
        Assert.Equal(200, thrown.Status);
        using (var doc = JsonDocument.Parse(thrown.Body))
        {
            Assert.False(doc.RootElement.GetProperty("available").GetBoolean());
            Assert.Contains("gpu probe failed", doc.RootElement.GetProperty("error").GetString());
            Assert.Contains("boom", doc.RootElement.GetProperty("error").GetString());
        }

        var tok = Ctx(gpu: () => snapshot, token: "secret");
        Assert.Equal(401, Call(tok, "GET", "/api/node/gpu").Status);
        Assert.Equal(200, Call(tok, "GET", "/api/node/gpu", auth: "Bearer secret").Status);
    }

    [Fact]
    public void Status_ExposesDeepScopeFields()
    {
        const string unit = "mempilot-low-20261227120000-1-abcd1234.scope";
        var dir = Path.Combine(SliceDir, unit);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "cgroup.events"), "populated 1\nfrozen 0\n");
        File.WriteAllText(Path.Combine(dir, "memory.current"), "2048");
        File.WriteAllText(Path.Combine(dir, "memory.min"), "1048576");
        File.WriteAllText(Path.Combine(dir, "cpuset.cpus"), "0-3");
        File.WriteAllText(Path.Combine(dir, "io.weight"), "default 300\n");
        File.WriteAllText(Path.Combine(dir, "cpu.stat"),
            "usage_usec 1000\nnr_periods 10\nnr_throttled 2\nthrottled_usec 500\n");
        File.WriteAllText(Path.Combine(dir, "memory.events"),
            "high 1\nmax 3\noom 2\noom_kill 1\n");
        Directory.CreateDirectory(Path.Combine(Root, "user.slice"));
        File.WriteAllText(Path.Combine(SliceDir, "cgroup.controllers"), "cpu memory pids io cpuset\n");

        var r = Call(Ctx(), "GET", "/api/node/status");
        Assert.Equal(200, r.Status);
        using var doc = JsonDocument.Parse(r.Body);
        var scope = doc.RootElement.GetProperty("status").GetProperty("scopes")[0];
        Assert.Equal("0-3", scope.GetProperty("cpus").GetString());
        Assert.Equal(300, scope.GetProperty("ioWeight").GetInt64());
        Assert.Equal(1048576, scope.GetProperty("memoryMinBytes").GetInt64());
        Assert.Equal(500, scope.GetProperty("cpuThrottledUsec").GetInt64());
        Assert.Equal(2, scope.GetProperty("cpuThrottledCount").GetInt64());
        Assert.Equal(1, scope.GetProperty("oomKills").GetInt64());
        Assert.Equal(3, scope.GetProperty("memoryMaxEvents").GetInt64());
    }

    [Fact]
    public void Doctor_AddsNonCriticalGpuCheck()
    {
        var dataDir = Path.Combine(_dir, "doctor-data");
        Directory.CreateDirectory(dataDir);
        const string csv = "0, RTX 4090, GPU-a, 24564, 18211, 6353, 43, 12, 55, 120.5, 450.0\n";
        Func<string, IReadOnlyList<string>, (int, string, string)> runner = (file, args) =>
            file == "nvidia-smi" && string.Join(" ", args).Contains("--query-gpu=", StringComparison.Ordinal)
                ? (0, csv, "")
                : (1, "", "not available");
        var report = DoctorCommand.BuildReport(isLinux: false, dataDir: dataDir, commandRunner: runner,
            utcNow: () => Now, userHome: _dir, userName: "tester");
        var gpu = report.Checks.Single(c => c.Name == "gpu");
        Assert.True(gpu.Ok);
        Assert.False(gpu.Critical);
        Assert.Contains("1 device(s)", gpu.Detail);

        var missing = DoctorCommand.BuildReport(isLinux: false, dataDir: dataDir,
            commandRunner: (_, _) => (1, "", "nvidia-smi unavailable"), utcNow: () => Now, userHome: _dir, userName: "tester");
        var gpuMissing = missing.Checks.Single(c => c.Name == "gpu");
        Assert.False(gpuMissing.Ok);
        Assert.False(gpuMissing.Critical);
        Assert.Contains("unavailable", gpuMissing.Detail);
    }
}
