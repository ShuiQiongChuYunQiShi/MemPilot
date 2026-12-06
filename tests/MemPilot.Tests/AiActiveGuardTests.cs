using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.37.0：AI 生成态的处置收紧（与游戏态对称）。
///
/// 缺口现场：游戏有"活跃态收紧"（只允许最保守的 L1，且无窗口 + CPU&lt;1% + IO&lt;256KB/s），
/// AI 没有。跑扩散模型时 CPU 常常很低（在等 GPU 算），恰好落进"看起来没在干活"的区间，
/// 压它的工作集会让模型/张量重新从页面文件读回，出图直接变慢。
/// </summary>
public class AiActiveGuardTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Local);

    private static ProcessInfo P(string name = "background", double cpu = 0, long ioPerSec = 0,
        bool visibleWindow = false, ProcessCategory cat = ProcessCategory.ThirdPartyApp)
        => new()
        {
            Pid = 5000,
            Name = name,
            Category = cat,
            HasVisibleWindow = visibleWindow,
            StartTime = Now.AddHours(-2),
            Memory = new MemoryMetrics
            {
                CpuPercent = cpu,
                IoReadRateBytesPerSec = ioPerSec / 2,
                IoWriteRateBytesPerSec = ioPerSec / 2,
            },
        };

    private static DisposalContext Ctx(bool aiActive = false, bool gameActive = false, bool manual = false)
        => new()
        {
            ForegroundPid = 1,
            AudioPids = new HashSet<int>(),
            AiActive = aiActive,
            GameActive = gameActive,
            MinAgeSeconds = 0,
            Now = Now,
            ManualOverride = manual,
        };

    [Fact]
    public void AiActive_RejectsSuspend_EvenForPlainBackground()
    {
        var v = DisposalGuard.Check(P(), DisposalKind.L2Suspend, Ctx(aiActive: true));

        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.AiActive, v.Reason);
    }

    [Fact]
    public void AiActive_RejectsClose_EvenForPlainBackground()
    {
        var v = DisposalGuard.Check(P(), DisposalKind.L3Close, Ctx(aiActive: true));

        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.AiActive, v.Reason);
    }

    [Fact]
    public void AiActive_AllowsQuietWindowlessBackground_ForTrim()
    {
        // 最保守的 L1 仍允许：无窗口 + 几乎零 CPU + 几乎零 IO 的纯后台可以压。
        var v = DisposalGuard.Check(P(cpu: 0, ioPerSec: 0), DisposalKind.L1Trim, Ctx(aiActive: true));

        Assert.True(v.Allowed);
    }

    [Fact]
    public void AiActive_RejectsVisibleWindow_ForTrim()
    {
        var v = DisposalGuard.Check(P(visibleWindow: true), DisposalKind.L1Trim, Ctx(aiActive: true));

        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.AiActive, v.Reason);
    }

    [Fact]
    public void AiActive_RejectsBusyCpu_ForTrim()
    {
        // 游戏态阈值 1% 同样适用于 AI 态：超过就不压。
        var v = DisposalGuard.Check(P(cpu: 5), DisposalKind.L1Trim, Ctx(aiActive: true));

        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.AiActive, v.Reason);
    }

    [Fact]
    public void AiActive_RejectsHighIo_ForTrim()
    {
        var v = DisposalGuard.Check(P(ioPerSec: 4L * 1024 * 1024), DisposalKind.L1Trim, Ctx(aiActive: true));

        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.AiActive, v.Reason);
    }

    [Fact]
    public void AiInactive_KeepsNormalBehaviour()
    {
        // 没有 AI 活跃时，普通后台照常可压。
        var v = DisposalGuard.Check(P(cpu: 0), DisposalKind.L1Trim, Ctx(aiActive: false));

        Assert.True(v.Allowed);
    }

    [Fact]
    public void ManualOverride_StillBypassesAiActive()
    {
        // ManualOverride 可以越过偏好性拒绝（游戏态/AI 收敛档），但不能越过安全不变式。
        // 注意：本实现里 AiActive 分支同样被 !ManualOverride 包住——与 GameActive 一致。
        var v = DisposalGuard.Check(P(), DisposalKind.L1Trim, Ctx(aiActive: true, manual: true));

        Assert.True(v.Allowed);
    }

    // ---------------- IsAiActive 判定本身 ----------------

    [Fact]
    public void IsAiActive_HighVramProcess_IsActive()
    {
        var procs = new List<ProcessInfo>
        {
            new() { Pid = 10, Name = "python", Category = ProcessCategory.AiImageVideo,
                    GpuDedicatedMemoryBytes = 9L * 1024 * 1024 * 1024 }
        };
        Assert.True(TrimSelection.IsAiActive(procs));
    }

    [Fact]
    public void IsAiActive_HighCpuProcess_IsActive()
    {
        var procs = new List<ProcessInfo>
        {
            new() { Pid = 11, Name = "python", Category = ProcessCategory.AiImageVideo,
                    Memory = new MemoryMetrics { CpuPercent = 50 } }
        };
        Assert.True(TrimSelection.IsAiActive(procs));
    }

    [Fact]
    public void IsAiActive_HighGpuPercent_IsActive()
    {
        var procs = new List<ProcessInfo>
        {
            new() { Pid = 12, Name = "python", Category = ProcessCategory.AiImageVideo }
        };
        var gpu = new Dictionary<int, double> { [12] = 95 };
        Assert.True(TrimSelection.IsAiActive(procs, gpu));
    }

    [Fact]
    public void IsAiActive_IdleSmallAiProcess_IsNotActive()
    {
        // 小显存 + 低 CPU → 不认为在生成（可能只是常驻的 Ollama 之类）。
        var procs = new List<ProcessInfo>
        {
            new() { Pid = 13, Name = "ollama", Category = ProcessCategory.AiImageVideo,
                    GpuDedicatedMemoryBytes = 200L * 1024 * 1024,
                    Memory = new MemoryMetrics { CpuPercent = 1 } }
        };
        Assert.False(TrimSelection.IsAiActive(procs));
    }

    [Fact]
    public void IsAiActive_NonAiProcesses_AreIgnored()
    {
        var procs = new List<ProcessInfo>
        {
            new() { Pid = 14, Name = "chrome", Category = ProcessCategory.ThirdPartyApp,
                    GpuDedicatedMemoryBytes = 9L * 1024 * 1024 * 1024 }
        };
        Assert.False(TrimSelection.IsAiActive(procs));
    }

    [Fact]
    public void IsAiActive_NullOrEmpty_IsFalse()
    {
        Assert.False(TrimSelection.IsAiActive(null));
        Assert.False(TrimSelection.IsAiActive(new List<ProcessInfo>()));
    }
}
