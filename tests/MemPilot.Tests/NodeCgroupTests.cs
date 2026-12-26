using MemPilot.Node.Cgroup;
using MemPilot.Node.Models;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.79.0：Linux compute node 的 cgroup v2 读取器与 systemd-run 参数纯函数测试。
/// 用临时目录模拟 cgroup 树，因此 Windows 上也能全量跑。
/// </summary>
public class NodeCgroupTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-cgroup-" + Guid.NewGuid().ToString("N"));
    private const string Manager = "/user.slice/user-1000.slice/user@1000.service";

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Root => _dir;
    private string SliceDir => Path.Combine(_dir, "user.slice", "user-1000.slice", "user@1000.service", "mempilot.slice");

    private void WriteScope(string unit, params (string Name, string Content)[] files)
    {
        var dir = Path.Combine(SliceDir, unit);
        Directory.CreateDirectory(dir);
        foreach (var (name, content) in files)
            File.WriteAllText(Path.Combine(dir, name), content);
    }

    [Fact]
    public void ParseManagerCgroupOutput_AcceptsValueAndKeyForms_RejectsBadInput()
    {
        Assert.Equal(Manager, CgroupV2.ParseManagerCgroupOutput(Manager + "\n"));
        Assert.Equal(Manager, CgroupV2.ParseManagerCgroupOutput("ControlGroup=" + Manager + "\n"));
        Assert.Equal(Manager, CgroupV2.ParseManagerCgroupOutput("Id=user@1000.service\nControlGroup=" + Manager));
        Assert.Null(CgroupV2.ParseManagerCgroupOutput(""));
        Assert.Null(CgroupV2.ParseManagerCgroupOutput("   \n"));
        Assert.Null(CgroupV2.ParseManagerCgroupOutput("not a path"));
        Assert.Null(CgroupV2.NormalizeManagerCgroup("/user.slice/../etc"));
        Assert.Null(CgroupV2.NormalizeManagerCgroup("/"));
    }

    [Fact]
    public void ReadScopeStats_ParsesAllFields_AndTreatsMaxAsNull()
    {
        WriteScope("mempilot-a.scope",
            ("memory.current", "1400832\n"),
            ("memory.peak", "1757184\n"),
            ("memory.max", "67108864\n"),
            ("memory.high", "33554432\n"),
            ("memory.swap.max", "max\n"),
            ("cpu.weight", "500\n"),
            ("pids.current", "2\n"),
            ("pids.peak", "3\n"),
            ("cgroup.events", "populated 1\nfrozen 0\n"),
            ("memory.events", "high 2\noom 0\noom_kill 1\n"),
            ("cpu.stat", "usage_usec 123456\nuser_usec 100000\nsystem_usec 23456\n"));

        var cg = new CgroupV2(Root, Manager);
        Assert.True(cg.TryGetScopeDir("mempilot-a.scope", out var scopeDir));
        Assert.Equal(Path.Combine(SliceDir, "mempilot-a.scope"), scopeDir);

        var s = CgroupV2.ReadScopeStats(scopeDir, "mempilot-a.scope");
        Assert.NotNull(s);
        Assert.Equal("mempilot-a.scope", s!.Unit);
        Assert.Equal(1400832, s.MemoryCurrentBytes);
        Assert.Equal(1757184, s.MemoryPeakBytes);
        Assert.Equal(67108864, s.MemoryMaxBytes);
        Assert.Equal(2, s.PidsCurrent);
        Assert.Equal(3, s.PidsPeak);
        Assert.Equal(123456, s.CpuUsageUsec);
        Assert.Equal(33554432, s.MemoryHighBytes);
        Assert.Null(s.SwapMaxBytes);   // memory.swap.max = "max" → null
        Assert.Equal(500, s.CpuWeight);
        Assert.False(s.Frozen);
        Assert.True(s.Populated);
        Assert.Equal(1, s.OomKills);

        WriteScope("mempilot-unlimited.scope", ("memory.current", "100"), ("memory.max", "max\n"));
        var u = CgroupV2.ReadScopeStats(Path.Combine(SliceDir, "mempilot-unlimited.scope"), "mempilot-unlimited.scope");
        Assert.NotNull(u);
        Assert.Equal(100, u!.MemoryCurrentBytes);
        Assert.Null(u.MemoryMaxBytes);   // memory.max = "max" → null，不是 0
        Assert.Null(u.PidsPeak);
    }

    [Fact]
    public void ReadScopeStats_MissingDirOrBadNumbers_ReturnsNulls()
    {
        Assert.Null(CgroupV2.ReadScopeStats(Path.Combine(_dir, "missing"), "x"));

        WriteScope("mempilot-bad.scope",
            ("memory.current", "not-a-number\n"),
            ("memory.peak", ""),
            ("cpu.stat", "usage_usec nope\nother 1\n"));
        var s = CgroupV2.ReadScopeStats(Path.Combine(SliceDir, "mempilot-bad.scope"), "mempilot-bad.scope");
        Assert.NotNull(s);
        Assert.Null(s!.MemoryCurrentBytes);
        Assert.Null(s.MemoryPeakBytes);
        Assert.Null(s.CpuUsageUsec);
    }

    [Fact]
    public void ReadScopes_ReadsSliceMemory_AndOnlyScopeDirectories()
    {
        WriteScope("mempilot-a.scope", ("memory.current", "1000"), ("memory.peak", "2000"));
        WriteScope("mempilot-b.scope", ("memory.current", "3000"), ("memory.peak", "4000"));
        Directory.CreateDirectory(Path.Combine(SliceDir, "not-a-scope"));
        File.WriteAllText(Path.Combine(SliceDir, "memory.current"), "9999");
        File.WriteAllText(Path.Combine(SliceDir, "memory.peak"), "12000");

        var cg = new CgroupV2(Root, Manager);
        var scopes = cg.ReadScopes();
        Assert.Equal(new[] { "mempilot-a.scope", "mempilot-b.scope" }, scopes.Select(s => s.Unit).ToArray());
        Assert.Equal(1000, scopes[0].MemoryCurrentBytes);
        Assert.Equal(3000, scopes[1].MemoryCurrentBytes);

        var (cur, peak) = cg.ReadSliceMemory();
        Assert.Equal(9999, cur);
        Assert.Equal(12000, peak);

        var cgMissing = new CgroupV2(Root, "/user.slice/missing.service");
        Assert.Empty(cgMissing.ReadScopes());
        Assert.Equal((null, null), cgMissing.ReadSliceMemory());
        Assert.Empty(new CgroupV2(Root, null).ListScopeUnits());
    }

    [Fact]
    public void WritePrimitives_RoundTripAndReportErrors()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "memory.max");
        Assert.True(CgroupV2.TryWriteLong(path, 123456, out var e1));
        Assert.Null(e1);
        Assert.Equal(123456, CgroupV2.ReadLongFile(path));

        Assert.True(CgroupV2.TryWriteLong(path, null, out _));
        Assert.Equal("max", File.ReadAllText(path));
        Assert.Null(CgroupV2.ReadLongFile(path));   // max → null

        Assert.False(CgroupV2.TryWriteFile(Path.Combine(_dir, "missing-dir", "x"), "1", out var e2));
        Assert.NotNull(e2);
    }

    [Fact]
    public void ReadCgroupAndMemoryEvents_ParsesFields_ToleratesMissing()
    {
        Directory.CreateDirectory(_dir);
        var events = Path.Combine(_dir, "cgroup.events");
        File.WriteAllText(events, "populated 1\nfrozen 1\n");
        var (populated, frozen) = CgroupV2.ReadCgroupEvents(events);
        Assert.True(populated);
        Assert.True(frozen);
        Assert.Equal((null, null), CgroupV2.ReadCgroupEvents(Path.Combine(_dir, "missing")));

        var mem = Path.Combine(_dir, "memory.events");
        File.WriteAllText(mem, "low 0\nhigh 3\nmax 1\noom 2\noom_kill 1\n");
        var (high, oom, oomKill) = CgroupV2.ReadMemoryEvents(mem);
        Assert.Equal(3, high);
        Assert.Equal(2, oom);
        Assert.Equal(1, oomKill);
        Assert.Equal((null, null, null), CgroupV2.ReadMemoryEvents(Path.Combine(_dir, "missing")));
    }

    [Fact]
    public void FindManagerCgroupByScan_FindsUserManager()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "user.slice", "user-1000.slice", "user@1000.service"));
        Assert.Equal(Manager, CgroupV2.FindManagerCgroupByScan(_dir));
        Assert.Null(CgroupV2.FindManagerCgroupByScan(Path.Combine(_dir, "missing")));
        var empty = Path.Combine(_dir, "empty-root");
        Directory.CreateDirectory(empty);
        Assert.Null(CgroupV2.FindManagerCgroupByScan(empty));
    }

    [Fact]
    public void ResolveManagerCgroup_UsesRunnerThenFallsBackToScan()
    {
        var fromRunner = SystemdCli.ResolveManagerCgroup(Root,
            (_, _) => (0, Manager + "\n", ""));
        Assert.Equal(Manager, fromRunner);

        Directory.CreateDirectory(Path.Combine(_dir, "user.slice", "user-1000.slice", "user@1000.service"));
        var fallback = SystemdCli.ResolveManagerCgroup(Root,
            (_, _) => (1, "", "Failed to connect to bus"));
        Assert.Equal(Manager, fallback);
    }

    [Fact]
    public void ReadHostMemory_ParsesMeminfo()
    {
        var path = Path.Combine(_dir, "meminfo");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, "MemTotal:       64036 kB\nMemFree:        5739 kB\nMemAvailable:   44209 kB\nSwapTotal:          0 kB\nSwapFree:           0 kB\n");
        var info = CgroupV2.ReadHostMemory(path);
        Assert.Equal(64036L * 1024, info.MemTotalBytes);
        Assert.Equal(44209L * 1024, info.MemAvailableBytes);
        Assert.Equal(0, info.SwapTotalBytes);
        Assert.Equal(0, info.SwapFreeBytes);

        var missing = CgroupV2.ReadHostMemory(Path.Combine(_dir, "missing"));
        Assert.Null(missing.MemTotalBytes);
        Assert.Null(missing.MemAvailableBytes);
    }
}

public class NodeSystemdArgsTests
{
    [Fact]
    public void BuildArgs_OrdersFlags_AndPreservesCommandArguments()
    {
        var args = SystemdRunArgs.BuildArgs("mempilot-abc.scope", "mempilot.slice",
            "/bin/sh", new[] { "-c", "echo $HOME" }, 134217728);

        Assert.Equal(new[]
        {
            "--user", "--scope", "--quiet", "--same-dir", "--expand-environment=no",
            "--unit=mempilot-abc.scope", "--slice=mempilot.slice",
            "--property=MemoryMax=134217728", "--", "/bin/sh", "-c", "echo $HOME"
        }, args.ToArray());

        var noLimit = SystemdRunArgs.BuildArgs("mempilot-abc.scope", "mempilot.slice", "true", Array.Empty<string>(), null);
        Assert.DoesNotContain(noLimit, a => a.StartsWith("--property=", StringComparison.Ordinal));
        Assert.Equal("--", noLimit[^2]);
        Assert.Equal("true", noLimit[^1]);
    }

    [Fact]
    public void BuildArgs_RejectsInvalidUnitOrEmptyCommand()
    {
        Assert.Throws<ArgumentException>(() => SystemdRunArgs.BuildArgs("../bad.scope", "s.slice", "true", Array.Empty<string>(), null));
        Assert.Throws<ArgumentException>(() => SystemdRunArgs.BuildArgs("mempilot-a.scope", "s.slice", "", Array.Empty<string>(), null));
    }

    [Fact]
    public void UnitNames_AreValidAndUnique()
    {
        var t = new DateTime(2026, 12, 22, 13, 40, 0, DateTimeKind.Utc);
        var a = SystemdRunArgs.MakeUnitName(t, 1234, "abcd1234");
        Assert.Equal("mempilot-20261222134000-1234-abcd1234.scope", a);
        Assert.True(SystemdRunArgs.IsValidUnitName(a));
        Assert.True(SystemdRunArgs.IsValidUnitName("mempilot-a.service"));   // v0.96.0：单元泛化 scope|service
        Assert.False(SystemdRunArgs.IsValidUnitName("a/b.scope"));
        Assert.NotEqual(SystemdRunArgs.MakeUnitName(t, 1234), SystemdRunArgs.MakeUnitName(t, 1234));
    }

    [Fact]
    public void MemoryMbToBytes_ConvertsAndNullStaysNull()
    {
        Assert.Null(SystemdRunArgs.MemoryMbToBytes(null));
        Assert.Equal(134217728L, SystemdRunArgs.MemoryMbToBytes(128));
        Assert.Equal(1048576L, SystemdRunArgs.MemoryMbToBytes(1));
    }
}
