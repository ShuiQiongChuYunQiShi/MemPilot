using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// A03（2026-12-15 执行手册）：让受保护对象和优先级有明确来源。
///
/// 覆盖：根进程身份校验（(pid, startTime)），保护并集与优先级排序无关；
/// 无根声明绝不按名称绑定；同名两项目各成一条；请求优先级与项目偏好分列；
/// 快照过旧/根退出/PID 复用/占位租约时写明原因且不向新身份转移义务。
/// </summary>
public class LeaseOwnershipProtectionTests
{
    private static readonly DateTime Base = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
    private static readonly HashSet<int> NoAudio = new();

    private static ProcessInfo P(int pid, int parent, string name, DateTime startUtc)
        => new()
        {
            Pid = pid,
            ParentPid = parent,
            Name = name,
            StartTime = startUtc.ToLocalTime(),
            Category = ProcessCategory.ThirdPartyApp,
        };

    private static LeaseInfo Lease(string id, int pid, DateTime? startUtc, int priority,
        DateTime? start = null, string? project = null, string state = "active")
        => new()
        {
            Id = id,
            RequesterPid = pid,
            RequesterStartTime = startUtc,
            Priority = priority,
            StartUtc = start ?? Base,
            State = state,
            Project = project,
            Requester = "req-" + id,
        };

    // ================= A03-C1：并集 / 顺序无关 / 释放一条后剩余树仍受保护 =================

    [Fact]
    public void TwoRoots_Priorities80And30_UnionProtectsBothSubtree_OrderIndependent()
    {
        var procs = new[]
        {
            P(100, 0, "rootA", Base.AddHours(-1)), P(101, 100, "childA", Base.AddHours(-1)),
            P(200, 0, "rootB", Base.AddHours(-1)), P(201, 200, "childB", Base.AddHours(-1)),
            P(300, 0, "innocent", Base.AddHours(-1)),
        };
        var a = Lease("la", 100, Base.AddHours(-1), 80);
        var b = Lease("lb", 200, Base.AddHours(-1), 30);

        var s1 = LeaseProtection.Compute(procs, new[] { a, b });
        var s2 = LeaseProtection.Compute(procs, new[] { b, a });   // 交换排序

        Assert.Equal(new[] { 100, 101, 200, 201 }, s1.Pids.OrderBy(x => x).ToArray());
        Assert.Equal(s1.Pids.OrderBy(x => x), s2.Pids.OrderBy(x => x));
        Assert.DoesNotContain(300, s1.Pids);
        var ba = s1.Find("la")!;
        var bb = s1.Find("lb")!;
        Assert.Equal(LeaseProtection.StateVerified, ba.State);
        Assert.Equal(80, ba.Priority);
        Assert.Equal(2, ba.ProtectedCount);
        Assert.Equal(LeaseProtection.StateVerified, bb.State);
        Assert.Equal(30, bb.Priority);
        Assert.Equal(2, bb.ProtectedCount);

        // 释放 A 后 B 的树仍完整受保护，A 的 PID 不再受保护
        var afterRelease = LeaseProtection.Compute(procs, new[] { b });
        Assert.Equal(new[] { 200, 201 }, afterRelease.Pids.OrderBy(x => x).ToArray());
        Assert.DoesNotContain(100, afterRelease.Pids);
        Assert.DoesNotContain(101, afterRelease.Pids);
    }

    [Fact]
    public void LeaseManager_CarriesRequesterStartTime_AndReservingLeaseIsProtected()
    {
        var m = new LeaseManager();
        var reqA = new LeaseRequest
        {
            TargetAvailableGb = 8, TtlSeconds = 3600, Requester = "A",
            RequesterPid = 100, RequesterStartTime = Base.AddHours(-1), Priority = 80
        };
        var a = m.Acquire(reqA, new LeaseReliefResult(2, 7, "t"), Base, LeasePolicy.Soft, null)!;
        Assert.Equal(Base.AddHours(-1), a.RequesterStartTime);

        // 占位（reserving）阶段也参与保护
        var reqB = new LeaseRequest
        {
            TargetAvailableGb = 8, TtlSeconds = 3600, Requester = "B",
            RequesterPid = 200, RequesterStartTime = Base.AddHours(-1), Priority = 30
        };
        var reserved = m.TryReserve(reqB, Base.AddMinutes(1));
        Assert.NotNull(reserved);
        Assert.Equal("reserving", reserved!.State);
        Assert.Equal(Base.AddHours(-1), reserved.RequesterStartTime);

        var procs = new[]
        {
            P(100, 0, "rootA", Base.AddHours(-1)), P(101, 100, "childA", Base.AddHours(-1)),
            P(200, 0, "rootB", Base.AddHours(-1)), P(201, 200, "childB", Base.AddHours(-1)),
        };
        var snap = LeaseProtection.Compute(procs, m.List(Base.AddMinutes(2)));
        Assert.Contains(100, snap.Pids);
        Assert.Contains(101, snap.Pids);
        Assert.Contains(200, snap.Pids);
        Assert.Contains(201, snap.Pids);

        // 释放 A，B 仍受保护
        m.Release(a.Id, Base.AddMinutes(3));
        var after = LeaseProtection.Compute(procs, m.List(Base.AddMinutes(4)));
        Assert.DoesNotContain(100, after.Pids);
        Assert.Contains(200, after.Pids);
        Assert.Contains(201, after.Pids);
    }

    // ================= A03-C2：无根 / 同名两项目 / 快照过旧 =================

    [Fact]
    public void RootlessLease_NeverBindsByProjectName()
    {
        // 同名进程存在也不能被无根声明绑定
        var procs = new[]
        {
            P(400, 0, "auto:ai-session", Base.AddHours(-1)),
            P(401, 400, "worker", Base.AddHours(-1)),
        };
        var lease = Lease("auto1", 0, null, 20, project: "auto:ai-session", start: Base);

        var snap = LeaseProtection.Compute(procs, new[] { lease });

        Assert.Empty(snap.Pids);
        Assert.Empty(snap.Roots);
        var basis = snap.Find("auto1")!;
        Assert.Equal(LeaseProtection.StateNoRoot, basis.State);
        Assert.Equal(0, basis.ProtectedCount);

        // 自动会话无根时不触发腾挪（观察模式）
        var req = new LeaseRequest
        {
            TargetAvailableGb = 8, Requester = "auto:ai-session", Project = "auto:ai-session",
            RequesterPid = 0
        };
        var gate = LeaseActionGate.Evaluate(req, Base, Base, procs);
        Assert.True(gate.ObserveOnly);
        Assert.Equal("no-trusted-root", gate.Reason);
        Assert.True(AutoLeaseCoordinator.IsObservationOnly(req));
    }

    [Fact]
    public void SameNamedProjects_AreSeparateAccounts_RequestsDoNotOverwritePreference()
    {
        var startA = Base.AddHours(-1);
        var startB = Base.AddHours(-30);
        var procs = new[]
        {
            P(100, 0, "proj", startA), P(101, 100, "worker", startA),
            P(200, 0, "proj", startB), P(201, 200, "worker2", startB),
        };
        var decls = new[]
        {
            new LeaseDeclaration("Shared", 100, 8, 80, "l1", startA),
            new LeaseDeclaration("Shared", 200, 12, 30, "l2", startB),
        };

        var accounts = ProjectGrouper.Build(procs, leaseDeclarations: decls);
        Assert.Equal(2, accounts.Count);
        Assert.NotEqual(accounts[0].Id, accounts[1].Id);

        var a = Assert.Single(accounts, x => x.LeaseIds.Contains("l1"));
        var b = Assert.Single(accounts, x => x.LeaseIds.Contains("l2"));
        Assert.Equal("Shared", a.Name);
        Assert.Equal("Shared", b.Name);
        Assert.Equal(80, a.Priority);
        Assert.Equal(30, b.Priority);
        Assert.Equal(new[] { 80 }, a.PriorityRequests.Select(r => r.Priority).ToArray());
        Assert.Equal(new[] { 30 }, b.PriorityRequests.Select(r => r.Priority).ToArray());
        Assert.Null(a.PreferencePriority);
        Assert.Equal(8, a.DeclaredMemoryGb);
        Assert.Equal(12, b.DeclaredMemoryGb);
        Assert.Equal(2, a.ProcessCount);
        Assert.Equal(2, b.ProcessCount);

        // 同项目多请求：分别显示（80/30），不合并；用户偏好 99 不覆盖请求列表
        var twoRequests = ProjectGrouper.Build(procs, leaseDeclarations: new[]
        {
            new LeaseDeclaration("Shared", 100, 8, 80, "l1", startA),
            new LeaseDeclaration("Shared", 100, 8, 30, "l3", startA),
            new LeaseDeclaration("Shared", 200, 12, 30, "l2", startB),
        }, priorityOverrides: new Dictionary<string, int> { ["Shared"] = 99 });

        var merged = Assert.Single(twoRequests, x => x.LeaseIds.Contains("l1"));
        Assert.Equal(new[] { 80, 30 }, merged.PriorityRequests.Select(r => r.Priority).ToArray());
        Assert.Equal(99, merged.PreferencePriority);
        Assert.Equal(99, merged.Priority);                 // 用户偏好优先用于排序
        Assert.Contains(merged.LeaseIds, x => x == "l3");  // 两条租约归同一项目

        // 第二条同名根（PID 200）独立存在，不被并入
        Assert.Contains(twoRequests, x => x.LeaseIds.Contains("l2"));
    }

    [Fact]
    public void StaleSnapshot_OrUnreadableIdentity_ObserveOnly_WithReason()
    {
        var procs = new[] { P(100, 0, "root", Base.AddHours(-1)) };
        var okReq = new LeaseRequest
        {
            TargetAvailableGb = 8, Requester = "script", RequesterPid = 100,
            RequesterStartTime = Base.AddHours(-1)
        };

        var fresh = LeaseActionGate.Evaluate(okReq, Base, Base.AddSeconds(10), procs);
        Assert.False(fresh.ObserveOnly);

        var stale = LeaseActionGate.Evaluate(okReq, Base, Base.AddSeconds(120), procs);
        Assert.True(stale.ObserveOnly);
        Assert.Equal("snapshot-stale", stale.Reason);

        var none = LeaseActionGate.Evaluate(okReq, DateTime.MinValue, Base, Array.Empty<ProcessInfo>());
        Assert.True(none.ObserveOnly);
        Assert.Equal("snapshot-unavailable", none.Reason);

        var exited = LeaseActionGate.Evaluate(okReq, Base, Base.AddSeconds(1),
            new[] { P(999, 0, "other", Base.AddHours(-1)) });
        Assert.True(exited.ObserveOnly);
        Assert.Equal("root-exited", exited.Reason);

        // PID 复用：同 PID 但启动时间不同
        var reusedReq = new LeaseRequest
        {
            TargetAvailableGb = 8, Requester = "script", RequesterPid = 100,
            RequesterStartTime = Base.AddHours(-5)
        };
        var reused = LeaseActionGate.Evaluate(reusedReq, Base, Base.AddSeconds(1), procs);
        Assert.True(reused.ObserveOnly);
        Assert.Equal("pid-reused", reused.Reason);
    }

    // ================= A03-C3：根退出 / PID 复用不转移义务；预演输出匿名依据 =================

    [Fact]
    public void RootExitedOrPidReused_DoesNotProtectNewIdentity()
    {
        var oldStart = Base.AddHours(-10);
        var newStart = Base.AddHours(-1);
        var procs = new[] { P(100, 0, "root", newStart), P(101, 100, "new-child", newStart) };
        var leaseOld = Lease("old", 100, oldStart, 80, start: Base.AddHours(-11));

        // 记录过启动时间：不一致 → pid-reused，零保护
        var reused = LeaseProtection.Compute(procs, new[] { leaseOld });
        Assert.Empty(reused.Pids);
        var b = reused.Find("old")!;
        Assert.Equal(LeaseProtection.StatePidReused, b.State);
        Assert.Equal(0, b.ProtectedCount);

        // 旧租约没有启动时间：进程启动时间晚于租约开始 → 同样判复用
        var leaseLegacy = Lease("legacy", 100, null, 50, start: Base.AddHours(-11));
        var legacyReused = LeaseProtection.Compute(procs, new[] { leaseLegacy });
        Assert.Empty(legacyReused.Pids);
        Assert.Equal(LeaseProtection.StatePidReused, legacyReused.Find("legacy")!.State);

        // 根已退出：快照里没有该 PID → root-exited，零保护（不按名字找同名）
        var goneProcs = new[] { P(500, 0, "root", newStart) };
        var gone = LeaseProtection.Compute(goneProcs, new[] { Lease("gone", 100, oldStart, 80) });
        Assert.Empty(gone.Pids);
        Assert.Equal(LeaseProtection.StateRootExited, gone.Find("gone")!.State);
    }

    [Fact]
    public void Plan_ExposesAnonymousProtectionBasis_WithoutProcessNames()
    {
        var procs = new[]
        {
            P(100, 0, "secret-worker-name", Base.AddHours(-1)),
            P(101, 100, "secret-child", Base.AddHours(-1)),
            P(200, 0, "candidate-victim", Base.AddHours(-2)),
        };
        var lease = Lease("l1", 100, Base.AddHours(-1), 80);

        var plan = LeasePlanner.Build(procs, foregroundPid: -1, audioPids: NoAudio, now: Base,
            targetAvailableGb: 16, policy: LeasePolicy.Soft, currentAvailableGb: 4,
            snapshotAgeSeconds: 2, activeLeases: new[] { lease },
            extraRequesterPid: 100, extraRequesterStartTime: Base.AddHours(-1));

        Assert.NotEmpty(plan.Protection);
        var requestBasis = Assert.Single(plan.Protection, x => x.LeaseId == "request");
        Assert.Equal(LeaseProtection.StateVerified, requestBasis.State);
        Assert.Equal(2, requestBasis.ProtectedCount);
        var leaseBasis = Assert.Single(plan.Protection, x => x.LeaseId == "l1");
        Assert.Equal(80, leaseBasis.Priority);

        var json = System.Text.Json.JsonSerializer.Serialize(plan);
        Assert.DoesNotContain("secret-worker-name", json);
        Assert.DoesNotContain("candidate-victim", json);
        Assert.Contains("verified-root", json);
    }
}
