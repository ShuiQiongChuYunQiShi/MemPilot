using System.Text.Json;
using MemPilot.Node.Cli;
using MemPilot.Node.Config;
using MemPilot.Node.Health;
using MemPilot.Node.Helpers;
using MemPilot.Node.Logging;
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

    [EnvironmentFact("non-linux")]
    public void StatusCommand_OnWindowsWithoutCgroup_EmitsUnsupportedJsonAndExit1()
    {
        if (OperatingSystem.IsLinux()) TestSkip.Because("Windows-only test (non-Linux status path)");
        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "status", "--json" }));
        Assert.Equal(1, code);
        using var doc = JsonDocument.Parse(output);
        Assert.False(doc.RootElement.GetProperty("supported").GetBoolean());
        Assert.Equal(0, doc.RootElement.GetProperty("scopes").GetArrayLength());
    }

    // ---------- v0.95.0：config / health / logs 与 doctor 增强 ----------

    [Fact]
    public void ConfigCommand_JsonReportsSourcesAndEffectiveValues()
    {
        var dataDir = Path.Combine(_dir, "config-data");
        Directory.CreateDirectory(dataDir);
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", dataDir);

        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "config", "--json" }));
        Assert.Equal(0, code);
        using (var doc = JsonDocument.Parse(output))
        {
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(dataDir, root.GetProperty("dataDir").GetString());
            Assert.Equal("default", root.GetProperty("nodeConfigSource").GetString());
            Assert.Equal("default", root.GetProperty("policySource").GetString());
            Assert.Equal(5, root.GetProperty("node").GetProperty("daemon").GetProperty("intervalSeconds").GetInt32());
            Assert.Equal(52718, root.GetProperty("node").GetProperty("web").GetProperty("port").GetInt32());
            Assert.False(root.GetProperty("policy").GetProperty("autoFreeze").GetBoolean());
        }

        File.WriteAllText(NodeConfigFile.PathFor(dataDir), """{"daemon":{"intervalSeconds":9},"web":{"readOnly":true}}""");
        File.WriteAllText(PolicyConfigFile.PathFor(dataDir), "{bad");
        var (code2, output2, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "config", "--json" }));
        Assert.Equal(0, code2);
        using (var doc = JsonDocument.Parse(output2))
        {
            Assert.Equal("file", doc.RootElement.GetProperty("nodeConfigSource").GetString());
            Assert.Equal("invalid", doc.RootElement.GetProperty("policySource").GetString());
            Assert.Equal(9, doc.RootElement.GetProperty("node").GetProperty("daemon").GetProperty("intervalSeconds").GetInt32());
            Assert.True(doc.RootElement.GetProperty("node").GetProperty("web").GetProperty("readOnly").GetBoolean());
        }

        var (humanCode, humanOut, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "config" }));
        Assert.Equal(0, humanCode);
        Assert.Contains("node config:", humanOut);
        Assert.Contains("interval 9s", humanOut);
        Assert.Contains("(invalid)", humanOut);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "config", "--bogus" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "config", "--help" })).Code);
    }

    [Fact]
    public void HealthCommand_JsonShapeAndExitCodeFollowsStatus()
    {
        var dataDir = Path.Combine(_dir, "health-data");
        Directory.CreateDirectory(dataDir);
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", dataDir);

        var (code, output, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "health", "--json" }));
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        var status = doc.RootElement.GetProperty("status").GetString();
        var ok = doc.RootElement.GetProperty("ok").GetBoolean();
        Assert.Contains(status, new[] { "ok", "degraded", "down" });
        Assert.Equal(status == "ok", ok);
        Assert.Equal(ok ? 0 : 1, code);
        Assert.False(doc.RootElement.GetProperty("daemon").GetProperty("present").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("checks").GetArrayLength() >= 8);
        Assert.Contains(doc.RootElement.GetProperty("checks").EnumerateArray(),
            c => c.GetProperty("name").GetString() == "daemon-heartbeat");

        // 写入新鲜心跳（pid 用当前进程，Linux /proc 下也存活）→ daemon 字段应显示运行中
        var snap = new HealthSnapshot
        {
            Pid = Environment.ProcessId, Version = MemPilot.Node.Program.Version,
            StartedUtc = DateTime.UtcNow.AddMinutes(-1), LastTickUtc = DateTime.UtcNow,
            Running = true, Ticks = 3, IntervalSeconds = 5, PolicyMode = "observe-only"
        };
        Assert.True(HealthHeartbeatFile.Write(dataDir, snap));
        var (code2, output2, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "health", "--json" }));
        using var doc2 = JsonDocument.Parse(output2);
        var daemon = doc2.RootElement.GetProperty("daemon");
        Assert.True(daemon.GetProperty("present").GetBoolean());
        Assert.True(daemon.GetProperty("running").GetBoolean());
        Assert.Equal(Environment.ProcessId, daemon.GetProperty("pid").GetInt32());
        Assert.Equal(3, daemon.GetProperty("ticks").GetInt64());
        if (!OperatingSystem.IsLinux())
        {
            // Windows 上 doctor 的 os-linux 是 critical 失败 → down + exit 1
            Assert.Equal("down", doc2.RootElement.GetProperty("status").GetString());
            Assert.Equal(1, code2);
        }
        else
        {
            Assert.Equal(doc2.RootElement.GetProperty("status").GetString() == "ok" ? 0 : 1, code2);
        }

        var (humanCode, humanOut, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "health" }));
        Assert.Equal(code2, humanCode);
        Assert.Contains("health:", humanOut);
        Assert.Contains("daemon:", humanOut);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "health", "--bogus" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "health", "--help" })).Code);
    }

    [Fact]
    public void LogsCommand_JsonAndHumanReadTailsAcrossRotation()
    {
        var dataDir = Path.Combine(_dir, "logs-data");
        Directory.CreateDirectory(dataDir);
        Environment.SetEnvironmentVariable("MEMPILOT_DATA_DIR", dataDir);

        var (emptyCode, emptyOut, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "logs" }));
        Assert.Equal(0, emptyCode);
        Assert.Contains("no logs recorded", emptyOut);

        var daemonPath = NodeLog.LogPathFor(dataDir, "mempilotd");
        var webPath = NodeLog.LogPathFor(dataDir, "web");
        Directory.CreateDirectory(Path.GetDirectoryName(daemonPath)!);
        File.WriteAllText(daemonPath + ".1", "old-daemon-line\n");
        File.WriteAllText(daemonPath, "new-daemon-line\n");
        File.WriteAllText(webPath, "web-line-1\nweb-line-2\nweb-line-3\n");

        var (code, jsonOut, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "logs", "--json", "--tail", "2" }));
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.Equal(4, doc.RootElement.GetProperty("count").GetInt32());   // daemon 2 + web 2
        Assert.Equal(new[] { "old-daemon-line", "new-daemon-line" },
            doc.RootElement.GetProperty("daemon").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal(new[] { "web-line-2", "web-line-3" },
            doc.RootElement.GetProperty("web").EnumerateArray().Select(x => x.GetString()).ToArray());

        var (humanCode, humanOut, _) = Capture(() => MemPilot.Node.Program.Run(new[] { "logs", "--tail", "10" }));
        Assert.Equal(0, humanCode);
        Assert.Contains("daemon: old-daemon-line", humanOut);
        Assert.Contains("web: web-line-1", humanOut);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "logs", "--tail", "0" })).Code);
        Assert.Equal(2, Capture(() => MemPilot.Node.Program.Run(new[] { "logs", "--bogus" })).Code);
        Assert.Equal(0, Capture(() => MemPilot.Node.Program.Run(new[] { "logs", "--help" })).Code);
    }

    [Fact]
    public void DoctorBuildReport_NodeReliabilityChecks()
    {
        var root = Path.Combine(_dir, "cgroup2");
        var proc = Path.Combine(_dir, "proc2");
        var data = Path.Combine(_dir, "data2");
        var home = Path.Combine(_dir, "home2");
        const string manager = "/user.slice/user-1000.slice/user@1000.service";
        var managerDir = Path.Combine(root, "user.slice", "user-1000.slice", "user@1000.service");
        var slice = Path.Combine(managerDir, "mempilot.slice");
        var unitDir = Path.Combine(home, ".config", "systemd", "user");
        Directory.CreateDirectory(slice);
        Directory.CreateDirectory(Path.Combine(proc, "self"));
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(unitDir);
        File.WriteAllText(Path.Combine(root, "cgroup.controllers"), "cpu memory pids\n");
        File.WriteAllText(Path.Combine(managerDir, "cgroup.controllers"), "cpu memory pids\n");
        File.WriteAllText(Path.Combine(proc, "self", "cgroup"), "0::/user.slice/user-1000.slice/session-1.scope\n");
        File.WriteAllText(Path.Combine(slice, "cgroup.freeze"), "0");
        File.WriteAllText(Path.Combine(data, "policy.json"), """{"groups":{"low":{"priority":2}}}""");
        File.WriteAllText(Path.Combine(data, "node.json"), """{"daemon":{"intervalSeconds":5}}""");
        File.WriteAllText(Path.Combine(unitDir, "mempilotd.service"), "[Service]\n");
        File.WriteAllText(Path.Combine(unitDir, "mempilot-web.service"), "[Service]\n");
        var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

        var calls = new List<string>();
        (int, string, string) ActiveRunner(string file, IReadOnlyList<string> args)
        {
            var joined = file + " " + string.Join(" ", args);
            calls.Add(joined);
            if (file == "systemctl") return (0, "active\n", "");
            if (file == "loginctl") return (0, "yes\n", "");
            return (1, "", "unexpected");
        }

        var snap = new HealthSnapshot
        {
            Pid = 4321, Version = "0.95.0", StartedUtc = now.AddMinutes(-10),
            LastTickUtc = now.AddSeconds(-5), Running = true, Ticks = 100,
            IntervalSeconds = 5, PolicyMode = "observe-only"
        };
        Assert.True(HealthHeartbeatFile.Write(data, snap));

        var report = DoctorCommand.BuildReport(root, proc, _ => manager, isLinux: true,
            pathFinder: _ => "/usr/bin/systemd-run", dataDir: data,
            commandRunner: ActiveRunner, utcNow: () => now, userHome: home, userName: "tester");
        Assert.True(report.Ok);
        foreach (var name in new[]
                 {
                     "node-config", "data-dir-writable", "disk-space",
                     "daemon-heartbeat", "systemd-units", "linger"
                 })
        {
            var c = report.Checks.Single(x => x.Name == name);
            Assert.True(c.Ok, name + ": " + c.Detail);
            Assert.False(c.Critical);
        }
        Assert.Contains("systemctl --user is-active mempilotd.service", calls);
        Assert.Contains("systemctl --user is-active mempilot-web.service", calls);
        Assert.Contains("loginctl show-user tester -p Linger --value", calls);

        // 心跳过期 → 非 critical 失败，doctor 总 Ok 不变
        snap.LastTickUtc = now.AddSeconds(-100);
        Assert.True(HealthHeartbeatFile.Write(data, snap));
        var stale = DoctorCommand.BuildReport(root, proc, _ => manager, isLinux: true,
            pathFinder: _ => "/usr/bin/systemd-run", dataDir: data,
            commandRunner: ActiveRunner, utcNow: () => now, userHome: home, userName: "tester");
        Assert.True(stale.Ok);
        var staleCheck = stale.Checks.Single(c => c.Name == "daemon-heartbeat");
        Assert.False(staleCheck.Ok);
        Assert.Contains("stale", staleCheck.Detail);

        // 无心跳文件
        File.Delete(HealthHeartbeatFile.PathFor(data));
        var missing = DoctorCommand.BuildReport(root, proc, _ => manager, isLinux: true,
            pathFinder: _ => "/usr/bin/systemd-run", dataDir: data,
            commandRunner: ActiveRunner, utcNow: () => now, userHome: home, userName: "tester");
        Assert.False(missing.Checks.Single(c => c.Name == "daemon-heartbeat").Ok);
        Assert.Contains("no heartbeat", missing.Checks.Single(c => c.Name == "daemon-heartbeat").Detail);

        // 坏 node.json → node-config 失败（非 critical）
        File.WriteAllText(Path.Combine(data, "node.json"), "{bad");
        var badNode = DoctorCommand.BuildReport(root, proc, _ => manager, isLinux: true,
            pathFinder: _ => "/usr/bin/systemd-run", dataDir: data,
            commandRunner: ActiveRunner, utcNow: () => now, userHome: home, userName: "tester");
        Assert.True(badNode.Ok);
        Assert.False(badNode.Checks.Single(c => c.Name == "node-config").Ok);

        // 单元 inactive 与 linger=no
        (int, string, string) BadRunner(string file, IReadOnlyList<string> args)
        {
            if (file == "systemctl") return (3, "inactive\n", "");
            if (file == "loginctl") return (0, "no\n", "");
            return (1, "", "unexpected");
        }
        var badUnits = DoctorCommand.BuildReport(root, proc, _ => manager, isLinux: true,
            pathFinder: _ => "/usr/bin/systemd-run", dataDir: data,
            commandRunner: BadRunner, utcNow: () => now, userHome: home, userName: "tester");
        Assert.False(badUnits.Checks.Single(c => c.Name == "systemd-units").Ok);
        Assert.Contains("mempilot-web.service=inactive", badUnits.Checks.Single(c => c.Name == "systemd-units").Detail);
        Assert.False(badUnits.Checks.Single(c => c.Name == "linger").Ok);
        Assert.Contains("enable-linger tester", badUnits.Checks.Single(c => c.Name == "linger").Detail);

        // 未安装任何 unit → systemd-units 提示安装脚本
        var emptyHome = Path.Combine(_dir, "home-empty");
        Directory.CreateDirectory(emptyHome);
        var noUnits = DoctorCommand.BuildReport(root, proc, _ => manager, isLinux: true,
            pathFinder: _ => "/usr/bin/systemd-run", dataDir: data,
            commandRunner: ActiveRunner, utcNow: () => now, userHome: emptyHome, userName: "tester");
        Assert.False(noUnits.Checks.Single(c => c.Name == "systemd-units").Ok);
        Assert.Contains("install-linux-node.sh", noUnits.Checks.Single(c => c.Name == "systemd-units").Detail);
    }
}
