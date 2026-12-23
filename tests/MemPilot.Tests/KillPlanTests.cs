using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.76.0 KillPlan 泛化（应用族候选经 OccupancyLedger.ToKillCandidates 进入同一安全规划）：
/// Guard 硬不变式拦截、ManualOverride 越过偏好性拒绝（多进程应用）、启动时间复核、去重。
/// </summary>
public class KillPlanTests
{
    private static readonly DateTime Base = new(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int pid, string name, ProcessCategory cat = ProcessCategory.ThirdPartyApp,
        WorkloadKind workload = WorkloadKind.Unknown, bool isProtected = false, bool isSystem = false,
        bool audio = false, DateTime? start = null) => new()
    {
        Pid = pid,
        Name = name,
        ExecutablePath = $@"D:\apps\{name}.exe",
        StartTime = start ?? Base.AddHours(-1),
        Category = cat,
        Workload = workload,
        IsProtected = isProtected,
        IsSystemProcess = isSystem,
        AudioActive = audio,
        Memory = new MemoryMetrics
        {
            WorkingSetBytes = 50L * 1024 * 1024,
            CommitBytes = 40L * 1024 * 1024,
            CpuPercent = 0.5
        }
    };

    private static DisposalContext Ctx(bool manual = true, int foreground = 0, IReadOnlySet<int>? audio = null,
        IReadOnlySet<int>? lease = null) => new()
    {
        ManualOverride = manual,
        ForegroundPid = foreground,
        AudioPids = audio ?? new HashSet<int>(),
        LeaseExcludedPids = lease,
        MinAgeSeconds = 120,
        Now = Base,
    };

    private static KillCandidate C(int pid, string name, DateTime? start = null, string basis = "family:dg")
        => new(pid, name, basis, start ?? Base.AddHours(-1));

    [Fact]
    public void Build_AppFamilyCandidate_KillableWithManualOverride()
    {
        var live = new[] { P(100, "python"), P(101, "python") };
        var cands = new[] { C(100, "python"), C(101, "python") };

        var r = KillPlan.Build(cands, live, Ctx(manual: true));

        Assert.Empty(r.Skipped);
        Assert.Equal(new[] { 100, 101 }, r.Killable.Select(k => k.Pid).ToArray());
        Assert.All(r.Killable, k => Assert.Equal("family:dg", k.Basis));
    }

    [Fact]
    public void Build_HardInvariants_RejectedEvenWithManualOverride()
    {
        int self = Environment.ProcessId;
        var live = new[]
        {
            P(self, "python"),
            P(201, "python", isProtected: true),
            P(202, "python", isSystem: true),
            P(203, "python", cat: ProcessCategory.SystemService),
            P(204, "python", audio: true),
            P(205, "python"),
        };
        var cands = new[] { C(self, "python"), C(201, "python"), C(202, "python"), C(203, "python"), C(204, "python"), C(205, "python") };
        var ctx = Ctx(manual: true, audio: new HashSet<int> { 204 }, lease: new HashSet<int> { 205 });

        var r = KillPlan.Build(cands, live, ctx);

        Assert.Empty(r.Killable);
        DisposalReject ReasonOf(int pid) => r.Skipped.Single(s => s.Pid == pid).Reason;
        Assert.Equal(DisposalReject.Self, ReasonOf(self));
        Assert.Equal(DisposalReject.Protected, ReasonOf(201));
        Assert.Equal(DisposalReject.Protected, ReasonOf(202));
        Assert.Equal(DisposalReject.Category, ReasonOf(203));
        Assert.Equal(DisposalReject.InUse, ReasonOf(204));
        Assert.Equal(DisposalReject.LeaseCaller, ReasonOf(205));
    }

    [Fact]
    public void Build_MultiProcessApp_NeedsManualOverride()
    {
        var live = new[] { P(300, "chrome") };
        var cands = new[] { C(300, "chrome", basis: "family:multi") };

        var auto = KillPlan.Build(cands, live, Ctx(manual: false));
        Assert.Empty(auto.Killable);
        Assert.Equal(DisposalReject.MultiProcessApp, Assert.Single(auto.Skipped).Reason);

        var manual = KillPlan.Build(cands, live, Ctx(manual: true));
        Assert.Single(manual.Killable);
        Assert.Empty(manual.Skipped);
    }

    [Fact]
    public void Build_StartTimeMismatchOrMissing_IsSkipped()
    {
        var live = new[]
        {
            P(400, "python", start: Base.AddHours(-1).AddSeconds(30)),
            P(401, "python"),
        };
        var cands = new[]
        {
            C(400, "python", start: Base.AddHours(-1)),
            new KillCandidate(401, "python", "family:dg", null),
            C(402, "python"),   // 不在 live 快照里
        };

        var r = KillPlan.Build(cands, live, Ctx(manual: true));

        Assert.Empty(r.Killable);
        Assert.Equal(3, r.Skipped.Count);
        Assert.All(r.Skipped, s => Assert.Equal(DisposalReject.Invalid, s.Reason));
        Assert.Contains(r.Skipped, s => s.Pid == 402 && s.Detail.Contains("不存在"));
    }

    [Fact]
    public void Build_UsesLiveSnapshot_NotCandidateStartTimeAlone()
    {
        // R-03（v0.84.0）：候选的 StartTimeUtc 只是「候选时声明」，身份必须以 live 快照为准。
        // 旧实现会优先使用候选内嵌的 ProcessInfo；该字段已删除（编译期约束）。
        // 红证据：字段删除前，本用例的旧版本在旧实现上得到 Killable（Assert.Empty 失败）。
        var liveProc = P(500, "python", start: Base.AddHours(-1).AddSeconds(10));
        var cands = new[] { C(500, "python", start: Base.AddHours(-1)) };

        var r = KillPlan.Build(cands, new[] { liveProc }, Ctx(manual: true));

        Assert.Empty(r.Killable);
        Assert.Equal(DisposalReject.Invalid, Assert.Single(r.Skipped).Reason);
    }

    [Fact]
    public void Build_WithoutLiveSnapshot_IsSkipped()
    {
        // 没有 live 快照就不能确认进程仍在：候选自身不是身份证据。
        var cands = new[] { C(501, "python") };

        var r = KillPlan.Build(cands, live: null, Ctx(manual: true));

        Assert.Empty(r.Killable);
        Assert.Single(r.Skipped);
    }

    [Fact]
    public void Build_DuplicatePid_CountedOnce_AndNullGuardSkipsAll()
    {
        var live = new[] { P(600, "python") };
        var cands = new[] { C(600, "python", basis: "family:dg"), C(600, "python", basis: "family:multi") };

        var r = KillPlan.Build(cands, live, Ctx(manual: true));
        Assert.Single(r.Killable);
        Assert.Equal("family:dg", r.Killable[0].Basis);

        var noGuard = KillPlan.Build(cands, live, null);
        Assert.Empty(noGuard.Killable);
        Assert.Equal(DisposalReject.Invalid, Assert.Single(noGuard.Skipped).Reason);
    }

    [Fact]
    public void Build_EmptyCandidates_Safe()
    {
        Assert.Empty(KillPlan.Build(Array.Empty<KillCandidate>(), new[] { P(700, "python") }, Ctx()).Killable);
        Assert.Empty(KillPlan.Build(null, null, null).Killable);
    }
}
