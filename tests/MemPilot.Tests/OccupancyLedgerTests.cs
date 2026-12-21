using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.76.0 统一占用账本：外部项目 + 应用族聚合、项目优先、PID 不重复、排序、null 语义、KillPlan 泛化。
/// </summary>
public class OccupancyLedgerTests
{
    private static readonly DateTime Base = new(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int pid, string name, long wsMb, double cpu = 1.0, DateTime? start = null,
        string? path = null, string? company = null, string? signer = null) => new()
    {
        Pid = pid,
        Name = name,
        ExecutablePath = path ?? $@"C:\apps\{name}.exe",
        Company = company ?? "",
        SignatureSubject = signer ?? "",
        StartTime = start ?? Base.AddHours(-1),
        Category = ProcessCategory.ThirdPartyApp,
        Workload = WorkloadKind.Unknown,
        Memory = new MemoryMetrics
        {
            WorkingSetBytes = wsMb * 1024 * 1024,
            CommitBytes = wsMb * 1024 * 1024,
            CpuPercent = cpu,
        }
    };

    private static ExternalProjectSpec Spec(string id, string root, string? name = null) => new()
    {
        Id = id,
        Name = name ?? id,
        Root = root,
        MemoryBudgetMb = 1024,
    };

    [Fact]
    public void Build_EmptyOrNull_ReturnsEmpty()
    {
        Assert.Empty(OccupancyLedger.Build(null, null).Rows);
        Assert.Empty(OccupancyLedger.Build(Array.Empty<ProcessInfo>(), Array.Empty<ExternalProjectSpec>()).Rows);
    }

    [Fact]
    public void Build_ProjectRow_And_AppRow_AreSeparate()
    {
        var procs = new[]
        {
            P(100, "editor", 200, path: @"D:\work\zhishiku\src\editor.exe"),
            P(101, "editor", 100, path: @"D:\work\zhishiku\src\editor.exe"),
            P(200, "python", 50),
            P(201, "python", 30),
        };
        var specs = new[] { Spec("zhishiku", @"D:\work\zhishiku", "知识库") };

        var snap = OccupancyLedger.Build(procs, specs, nowUtc: Base);

        Assert.Equal(2, snap.Rows.Count);
        var project = snap.Rows.Single(r => r.Key == "project:zhishiku");
        Assert.Equal(OccupancyLedger.KindProject, project.Kind);
        Assert.Equal("知识库", project.DisplayName);
        Assert.Equal(2, project.ProcessCount);
        Assert.Equal(300L * 1024 * 1024, project.TotalWorkingSetBytes);
        Assert.Equal(new[] { 100, 101 }, project.Processes.Select(p => p.Pid).ToArray());   // 工作集降序

        var app = snap.Rows.Single(r => r.Key == "app:python");
        Assert.Equal(OccupancyLedger.KindApp, app.Kind);
        Assert.Equal("Python", app.DisplayName);
        Assert.Equal(2, app.ProcessCount);
        Assert.Equal(80L * 1024 * 1024, app.TotalWorkingSetBytes);
        Assert.All(app.Processes, p => Assert.Equal("family:dg", p.Basis));
    }

    [Fact]
    public void Build_WeChatFamily_MergesIntoOneRow_And_GenericMicrosoftSigner_NotAttributed()
    {
        // 冒烟实况回归：WeChat.exe（DG 别名）/ Weixin.exe / WeChatAppEx.exe 曾是 "WeChat" + "微信 / WeChat" 两行；
        // 通用 Microsoft 签名进程曾被签名兜底误归到 app:vscode（191 个进程）。
        var procs = new[]
        {
            P(300, "WeChat.exe", 10),
            P(301, "Weixin.exe", 20),
            P(302, "WeChatAppEx.exe", 30),
            P(400, "WindowsTerminal.exe", 40, company: "Microsoft Corporation", signer: "Microsoft Corporation"),
            P(401, "Code.exe", 50),
        };

        var snap = OccupancyLedger.Build(procs, Array.Empty<ExternalProjectSpec>(), nowUtc: Base);

        var wechat = snap.Rows.Single(r => r.Key == "app:weixin");
        Assert.Equal("微信 / WeChat", wechat.DisplayName);
        Assert.Equal(3, wechat.ProcessCount);
        Assert.Equal(60L * 1024 * 1024, wechat.TotalWorkingSetBytes);

        var code = snap.Rows.Single(r => r.Key == "app:vscode");
        Assert.Equal(1, code.ProcessCount);
        Assert.Equal(401, code.Processes.Single().Pid);
        Assert.DoesNotContain(snap.Rows, r => r.Processes.Any(p => p.Pid == 400));   // 不猜就不入账
    }

    [Fact]
    public void Build_ProjectAttributionWinsOverAppFamily()
    {
        // python 落在项目 root 下 → 归项目，不进 app:python
        var procs = new[] { P(300, "python", 500, path: @"D:\proj\venv\python.exe") };
        var specs = new[] { Spec("proj", @"D:\proj") };

        var snap = OccupancyLedger.Build(procs, specs, nowUtc: Base);

        var row = Assert.Single(snap.Rows);
        Assert.Equal("project:proj", row.Key);
        Assert.DoesNotContain(snap.Rows, r => r.Key == "app:python");
    }

    [Fact]
    public void Build_UnmatchedProcesses_AreNotGuessed()
    {
        var procs = new[]
        {
            P(400, "notepad", 10, company: "Microsoft", signer: "Microsoft Windows"),
            P(401, "unknown-thing", 20),
        };

        var snap = OccupancyLedger.Build(procs, Array.Empty<ExternalProjectSpec>(), nowUtc: Base);
        Assert.Empty(snap.Rows);
    }

    [Fact]
    public void Build_SortedByWorkingSetDescending()
    {
        var procs = new[]
        {
            P(500, "python", 10),
            P(501, "chrome", 900),
            P(502, "weixin", 300),
        };
        var snap = OccupancyLedger.Build(procs, null, nowUtc: Base);
        Assert.Equal(new[] { "app:chrome", "app:weixin", "app:python" }, snap.Rows.Select(r => r.Key).ToArray());
    }

    [Fact]
    public void Build_CpuNull_WhenNotMeasured_AndGpuNull_WhenUnavailable()
    {
        var procs = new[] { P(600, "python", 40, cpu: 2.5) };
        var snap = OccupancyLedger.Build(procs, null, gpu: null, nowUtc: Base, cpuMeasured: false);
        var row = Assert.Single(snap.Rows);
        Assert.Null(row.CpuPercent);
        Assert.Null(row.GpuBytes);
    }

    [Fact]
    public void Build_ToKillCandidates_CarriesStartTimeAndBasis()
    {
        var procs = new[] { P(700, "python", 40, start: Base.AddMinutes(-30)) };
        var snap = OccupancyLedger.Build(procs, null, nowUtc: Base);
        var row = Assert.Single(snap.Rows);

        var cands = OccupancyLedger.ToKillCandidates(row);

        var c = Assert.Single(cands);
        Assert.Equal(700, c.Pid);
        Assert.Equal("python", c.Name);
        Assert.Equal("family:dg", c.Basis);
        Assert.Equal(Base.AddMinutes(-30), c.StartTimeUtc);
        Assert.Same(procs[0], c.Process);
    }

    [Fact]
    public void Build_SamePidOnlyOnce_AcrossProjectsAndApps()
    {
        var procs = new[]
        {
            P(800, "python", 10, path: @"D:\proj\python.exe"),
        };
        var specs = new[] { Spec("proj", @"D:\proj"), Spec("proj2", @"D:\proj2") };

        var snap = OccupancyLedger.Build(procs, specs, nowUtc: Base);

        Assert.Single(snap.Rows);
        Assert.Equal(1, snap.Rows.Sum(r => r.Processes.Count(p => p.Pid == 800)));
    }

    [Fact]
    public void ParseKey_SplitsKindAndId()
    {
        Assert.Equal(("project", "zhishiku"), OccupancyLedger.ParseKey("project:zhishiku"));
        Assert.Equal(("app", "python"), OccupancyLedger.ParseKey("app:python"));
        Assert.Equal(("", "x"), OccupancyLedger.ParseKey("x"));
        Assert.Equal(("", ""), OccupancyLedger.ParseKey(null));
    }

    [Fact]
    public void BasisLabelKey_MapsFamilyKeys()
    {
        Assert.Equal("Projects_Basis_family_dg", OccupancyLedger.BasisLabelKey("family:dg"));
        Assert.Equal("Projects_Basis_family_multi", OccupancyLedger.BasisLabelKey("family:multi"));
        Assert.Equal("Projects_Basis_path", OccupancyLedger.BasisLabelKey("path"));
    }
}
