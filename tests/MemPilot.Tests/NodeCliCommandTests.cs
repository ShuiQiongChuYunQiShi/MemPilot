using System.Text.Json;
using MemPilot.Node.Cli;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.79.0：Linux node CLI 参数解析与只读子命令输出。</summary>
[Collection("node-cli-env")]
public class NodeCliCommandTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-cli-" + Guid.NewGuid().ToString("N"));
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
    public void VersionCommand_PrintsVersion0_79_0()
    {
        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "version" }));
        Assert.Equal(0, code);
        Assert.Equal("0.79.0", output.Trim());
        Assert.Equal("0.79.0", MemPilot.Node.Program.Version);
    }

    [Fact]
    public void UnknownCommand_AndNoArgs_Return2()
    {
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(Array.Empty<string>())).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "bogus" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "--help" })).Code);
    }

    [Fact]
    public void SessionsCommand_JsonMissingDir_IsEmptySchema()
    {
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", Path.Combine(_dir, "missing"));
        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "sessions", "--json" }));
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("count").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("sessions").GetArrayLength());
    }

    [Fact]
    public void SessionsCommand_JsonReadsSeededRecord()
    {
        var dataDir = Path.Combine(_dir, "data");
        Directory.CreateDirectory(dataDir);
        var rec = new SessionRecord
        {
            Id = "abc123", Project = "demo", Label = "smoke", Argv = new[] { "/bin/true" },
            Unit = "mempilot-x.scope", StartUtc = new DateTime(2026, 12, 22, 5, 0, 0, DateTimeKind.Utc),
            EndUtc = new DateTime(2026, 12, 22, 5, 0, 1, DateTimeKind.Utc), DurationMs = 1000,
            ExitCode = 7, MemoryMaxBytes = 134217728, PeakMemoryBytes = 80000000,
            AvgMemoryBytes = 70000000, PeakPids = 2, CpuUsageUsec = 5000, SampleCount = 4
        };
        File.WriteAllText(Path.Combine(dataDir, $"sessions-{DateTime.Now:yyyyMMdd}.jsonl"), NodeJson.Serialize(rec) + "\n");
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", dataDir);

        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "sessions", "--json", "--days", "3650", "--limit", "10" }));
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
        var s = doc.RootElement.GetProperty("sessions")[0];
        Assert.Equal("demo", s.GetProperty("project").GetString());
        Assert.Equal(7, s.GetProperty("exitCode").GetInt32());
        Assert.Equal(80000000, s.GetProperty("peakMemoryBytes").GetInt64());
        Assert.Equal(134217728, s.GetProperty("memoryMaxBytes").GetInt64());
    }

    [Fact]
    public void SessionsCommand_BadArgsReturn2()
    {
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "sessions", "--days", "0" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "sessions", "--limit", "0" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "sessions", "--bogus" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "sessions", "--help" })).Code);
    }

    [Fact]
    public void RunCommand_Parse_OptionsAndPassthrough()
    {
        var o = RunCommand.Parse(new[]
        {
            "--project", "demo", "--label", "smoke", "--memory-mb", "128", "--sample-ms", "500",
            "--json", "--", "/bin/sh", "-c", "echo $HOME"
        }, out var err);
        Assert.Null(err);
        Assert.NotNull(o);
        Assert.Equal("demo", o!.Project);
        Assert.Equal("smoke", o.Label);
        Assert.Equal(128, o.MemoryMb);
        Assert.Equal(500, o.SampleMs);
        Assert.True(o.Json);
        Assert.Equal(new[] { "/bin/sh", "-c", "echo $HOME" }, o.Command.ToArray());

        var direct = RunCommand.Parse(new[] { "echo", "hi" }, out var err2);
        Assert.Null(err2);
        Assert.Equal(new[] { "echo", "hi" }, direct!.Command.ToArray());

        var help = RunCommand.Parse(new[] { "--help" }, out var err3);
        Assert.Null(err3);
        Assert.True(help!.Help);
    }

    [Fact]
    public void RunCommand_Parse_InvalidInputsReturnErrors()
    {
        Assert.Null(RunCommand.Parse(new[] { "--project", "x" }, out var e1));
        Assert.Contains("missing command", e1);
        Assert.Null(RunCommand.Parse(new[] { "--memory-mb", "0", "--", "true" }, out var e2));
        Assert.Contains("--memory-mb", e2);
        Assert.Null(RunCommand.Parse(new[] { "--sample-ms", "49", "--", "true" }, out var e3));
        Assert.Contains("--sample-ms", e3);
        Assert.Null(RunCommand.Parse(new[] { "--unknown", "x", "--", "true" }, out var e4));
        Assert.Contains("unknown option", e4);
    }

    [Fact]
    public void DaemonCommand_Parse_IntervalAndFlags()
    {
        var o = DaemonCommand.Parse(new[] { "--interval-seconds", "10", "--once", "--json", "--pretty" }, out var err);
        Assert.Null(err);
        Assert.Equal(10, o!.IntervalSeconds);
        Assert.True(o.Once);
        Assert.True(o.Json);
        Assert.True(o.Pretty);

        Assert.Null(DaemonCommand.Parse(new[] { "--interval-seconds", "0" }, out var e1));
        Assert.Contains("--interval-seconds", e1);
        Assert.Null(DaemonCommand.Parse(new[] { "--interval-seconds", "3601" }, out var e2));
        Assert.Null(DaemonCommand.Parse(new[] { "--bogus" }, out var e3));
    }

    [Fact]
    public void StatusBuildReport_WithFakeLinuxTree_ReportsHostSliceAndScopes()
    {
        var root = Path.Combine(_dir, "cgroup");
        var proc = Path.Combine(_dir, "proc");
        const string manager = "/user.slice/user-1000.slice/user@1000.service";
        var slice = Path.Combine(root, "user.slice", "user-1000.slice", "user@1000.service", "mempilot.slice");
        var scope = Path.Combine(slice, "mempilot-demo.scope");
        Directory.CreateDirectory(scope);
        Directory.CreateDirectory(proc);
        File.WriteAllText(Path.Combine(root, "cgroup.controllers"), "cpuset cpu io memory pids\n");
        File.WriteAllText(Path.Combine(proc, "meminfo"), "MemTotal: 1000 kB\nMemAvailable: 400 kB\n");
        File.WriteAllText(Path.Combine(slice, "memory.current"), "5000");
        File.WriteAllText(Path.Combine(slice, "memory.peak"), "6000");
        File.WriteAllText(Path.Combine(scope, "memory.current"), "4000");
        File.WriteAllText(Path.Combine(scope, "memory.peak"), "4500");
        File.WriteAllText(Path.Combine(scope, "memory.max"), "max");
        File.WriteAllText(Path.Combine(scope, "pids.current"), "2");
        File.WriteAllText(Path.Combine(scope, "cpu.stat"), "usage_usec 12345\n");

        var report = StatusCommand.BuildReport(root, proc, _ => manager, isLinux: true);
        Assert.True(report.Supported);
        Assert.Equal("/user.slice/user-1000.slice/user@1000.service", manager);
        Assert.Equal(1000L * 1024, report.Host.MemTotalBytes);
        Assert.Equal(400L * 1024, report.Host.MemAvailableBytes);
        Assert.Equal(5000, report.SliceMemoryCurrentBytes);
        Assert.Equal(6000, report.SliceMemoryPeakBytes);
        var s = Assert.Single(report.Scopes);
        Assert.Equal("mempilot-demo.scope", s.Unit);
        Assert.Equal(4000, s.MemoryCurrentBytes);
        Assert.Equal(4500, s.MemoryPeakBytes);
        Assert.Null(s.MemoryMaxBytes);
        Assert.Equal(2, s.PidsCurrent);
        Assert.Equal(12345, s.CpuUsageUsec);

        var unsupported = StatusCommand.BuildReport(root, proc, _ => null, isLinux: true);
        Assert.False(unsupported.Supported);
        Assert.Contains("manager", unsupported.Note);
    }

    [Fact]
    public void StatusCommand_OnWindowsWithoutCgroup_EmitsUnsupportedJsonAndExit1()
    {
        if (OperatingSystem.IsLinux()) return;   // 本测试针对非 Linux 平台
        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "status", "--json" }));
        Assert.Equal(1, code);
        using var doc = JsonDocument.Parse(output);
        Assert.False(doc.RootElement.GetProperty("supported").GetBoolean());
        Assert.Equal(0, doc.RootElement.GetProperty("scopes").GetArrayLength());
    }
}
