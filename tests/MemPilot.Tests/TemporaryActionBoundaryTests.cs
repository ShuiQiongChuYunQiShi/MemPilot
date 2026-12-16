using System.Text.RegularExpressions;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// A02（2026-12-15 执行手册）：暂时腾挪不留下未声明的优先级改变。
///
/// 覆盖：L1 最小年龄取用户配置与 300 秒的更严格值；白名单/保护不减弱；
/// 压缩改用已验证句柄并按真实返回值计数（成功/失败/跳过/读取失败可追、句柄全释放）；
/// 负净差在审计与回报中保留方向；临时批量路径不再隐式写 EcoQoS/内存优先级，
/// 手动右键入口仍由用户控制。
/// </summary>
public class TemporaryActionBoundaryTests : IDisposable
{
    private readonly string _dir;
    private readonly DateTime _now = DateTime.Now;

    public TemporaryActionBoundaryTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "a02-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private ProcessInfo P(int pid, string? name = null, int ageMinutes = 60, ProcessCategory cat = ProcessCategory.ThirdPartyApp)
        => new()
        {
            Pid = pid,
            Name = name ?? "cand" + pid,
            Category = cat,
            StartTime = _now.AddMinutes(-ageMinutes),
            Memory = new MemoryMetrics
            {
                CpuPercent = 0,
                IoReadRateBytesPerSec = 0,
                IoWriteRateBytesPerSec = 0,
                PrivateWorkingSetBytes = 100L * 1024 * 1024,
            },
        };

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { TestTmp.RepoRoot }.Concat(parts).ToArray()));

    // ================= A02-C1：年龄阈值 / 白名单 / 逐项原因 =================

    [Fact]
    public void L114_ConfiguredMinAge_TakesStricterOf300AndConfig_WithPerItemReasons()
    {
        var procs = Enumerable.Range(1, 5).Select(i => P(i)).ToList();
        // 默认（用户配置更宽松/未设置）：L1 的 300 秒保守下限生效，1 小时龄的 5 个全部入选
        var defaultSet = TrimSelection.BuildSafeTrimSet(procs, -1, new HashSet<int>(), nowOverride: _now);
        Assert.Equal(5, defaultSet.Count);

        // 用户配置 7200 秒更严格：零动作，且逐项原因可查
        var strictSet = TrimSelection.BuildSafeTrimSet(procs, -1, new HashSet<int>(), nowOverride: _now,
            configuredMinAgeSeconds: 7200);
        Assert.Empty(strictSet);
        foreach (var p in procs)
        {
            var reject = TrimSelection.ExplainUnsafe(p, -1, new HashSet<int>(), _now,
                minAgeSeconds: Math.Max((int)TrimSelection.MinAgeSeconds, 7200));
            Assert.Equal(TrimSelection.TrimReject.InUse, reject);
        }

        // hard 预演同口径：排除 5 个，不会给出"会挂起/会处置"的候选
        var plan = LeasePlanner.Build(procs, -1, new HashSet<int>(), _now,
            targetAvailableGb: 16, LeasePolicy.Hard, currentAvailableGb: 2, snapshotAgeSeconds: 1,
            minAgeSeconds: 7200);
        Assert.Empty(plan.WouldSuspend);
        Assert.Equal(5, plan.Excluded.Total);
        Assert.Equal(5, plan.Excluded.ByReason["inUse"]);

        // 用户配置比 300 宽松（120）：L1 仍用 300 秒下限，不会压低既有保守保护
        var young = P(10, "young", ageMinutes: 4);     // 240 秒 < 300
        var older = P(11, "older", ageMinutes: 6);     // 360 秒 > 300
        var set = TrimSelection.BuildSafeTrimSet(new[] { young, older }, -1, new HashSet<int>(),
            nowOverride: _now, configuredMinAgeSeconds: 120);
        Assert.Equal(new[] { 11 }, set.Select(x => x.Pid).ToArray());
    }

    [Fact]
    public void Whitelist_AndDefaultProtection_StillExclude()
    {
        var keep = P(1, "VendorKeep");
        var normal = P(2, "normalapp");
        var prot = P(3, "protectedapp");
        prot.IsProtected = true;

        var set = TrimSelection.BuildSafeTrimSet(new[] { keep, normal, prot }, -1, new HashSet<int>(),
            nowOverride: _now, whitelist: new[] { "VendorKeep" });

        Assert.Equal(new[] { 2 }, set.Select(x => x.Pid).ToArray());
        Assert.Equal(TrimSelection.TrimReject.Protected,
            TrimSelection.ExplainUnsafe(prot, -1, new HashSet<int>(), _now, whitelist: new[] { "VendorKeep" }));
        Assert.Equal(TrimSelection.TrimReject.Protected,
            TrimSelection.ExplainUnsafe(keep, -1, new HashSet<int>(), _now, whitelist: new[] { "VendorKeep" }));
        Assert.Equal(TrimSelection.TrimReject.None,
            TrimSelection.ExplainUnsafe(normal, -1, new HashSet<int>(), _now, whitelist: new[] { "VendorKeep" }));
    }

    // ================= A02-C2：句柄验证 / 计数 / 释放 =================

    private sealed class StubState
    {
        public Dictionary<int, VerifiedOpenOutcome> Outcomes = new();
        public HashSet<int> TrimReturnsTrue = new();
        public Dictionary<int, (long before, long after)> WorkingSets = new();
        public HashSet<int> UnreadableWs = new();
        public List<IntPtr> Closed = new();
        public List<int> OpenedPids = new();
    }

    private static (CleanupEngine engine, StubState st, AuditLogger audit, Queue<long> mem) NewTrimEngine(
        string dir, params long[] memorySequence)
    {
        var audit = new AuditLogger(dir);
        var engine = new CleanupEngine(new ProcessService(), audit, dir);
        var st = new StubState();
        var mem = new Queue<long>(memorySequence.Length > 0 ? memorySequence : new long[] { 100L * 1048576, 100L * 1048576 });
        var reads = new Dictionary<int, int>();

        engine.OpenVerifiedDetailed = (pid, _, _) =>
        {
            st.OpenedPids.Add(pid);
            var outcome = st.Outcomes.TryGetValue(pid, out var o) ? o : VerifiedOpenOutcome.HandleFailed;
            return new VerifiedOpenResult(outcome == VerifiedOpenOutcome.Opened ? new IntPtr(pid) : IntPtr.Zero, outcome);
        };
        engine.TrimHandle = h =>
        {
            int pid = (int)h;
            bool ok = st.TrimReturnsTrue.Contains(pid);
            return ok;
        };
        engine.ReadWorkingSetHandle = h =>
        {
            int pid = (int)h;
            if (st.UnreadableWs.Contains(pid)) return -1;
            reads.TryGetValue(pid, out var n);
            reads[pid] = n + 1;
            if (st.WorkingSets.TryGetValue(pid, out var ws)) return n == 0 ? ws.before : ws.after;
            return 0;
        };
        engine.CloseHandle = h => st.Closed.Add(h);
        engine.AvailableMemoryBytes = () => mem.Count > 0 ? mem.Dequeue() : 0;
        return (engine, st, audit, mem);
    }

    [Fact]
    public void TrimWorkingSets_UsesVerifiedHandle_CountsOutcomes_ReleasesEveryHandle()
    {
        var (engine, st, audit, _) = NewTrimEngine(_dir, 1000L * 1048576, 800L * 1048576);

        var p1 = P(101, "ok-app");
        var p2 = P(102, "false-app");
        var p3 = P(103, "open-fail");
        var p4 = P(104, "pid-reused");
        var p5 = P(105, "read-fail-ok");
        var p6 = P(106, "unknown-start");
        p6.StartTime = DateTime.MinValue;

        st.Outcomes[101] = VerifiedOpenOutcome.Opened;
        st.Outcomes[102] = VerifiedOpenOutcome.Opened;
        st.Outcomes[103] = VerifiedOpenOutcome.HandleFailed;
        st.Outcomes[104] = VerifiedOpenOutcome.IdentityMismatch;
        st.Outcomes[105] = VerifiedOpenOutcome.Opened;
        st.TrimReturnsTrue.UnionWith(new[] { 101, 105 });
        st.WorkingSets[101] = (1000, 400);
        st.WorkingSets[102] = (500, 500);
        st.UnreadableWs.Add(105);

        var r = engine.TrimWorkingSets(new List<ProcessInfo> { p1, p2, p3, p4, p5, p6 });

        Assert.Equal(6, r.Attempted);
        Assert.Equal(2, r.Trimmed);                 // 只有真实返回 true 的 2 个
        Assert.Equal(1, r.Failed);                  // 系统返回 false 的 1 个
        Assert.Equal(3, r.Skipped);                 // 句柄失败 / 身份不同 / 启动时间未知
        Assert.Equal(2, r.ReadFailed);              // p5 压前/压后各一次
        Assert.Equal(new[] { 101, 102, 103, 104, 105 }, st.OpenedPids);   // unknown-start 不打开
        Assert.Equal(new[] { 101, 102, 105 }, st.Closed.Select(h => (int)h).OrderBy(x => x).ToArray());

        var log = Assert.Single(audit.Recent(10), e => e.Action == "L1TrimAll");
        Assert.Contains("尝试 6", log.Result);
        Assert.Contains("成功 2", log.Result);
        Assert.Contains("失败 1", log.Result);
        Assert.Contains("跳过 3", log.Result);
        Assert.Contains("ok-app", log.Details);
        Assert.Contains("false-app", log.Details);
        Assert.Contains("open-fail", log.Details);
        Assert.Contains("pid-reused", log.Details);
        Assert.Contains("unknown-start", log.Details);
    }

    [Fact]
    public void TrimWorkingSets_NegativeDelta_RetainsSignInAuditAndResult()
    {
        long before = 1000L * 1048576, after = 800L * 1048576;
        var (engine, st, audit, _) = NewTrimEngine(_dir, before, after);
        var p = P(201, "ok-app");
        st.Outcomes[201] = VerifiedOpenOutcome.Opened;
        st.TrimReturnsTrue.Add(201);

        var r = engine.TrimWorkingSets(new List<ProcessInfo> { p });

        Assert.Equal(1, r.Trimmed);
        Assert.Equal(0, r.FreedBytes);                              // 兼容字段仍是非负"释放量"
        Assert.Equal(after - before, r.SignedFreedBytes);           // 方向保留
        var log = Assert.Single(audit.Recent(10), e => e.Action == "L1TrimAll");
        Assert.Equal(before, log.MemoryBeforeBytes);
        Assert.Equal(after, log.MemoryAfterBytes);
        Assert.Contains("净变化 -200 MB", log.Result);
    }

    // ================= A02-C3：临时路径不写持久设置；租约负差额保留 =================

    [Fact]
    public void TrimWorkingSets_HasNoPersistentSchedulingWrites_AndManualEntryRemainsExplicit()
    {
        var src = Read("src", "MemPilot.Core", "Services", "CleanupEngine.cs");
        int start = src.IndexOf("public BatchTrimResult TrimWorkingSets(", StringComparison.Ordinal);
        Assert.True(start > 0, "找不到 TrimWorkingSets");
        int end = src.IndexOf("\n    /// <summary>", start, StringComparison.Ordinal);
        var body = src[start..(end > start ? end : Math.Min(src.Length, start + 6000))];
        Assert.DoesNotContain("SetEcoMode", body);
        Assert.DoesNotContain("SetMemoryPriority", body);
        Assert.DoesNotContain("applyEcoQos", body);
        Assert.Contains("OpenVerifiedDetailed", body);
        Assert.Contains("TrimHandle(", body);
        Assert.Contains("ReadWorkingSetHandle(", body);

        // 任何生产代码都不再传 applyEcoQos（批量/临时路径无隐式持久设置写入）
        var srcRoot = Path.Combine(TestTmp.RepoRoot, "src");
        foreach (var path in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            Assert.DoesNotContain("applyEcoQos", File.ReadAllText(path));
        }

        // 手动右键入口仍在，且由用户点击触发（不是自动路径）
        var page = Read("src", "MemPilot.App", "MainWindow.ProcessPage.cs");
        Assert.Contains("CtxMemPriorityLow_Click", page);
        Assert.Contains("CtxMemPriorityNormal_Click", page);
        Assert.Contains("CtxEcoOn_Click", page);
        Assert.Contains("CtxEcoOff_Click", page);
        Assert.Contains("_vm.ProcessService.SetEcoMode(p.Pid, true)", page);
    }

    [Fact]
    public void Lease_SoftAcquireRelease_EarlyExit_NegativeDelta_IsNotClamped()
    {
        var m = new LeaseManager();
        var now = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        var relief = new LeaseReliefResult(BeforeGb: 10.0, AfterGb: 8.5, Details: "trim", Trimmed: 3);
        var lease = m.Acquire(new LeaseRequest
        {
            TargetAvailableGb = 12, TtlSeconds = 3600, Policy = "soft", Requester = "script"
        }, relief, now)!;

        // 模拟后测低于前测：不截断、不冒充达标
        Assert.Equal(10.0, lease.BeforeAvailableGb);
        Assert.Equal(8.5, lease.AfterAvailableGb);
        Assert.Equal(8.5, lease.AchievedAvailableGb);
        Assert.Equal(3.5, lease.ShortfallGb, precision: 6);

        // 提前退出（归还）
        var released = m.Release(lease.Id, now.AddMinutes(5));
        Assert.NotNull(released);
        Assert.Equal("released", released!.State);
        Assert.Equal(8.5, released.AfterAvailableGb);
        Assert.Empty(m.List(now.AddMinutes(6)));

        // TTL 到期路径同样保留原始前后值
        var l2 = m.Acquire(new LeaseRequest
        {
            TargetAvailableGb = 12, TtlSeconds = 60, Policy = "soft", Requester = "script2"
        }, new LeaseReliefResult(BeforeGb: 9.0, AfterGb: 7.0, Details: "trim"), now)!;
        var current = m.Current(now.AddSeconds(61));
        Assert.Null(current);
        var expired = m.FindById(l2.Id);
        Assert.Null(expired);   // 过期后从活跃表移除（账本状态为 expired）
    }
}
