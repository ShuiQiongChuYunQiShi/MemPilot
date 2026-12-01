using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 处置路径覆盖守卫（v0.30.0）。
///
/// 这是**源码级守卫**，不是行为测试。存在理由：2026-11-30 的事故根因是
/// "每个处置入口各写一份排除列表，改一份漏三份"。行为测试只能覆盖已存在的入口，
/// 而新增入口时没人会记得回来加测试——源码守卫能保证"新入口也必须过网关"。
///
/// 与其他源码守卫（`RegressionGuardTests`）同一思路：行为无法在 CI 里确定性触发时，
/// 就断言"导致事故的写法不能回来"。
/// </summary>
public class DisposalCoverageTests
{
    private static string Src(params string[] parts)
        => Path.Combine(new[] { Directory.GetParent(TestTmp.Dir)!.FullName, "src" }.Concat(parts).ToArray());
    private static string Read(params string[] parts) => File.ReadAllText(Src(parts));

    [Fact]
    public void TrimWorkingSets_Callers_MustNotBypassGuard()
    {
        // TrimWorkingSets 本身不做保护判定（它是批量执行原语），
        // 所以调用方必须先过 TrimSelection.BuildSafeTrimSet 或 DisposalGuard。
        var pressure = Read("MemPilot.Core", "Services", "ResidentEngine.Pressure.cs");
        var cleanupPage = Read("MemPilot.App", "ViewModels", "MainViewModel.CleanupPage.cs");
        var lease = Read("MemPilot.App", "ViewModels", "MainViewModel.Lease.cs");
        var relief = Read("MemPilot.App", "ViewModels", "MainViewModel.Relief.cs");

        // 每条含 TrimWorkingSets 的路径附近都应有 BuildSafeTrimSet 或 DisposalGuard
        foreach (var (file, src) in new[]
                 {
                     ("ResidentEngine.Pressure.cs", pressure),
                     ("MainViewModel.CleanupPage.cs", cleanupPage),
                     ("MainViewModel.Lease.cs", lease),
                     ("MainViewModel.Relief.cs", relief),
                 })
        {
            if (!src.Contains("TrimWorkingSets")) continue;
            Assert.True(src.Contains("BuildSafeTrimSet") || src.Contains("DisposalGuard"),
                $"{file} 调用了 TrimWorkingSets 但没有可见的安全筛选（BuildSafeTrimSet / DisposalGuard）");
        }
    }

    [Fact]
    public void Execute_Callers_InEngine_MustPassGuard()
    {
        // CleanupEngine.Execute 的 guard 参数是可选的（兼容旧调用），
        // 但**引擎内部**的自动路径必须传——否则又是一条绕过路。
        var auto = Read("MemPilot.Core", "Services", "ResidentEngine.AutoActions.cs");
        Assert.Contains("guard:", auto);

        var pressure = Read("MemPilot.Core", "Services", "ResidentEngine.Pressure.cs");
        // Pressure.cs 走 TrimWorkingSets（批量）而非 Execute，这里只确认它用了安全子集
        Assert.Contains("BuildSafeTrimSet", pressure);
    }

    [Fact]
    public void AutoCleanup_UsesDisposalGuard()
    {
        var auto = Read("MemPilot.Core", "Services", "ResidentEngine.AutoActions.cs");
        Assert.Contains("DisposalGuard.Check", auto);
        // 旧的硬编码 skip 链不能回来（它漏了 Game/Ai/Container/Workload）
        Assert.DoesNotContain("p.Category is ProcessCategory.Unknown or ProcessCategory.SystemCritical\n                    or ProcessCategory.SecuritySoftware", auto);
    }

    [Fact]
    public void AutoJunkSweep_UsesIsGameActive_NotOnlyFullscreen()
    {
        var auto = Read("MemPilot.Core", "Services", "ResidentEngine.AutoActions.cs");
        // 旧的 "只看独占全屏" 写法必须消失
        Assert.DoesNotContain("if (ForegroundFullscreen) return; // 游戏/全屏时不动作", auto);
        Assert.Contains("IsGameActive", auto);
    }

    [Fact]
    public void BuildPlan_UsesDisposalGuard_NotHandWrittenExclusions()
    {
        var engine = Read("MemPilot.Core", "Services", "CleanupEngine.cs");
        // BuildPlan 必须走网关
        Assert.Contains("DisposalGuard.Check(p, DisposalKind.L3Close, guardCtx)", engine);
        // 旧的手写排除链（缺 Game/Ai）必须消失
        Assert.DoesNotContain("or ProcessCategory.SecuritySoftware or ProcessCategory.AntiCheat or ProcessCategory.Driver\n                // v0.22.0", engine);
    }

    [Fact]
    public void TrimSelection_And_JunkSafetyFilter_ShareOneImplementation()
    {
        // 两份安全判定都必须是 DisposalGuard 的薄封装，不能各写一套
        var trim = Read("MemPilot.Core", "Services", "TrimSelection.cs");
        Assert.Contains("DisposalGuard.Check", trim);

        var junk = Read("MemPilot.Core", "Services", "JunkSafetyFilter.cs");
        Assert.Contains("DisposalGuard.IsAllowed", junk);
    }

    [Fact]
    public void GameActive_Thresholds_AreStricterThanNormal()
    {
        // 游戏态的 CPU/IO 门槛必须比平时严格（1%/256KB vs 5%/1MB）
        Assert.Equal(1.0, DisposalContext.GameActiveMaxCpuPercent);
        Assert.Equal(256 * 1024, DisposalContext.GameActiveMaxIoBytesPerSec);
        Assert.True(DisposalContext.GameActiveMaxCpuPercent < TrimSelection.MaxCpuPercent);
        Assert.True(DisposalContext.GameActiveMaxIoBytesPerSec < TrimSelection.MaxIoBytesPerSec);
    }

    [Fact]
    public void GrowthHysteresis_Is8Mb()
    {
        // 对齐 TrimFlow 的经验值
        Assert.Equal(8L * 1024 * 1024, DisposalContext.GrowthHysteresisBytes);
    }
}
