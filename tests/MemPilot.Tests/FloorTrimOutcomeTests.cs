using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// T09 / Q07 验收（2026-12-14 复盘）：
/// 兜底结果用 `Math.Max(0, after-before)` 截断负净差（75 次里 10 次为负，一次 −654.64 MiB
/// 被显示成 0）；危急游戏日志在冷却/空候选判断之前就写了"执行"（122 条日志只对应 2 次
/// 真实全量压缩）；托盘跳过和 20 秒超时共用同一个决策码。
///
/// 守卫：净变化保留方向（正/负/零/未知四态）；触发维度结构化；
/// 执行记录只在真正执行时写；托盘与超时各有独立 code。
/// </summary>
public class FloorTrimOutcomeTests
{
    private static string PressureSrc() => File.ReadAllText(
        Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.Core", "Services", "ResidentEngine.Pressure.cs"));

    private static string ReliefSrc() => File.ReadAllText(
        Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "ViewModels", "MainViewModel.Relief.cs"));

    [Fact]
    public void Notice_CarriesSignedDeltaAndTriggerDimension()
    {
        var notice = new ResidentEngine.FloorTrimNotice(
            ResidentEngine.FloorTrimStage.MildDone, Count: 5, FreedMb: 0, AvailGb: 0.83,
            ExcludedCount: 65, SignedDeltaMb: -655, BeforeMb: 1501, AfterMb: 846,
            TriggerDimension: "avail");

        Assert.Equal(-655, notice.SignedDeltaMb);
        Assert.Equal(1501, notice.BeforeMb);
        Assert.Equal(846, notice.AfterMb);
        Assert.Equal("avail", notice.TriggerDimension);
    }

    [Fact]
    public void Engine_KeepsSignedDelta_AndStructuredTrigger()
    {
        var src = PressureSrc();
        // 不再有 after-before 的 Math.Max 截断（唯一锚点：可用物理内存差）。
        Assert.DoesNotContain("Math.Max(0, after.AvailablePhysicalBytes - before)", src);
        Assert.Contains("long signedDeltaMb = (after.AvailablePhysicalBytes - before) / 1048576;", src);
        Assert.Contains("SignedDeltaMb: signedDeltaMb", src);
        Assert.Contains("TriggerDimension: triggerDim", src);
        Assert.Contains("string triggerDim = availTight && commitTight ? \"both\"", src);
    }

    [Fact]
    public void CriticalGameExecutionLog_IsWrittenOnlyAfterCooldownAndEmptySetChecks()
    {
        var src = PressureSrc();
        var start = src.IndexOf("private void WatchAvailableFloor", StringComparison.Ordinal);
        Assert.True(start >= 0, "找不到 WatchAvailableFloor");
        var end = src.IndexOf("private void WatchMemoryGrowth", start, StringComparison.Ordinal);
        Assert.True(end > start, "找不到方法边界");
        var body = src[start..end];

        var cooldown = body.IndexOf("TotalMinutes < 10", StringComparison.Ordinal);
        var empty = body.IndexOf("safeSet.Count == 0", StringComparison.Ordinal);
        var criticalLog = body.IndexOf("floor_trim.critical_during_game", StringComparison.Ordinal);
        Assert.True(cooldown >= 0 && empty >= 0 && criticalLog >= 0, "关键片段缺失");
        Assert.True(criticalLog > cooldown, "执行记录必须在冷却检查之后");
        Assert.True(criticalLog > empty, "执行记录必须在空候选检查之后");
    }

    [Fact]
    public void ViewModel_RendersFourStateNetChange()
    {
        var src = ReliefSrc();
        Assert.Contains("Floor_NetPositive", src);
        Assert.Contains("Floor_NetNegative", src);
        Assert.Contains("Floor_NetZero", src);
        Assert.Contains("Floor_NetUnknown", src);

        var resources = File.ReadAllText(
            Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "Resources", "Strings.zh-CN.xaml"));
        // 温和/危急文案必须包含前后值与净变化占位符，而不是旧的"释放 {1} MB"。
        Assert.Contains("x:Key=\"Floor_MildBody\">已温和压缩 {0} 个后台进程；可用 {1} → {2} MiB，净变化 {3}", resources);
        Assert.Contains("x:Key=\"Floor_FullBody\">可用仅 {4:F1} GB，已压缩 {0} 个后台进程；可用 {1} → {2} MiB，净变化 {3}", resources);
        Assert.DoesNotContain("已温和压缩 {0} 个后台进程，释放 {1} MB", resources);
    }

    [Fact]
    public void TrayAndTimeoutUseDistinctDecisionCodes()
    {
        var src = ReliefSrc();
        Assert.Contains("floor_trim.deferred_tray", src);
        Assert.Contains("floor_trim.deferred_timeout", src);
        Assert.DoesNotContain("floor_trim.deferred\"", src);   // 旧的共用码不得再被写入

        var resources = File.ReadAllText(
            Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "Resources", "Strings.zh-CN.xaml"));
        Assert.Contains("Decision_floor_trim_deferred_tray", resources);
        Assert.Contains("Decision_floor_trim_deferred_timeout", resources);
        Assert.Contains("Decision_floor_trim_empty_set", resources);
    }
}
