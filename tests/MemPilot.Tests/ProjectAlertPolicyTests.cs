using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.73.0/v0.74.0 项目超预算提示策略：60 秒确认防抖、每次超预算只提醒一次（恢复后重新武装）、
/// 静默时段延后、仅 Over 触发、状态清理。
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
    public void Disabled_DoesNotConsumeTheAlert_AndItFiresAfterReenable()
    {
        // v0.86.0（R-15）：关闭告警时不能把「已提醒」置位，否则重新打开后这一轮超预算被吞掉。
        var p = new ProjectAlertPolicy();
        var over = new[] { O("zhishiku", ProjectRatingLevel.Over) };

        Assert.Empty(p.Observe(over, T0, enabled: false));
        Assert.Empty(p.Observe(over, T0.AddSeconds(61), enabled: false));
        var ev = Assert.Single(p.Observe(over, T0.AddSeconds(62), enabled: true));
        Assert.Equal("zhishiku", ev.Id);
        Assert.Equal(T0, ev.SinceUtc);   // 计时从第一次观测开始，不因关闭而重置
    }

    [Fact]
    public void StillOver_DoesNotRepeatUntilRecovered()
    {
        var p = new ProjectAlertPolicy();
        var over = new[] { O("zhishiku", ProjectRatingLevel.Over) };
        var ok = new[] { O("zhishiku", ProjectRatingLevel.Ok) };

        Assert.Empty(p.Observe(over, T0));
        Assert.Single(p.Observe(over, T0.AddSeconds(61)));
        // v0.74.0：同一段超预算只提醒一次，不再每 30 分钟重复
        Assert.Empty(p.Observe(over, T0.AddMinutes(10)));
        Assert.Empty(p.Observe(over, T0.AddMinutes(50)));
        Assert.Empty(p.Observe(over, T0.AddHours(5)));

        // 回到预算内后重新武装：再次超预算重新计时 60 秒、只提醒一次
        Assert.Empty(p.Observe(ok, T0.AddHours(5).AddMinutes(1)));
        Assert.Empty(p.Observe(over, T0.AddHours(5).AddMinutes(2)));
        Assert.Empty(p.Observe(over, T0.AddHours(5).AddMinutes(2).AddSeconds(59)));
        var again = Assert.Single(p.Observe(over, T0.AddHours(5).AddMinutes(2).AddSeconds(61)));
        Assert.Equal(T0.AddHours(5).AddMinutes(2), again.SinceUtc);
    }

    [Fact]
    public void Quiet_SuppressesAndDefersUntilAfterQuiet()
    {
        var p = new ProjectAlertPolicy();
        var over = new[] { O("zhishiku", ProjectRatingLevel.Over) };

        Assert.Empty(p.Observe(over, T0, quiet: true));
        Assert.Empty(p.Observe(over, T0.AddSeconds(61), quiet: true));   // 静默期：已满 60 秒也不发
        Assert.Empty(p.Observe(over, T0.AddMinutes(10), quiet: true));

        // 静默结束：首次观测立即补发一次（SinceUtc 仍是首次 over 的时间）
        var ev = Assert.Single(p.Observe(over, T0.AddMinutes(11), quiet: false));
        Assert.Equal(T0, ev.SinceUtc);

        Assert.Empty(p.Observe(over, T0.AddMinutes(12), quiet: false));  // 已提醒，不重复
    }

    [Fact]
    public void Quiet_StillClearsOnRecovery_AndRearms()
    {
        var p = new ProjectAlertPolicy();
        var over = new[] { O("x", ProjectRatingLevel.Over) };
        var ok = new[] { O("x", ProjectRatingLevel.Ok) };

        Assert.Empty(p.Observe(over, T0, quiet: true));
        Assert.Equal(1, p.TrackedCount);
        Assert.Empty(p.Observe(ok, T0.AddSeconds(30), quiet: true));
        Assert.Equal(0, p.TrackedCount);                                  // 静默期也照常清状态

        Assert.Empty(p.Observe(over, T0.AddMinutes(1), quiet: false));    // 新一段：重新计时
        Assert.Empty(p.Observe(over, T0.AddMinutes(1).AddSeconds(59), quiet: false));
        Assert.Single(p.Observe(over, T0.AddMinutes(1).AddSeconds(61), quiet: false));
    }

    [Fact]
    public void Quiet_DisappearedProject_IsPruned()
    {
        var p = new ProjectAlertPolicy();
        Assert.Empty(p.Observe(new[] { O("x", ProjectRatingLevel.Over) }, T0, quiet: true));
        Assert.Equal(1, p.TrackedCount);
        Assert.Empty(p.Observe(Array.Empty<ExternalProjectObservation>(), T0.AddMinutes(1), quiet: true));
        Assert.Equal(0, p.TrackedCount);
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
