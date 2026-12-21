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
    [InlineData(NotifyKind.ProjectBudget)]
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
    public void ProjectBudget_IsBalloonOnly_NeverBanner()
    {
        // v0.73.0：项目持续超预算属提示型通知，只走托盘气泡，不占主页横幅。
        var d = NotificationPolicy.Decide(NotifyKind.ProjectBudget, NotifyUrgency.Normal, uiActive: true, Cfg());
        Assert.True(d.Notify);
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
    public void EveryNotifyKind_HasARegisteredRank()
    {
        // v0.59.0：Rank 从 `_ =>` 兜底改为显式表。新增类别忘了登记时这里会红，
        // 而不是悄悄拿到 0 分。
        foreach (var kind in Enum.GetValues<NotifyKind>())
            Assert.Contains(kind, NotificationPolicy.RankedKinds);
    }

    [Fact]
    public void Cooldown_PassesOncePerWindow()
    {
        // v0.59.0：30 分钟冷却从 AlertRaised 订阅里抽出来，成为可测的纯逻辑。
        var cd = new NotificationCooldown(TimeSpan.FromMinutes(30));
        var t0 = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);

        Assert.True(cd.TryPass("提交告急（92%）", t0));
        Assert.False(cd.TryPass("提交告急（95%）", t0.AddMinutes(5)));   // 同 key 窗口内
        Assert.True(cd.TryPass("提交告急（98%）", t0.AddMinutes(31)));   // 窗口外
        Assert.True(cd.TryPass("另一类通知", t0.AddMinutes(6)));         // 不同 key
    }

    [Fact]
    public void IsEnabled_FollowsMasterSwitch()
    {
        Assert.True(NotificationPolicy.IsEnabled(Cfg(), NotifyKind.AiSession));
        Assert.False(NotificationPolicy.IsEnabled(Cfg(alerts: false), NotifyKind.AiSession));
    }
}
