using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.75.0 项目强制结束规划：PID+启动时间身份复核（防复用）、DisposalGuard 安全不变式
/// 硬拦截、ManualOverride 只越过偏好性拒绝、去重与空输入。
/// </summary>
public class ProjectKillPlanTests
{
    private static readonly DateTime Base = new(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc);

    private static DateTime Start(int pid) => Base.AddHours(-1).AddSeconds(pid);

    private static ProcessInfo P(
        int pid,
        DateTime? start = null,
        ProcessCategory cat = ProcessCategory.DevTool,
        WorkloadKind workload = WorkloadKind.Work,
        bool isProtected = false,
        bool isSystem = false,
        bool isService = false,
        bool audio = false,
        bool modeKeep = false) => new()
    {
        Pid = pid,
        Name = "proc" + pid,
        ExecutablePath = $@"D:\apps\proc{pid}.exe",
        StartTime = start ?? Start(pid),
        Category = cat,
        Workload = workload,
        IsProtected = isProtected,
        IsSystemProcess = isSystem,
        IsService = isService,
        AudioActive = audio,
        ModeKeep = modeKeep,
        Memory = new MemoryMetrics
        {
            WorkingSetBytes = 50L * 1024 * 1024,
            CommitBytes = 40L * 1024 * 1024,
            CpuPercent = 0.5
        }
    };

    private static ExternalProjectProcess O(int pid, DateTime? start = null, string basis = "path", string? name = null) => new()
    {
        Pid = pid,
        Name = name ?? "proc" + pid,
        Basis = basis,
        StartTimeUtc = start ?? Start(pid),
        WorkingSetBytes = 50L * 1024 * 1024,
        PrivateBytes = 40L * 1024 * 1024
    };

    private static DisposalContext Ctx(
        bool manual = true,
        int foreground = 0,
        IReadOnlySet<int>? audio = null,
        IReadOnlySet<int>? lease = null) => new()
    {
        ManualOverride = manual,
        ForegroundPid = foreground,
        AudioPids = audio ?? new HashSet<int>(),
        LeaseExcludedPids = lease,
        MinAgeSeconds = 120,
        Now = Base,
    };

    [Fact]
    public void Build_MatchesPidAndStartTime_ReturnsKillableWithBasis()
    {
        var live = new[] { P(100), P(101) };
        var observed = new[] { O(100, basis: "path"), O(101, basis: "tree") };

        var r = ProjectKillPlan.Build(observed, live, Ctx());

        Assert.Empty(r.Skipped);
        Assert.Equal(new[] { 100, 101 }, r.Killable.Select(k => k.Pid).ToArray());
        Assert.Equal(new[] { "path", "tree" }, r.Killable.Select(k => k.Basis).ToArray());
        Assert.Same(live[0], r.Killable[0].Process);
    }

    [Fact]
    public void Build_MissingOrChangedProcess_IsSkipped()
    {
        var live = new[]
        {
            P(201, start: Start(201).AddSeconds(10)),   // 启动时间不一致 → PID 可能复用
            P(202, start: Start(202))                   // 观测缺启动时间
        };
        var observed = new[]
        {
            O(200),                                     // live 快照不存在
            O(201),
            new ExternalProjectProcess { Pid = 202, Name = "proc202", Basis = "path", StartTimeUtc = null }
        };

        var r = ProjectKillPlan.Build(observed, live, Ctx());

        Assert.Empty(r.Killable);
        Assert.Equal(3, r.Skipped.Count);
        Assert.All(r.Skipped, s => Assert.Equal(DisposalReject.Invalid, s.Reason));
        Assert.Contains(r.Skipped, s => s.Pid == 200 && s.Detail.Contains("不存在"));
        Assert.Contains(r.Skipped, s => s.Pid == 201 && s.Detail.Contains("不是原进程"));
        Assert.Contains(r.Skipped, s => s.Pid == 202 && s.Detail.Contains("缺少启动时间"));
    }

    [Fact]
    public void Build_HardInvariants_AreSkippedEvenWithManualOverride()
    {
        int self = Environment.ProcessId;
        var live = new[]
        {
            P(self),
            P(301, isProtected: true),
            P(302, isSystem: true),
            P(303, cat: ProcessCategory.Unknown),
            P(304, cat: ProcessCategory.AiImageVideo),
            P(305),
            P(306),
            P(307, audio: true),
        };
        var observed = live.Select(p => O(p.Pid)).ToArray();
        var ctx = Ctx(manual: true, foreground: 306, audio: new HashSet<int> { 307 }, lease: new HashSet<int> { 305 });

        var r = ProjectKillPlan.Build(observed, live, ctx);

        Assert.Empty(r.Killable);
        Assert.Equal(8, r.Skipped.Count);
        DisposalReject ReasonOf(int pid) => r.Skipped.Single(s => s.Pid == pid).Reason;
        Assert.Equal(DisposalReject.Self, ReasonOf(self));
        Assert.Equal(DisposalReject.Protected, ReasonOf(301));
        Assert.Equal(DisposalReject.Protected, ReasonOf(302));
        Assert.Equal(DisposalReject.Category, ReasonOf(303));
        Assert.Equal(DisposalReject.Category, ReasonOf(304));
        Assert.Equal(DisposalReject.LeaseCaller, ReasonOf(305));
        Assert.Equal(DisposalReject.InUse, ReasonOf(306));
        Assert.Equal(DisposalReject.InUse, ReasonOf(307));
    }

    [Fact]
    public void Build_ManualOverride_AllowsPreferenceRejects()
    {
        var live = new[] { P(400, workload: WorkloadKind.Work, modeKeep: true) };
        var observed = new[] { O(400) };

        var r = ProjectKillPlan.Build(observed, live, Ctx(manual: true));

        var item = Assert.Single(r.Killable);
        Assert.Equal(400, item.Pid);
        Assert.Empty(r.Skipped);
    }

    [Fact]
    public void Build_WithoutManualOverride_PreferenceRejectsApply()
    {
        var live = new[]
        {
            P(401, workload: WorkloadKind.Work, modeKeep: true),
            P(402, workload: WorkloadKind.Work),
        };
        var observed = new[] { O(401), O(402) };

        var r = ProjectKillPlan.Build(observed, live, Ctx(manual: false));

        Assert.Empty(r.Killable);
        Assert.Equal(DisposalReject.ModeKeep, r.Skipped.Single(s => s.Pid == 401).Reason);
        Assert.Equal(DisposalReject.Workload, r.Skipped.Single(s => s.Pid == 402).Reason);
    }

    [Fact]
    public void Build_DuplicatePid_IsCountedOnce()
    {
        var live = new[] { P(500) };
        var observed = new[] { O(500), O(500) };

        var r = ProjectKillPlan.Build(observed, live, Ctx());

        Assert.Single(r.Killable);
        Assert.Empty(r.Skipped);
    }

    [Fact]
    public void Build_EmptyOrNullInputs_AreSafe()
    {
        Assert.Empty(ProjectKillPlan.Build(Array.Empty<ExternalProjectProcess>(), new[] { P(1) }, Ctx()).Killable);
        var r = ProjectKillPlan.Build(new[] { O(600) }, null, Ctx());
        Assert.Empty(r.Killable);
        Assert.Equal(DisposalReject.Invalid, Assert.Single(r.Skipped).Reason);
    }

    [Fact]
    public void Build_NullGuard_SkipsAllWithoutThrowing()
    {
        var r = ProjectKillPlan.Build(new[] { O(700), O(701) }, new[] { P(700), P(701) }, null);
        Assert.Empty(r.Killable);
        Assert.Equal(2, r.Skipped.Count);
        Assert.All(r.Skipped, s => Assert.Equal(DisposalReject.Invalid, s.Reason));
    }
}
