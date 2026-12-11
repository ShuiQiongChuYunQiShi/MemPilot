using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 优先级建议引擎（v0.62.0）：只建议更低优先级、候选必须过安全网关、
/// 游戏/AI 只提醒、显存缺口只能建议结束、CPU 只提醒。
/// </summary>
public class PriorityAdvisorTests
{
    private static readonly DateTime Base = new(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);
    private const long Mb = 1024 * 1024;

    private static ProcessInfo P(int pid, string name, long privateMb = 100,
        ProcessCategory cat = ProcessCategory.ThirdPartyApp, double cpu = 0, long gpu = 0,
        int parent = 0) => new()
    {
        Pid = pid,
        ParentPid = parent,
        Name = name,
        StartTime = Base.AddSeconds(pid),
        Category = cat,
        ExecutablePath = $@"C:\fake\{name}.exe",
        Memory = new MemoryMetrics
        {
            PrivateBytes = privateMb * Mb,
            CommitBytes = privateMb * Mb,
            CpuPercent = cpu,
        },
        GpuDedicatedMemoryBytes = gpu,
    };

    private static ProjectAccount Proj(string id, string name, int priority, params ProcessInfo[] procs) => new()
    {
        Id = id,
        Name = name,
        Priority = priority,
        Processes = procs.Select(p => new ProjectProcessKey { Pid = p.Pid, StartTime = p.StartTime }).ToList(),
    };

    private static DisposalContext Ctx(bool game = false, bool ai = false, int foreground = 0) => new()
    {
        ForegroundPid = foreground,
        AudioPids = new HashSet<int>(),
        GameActive = game,
        AiActive = ai,
        Now = Base,
    };

    [Fact]
    public void NoShortfall_ReturnsNull()
    {
        var requesting = new ProjectAccount { Id = "a", Name = "A", Priority = 80, DeclaredMemoryGb = 8 };
        var advice = PriorityAdvisor.Build(requesting, new List<ProjectAccount>(),
            new List<ProcessInfo>(), Ctx(), currentAvailableGb: 10);
        Assert.Null(advice);
    }

    [Fact]
    public void MemoryShortfall_SuggestsLowerPriorityProject()
    {
        var p = P(200, "idle-tool", privateMb: 2048);
        var requesting = new ProjectAccount { Id = "a", Name = "A", Priority = 80, DeclaredMemoryGb = 12 };
        var low = Proj("b", "B", 30, p);

        var advice = PriorityAdvisor.Build(requesting, new[] { low }, new[] { p }, Ctx(),
            currentAvailableGb: 4);

        Assert.NotNull(advice);
        Assert.Equal(8, advice!.ShortfallGb);
        var s = Assert.Single(advice.Suggestions);
        Assert.Equal("B", s.ProjectName);
        Assert.Single(s.Candidates);
        Assert.Equal(2048 * Mb, s.ReclaimableBytes);
        Assert.Equal("suspend", s.RecommendedAction);
        Assert.True(advice.HasActionable);
    }

    [Fact]
    public void HigherOrEqualPriority_IsNotSuggested()
    {
        var p = P(201, "peer");
        var requesting = new ProjectAccount { Id = "a", Name = "A", Priority = 80, DeclaredMemoryGb = 12 };

        var advice = PriorityAdvisor.Build(requesting,
            new[] { Proj("b", "B", 80, p), Proj("c", "C", 90, p) },
            new[] { p }, Ctx(), currentAvailableGb: 4);

        Assert.NotNull(advice);
        Assert.Empty(advice!.Suggestions);       // 同级/更高级都不该被建议让出
        Assert.False(advice.HasActionable);
    }

    [Fact]
    public void ForegroundProcess_IsExcludedWithReason()
    {
        var p = P(202, "visible");
        var requesting = new ProjectAccount { Id = "a", Name = "A", Priority = 80, DeclaredMemoryGb = 12 };

        var advice = PriorityAdvisor.Build(requesting, new[] { Proj("b", "B", 30, p) },
            new[] { p }, Ctx(foreground: p.Pid), currentAvailableGb: 4);

        Assert.NotNull(advice);
        Assert.Empty(advice!.Suggestions);       // 前台进程不进候选
        Assert.True(advice.ExcludedByReason.ContainsKey("InUse"));
    }

    [Fact]
    public void AntiCheatProcess_IsExcludedByCategory()
    {
        var p = P(203, "anticheat", cat: ProcessCategory.AntiCheat);
        var requesting = new ProjectAccount { Id = "a", Name = "A", Priority = 80, DeclaredMemoryGb = 12 };

        var advice = PriorityAdvisor.Build(requesting, new[] { Proj("b", "B", 30, p) },
            new[] { p }, Ctx(), currentAvailableGb: 4);

        Assert.NotNull(advice);
        Assert.Empty(advice!.Suggestions);
        Assert.True(advice.ExcludedByReason.ContainsKey("Category"));
    }

    [Fact]
    public void GameActive_IsNotifyOnly()
    {
        var p = P(204, "idle");
        var requesting = new ProjectAccount { Id = "a", Name = "A", Priority = 80, DeclaredMemoryGb = 12 };

        var advice = PriorityAdvisor.Build(requesting, new[] { Proj("b", "B", 30, p) },
            new[] { p }, Ctx(game: true), currentAvailableGb: 4);

        Assert.NotNull(advice);
        Assert.Equal("notify-only", advice!.Mode);
        Assert.Empty(advice.Suggestions);
        Assert.False(advice.HasActionable);
    }

    [Fact]
    public void GpuShortfallWithoutMemory_GivesKillOnly()
    {
        var p = P(205, "gpu-hog", gpu: 4L * 1024 * Mb);
        var requesting = new ProjectAccount
        {
            Id = "a", Name = "A", Priority = 80,
            DeclaredMemoryGb = 4, DeclaredGpuGb = 8,
        };

        var advice = PriorityAdvisor.Build(requesting, new[] { Proj("b", "B", 30, p) },
            new[] { p }, Ctx(), currentAvailableGb: 10, gpuFreeGb: 2);

        Assert.NotNull(advice);
        Assert.Equal(6, advice!.GpuShortfallGb);
        var s = Assert.Single(advice.Suggestions);
        Assert.Equal("kill-only", s.RecommendedAction);   // 显存只能靠结束释放
        Assert.Equal(4L * 1024 * Mb, s.ReclaimableGpuBytes);
    }

    [Fact]
    public void CpuShortfall_IsNotifyOnly()
    {
        var p = P(206, "idle");
        var requesting = new ProjectAccount
        {
            Id = "a", Name = "A", Priority = 80,
            DeclaredMemoryGb = 4, DeclaredCpuPct = 100, ObservedCpuPct = 10,
        };

        var advice = PriorityAdvisor.Build(requesting, new[] { Proj("b", "B", 30, p) },
            new[] { p }, Ctx(), currentAvailableGb: 10);

        Assert.NotNull(advice);
        Assert.Equal(90, advice!.CpuShortfallPct);
        Assert.Equal("notify-only", advice.Mode);          // CPU 不可预留
        Assert.Empty(advice.Suggestions);
    }

    [Fact]
    public void SameNameProject_IsNeverSuggested()
    {
        // 账本条目与租约临时条目可能 id 不同但同名：不能让用户"让出自己"。
        var p = P(209, "self-proc");
        var requesting = new ProjectAccount { Id = "lease:x", Name = "A", Priority = 80, DeclaredMemoryGb = 12 };
        var same = Proj("other-id", "A", 30, p);

        var advice = PriorityAdvisor.Build(requesting, new[] { same }, new[] { p }, Ctx(), currentAvailableGb: 4);

        Assert.NotNull(advice);
        Assert.Empty(advice!.Suggestions);
    }

    [Fact]
    public void Suggestions_OrderByLowestPriorityFirst()
    {
        var p1 = P(207, "low", privateMb: 100);
        var p2 = P(208, "lower", privateMb: 100);
        var requesting = new ProjectAccount { Id = "a", Name = "A", Priority = 80, DeclaredMemoryGb = 12 };

        var advice = PriorityAdvisor.Build(requesting,
            new[] { Proj("b", "B", 50, p1), Proj("c", "C", 10, p2) },
            new[] { p1, p2 }, Ctx(), currentAvailableGb: 4);

        Assert.NotNull(advice);
        Assert.Equal(new[] { "C", "B" }, advice!.Suggestions.Select(s => s.ProjectName));
    }
}
