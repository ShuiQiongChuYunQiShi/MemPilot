using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 单一安全网关（v0.30.0）。
///
/// 事故背景：2026-11-30 用户在娱乐模式打三角洲，MemPilot 压缩 91 个进程（含游戏）
/// 导致断网。v0.29.0 修了三条路径，但审查发现**还有四条路没堵**，根因是
/// "安全判定散落在每个入口，各写一份排除列表"。
///
/// 本文件以**负例为主**：每个应当被拒绝的组合都必须被拒绝，
/// 且手动操作不能越过安全不变式。
/// </summary>
public class DisposalGuardTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Local);

    private static ProcessInfo P(
        int pid = 1000,
        string name = "someapp",
        ProcessCategory cat = ProcessCategory.ThirdPartyApp,
        WorkloadKind workload = WorkloadKind.Other,
        bool window = false,
        bool audio = false,
        double cpu = 0,
        double io = 0,
        double ageHours = 5,
        bool hasWindow = false)
        => new()
        {
            Pid = pid,
            Name = name,
            ExecutablePath = $@"D:\apps\{name}.exe",
            Category = cat,
            Workload = workload,
            HasVisibleWindow = window || hasWindow,
            AudioActive = audio,
            StartTime = Now.AddHours(-ageHours),
            Memory = new MemoryMetrics
            {
                CpuPercent = cpu,
                IoReadRateBytesPerSec = io,
                PrivateWorkingSetBytes = 200L * 1024 * 1024,
            },
        };

    private static DisposalContext Ctx(
        int fg = 0,
        bool gameActive = false,
        bool manual = false,
        IReadOnlySet<int>? audio = null,
        IReadOnlySet<int>? lease = null,
        int minAge = 120,
        Func<ProcessInfo, long>? lastPost = null)
        => new()
        {
            ForegroundPid = fg,
            GameActive = gameActive,
            ManualOverride = manual,
            AudioPids = audio ?? new HashSet<int>(),
            LeaseExcludedPids = lease,
            MinAgeSeconds = minAge,
            Now = Now,
            LastPostTrimBytes = lastPost,
        };

    // ================= 安全不变式：手动操作也不能越过 =================

    [Fact]
    public void Self_IsAlwaysRejected()
    {
        var p = P(pid: Environment.ProcessId);
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(manual: true)));
    }

    [Fact]
    public void LeaseCaller_IsRejected_EvenManually()
    {
        var p = P(pid: 42);
        var ctx = Ctx(lease: new HashSet<int> { 42 }, manual: true);
        var v = DisposalGuard.Check(p, DisposalKind.L1Trim, ctx);
        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.LeaseCaller, v.Reason);
    }

    [Theory]
    [InlineData(ProcessCategory.Game)]
    [InlineData(ProcessCategory.GameLauncher)]
    [InlineData(ProcessCategory.AiImageVideo)]
    [InlineData(ProcessCategory.AntiCheat)]
    [InlineData(ProcessCategory.SecuritySoftware)]
    [InlineData(ProcessCategory.Driver)]
    [InlineData(ProcessCategory.SystemCritical)]
    [InlineData(ProcessCategory.ContainerVm)]
    [InlineData(ProcessCategory.Unknown)]
    public void ProtectedCategories_AreRejected_EvenManually(ProcessCategory cat)
    {
        var p = P(cat: cat);
        var v = DisposalGuard.Check(p, DisposalKind.L1Trim, Ctx(manual: true));
        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.Category, v.Reason);
    }

    [Fact]
    public void ProtectedProcess_IsRejected_EvenManually()
    {
        var p = P();
        p.IsProtected = true;
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(manual: true)));
    }

    [Fact]
    public void UserProtectedProcess_IsRejected_EvenManually()
    {
        // 2026-11-30 的核心缺陷：用户加进保护名单的进程必须真的受保护
        var p = P(name: "deltaforceclient-win64-shipping");
        p.IsProtected = true;
        p.UserProtected = true;
        var v = DisposalGuard.Check(p, DisposalKind.L1Trim, Ctx(manual: true));
        Assert.False(v.Allowed);
        Assert.Contains("用户保护", v.Detail);
    }

    [Fact]
    public void Foreground_IsRejected_EvenManually()
    {
        // 用户此刻正在用它的窗口——手动操作也不该把它压掉
        var p = P(pid: 7);
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(fg: 7, manual: true)));
    }

    [Fact]
    public void AudioPlaying_IsRejected_EvenManually()
    {
        var p = P(pid: 8, audio: true);
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(manual: true)));
    }

    // ================= 偏好性拒绝：手动可越过 =================

    [Fact]
    public void WorkloadProcess_IsRejectedAutomatically_ButManualCanOverride()
    {
        var p = P(workload: WorkloadKind.Ai);
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx()));
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(manual: true)));
    }

    [Fact]
    public void ModeKeep_IsRejectedAutomatically_ButManualCanOverride()
    {
        var p = P();
        p.ModeKeep = true;
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx()));
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(manual: true)));
    }

    [Fact]
    public void Whitelisted_IsRejectedAutomatically_ButManualCanOverride()
    {
        var p = P();
        p.IsWhitelisted = true;
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx()));
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(manual: true)));
    }

    [Fact]
    public void BusyProcess_IsRejectedAutomatically()
    {
        Assert.False(DisposalGuard.IsAllowed(P(cpu: 8), DisposalKind.L1Trim, Ctx()));
        Assert.False(DisposalGuard.IsAllowed(P(io: 2 * 1024 * 1024), DisposalKind.L1Trim, Ctx()));
    }

    [Fact]
    public void TooYoung_IsRejectedAutomatically()
    {
        var p = P(ageHours: 0.01);   // ~36 秒
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(minAge: 120)));
    }

    // ================= 游戏态：只允许最保守的 L1 =================

    [Theory]
    [InlineData(DisposalKind.L2Suspend)]
    [InlineData(DisposalKind.L3Close)]
    [InlineData(DisposalKind.L4Kill)]
    public void GameActive_RejectsEverythingExceptL1(DisposalKind kind)
    {
        var v = DisposalGuard.Check(P(), kind, Ctx(gameActive: true));
        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.GameActive, v.Reason);
    }

    [Fact]
    public void GameActive_AllowsL1_ForPureIdleBackground()
    {
        var p = P(cpu: 0, io: 0);
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(gameActive: true)));
    }

    [Fact]
    public void GameActive_RejectsL1_ForWindowedProcess()
    {
        var p = P(window: true);
        var v = DisposalGuard.Check(p, DisposalKind.L1Trim, Ctx(gameActive: true));
        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.GameActive, v.Reason);
    }

    [Fact]
    public void GameActive_RejectsL1_AboveOnePercentCpu()
    {
        // 游戏态门槛是 1%（平时 5%）——1.5% 平时能过，游戏态不能
        var p = P(cpu: 1.5);
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx()));
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(gameActive: true)));
    }

    [Fact]
    public void GameActive_RejectsL1_Above256KbIo()
    {
        var p = P(io: 300 * 1024);
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx()));
        Assert.False(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx(gameActive: true)));
    }

    // ================= 生长迟滞 =================

    [Fact]
    public void GrowthHysteresis_SkipsWhenNotRegrown()
    {
        // 上次压后 100MB，当前 105MB（只涨 5MB < 8MB）→ 跳过
        var p = P();
        p.Memory.PrivateWorkingSetBytes = 105L * 1024 * 1024;
        var ctx = Ctx(lastPost: _ => 100L * 1024 * 1024);
        var v = DisposalGuard.Check(p, DisposalKind.L1Trim, ctx);
        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.GrowthHysteresis, v.Reason);
    }

    [Fact]
    public void GrowthHysteresis_AllowsWhenRegrownBeyond8Mb()
    {
        var p = P();
        p.Memory.PrivateWorkingSetBytes = 120L * 1024 * 1024;
        var ctx = Ctx(lastPost: _ => 100L * 1024 * 1024);
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, ctx));
    }

    [Fact]
    public void GrowthHysteresis_DoesNotApplyToNonTrim()
    {
        // 迟滞只针对重复压缩；挂起/关闭不受影响
        var p = P();
        p.Memory.PrivateWorkingSetBytes = 105L * 1024 * 1024;
        var ctx = Ctx(lastPost: _ => 100L * 1024 * 1024);
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L2Suspend, ctx));
    }

    [Fact]
    public void GrowthHysteresis_ManualOverrideBypasses()
    {
        var p = P();
        p.Memory.PrivateWorkingSetBytes = 105L * 1024 * 1024;
        var ctx = Ctx(manual: true, lastPost: _ => 100L * 1024 * 1024);
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, ctx));
    }

    // ================= 正向：正常后台应放行 =================

    [Fact]
    public void IdleBackground_IsAllowed()
    {
        var p = P(name: "wpsupdate", cpu: 0, io: 0, ageHours: 8);
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx()));
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L3Close, Ctx()));
    }

    [Fact]
    public void WorkloadOther_IsNotTreatedAsInUse()
    {
        var p = P(workload: WorkloadKind.Other);
        Assert.True(DisposalGuard.IsAllowed(p, DisposalKind.L1Trim, Ctx()));
    }
}
