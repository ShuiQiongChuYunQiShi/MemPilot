using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 项目账本（v0.61.0）：证据分级归组、单项项目、GPU 不可用写 null、
/// 优先级覆盖与排序、声明/实测缺口、偏好持久化。
/// </summary>
public class ProjectCatalogTests
{
    private static readonly DateTime Base = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int pid, int parent, string name, double cpu = 0,
        long commitMb = 100, ProcessCategory cat = ProcessCategory.ThirdPartyApp, string? exe = null) => new()
    {
        Pid = pid,
        ParentPid = parent,
        Name = name,
        StartTime = Base.AddSeconds(pid),
        Category = cat,
        ExecutablePath = exe ?? $@"C:\fake\{name}.exe",
        Memory = new MemoryMetrics { CommitBytes = commitMb * 1024 * 1024, CpuPercent = cpu }
    };

    [Fact]
    public void DeclaredSubtree_BecomesOneProject()
    {
        var procs = new[] { P(100, 0, "python"), P(101, 100, "worker"), P(200, 0, "other") };

        var projects = ProjectGrouper.Build(procs, declared: new[] { ("comfyui", 100, (double?)12) });

        var p = Assert.Single(projects, x => x.Name == "comfyui");
        Assert.Equal(ProjectSource.Declared, p.Source);
        Assert.Equal(2, p.ProcessCount);
        Assert.Contains(p.Processes, k => k.Pid == 101);
        Assert.Equal(12, p.DeclaredMemoryGb);
        Assert.Equal(200L * 1024 * 1024, p.ObservedMemoryBytes);
    }

    [Fact]
    public void UngroupedProcess_BecomesSingleProject_NotDropped()
    {
        // 未归组也必须进账本，否则大量第三方程序会从统计里消失。
        var p = Assert.Single(ProjectGrouper.Build(new[] { P(300, 0, "solo") }));
        Assert.Equal("solo", p.Name);
        Assert.Equal(ProjectSource.Inferred, p.Source);
        Assert.Contains("process tree root", p.Basis);
    }

    [Fact]
    public void InstallLocation_GroupsSeparateProcesses()
    {
        var procs = new[] { P(400, 0, "chrome"), P(401, 0, "chrome-renderer") };
        InstalledProgram? Find(string? path) => path != null && path.Contains("chrome")
            ? new InstalledProgram
            {
                DisplayName = "Google Chrome",
                InstallLocation = @"C:\Program Files\Chrome",
                ExecutablePath = @"C:\Program Files\Chrome\chrome.exe"
            }
            : null;

        var p = Assert.Single(ProjectGrouper.Build(procs, findByPath: Find));
        Assert.Equal("Google Chrome", p.Name);
        Assert.Equal(2, p.ProcessCount);
        Assert.Contains("installed program", p.Basis);
    }

    [Fact]
    public void ProcessTree_GroupsChildrenUnderRoot()
    {
        var procs = new[] { P(500, 0, "app"), P(501, 500, "app-child"), P(502, 501, "app-grandchild") };
        var p = Assert.Single(ProjectGrouper.Build(procs));
        Assert.Equal(3, p.ProcessCount);
    }

    [Fact]
    public void GpuUnavailable_IsNull_NotZero_AndNeverAllocatable()
    {
        var p = Assert.Single(ProjectGrouper.Build(new[] { P(600, 0, "x") }));
        Assert.Null(p.ObservedGpuBytes);          // 不可用写 null
        Assert.False(p.Allocatable);              // GPU/CPU 只观测
    }

    [Fact]
    public void GpuAvailable_SumsPerProcessDedicated()
    {
        var gpu = new GpuMemorySnapshot { ProcessDedicatedAvailable = true };
        gpu.ProcessDedicated[600] = 123;
        gpu.ProcessDedicated[601] = 77;

        var p = Assert.Single(ProjectGrouper.Build(
            new[] { P(600, 0, "x"), P(601, 600, "x-child") }, gpu: gpu));
        Assert.Equal(200, p.ObservedGpuBytes);
    }

    [Fact]
    public void PriorityOverride_WinsOverDefault()
    {
        var projects = ProjectGrouper.Build(new[] { P(700, 0, "a") },
            priorityOverrides: new Dictionary<string, int> { ["a"] = 99 });
        Assert.Equal(99, Assert.Single(projects).Priority);
    }

    [Fact]
    public void List_OrdersByPriority()
    {
        var procs = new[]
        {
            P(800, 0, "bg", cat: ProcessCategory.BackgroundService),
            P(801, 0, "game", cat: ProcessCategory.Game)
        };
        var list = ProjectGrouper.Build(procs);
        Assert.Equal("game", list[0].Name);      // 80 > 40
        Assert.Equal("bg", list[1].Name);
    }

    [Fact]
    public void MemoryShortfall_IsDeclaredMinusObserved()
    {
        var p = Assert.Single(ProjectGrouper.Build(
            new[] { P(900, 0, "x", commitMb: 2048) },
            declared: new[] { ("x", 900, (double?)4) }));
        Assert.Equal(2.0, p.MemoryShortfallGb!.Value, precision: 2);
    }

    [Fact]
    public void Service_PersistsPriority_AcrossReload()
    {
        var dir = Path.Combine(TestTmp.Dir, "mt-tests-projects-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s1 = new ProjectCatalogService(dir);
            Assert.True(s1.SetPriority("demo", 88));

            var s2 = new ProjectCatalogService(dir);
            Assert.Equal(88, s2.Preferences.PriorityByProject["demo"]);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Service_DismissedProject_IsHidden()
    {
        var dir = Path.Combine(TestTmp.Dir, "mt-tests-projects-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s = new ProjectCatalogService(dir);
            Assert.True(s.Dismiss("noisy"));
            Assert.Empty(s.Observe(new[] { P(1000, 0, "noisy") }));
            Assert.Single(s.Observe(new[] { P(1001, 0, "kept") }));
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
