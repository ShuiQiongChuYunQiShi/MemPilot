using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.93.0：租约项目/应用预算纯规则（规范化、在途合计、超额）与 LeaseManager 锁内原子准入。
/// </summary>
public class LeaseBudgetTests
{
    private static readonly DateTime T0 = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

    private static LeaseBudgetScope Project(string id, int mb) =>
        new() { Kind = "project", Target = id, BudgetMb = mb };

    private static LeaseBudgetScope App(string target, int mb) =>
        new() { Kind = "app", Target = target, BudgetMb = mb };

    private static LeaseRequest Req(string project, double gb, IReadOnlyList<LeaseBudgetScope>? scopes = null,
        int wait = 0) => new()
        {
            Requester = "job-" + project, Project = project, TargetAvailableGb = gb, TtlSeconds = 600,
            WaitSeconds = wait, BudgetScopes = scopes
        };

    private static LeaseInfo Live(string id, double gb, IReadOnlyList<LeaseBudgetScope> scopes, string state = "active") => new()
        {
            Id = id, State = state, TargetAvailableGb = gb,
            Budget = new LeaseBudgetEvaluation
            {
                Scopes = scopes.Select(s => new LeaseBudgetScopeUsage
                {
                    Kind = s.Kind, Target = s.Target, BudgetMb = s.BudgetMb
                }).ToList()
            }
        };

    [Fact]
    public void NormalizeScopes_FiltersInvalid_DedupesCaseInsensitively_KeepsTighterBudget()
    {
        var norm = LeaseBudgetPolicy.NormalizeScopes(new LeaseBudgetScope[]
        {
            Project("videoai", 8192),
            Project("VIDEOAI", 4096),          // 同 key 取更小
            new() { Kind = "bogus", Target = "x", BudgetMb = 100 },
            new() { Kind = "project", Target = "  ", BudgetMb = 100 },
            new() { Kind = "project", Target = "zero", BudgetMb = 0 },
            App("python.exe", 2048)
        });

        Assert.Equal(2, norm.Count);
        Assert.Equal(4096, norm[0].BudgetMb);
        Assert.Equal("videoai", norm[0].Target);
        Assert.Equal("app", norm[1].Kind);
        Assert.Equal(2048, norm[1].BudgetMb);
    }

    [Fact]
    public void ResolveScopes_ProjectPolicyOverridesExternal_AppMatchesRequester()
    {
        var projectRule = new PolicyRule
        {
            TargetKind = PolicyTargetKinds.Project, Target = "videoai",
            Mode = PolicyModes.Allow, BudgetMb = 12288
        };
        var appRule = new PolicyRule
        {
            TargetKind = PolicyTargetKinds.Name, Target = "python.exe",
            Mode = PolicyModes.Allow, BudgetMb = 4096
        };
        var rules = new List<PolicyRule> { projectRule, appRule };

        // policy project 预算优先于外部清单
        var fromPolicy = LeaseBudgetPolicy.ResolveScopes("videoai", rules, 2048, "python", @"C:\py\python.exe");
        Assert.Equal(2, fromPolicy.Count);
        Assert.Equal("policy", fromPolicy[0].Source);
        Assert.Equal(12288, fromPolicy[0].BudgetMb);
        Assert.Equal("videoai", fromPolicy[0].Target);
        Assert.Equal("app", fromPolicy[1].Kind);
        Assert.Equal(4096, fromPolicy[1].BudgetMb);
        Assert.Equal("policy:name", fromPolicy[1].Source);

        // 无 project 规则 → 回退外部清单预算；无匹配 → 无 scope
        var external = LeaseBudgetPolicy.ResolveScopes("videoai", rules: null, externalProjectBudgetMb: 3072,
            requesterName: null, requesterPath: null);
        Assert.Single(external);
        Assert.Equal("external-manifest", external[0].Source);
        Assert.Equal(3072, external[0].BudgetMb);
        Assert.Empty(LeaseBudgetPolicy.ResolveScopes(null, null, null, "other.exe", @"C:\other.exe"));
        Assert.Empty(LeaseBudgetPolicy.ResolveScopes("nobudget", null, null, null, null));
    }

    [Fact]
    public void Evaluate_NoScopes_ReturnsNull()
    {
        Assert.Null(LeaseBudgetPolicy.Evaluate(null, Array.Empty<LeaseInfo>(), 8));
        Assert.Null(LeaseBudgetPolicy.Evaluate(Array.Empty<LeaseBudgetScope>(), Array.Empty<LeaseInfo>(), 8));
    }

    [Fact]
    public void Evaluate_SumsSameScopeLiveLeases_AndFlagsExceeded()
    {
        var scopes = new List<LeaseBudgetScope> { Project("videoai", 8192) };
        var none = LeaseBudgetPolicy.Evaluate(scopes, Array.Empty<LeaseInfo>(), 6, T0)!;
        Assert.False(none.Exceeded);
        Assert.Equal(0, none.Scopes[0].CommittedBeforeGb);
        Assert.Equal(6, none.Scopes[0].CommittedAfterGb);
        Assert.Equal(8, none.Scopes[0].AvailableBeforeGb);
        Assert.Equal(2, none.Scopes[0].RemainingAfterGb);

        var live = new List<LeaseInfo>
        {
            Live("a", 6, new List<LeaseBudgetScope> { Project("videoai", 8192) }),
            Live("b", 5, new List<LeaseBudgetScope> { Project("other", 16384) }),          // 不同 scope 不计
            Live("c", 3, new List<LeaseBudgetScope> { Project("videoai", 8192) }, "reserving"),
            Live("d", 2, new List<LeaseBudgetScope> { Project("videoai", 8192) }, "queued"), // 无 deadline 视为在途
            Live("e", 10, new List<LeaseBudgetScope> { Project("videoai", 8192) }, "released") // 终态不计
        };
        var eval = LeaseBudgetPolicy.Evaluate(scopes, live, 4, T0)!;
        Assert.True(eval.Exceeded);
        Assert.Equal(11, eval.Scopes[0].CommittedBeforeGb);    // 6 + 3 + 2
        Assert.Equal(15, eval.Scopes[0].CommittedAfterGb);
        Assert.Equal(0, eval.Scopes[0].AvailableBeforeGb);
        Assert.Equal(0, eval.Scopes[0].RemainingAfterGb);
        Assert.True(eval.Scopes[0].Exceeded);
    }

    [Fact]
    public void Evaluate_ExcludesQueuedEntriesPastDeadline()
    {
        var scopes = new List<LeaseBudgetScope> { Project("videoai", 8192) };
        var queued = Live("q", 5, scopes, "queued");
        queued.QueueDeadlineUtc = T0.AddSeconds(-1);
        var eval = LeaseBudgetPolicy.Evaluate(scopes, new[] { queued }, 6, T0)!;
        Assert.False(eval.Exceeded);
        Assert.Equal(0, eval.Scopes[0].CommittedBeforeGb);
    }

    [Fact]
    public void Evaluate_ChecksBothProjectAndAppScopes_AndCloneIsDeep()
    {
        var scopes = new List<LeaseBudgetScope> { Project("videoai", 8192), App("python.exe", 4096) };
        var live = new List<LeaseInfo>
        {
            Live("a", 3, new List<LeaseBudgetScope> { App("python.exe", 4096) })
        };
        var eval = LeaseBudgetPolicy.Evaluate(scopes, live, 1, T0)!;
        Assert.False(eval.Exceeded);
        Assert.Equal(2, eval.Scopes.Count);
        Assert.Equal(0, eval.Scopes[0].CommittedBeforeGb);
        Assert.Equal(3, eval.Scopes[1].CommittedBeforeGb);
        Assert.Equal(4, eval.Scopes[1].CommittedAfterGb);
        Assert.Equal(0, eval.Scopes[1].RemainingAfterGb);

        var clone = LeaseBudgetPolicy.CloneEvaluation(eval);
        clone.Scopes[0].BudgetMb = 1;
        clone.Scopes[0].Target = "changed";
        Assert.Equal(8192, eval.Scopes[0].BudgetMb);
        Assert.Equal("videoai", eval.Scopes[0].Target);
    }

    [Fact]
    public void Manager_TryReserve_EvaluatesBudgetAtomically_AndStoresSnapshot()
    {
        var manager = new LeaseManager();
        var scopes = new List<LeaseBudgetScope> { Project("videoai", 8192) };
        var first = manager.TryReserve(Req("videoai", 6, scopes), T0, out var rej1)!;
        Assert.Null(rej1);
        Assert.NotNull(first);
        Assert.False(first.Budget!.Exceeded);
        Assert.Equal(6, first.Budget.Scopes[0].CommittedAfterGb);
        manager.CompleteReservation(first.Id, new LeaseReliefResult(2, 8, "d"), T0.AddSeconds(1),
            LeasePolicy.Soft, new List<LeaseSuspendedProcess>());

        // 6 + 4 > 8 GB：锁内拒绝，不占位
        var second = manager.TryReserve(Req("videoai", 4, scopes), T0.AddSeconds(2), out var rej2);
        Assert.Null(second);
        Assert.NotNull(rej2);
        Assert.True(rej2!.Exceeded);
        Assert.Equal(6, rej2.Scopes[0].CommittedBeforeGb);
        Assert.Equal(2, rej2.Scopes[0].AvailableBeforeGb);
        Assert.Single(manager.List(T0.AddSeconds(2)));

        // 不同项目独立额度：不受 videoai 占用影响
        var otherScopes = new List<LeaseBudgetScope> { Project("other", 8192) };
        var other = manager.TryReserve(Req("other", 6, otherScopes), T0.AddSeconds(3), out var rejOther);
        Assert.NotNull(other);
        Assert.Null(rejOther);
        Assert.False(other!.Budget!.Exceeded);
        manager.CompleteReservation(other.Id, new LeaseReliefResult(2, 6, "d"), T0.AddSeconds(3.5),
            LeasePolicy.Soft, null);

        // 归还后额度释放
        manager.Release(first.Id, T0.AddSeconds(4));
        var retry = manager.TryReserve(Req("videoai", 4, scopes), T0.AddSeconds(5), out var rejRetry);
        Assert.NotNull(retry);
        Assert.Null(rejRetry);
        Assert.Equal(4, retry!.Budget!.Scopes[0].CommittedAfterGb);
    }

    [Fact]
    public void Manager_QueueCountsTowardBudget_AndExpiredQueueIsIgnored()
    {
        var manager = new LeaseManager();
        var scopes = new List<LeaseBudgetScope> { Project("videoai", 8192) };
        var active = manager.TryReserve(Req("videoai", 6, scopes), T0)!;
        manager.CompleteReservation(active.Id, new LeaseReliefResult(2, 8, "d"), T0.AddSeconds(1),
            LeasePolicy.Soft, null);

        // 直接入队 2 GB：6 + 2 = 8 整好，允许；预算快照写入租约
        var queued = manager.TryEnqueue(Req("videoai", 2, scopes, wait: 10), T0.AddSeconds(2), out var rejQ);
        Assert.NotNull(queued);
        Assert.Null(rejQ);
        Assert.Equal(8, queued!.Budget!.Scopes[0].CommittedAfterGb);

        // 再来 1 GB：预算超限（6+2+1 > 8），入队也拒绝
        var over = manager.TryEnqueue(Req("videoai", 1, scopes, wait: 10), T0.AddSeconds(3), out var rejOver);
        Assert.Null(over);
        Assert.True(rejOver!.Exceeded);
        Assert.Equal(8, rejOver.Scopes[0].CommittedBeforeGb);

        // 排队项过期后不再计入在途；/api/plan 用的 EvaluateBudget 返回剩余额度
        var eval = manager.EvaluateBudget(Req("videoai", 2, scopes), T0.AddSeconds(20));
        Assert.NotNull(eval);
        Assert.False(eval!.Exceeded);
        Assert.Equal(6, eval.Scopes[0].CommittedBeforeGb);
        Assert.Equal(8, eval.Scopes[0].CommittedAfterGb);
        Assert.Null(manager.EvaluateBudget(Req("videoai", 2, null), T0.AddSeconds(20)));
    }

    [Fact]
    public void Manager_BudgetRejection_ReleasesNothing_ButFailureReleasesKeyAndSlot()
    {
        var manager = new LeaseManager();
        var scopes = new List<LeaseBudgetScope> { Project("videoai", 2048) };   // 2 GB
        var ok = manager.TryReserve(Req("videoai", 1, scopes), T0);
        Assert.NotNull(ok);
        manager.CompleteReservation(ok!.Id, new LeaseReliefResult(2, 2, "d"), T0.AddSeconds(1), LeasePolicy.Soft, null);
        // 占位中的另一个请求（不同 scope）不妨碍预算评估；预算拒绝优先于 busy
        var busy = manager.TryReserve(Req("other", 1, null), T0.AddSeconds(2));
        Assert.NotNull(busy);
        var rejected = manager.TryReserve(Req("videoai", 2, scopes), T0.AddSeconds(3), out var budget);
        Assert.Null(rejected);
        Assert.True(budget!.Exceeded);
        // 失败的占位不占预算（占位属于 other 无预算；videoai 1GB 仍 active）
        manager.FailReservation(busy!.Id, "boom", T0.AddSeconds(4));
        var eval = manager.EvaluateBudget(Req("videoai", 1, scopes), T0.AddSeconds(5))!;
        Assert.False(eval.Exceeded);
        Assert.Equal(1, eval.Scopes[0].CommittedBeforeGb);
    }
}
