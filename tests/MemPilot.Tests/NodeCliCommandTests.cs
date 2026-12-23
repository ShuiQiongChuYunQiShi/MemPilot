using System.Text.Json;
using MemPilot.Node.Cli;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 串行集合：这些测试读写进程级全局状态（Console.SetOut 捕获输出、MEMPILOT_DATA_DIR），
/// 并行时会互相串台（曾出现 status --json 读到别的测试的中文输出）。
/// DisableParallelization 让该集合不与其它集合并行，与 diag-global / Localization 同一模式。
/// </summary>
[CollectionDefinition("node-cli-env", DisableParallelization = true)]
public class NodeCliEnvCollection { }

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
    public void VersionCommand_PrintsCurrentVersion()
    {
        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "version" }));
        Assert.Equal(0, code);
        Assert.Equal(MemPilot.Node.Program.Version, output.Trim());
    }

    [Fact]
    public void VersionMatchesNodeCsproj()
    {
        // 版本单一来源是 csproj 的 <Version>；不要在这里硬编码（v0.82.0）。
        var csproj = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.Node", "MemPilot.Node.csproj"));
        var m = System.Text.RegularExpressions.Regex.Match(csproj, "<Version>([^<]+)</Version>");
        Assert.True(m.Success, "MemPilot.Node.csproj 里找不到 Version");
        Assert.Equal(m.Groups[1].Value.Trim(), MemPilot.Node.Program.Version);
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

        var policy = RunCommand.Parse(new[]
        {
            "--group", "batch-low", "--priority", "7", "--memory-high-mb", "64", "--swap-max-mb", "0", "--", "true"
        }, out var err4);
        Assert.Null(err4);
        Assert.Equal("batch-low", policy!.Group);
        Assert.Equal(7, policy.Priority);
        Assert.Equal(64, policy.MemoryHighMb);
        Assert.Equal(0, policy.SwapMaxMb);
    }

    [Fact]
    public void RunCommand_ResolvePolicy_CliOverridesGroupConfig()
    {
        var config = PolicyConfigFile.Parse(
            """{"groups":{"batch-low":{"priority":2,"memoryMaxMb":256,"memoryHighMb":128,"swapMaxMb":0,"freezable":true}}}""");

        var fromGroup = RunCommand.ResolvePolicy(RunCommand.Parse(new[] { "--group", "batch-low", "--", "true" }, out _)!, config);
        Assert.Equal("batch-low", fromGroup.Group);
        Assert.Equal(2, fromGroup.Priority);
        Assert.Equal(256L * 1024 * 1024, fromGroup.MemoryMaxBytes);
        Assert.Equal(128L * 1024 * 1024, fromGroup.MemoryHighBytes);
        Assert.Equal(0, fromGroup.SwapMaxBytes);   // 显式 0（禁用 swap）保留
        Assert.Equal(200, fromGroup.CpuWeight);

        var cliWins = RunCommand.ResolvePolicy(
            RunCommand.Parse(new[] { "--group", "batch-low", "--priority", "9", "--memory-mb", "64", "--", "true" }, out _)!, config);
        Assert.Equal(9, cliWins.Priority);
        Assert.Equal(64L * 1024 * 1024, cliWins.MemoryMaxBytes);
        Assert.Equal(128L * 1024 * 1024, cliWins.MemoryHighBytes);   // 组配置仍生效
        Assert.Equal(900, cliWins.CpuWeight);

        var defaults = RunCommand.ResolvePolicy(RunCommand.Parse(new[] { "true" }, out _)!, null);
        Assert.Equal("default", defaults.Group);
        Assert.Equal(5, defaults.Priority);
        Assert.Null(defaults.MemoryMaxBytes);
        Assert.Equal(500, defaults.CpuWeight);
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
        Assert.Null(RunCommand.Parse(new[] { "--group", "Bad Name", "--", "true" }, out var e5));
        Assert.Contains("--group", e5);
        Assert.Null(RunCommand.Parse(new[] { "--priority", "11", "--", "true" }, out var e6));
        Assert.Contains("--priority", e6);
        Assert.Null(RunCommand.Parse(new[] { "--memory-high-mb", "0", "--", "true" }, out var e7));
        Assert.Contains("--memory-high-mb", e7);
        Assert.Null(RunCommand.Parse(new[] { "--swap-max-mb", "-1", "--", "true" }, out var e8));
        Assert.Contains("--swap-max-mb", e8);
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

        var p = DaemonCommand.Parse(new[] { "--auto-freeze", "--policy-dry-run", "--restore-orphans", "--no-policy", "--once" }, out var err2);
        Assert.Null(err2);
        Assert.True(p!.AutoFreeze);
        Assert.True(p.PolicyDryRun);
        Assert.True(p.RestoreOrphans);
        Assert.True(p.NoPolicy);
    }

    [Fact]
    public void PolicyCommands_BadArgsReturn2_HelpReturns0()
    {
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "freeze" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "freeze", "--all" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "unfreeze" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "freeze", "--group", "Bad Name" })).Code);
        // v0.88.0（R23-05）：--include-orphans 只允许与 unfreeze --all 合用。
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "freeze", "--group", "ok", "--include-orphans" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "unfreeze", "--group", "ok", "--include-orphans" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "freeze", "--help" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "unfreeze", "--help" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "policy", "--help" })).Code);
        if (!OperatingSystem.IsLinux())
            Assert.Equal(1, Capture(() => MemPilot.Node.Program.Run(new[] { "freeze", "--group", "ok" })).Code);
    }

    [Fact]
    public void PolicyCommand_JsonReportsConfigAndNote()
    {
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", Path.Combine(_dir, "missing"));
        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "policy", "--json" }));
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("groups").GetArrayLength());
        Assert.False(doc.RootElement.GetProperty("config").GetProperty("autoFreeze").GetBoolean());
        if (!OperatingSystem.IsLinux())
            Assert.Contains("not running on Linux", doc.RootElement.GetProperty("note").GetString());
    }

    [Fact]
    public void DoctorBuildReport_WithFakeTree_ChecksControllersFreezeAndPolicy()
    {
        var root = Path.Combine(_dir, "cgroup");
        var proc = Path.Combine(_dir, "proc");
        var data = Path.Combine(_dir, "data");
        const string manager = "/user.slice/user-1000.slice/user@1000.service";
        var managerDir = Path.Combine(root, "user.slice", "user-1000.slice", "user@1000.service");
        var slice = Path.Combine(managerDir, "mempilot.slice");
        Directory.CreateDirectory(slice);
        Directory.CreateDirectory(Path.Combine(proc, "self"));
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(root, "cgroup.controllers"), "cpu memory pids\n");
        File.WriteAllText(Path.Combine(managerDir, "cgroup.controllers"), "cpu memory pids\n");
        File.WriteAllText(Path.Combine(proc, "self", "cgroup"), "0::/user.slice/user-1000.slice/session-1.scope\n");
        File.WriteAllText(Path.Combine(slice, "cgroup.freeze"), "0");
        File.WriteAllText(Path.Combine(data, "policy.json"), """{"groups":{"low":{"priority":2}}}""");

        var report = DoctorCommand.BuildReport(root, proc, _ => manager, isLinux: true,
            pathFinder: _ => "/usr/bin/systemd-run", dataDir: data);
        Assert.True(report.Ok);
        Assert.All(report.Checks.Where(c => c.Critical), c => Assert.True(c.Ok, c.Name + ": " + c.Detail));
        Assert.Contains(report.Checks, c => c.Name == "cgroup-freeze" && c.Ok);
        Assert.Contains(report.Checks, c => c.Name == "policy-config" && c.Ok);

        // 坏 policy.json → policy-config 失败，但它是非 critical，不改变总 Ok
        File.WriteAllText(Path.Combine(data, "policy.json"), "{bad");
        var bad = DoctorCommand.BuildReport(root, proc, _ => manager, isLinux: true,
            pathFinder: _ => "/usr/bin/systemd-run", dataDir: data);
        Assert.True(bad.Ok);
        Assert.Contains(bad.Checks, c => c.Name == "policy-config" && !c.Ok);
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
