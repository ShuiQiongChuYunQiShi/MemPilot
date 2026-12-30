using System.Net;
using System.Net.Sockets;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.71.0 外部项目账本（归属/观测）：证据优先级、路径边界、PID 复用防护、
/// 端口归属、进程树继承、null 语义与排序。
/// </summary>
public class ExternalProjectLedgerTests
{
    private static readonly DateTime Base = new(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int pid, int parent, string name, long wsMb = 100, long commitMb = 80,
        double cpu = 0, string? exe = null, string? cmd = null, DateTime? start = null) => new()
    {
        Pid = pid,
        ParentPid = parent,
        Name = name,
        StartTime = start ?? Base.AddSeconds(pid),
        ExecutablePath = exe ?? "",
        CommandLine = cmd ?? "",
        Memory = new MemoryMetrics
        {
            WorkingSetBytes = wsMb * 1024 * 1024,
            CommitBytes = commitMb * 1024 * 1024,
            CpuPercent = cpu
        }
    };

    private static ExternalProjectSpec Spec(string id, string? root = null, double? budget = null,
        double? vram = null, IEnumerable<int>? ports = null, params ExternalUnit[] units) => new()
    {
        Id = id,
        Name = id,
        Root = root,
        MemoryBudgetMb = budget,
        VramBudgetMb = vram,
        Ports = ports?.ToList() ?? new List<int>(),
        Units = units.ToList()
    };

    private static ExternalUnit Unit(string id, params ExternalUnitPid[] pids) => new() { Id = id, Pids = pids.ToList() };

    // ---------------- path ----------------

    [Fact]
    public void PathUnderRoot_AttributesProcess()
    {
        var procs = new[] { P(10, 0, "app", wsMb: 200, exe: @"D:\work\app\app.exe") };
        var specs = new[] { Spec("app", root: @"D:\work\app", budget: 512) };

        var o = Assert.Single(ExternalProjectLedger.Observe(procs, specs));

        Assert.True(o.Running);
        Assert.Equal(1, o.ProcessCount);
        Assert.Equal(1, o.BasisCounts["path"]);
        Assert.Equal(200L * 1024 * 1024, o.WorkingSetBytes);
        Assert.Equal(ProjectRatingLevel.Ok, o.Rating.Level);
        var detail = Assert.Single(o.Processes);
        Assert.Equal(10, detail.Pid);
        Assert.Equal("app", detail.Name);
        Assert.Equal("path", detail.Basis);
        Assert.Equal(200L * 1024 * 1024, detail.WorkingSetBytes);
        Assert.Null(detail.GpuBytes);
        Assert.Equal(0, detail.CpuPercent);
    }

    [Fact]
    public void PathBoundary_DoesNotMatchSiblingPrefixOrCaseOrSlashes()
    {
        var procs = new[]
        {
            P(1, 0, "sibling", exe: @"D:\work\guiyi2\tool.exe"),    // 前缀但不是子路径
            P(2, 0, "exact", exe: @"D:\Work\GuiYi\tool.exe"),       // 大小写 + 正斜杠归一
            P(3, 0, "exact2", exe: "D:/work/guiyi/bin/x.exe")        // 正斜杠
        };
        var specs = new[] { Spec("guiyi", root: @"D:\work\guiyi") };

        var o = Assert.Single(ExternalProjectLedger.Observe(procs, specs));

        Assert.Equal(2, o.ProcessCount);
        Assert.DoesNotContain(1, o.Pids);
        Assert.Contains(2, o.Pids);
        Assert.Contains(3, o.Pids);
    }

    [Fact]
    public void LongestRootWins_WhenRootsNest()
    {
        var procs = new[]
        {
            P(1, 0, "inner", exe: @"D:\work\sub\a.exe"),
            P(2, 0, "outer", exe: @"D:\work\other\b.exe")
        };
        var specs = new[]
        {
            Spec("outer", root: @"D:\work"),
            Spec("inner", root: @"D:\work\sub")
        };

        var result = ExternalProjectLedger.Observe(procs, specs);
        var inner = Assert.Single(result, x => x.Id == "inner");
        var outer = Assert.Single(result, x => x.Id == "outer");
        Assert.Equal(new[] { 1 }, inner.Pids);
        Assert.Equal(new[] { 2 }, outer.Pids);
    }

    // ---------------- cmdline ----------------

    [Fact]
    public void CmdlineMentionsRoot_RequiresPathBoundary()
    {
        var procs = new[]
        {
            P(1, 0, "node", cmd: @"node D:\work\zhishiku\server\src\index.mjs"),
            P(2, 0, "node", cmd: @"node D:\work\zhishiku2\server\index.mjs"),   // 兄弟前缀：不算
            P(3, 0, "node", cmd: "node D:/work/zhishiku/run.js"),                // 正斜杠
            P(4, 0, "node", cmd: @"node --root=""D:\Work\ZhiShiKu"" run.js")    // 引号 + 大小写
        };
        var specs = new[] { Spec("zhishiku", root: @"D:\work\zhishiku") };

        var o = Assert.Single(ExternalProjectLedger.Observe(procs, specs));

        Assert.Equal(3, o.ProcessCount);
        Assert.DoesNotContain(2, o.Pids);
        Assert.Contains(1, o.Pids);
        Assert.Contains(3, o.Pids);
        Assert.Contains(4, o.Pids);
        Assert.Equal(3, o.BasisCounts["cmdline"]);
    }

    // ---------------- unit ----------------

    [Fact]
    public void UnitAttribution_MatchesStartTime_AndBlocksPidReuse()
    {
        var start = Base.AddMinutes(5);
        var procs = new[]
        {
            P(50, 0, "node", exe: @"C:\nodejs\node.exe", start: start.AddMilliseconds(400)),  // 容差内
            P(51, 0, "node", exe: @"C:\nodejs\node.exe", start: start.AddHours(1))            // 同 pid 不同启动时间：复用
        };
        var specs = new[]
        {
            Spec("nav", units: Unit("server", new ExternalUnitPid(50, start), new ExternalUnitPid(51, start)))
        };

        var o = Assert.Single(ExternalProjectLedger.Observe(procs, specs));

        Assert.Equal(new[] { 50 }, o.Pids);
        Assert.Equal(1, o.BasisCounts["unit"]);
    }

    [Fact]
    public void UnitAttribution_WithoutStartTime_IsNotAttributed()
    {
        // v0.106.0（D28）：只有 PID 没有启动时间 → 无法校验 PID 复用 → 默认不归属。
        var procs = new[] { P(60, 0, "node", exe: @"C:\nodejs\node.exe") };
        var specs = new[] { Spec("nav", units: Unit("server", new ExternalUnitPid(60, null))) };

        var o = Assert.Single(ExternalProjectLedger.Observe(procs, specs));

        Assert.Empty(o.Pids);
        Assert.False(o.BasisCounts.ContainsKey("unit"));
    }

    // ---------------- tcp listening table (v0.106.0 D28) ----------------

    private static void WriteTcpRow(byte[] buffer, int offset, bool ipv6, uint state, int port, int pid)
    {
        // 端口按 Windows 表约定：低 16 位网络字节序（与 NetworkHealthSampler.PortOf 对偶）。
        uint raw = (uint)(((port & 0xFF) << 8) | ((port >> 8) & 0xFF));
        int rowSize = ipv6 ? 56 : 24;
        BitConverter.GetBytes(state).CopyTo(buffer, offset + (ipv6 ? 48 : 0));
        BitConverter.GetBytes(raw).CopyTo(buffer, offset + (ipv6 ? 20 : 8));
        BitConverter.GetBytes(pid).CopyTo(buffer, offset + (ipv6 ? 52 : 20));
        Assert.Equal(rowSize, rowSize);
    }

    [Fact]
    public void ParseTcpTableBuffer_ReadsIpv4AndIpv6ListenRows_AndSkipsNonListen()
    {
        var v4 = new byte[4 + 24 * 2];
        BitConverter.GetBytes(2).CopyTo(v4, 0);
        WriteTcpRow(v4, 4, ipv6: false, state: 2, port: 7001, pid: 111);
        WriteTcpRow(v4, 4 + 24, ipv6: false, state: 1, port: 7002, pid: 222);
        var r4 = new Dictionary<int, HashSet<int>>();
        ExternalProjectLedger.ParseTcpTableBuffer(v4, ipv6: false, r4);
        Assert.Equal(new[] { 111 }, r4[7001].ToArray());
        Assert.False(r4.ContainsKey(7002));

        var v6 = new byte[4 + 56 * 2];
        BitConverter.GetBytes(2).CopyTo(v6, 0);
        WriteTcpRow(v6, 4, ipv6: true, state: 2, port: 8080, pid: 123);
        WriteTcpRow(v6, 4 + 56, ipv6: true, state: 10, port: 9090, pid: 456);
        var r6 = new Dictionary<int, HashSet<int>>();
        ExternalProjectLedger.ParseTcpTableBuffer(v6, ipv6: true, r6);
        Assert.Equal(new[] { 123 }, r6[8080].ToArray());
        Assert.False(r6.ContainsKey(9090));
    }

    [EnvironmentFact("ipv6-loopback")]
    public void SnapshotListeningTcpPorts_IncludesIpv6LoopbackListener()
    {
        using var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var map = ExternalProjectLedger.SnapshotListeningTcpPortsByPid();
            Assert.True(map.TryGetValue(port, out var pids), "IPv6 loopback listener port missing: " + port);
            Assert.Contains(Environment.ProcessId, pids!);
        }
        finally { listener.Stop(); }
    }

    // ---------------- port ----------------

    [Fact]
    public void PortAttribution_AssignsListeningPid_AndPathBeatsPort()
    {
        var procs = new[]
        {
            P(70, 0, "node", exe: @"C:\nodejs\node.exe"),            // 只有端口证据
            P(71, 0, "node", exe: @"D:\work\other\x.exe")            // 路径属于 B，但监听 A 的端口
        };
        var listening = new Dictionary<int, HashSet<int>>
        {
            [7801] = new() { 70 },
            [8080] = new() { 71 }
        };
        var specs = new[]
        {
            Spec("zhishiku", root: @"D:\work\zhishiku", ports: new[] { 7801 }),
            Spec("a", root: @"D:\work\a", ports: new[] { 8080 }),
            Spec("other", root: @"D:\work\other")
        };

        var result = ExternalProjectLedger.Observe(procs, specs, listeningPortsByPort: listening);

        var z = Assert.Single(result, x => x.Id == "zhishiku");
        Assert.Equal(new[] { 70 }, z.Pids);
        Assert.Equal(1, z.BasisCounts["port"]);

        // path 在 port 之前：71 属于 other（path），不会被 a 的端口抢走。
        var other = Assert.Single(result, x => x.Id == "other");
        Assert.Equal(new[] { 71 }, other.Pids);
        Assert.Equal(1, other.BasisCounts["path"]);
        Assert.DoesNotContain(71, Assert.Single(result, x => x.Id == "a").Pids);
    }

    // ---------------- tree ----------------

    [Fact]
    public void TreeInheritance_ChildFollowsParent_UnlessChildHasDirectEvidence()
    {
        var procs = new[]
        {
            P(80, 0, "app", exe: @"D:\work\app\app.exe"),
            P(81, 80, "worker", exe: @"C:\Windows\System32\conhost.exe"),
            P(82, 81, "grandchild", exe: @"C:\Windows\System32\cmd.exe"),
            P(83, 80, "other", exe: @"D:\work\other\tool.exe")      // 子进程自身有直接证据 → 归 other
        };
        var specs = new[]
        {
            Spec("app", root: @"D:\work\app"),
            Spec("other", root: @"D:\work\other")
        };

        var result = ExternalProjectLedger.Observe(procs, specs);
        var app = Assert.Single(result, x => x.Id == "app");
        var other = Assert.Single(result, x => x.Id == "other");

        Assert.Equal(new[] { 80, 81, 82 }, app.Pids);
        Assert.Equal(1, app.BasisCounts["path"]);
        Assert.Equal(2, app.BasisCounts["tree"]);
        Assert.Equal(new[] { 83 }, other.Pids);
        Assert.Equal(1, other.BasisCounts["path"]);
    }

    // ---------------- 观测与 null 语义 ----------------

    [Fact]
    public void UnmatchedProcesses_NotCounted_AndIdleProjectHasNoNumbers()
    {
        var procs = new[] { P(90, 0, "unrelated", exe: @"C:\Windows\notepad.exe") };
        var specs = new[] { Spec("idle", root: @"D:\work\idle", budget: 256) };

        var o = Assert.Single(ExternalProjectLedger.Observe(procs, specs));

        Assert.False(o.Running);
        Assert.Equal(0, o.ProcessCount);
        Assert.Null(o.WorkingSetBytes);
        Assert.Null(o.PrivateBytes);
        Assert.Null(o.GpuBytes);
        Assert.Null(o.CpuPercent);
        Assert.Equal(ProjectRatingLevel.Idle, o.Rating.Level);
        Assert.Empty(o.BasisCounts);
        Assert.Empty(o.Processes);
    }

    [Fact]
    public void GpuUnavailable_IsNull_NotZero__AvailableSumsDedicated()
    {
        var procs = new[]
        {
            P(100, 0, "a", exe: @"D:\work\a\a.exe"),
            P(101, 100, "a-child", exe: @"C:\child.exe")
        };
        var specs = new[] { Spec("a", root: @"D:\work\a", vram: 1024) };

        var noGpu = Assert.Single(ExternalProjectLedger.Observe(procs, specs));
        Assert.Null(noGpu.GpuBytes);
        Assert.Equal(ProjectRatingLevel.Unknown, noGpu.Rating.Level);

        var gpu = new GpuMemorySnapshot { ProcessDedicatedAvailable = true };
        gpu.ProcessDedicated[100] = 300L * 1024 * 1024;
        gpu.ProcessDedicated[101] = 200L * 1024 * 1024;
        var withGpu = Assert.Single(ExternalProjectLedger.Observe(procs, specs, gpu: gpu));
        Assert.Equal(500L * 1024 * 1024, withGpu.GpuBytes);
        Assert.Equal(0.4883, withGpu.Rating.GpuRatio);
    }

    [Fact]
    public void Processes_StartTimeNull_WhenUnreadable()
    {
        var procs = new[] { P(210, 0, "x", exe: @"D:\work\a\x.exe", start: DateTime.MinValue) };
        var specs = new[] { Spec("a", root: @"D:\work\a") };

        var o = Assert.Single(ExternalProjectLedger.Observe(procs, specs));

        Assert.Null(Assert.Single(o.Processes).StartTimeUtc);
    }

    [Fact]
    public void CpuNotMeasured_IsNull_CpuMeasuredSumsAndRounds()
    {
        var procs = new[]
        {
            P(110, 0, "a", exe: @"D:\work\a\a.exe", cpu: 10.04),
            P(111, 110, "b", exe: @"C:\b.exe", cpu: 5.02)
        };
        var specs = new[] { Spec("a", root: @"D:\work\a") };

        Assert.Null(Assert.Single(ExternalProjectLedger.Observe(procs, specs, cpuMeasured: false)).CpuPercent);
        Assert.Equal(15.1, Assert.Single(ExternalProjectLedger.Observe(procs, specs)).CpuPercent);
        // v0.73.0：逐进程明细同样遵守 cpuMeasured 与显存可用性（不可用 null，不写 0）
        var unmeasured = Assert.Single(ExternalProjectLedger.Observe(procs, specs, cpuMeasured: false));
        Assert.All(unmeasured.Processes, x => Assert.Null(x.CpuPercent));
        var measured = Assert.Single(ExternalProjectLedger.Observe(procs, specs));
        Assert.Equal(10.0, measured.Processes.Single(x => x.Pid == 110).CpuPercent);
        Assert.Equal(5.0, measured.Processes.Single(x => x.Pid == 111).CpuPercent);
    }

    [Fact]
    public void Processes_Detail_ListsByWorkingSet_WithBasisGpuAndCpu()
    {
        var procs = new[]
        {
            P(200, 0, "main", wsMb: 100, commitMb: 70, cpu: 4.5, exe: @"D:\work\a\main.exe"),
            P(201, 200, "child", wsMb: 300, commitMb: 250, cpu: 2.26, exe: @"C:\elsewhere\child.exe"),
            P(202, 0, "portproc", wsMb: 50, commitMb: 40, cpu: 0.5, exe: @"C:\other\srv.exe")
        };
        var specs = new[] { Spec("a", root: @"D:\work\a", budget: 1024, ports: new[] { 5555 }) };
        var listening = new Dictionary<int, HashSet<int>> { [5555] = new() { 202 } };
        var gpu = new GpuMemorySnapshot { ProcessDedicatedAvailable = true };
        gpu.ProcessDedicated[201] = 64L * 1024 * 1024;

        var o = Assert.Single(ExternalProjectLedger.Observe(
            procs, specs, gpu: gpu, listeningPortsByPort: listening, cpuMeasured: true));

        Assert.Equal(3, o.ProcessCount);
        Assert.Equal(new[] { 201, 200, 202 }, o.Processes.Select(x => x.Pid).ToArray());   // 按工作集降序
        Assert.Equal(o.Pids.OrderBy(x => x), o.Processes.Select(x => x.Pid).OrderBy(x => x));

        var child = o.Processes[0];
        Assert.Equal("child", child.Name);
        Assert.Equal(300L * 1024 * 1024, child.WorkingSetBytes);
        Assert.Equal(250L * 1024 * 1024, child.PrivateBytes);
        Assert.Equal(64L * 1024 * 1024, child.GpuBytes);
        Assert.Equal(2.3, child.CpuPercent);
        Assert.Equal("tree", child.Basis);
        // v0.75.0：启动时间（UTC）用于强制结束前的身份复核
        Assert.Equal(Base.AddSeconds(201), child.StartTimeUtc);

        var main = o.Processes[1];
        Assert.Equal("path", main.Basis);
        Assert.Null(main.GpuBytes);   // 该 pid 没有逐进程显存记录 → null

        var port = o.Processes[2];
        Assert.Equal("port", port.Basis);
        Assert.Null(port.GpuBytes);
    }

    // ---------------- 排序 ----------------

    [Fact]
    public void Ordering_OverFirst_ThenMemoryDescending()
    {
        var procs = new[]
        {
            P(120, 0, "over", exe: @"D:\work\over\a.exe", wsMb: 300),
            P(121, 0, "ok", exe: @"D:\work\ok\a.exe", wsMb: 100),
            P(122, 0, "high", exe: @"D:\work\high\a.exe", wsMb: 800)
        };
        var specs = new[]
        {
            Spec("ok", root: @"D:\work\ok", budget: 1000),
            Spec("high", root: @"D:\work\high", budget: 1000),
            Spec("over", root: @"D:\work\over", budget: 200),
            Spec("idle", root: @"D:\work\idle", budget: 1000)
        };

        var result = ExternalProjectLedger.Observe(procs, specs);

        Assert.Equal(new[] { "over", "high", "ok", "idle" }, result.Select(x => x.Id).ToArray());
    }

    // ---------------- 匹配原语边界 ----------------

    [Theory]
    [InlineData(@"D:\work\guiyi", @"D:\work\guiyi", true)]
    [InlineData(@"D:\work\guiyi\a.exe", @"D:\work\guiyi", true)]
    [InlineData(@"D:\work\guiyi2\a.exe", @"D:\work\guiyi", false)]
    [InlineData(@"D:\work\other\a.exe", @"D:\work\guiyi", false)]
    [InlineData(null, @"D:\work\guiyi", false)]
    public void PathUnderRoot_Boundaries(string? path, string root, bool expected)
        => Assert.Equal(expected, ExternalProjectLedger.PathUnderRoot(path, ExternalProjectLedger.NormalizeRoot(root)));

    [Theory]
    [InlineData(@"node D:\work\zhishiku\a.js", @"D:\work\zhishiku", true)]
    [InlineData(@"node D:\work\zhishiku", @"D:\work\zhishiku", true)]
    [InlineData(@"node D:\work\zhishiku2\a.js", @"D:\work\zhishiku", false)]
    [InlineData(@"node xD:\work\zhishiku\a.js", @"D:\work\zhishiku", false)]
    [InlineData("", @"D:\work\zhishiku", false)]
    public void CmdlineMentionsRoot_Boundaries(string cmd, string root, bool expected)
        => Assert.Equal(expected, ExternalProjectLedger.CmdlineMentionsRoot(cmd, ExternalProjectLedger.NormalizeRoot(root)));
}
