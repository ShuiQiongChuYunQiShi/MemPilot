using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.56.0：开机清理影子结算。影子记录此前只写不读，无法回答「开一周会做什么」。
/// </summary>
public class StartupJunkShadowReportTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    private static DecisionEntry E(string code, string decision, string reason, string target = "a (PID 1)")
        => new()
        {
            Kind = "StartupJunk",
            Code = code,
            Decision = decision,
            Reason = reason,
            Target = target,
            TimestampUtc = Now.AddHours(-1),
        };

    [Fact]
    public void AggregatesTiersAndBlockedReasons()
    {
        var r = StartupJunkShadowReport.Build(new[]
        {
            E("startup_junk.shadow", "影子：会 Kill", "证据 Fail/80"),
            E("startup_junk.shadow", "影子：会 Trim", "证据 Unknown/45"),
            E("startup_junk.blocked", "拦住 Kill", "证据 Fail/80；网关拒绝：RecentlyActive：今天用过"),
            E("startup_junk.execute", "执行 Trim", "证据 Unknown/45"),
            E("Other", "x", "y"),   // 别的 Kind 不该被计入
        }, Now, days: 7);

        Assert.Equal(2, r.ShadowTotal);
        Assert.Equal(1, r.ExecutedTotal);
        Assert.Equal(1, r.BlockedTotal);
        Assert.Equal(1, r.Tiers["Kill"]);
        Assert.Equal(1, r.Tiers["Trim"]);
        Assert.Equal(1, r.BlockedReasons["RecentlyActive"]);
        Assert.Contains("开机清理影子 2", r.Text);
    }

    [Fact]
    public void EmptyReport_SaysSo()
    {
        var r = StartupJunkShadowReport.Build(Array.Empty<DecisionEntry>(), Now);
        Assert.Equal(0, r.ShadowTotal);
        Assert.Contains("没有影子数据", r.Text);
    }
}
