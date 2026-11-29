using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 通知裁决（v0.27.0）：把散落的 ShowAlerts 检查收敛成一张可测试的决策表。
/// 关键约束：总开关优先；托盘模式不占只在主页可见的横幅；解释型通知永不占横幅。
/// </summary>
public class NotificationPolicyTests
{
    private static AppConfig Cfg(bool alerts = true) => new() { ShowAlerts = alerts };

    [Theory]
    [InlineData(NotifyKind.CommitWatch)]
    [InlineData(NotifyKind.HabitHint)]
    [InlineData(NotifyKind.AiSession)]
    [InlineData(NotifyKind.FloorTrim)]
    public void ShowAlertsOff_IsLogOnly(NotifyKind kind)
    {
        var d = NotificationPolicy.Decide(kind, NotifyUrgency.High, uiActive: true, Cfg(alerts: false));
        Assert.False(d.Notify);
        Assert.Equal(NotifyChannel.LogOnly, d.Channel);
        Assert.False(d.UsesBanner);
        Assert.False(d.UsesBalloon);
    }

    [Fact]
    public void CommitWatch_UiActive_BannerAndBalloon()
    {
        var d = NotificationPolicy.Decide(NotifyKind.CommitWatch, NotifyUrgency.Critical, uiActive: true, Cfg());
        Assert.True(d.Notify);
        Assert.True(d.UsesBanner);
        Assert.True(d.UsesBalloon);
    }

    [Fact]
    public void TrayMode_NeverUsesBanner()
    {
        // 托盘模式下主页横幅不可见，必须走跨页气球（v0.24.0 的既有结论）。
        foreach (var kind in new[] { NotifyKind.CommitWatch, NotifyKind.HabitHint, NotifyKind.AiSession })
        {
            var d = NotificationPolicy.Decide(kind, NotifyUrgency.Normal, uiActive: false, Cfg());
            Assert.True(d.UsesBalloon, $"{kind} 在托盘模式应走气球");
            Assert.False(d.UsesBanner, $"{kind} 在托盘模式不应占横幅");
        }
    }

    [Fact]
    public void FloorTrim_IsExplanationOnly_NeverBanner()
    {
        // 低可用兜底的解释不能覆盖"内存仍然告急"的横幅。
        var d = NotificationPolicy.Decide(NotifyKind.FloorTrim, NotifyUrgency.High, uiActive: true, Cfg());
        Assert.True(d.UsesBalloon);
        Assert.False(d.UsesBanner);
    }

    [Fact]
    public void Rank_CommitWatchOutranksFloorTrimAndAiSession()
    {
        int commit = NotificationPolicy.Rank(NotifyKind.CommitWatch, NotifyUrgency.High);
        int floor = NotificationPolicy.Rank(NotifyKind.FloorTrim, NotifyUrgency.High);
        int ai = NotificationPolicy.Rank(NotifyKind.AiSession, NotifyUrgency.High);
        int habit = NotificationPolicy.Rank(NotifyKind.HabitHint, NotifyUrgency.High);
        Assert.True(commit > floor);
        Assert.True(floor > ai);
        Assert.True(ai > habit);
    }

    [Fact]
    public void IsEnabled_FollowsMasterSwitch()
    {
        Assert.True(NotificationPolicy.IsEnabled(Cfg(), NotifyKind.AiSession));
        Assert.False(NotificationPolicy.IsEnabled(Cfg(alerts: false), NotifyKind.AiSession));
    }
}
