using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// T04 / Q03 验收（2026-12-14 复盘）：
/// LeasePlanner 的 hard 分支重新从原列表挑候选（LeaseHardPlanner 走 IsSafe + 默认 120 秒），
/// 丢掉了统计用的游戏/AI/今日活跃/最小年龄——同一快照里"被排除 5 个"仍"预测挂起 1 个、
/// 返回 feasible=true"。客户端因此会高估可行性。
///
/// 守卫：同一快照下，被 L2 资格拒绝的对象不得出现在 wouldSuspend；全部对象不合格时
/// 预测必须为空且不可行。
/// </summary>
public class LeasePlanConsistencyTests
{
    private static readonly DateTime Base = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
    private const long Gb = 1L << 30;

    private static ProcessInfo P(int pid, int ageSeconds = 3600) => new()
    {
        Pid = pid,
        Name = "idle" + pid,
        StartTime = Base.AddSeconds(-ageSeconds),
        Category = ProcessCategory.ThirdPartyApp,
        ExecutablePath = $@"C:\fake\idle{pid}.exe",
        HasVisibleWindow = false,
        IdleMinutes = 60,
        Memory = new MemoryMetrics
        {
            PrivateBytes = Gb,
            CommitBytes = Gb,
            CpuPercent = 0,
        },
    };

    private static LeasePlan Build(DateTime now, double targetGb, double currentGb,
        int minAgeSeconds, params ProcessInfo[] procs) =>
        LeasePlanner.Build(procs, foregroundPid: 0, audioPids: new HashSet<int>(), now,
            targetAvailableGb: targetGb, policy: LeasePolicy.Hard, currentAvailableGb: currentGb,
            snapshotAgeSeconds: 1, minAgeSeconds: minAgeSeconds);

    [Fact]
    public void HardPlan_ObjectsYoungerThanMinAge_AreNotPredicted()
    {
        // 五个进程都已运行一小时，而最小年龄要求 7200 秒：资格过滤应全部拒绝。
        var procs = Enumerable.Range(1, 5).Select(i => P(i, ageSeconds: 3600)).ToArray();
        var plan = Build(Base, targetGb: 12, currentGb: 11, minAgeSeconds: 7200, procs);

        Assert.Equal(5, plan.Excluded.Total);
        Assert.Empty(plan.WouldSuspend);
        Assert.False(plan.Feasible);
        Assert.Equal(1.0, plan.ShortfallGb, precision: 2);
    }

    [Fact]
    public void HardPlan_EveryPredictedProcessWouldPassTheSameEligibility()
    {
        // 目标缺口 1 GiB：两个合格对象（年龄足够）应被预测，且都通过 L2 复核。
        var procs = new[] { P(11, ageSeconds: 8000), P(12, ageSeconds: 8000), P(13, ageSeconds: 60) };
        var plan = Build(Base, targetGb: 12, currentGb: 11, minAgeSeconds: 7200, procs);

        Assert.NotEmpty(plan.WouldSuspend);
        Assert.All(plan.WouldSuspend, s => Assert.NotEqual(13, s.Pid));

        var ctx = new DisposalContext
        {
            ForegroundPid = 0,
            AudioPids = new HashSet<int>(),
            Now = Base,
            MinAgeSeconds = 7200,
        };
        foreach (var s in plan.WouldSuspend)
        {
            var p = procs.Single(x => x.Pid == s.Pid);
            var verdict = DisposalGuard.Check(p, DisposalKind.L2Suspend, ctx);
            Assert.True(verdict.Allowed, $"{p.Name} 被预测挂起但 L2 拒绝：{verdict.Detail}");
        }
    }

    [Fact]
    public void HardPlan_GameActive_IsNotPredicted()
    {
        // 游戏态只提醒；预演不得把任何对象计入达成量（现有执行端 leaseGuard.GameActive 也会拒）。
        var procs = new[] { P(21, ageSeconds: 8000), P(22, ageSeconds: 8000) };
        var plan = LeasePlanner.Build(procs, foregroundPid: 0, audioPids: new HashSet<int>(), Base,
            targetAvailableGb: 12, policy: LeasePolicy.Hard, currentAvailableGb: 11,
            snapshotAgeSeconds: 1, gameActive: true, minAgeSeconds: 7200);

        Assert.Empty(plan.WouldSuspend);
        Assert.False(plan.Feasible);
    }
}
