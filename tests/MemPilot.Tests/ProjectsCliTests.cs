using System.Text.Json;
using MemPilot.App.Cli;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.71.0 `mempilot projects` 外部契约：参数解析、JSON 字段形状与 null 语义、
/// 不泄露命令行/可执行路径、清单缺失走 source.ok=false。
/// </summary>
public class ProjectsCliTests
{
    // ---------------- 参数解析 ----------------

    [Fact]
    public void Parse_Defaults()
    {
        var o = Projects.Options.Parse(new[] { "projects", "--json" }, out var err);
        Assert.Null(err);
        Assert.NotNull(o);
        Assert.True(o!.Json);
        Assert.False(o.Pretty);
        Assert.Equal(1000, o.SampleMs);
        Assert.Null(o.Source);
    }

    [Fact]
    public void Parse_AllOptions()
    {
        var o = Projects.Options.Parse(new[]
        {
            "projects", "--source", @"C:\x.json", "--pretty", "--sample-ms", "0", "--json"
        }, out var err);
        Assert.Null(err);
        Assert.Equal(@"C:\x.json", o!.Source);
        Assert.True(o.Pretty);
        Assert.Equal(0, o.SampleMs);
        Assert.True(o.Json);
    }

    [Theory]
    [InlineData("--sample-ms")]
    [InlineData("--sample-ms abc")]
    [InlineData("--sample-ms -1")]
    [InlineData("--sample-ms 10001")]
    [InlineData("--source")]
    [InlineData("--bogus")]
    public void Parse_Invalid_Rejected(string argLine)
    {
        var args = new[] { "projects" }.Concat(argLine.Split(' ')).ToArray();
        var o = Projects.Options.Parse(args, out var err);
        Assert.Null(o);
        Assert.NotNull(err);
    }

    [Fact]
    public void Parse_Help()
    {
        var o = Projects.Options.Parse(new[] { "projects", "--help" }, out var err);
        Assert.Null(err);
        Assert.True(o!.Help);
    }

    // ---------------- JSON 契约 ----------------

    private static readonly DateTime Base = new(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int pid, int parent, string name, long wsMb, string exe, string? cmd = null) => new()
    {
        Pid = pid,
        ParentPid = parent,
        Name = name,
        StartTime = Base.AddSeconds(pid),
        ExecutablePath = exe,
        CommandLine = cmd ?? "",
        Memory = new MemoryMetrics
        {
            WorkingSetBytes = wsMb * 1024 * 1024,
            CommitBytes = wsMb * 1024 * 1024 / 2,
            CpuPercent = 2.5
        }
    };

    [Fact]
    public void Serialize_Shape_NullSemantics_AndNoLeakyFields()
    {
        var specs = new List<ExternalProjectSpec>
        {
            new() { Id = "app", Name = "App", Kind = "service", Root = @"D:\secret-root", MemoryBudgetMb = 100 },
            new() { Id = "idle", Name = "Idle", Root = @"D:\other-root", MemoryBudgetMb = 256 }
        };
        var procs = new[]
        {
            P(1, 0, "node", 40, @"D:\secret-root\a.exe", @"node D:\secret-root\app.js --token topsecret"),
            P(2, 1, "node", 10, @"C:\child.exe", "cmd.exe /c child")
        };
        var obs = ExternalProjectLedger.Observe(procs, specs, gpu: null);
        var source = new ExternalProjectSourceResult
        {
            Ok = true,
            Projects = specs,
            GeneratedAt = "2026-12-20T07:00:00Z",
            DeclaredSource = "wharf"
        };
        var mem = new SystemMemoryInfo { TotalPhysicalBytes = 32L * 1024 * 1024 * 1024, AvailablePhysicalBytes = 16L * 1024 * 1024 * 1024 };
        var gpu = new GpuMemorySnapshot();

        var report = Projects.BuildReport(@"C:\manifest.json", source, mem, gpu, obs, cpuSampled: true);
        var json = Projects.Serialize(report, pretty: false);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.True(root.GetProperty("cpuSampled").GetBoolean());
        Assert.True(root.GetProperty("source").GetProperty("ok").GetBoolean());
        Assert.Equal(2, root.GetProperty("source").GetProperty("projectCount").GetInt32());
        Assert.Equal("wharf", root.GetProperty("source").GetProperty("declaredSource").GetString());
        // v0.72.0：无文件时间戳（内存构造的 source）→ stale 为 null，不伪造 false
        Assert.Equal(JsonValueKind.Null, root.GetProperty("source").GetProperty("stale").ValueKind);

        var app = root.GetProperty("projects")[0];
        Assert.Equal("app", app.GetProperty("id").GetString());
        Assert.True(app.GetProperty("running").GetBoolean());
        Assert.Equal(2, app.GetProperty("processCount").GetInt32());
        Assert.Equal(50L * 1024 * 1024, app.GetProperty("observed").GetProperty("workingSetBytes").GetInt64());
        Assert.Equal(JsonValueKind.Null, app.GetProperty("observed").GetProperty("gpuBytes").ValueKind);
        Assert.Equal(5.0, app.GetProperty("observed").GetProperty("cpuPercent").GetDouble());
        Assert.Equal(100L * 1024 * 1024, app.GetProperty("budget").GetProperty("memoryBytes").GetInt64());
        Assert.Equal(JsonValueKind.Null, app.GetProperty("budget").GetProperty("vramBytes").ValueKind);
        Assert.Equal("ok", app.GetProperty("rating").GetProperty("level").GetString());
        Assert.Equal(0.5, app.GetProperty("rating").GetProperty("memoryRatio").GetDouble(), 4);
        Assert.Equal(1, app.GetProperty("basis").GetProperty("path").GetInt32());
        Assert.Equal(1, app.GetProperty("basis").GetProperty("tree").GetInt32());

        var idle = root.GetProperty("projects")[1];
        Assert.False(idle.GetProperty("running").GetBoolean());
        Assert.Equal("idle", idle.GetProperty("rating").GetProperty("level").GetString());
        Assert.Equal(JsonValueKind.Null, idle.GetProperty("observed").GetProperty("workingSetBytes").ValueKind);
        Assert.Equal(JsonValueKind.Null, idle.GetProperty("observed").GetProperty("cpuPercent").ValueKind);

        // 不外泄：命令行（含 secret）与可执行/项目 root 路径都不在 JSON 里。
        Assert.DoesNotContain("topsecret", json);
        Assert.DoesNotContain(@"D:\secret-root", json);
        Assert.DoesNotContain("CommandLine", json);
        Assert.DoesNotContain("\"root\"", json);

        // v0.73.0：进程明细只在内存/详情面板用，不进入 projects --json 契约（码头 W1 正在读）。
        Assert.False(app.TryGetProperty("processes", out _));
        Assert.DoesNotContain("startTime", json);   // v0.75.0：归属进程启动时间也不进 CLI JSON
        Assert.Equal(
            new[] { "basis", "budget", "id", "kind", "name", "observed", "processCount", "rating", "running" },
            app.EnumerateObject().Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal(
            new[] { "cpuSampled", "machine", "projects", "schemaVersion", "source", "ts", "version" },
            root.EnumerateObject().Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void BuildReport_SourceUnavailable_IsReportedNotThrown()
    {
        var bad = new ExternalProjectSourceResult { Ok = false, Error = "not_found" };
        var mem = new SystemMemoryInfo { TotalPhysicalBytes = 1, AvailablePhysicalBytes = 0 };
        var report = Projects.BuildReport(@"C:\missing.json", bad, mem, new GpuMemorySnapshot(),
            Array.Empty<ExternalProjectObservation>(), cpuSampled: false);

        using var doc = JsonDocument.Parse(Projects.Serialize(report, pretty: false));
        var src = doc.RootElement.GetProperty("source");
        Assert.False(src.GetProperty("ok").GetBoolean());
        Assert.Equal("not_found", src.GetProperty("error").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("projects").GetArrayLength());
        Assert.False(doc.RootElement.GetProperty("cpuSampled").GetBoolean());
    }

    [Fact]
    public void Collect_WithManifestFile_ReportsObservations()
    {
        var dir = Path.Combine(TestTmp.Dir, "projects-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var manifest = Path.Combine(dir, "external-projects.json");
            File.WriteAllText(manifest, """
            { "schemaVersion": 1, "projects": [
              { "id": "no-such", "name": "NoSuch", "root": "Z:\\definitely-not-here", "memoryBudgetMb": 128 } ] }
            """);
            var report = Projects.Collect(manifest, sampleMs: 0);
            Assert.True(report.Source.Ok, report.Source.Error);
            Assert.Equal(1, report.Source.ProjectCount);
            Assert.Single(report.Projects);
            Assert.False(report.CpuSampled);
            Assert.Null(report.Projects[0].Observed.CpuPercent);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Collect_StaleFlag_ReflectsManifestMtime()
    {
        var dir = Path.Combine(TestTmp.Dir, "projects-cli-stale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var manifest = Path.Combine(dir, "external-projects.json");
            File.WriteAllText(manifest, """{ "schemaVersion": 1, "projects": [] }""");

            File.SetLastWriteTimeUtc(manifest, DateTime.UtcNow.AddHours(-25));
            var old = Projects.Collect(manifest, sampleMs: 0);
            Assert.True(old.Source.Stale == true);
            Assert.Contains("\"stale\":true", Projects.Serialize(old, pretty: false));

            File.SetLastWriteTimeUtc(manifest, DateTime.UtcNow);
            var fresh = Projects.Collect(manifest, sampleMs: 0);
            Assert.True(fresh.Source.Stale == false);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
