using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.73.0 项目超预算提示策略：60 秒确认防抖、30 分钟重复冷却、恢复后重新武装、
/// 仅 Over 触发、状态清理。
/// </summary>
public class ProjectAlertPolicyTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    private static ExternalProjectObservation O(string id, ProjectRatingLevel level, double? ratio = null) => new()
    {
        Id = id,
        Name = id,
        Running = level is ProjectRatingLevel.Ok or ProjectRatingLevel.High or ProjectRatingLevel.Over,
        WorkingSetBytes = 128L * 1024 * 1024,
        MemoryBudgetMb = 100,
        Rating = new ProjectRating(level, ratio ?? (level == ProjectRatingLevel.Over ? 1.28 : 0.5), null)
    };

    [Fact]
    public void Over_ConfirmedAfter60Seconds_ThenAlertsOnce()
    {
        var p = new ProjectAlertPolicy();
        var over = new[] { O("zhishiku", ProjectRatingLevel.Over) };

        Assert.Empty(p.Observe(over, T0));
        Assert.Empty(p.Observe(over, T0.AddSeconds(59)));
        var ev = Assert.Single(p.Observe(over, T0.AddSeconds(61)));
        Assert.Equal("zhishiku", ev.Id);
        Assert.Equal(T0, ev.SinceUtc);
        Assert.Equal(1.28, ev.MemoryRatio);
        Assert.Equal(100, ev.BudgetMb);
        Assert.Empty(p.Observe(over, T0.AddMinutes(2)));   // 冷却内不重复
    }

    [Fact]
    public void StillOver_ReAlertsAfter30MinuteCooldown()
    {
        var p = new ProjectAlertPolicy();
        var over = new[] { O("zhishiku", ProjectRatingLevel.Over) };

        Assert.Empty(p.Observe(over, T0));
        Assert.Single(p.Observe(over, T0.AddSeconds(61)));
        Assert.Empty(p.Observe(over, T0.AddSeconds(61).AddMinutes(29)));
        var again = Assert.Single(p.Observe(over, T0.AddSeconds(61).AddMinutes(30)));
        Assert.Equal(T0, again.SinceUtc);
    }

    [Fact]
    public void ReturnToOk_RearmsConfirmation()
    {
        var p = new ProjectAlertPolicy();
        var over = new[] { O("zhishiku", ProjectRatingLevel.Over) };
        var ok = new[] { O("zhishiku", ProjectRatingLevel.Ok) };

        Assert.Empty(p.Observe(over, T0));
        Assert.Single(p.Observe(over, T0.AddSeconds(61)));
        Assert.Empty(p.Observe(ok, T0.AddMinutes(2)));               // 回到 ok → 清状态
        Assert.Empty(p.Observe(over, T0.AddMinutes(3)));             // 重新计时
        Assert.Empty(p.Observe(over, T0.AddMinutes(3).AddSeconds(59)));
        Assert.Single(p.Observe(over, T0.AddMinutes(3).AddSeconds(61)));
    }

    [Fact]
    public void High_Idle_Unknown_DoNotAlert()
    {
        var p = new ProjectAlertPolicy();
        var obs = new[]
        {
            O("high", ProjectRatingLevel.High),
            O("idle", ProjectRatingLevel.Idle),
            O("unknown", ProjectRatingLevel.Unknown)
        };

        Assert.Empty(p.Observe(obs, T0));
        Assert.Empty(p.Observe(obs, T0.AddMinutes(2)));
        Assert.Empty(p.Observe(obs, T0.AddMinutes(10)));
        Assert.Equal(0, p.TrackedCount);
    }

    [Fact]
    public void HighToOver_StartsConfirmClockAtOver()
    {
        var p = new ProjectAlertPolicy();
        Assert.Empty(p.Observe(new[] { O("x", ProjectRatingLevel.High) }, T0));
        Assert.Empty(p.Observe(new[] { O("x", ProjectRatingLevel.Over) }, T0.AddMinutes(1)));
        Assert.Empty(p.Observe(new[] { O("x", ProjectRatingLevel.Over) }, T0.AddMinutes(1).AddSeconds(59)));
        var ev = Assert.Single(p.Observe(new[] { O("x", ProjectRatingLevel.Over) }, T0.AddMinutes(1).AddSeconds(61)));
        Assert.Equal(T0.AddMinutes(1), ev.SinceUtc);
    }

    [Fact]
    public void ProjectDisappears_StateIsPruned()
    {
        var p = new ProjectAlertPolicy();
        Assert.Empty(p.Observe(new[] { O("x", ProjectRatingLevel.Over) }, T0));
        Assert.Equal(1, p.TrackedCount);
        Assert.Empty(p.Observe(Array.Empty<ExternalProjectObservation>(), T0.AddMinutes(1)));
        Assert.Equal(0, p.TrackedCount);
    }
}
