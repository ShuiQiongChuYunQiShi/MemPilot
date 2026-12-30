using MemPilot.Node.Cgroup;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.80.0：Linux compute node L2 的策略配置、纯决策引擎与 cgroup 执行器。</summary>
public class NodePolicyConfigTests
{
    [Fact]
    public void Parse_EmptyOrBadJson_FallsBackToDefaults()
    {
        var d = PolicyConfigFile.Parse(null);
        Assert.False(d.AutoFreeze);
        Assert.Equal(2048, d.MinAvailableMb);
        Assert.Equal(512, d.HysteresisMb);
        Assert.Equal(10, d.MaxFrozenMinutes);
        Assert.Equal(2, d.MaxFreezePerTick);
        Assert.Empty(d.Groups);

        Assert.Equal(2048, PolicyConfigFile.Parse("{not json").MinAvailableMb);
        Assert.Equal(2048, PolicyConfigFile.Parse("null").MinAvailableMb);
    }

    [Fact]
    public void Parse_NormalizesRangesGroupsAndNames()
    {
        var c = PolicyConfigFile.Parse("""
            {"schemaVersion":9,"autoFreeze":true,"minAvailableMb":0,"hysteresisMb":-5,
             "maxFrozenMinutes":0,"maxFreezePerTick":999,
             "groups":{"AI-High":{"priority":99,"memoryMaxMb":0,"freezable":true},
                       "bad name!":{"priority":2},"batch-low":{"priority":1}}}
            """);
        Assert.Equal(1, c.SchemaVersion);
        Assert.True(c.AutoFreeze);
        Assert.Equal(1, c.MinAvailableMb);
        Assert.Equal(0, c.HysteresisMb);
        Assert.Equal(1, c.MaxFrozenMinutes);
        Assert.Equal(PolicyConfigFile.MaxFreezePerTick, c.MaxFreezePerTick);
        Assert.Equal(2, c.Groups.Count);
        Assert.Equal(10, c.Groups["ai-high"].Priority);
        Assert.Equal(1, c.Groups["ai-high"].MemoryMaxMb);
        Assert.True(c.Groups["ai-high"].Freezable);
        Assert.False(c.Groups["batch-low"].Freezable);
    }

    [Fact]
    public void FindGroup_IsCaseInsensitive_AndMissingReturnsNull()
    {
        var c = PolicyConfigFile.Parse("""{"groups":{"ai-high":{"priority":8}}}""");
        Assert.Equal(8, c.FindGroup("AI-HIGH")!.Priority);
        Assert.Null(c.FindGroup("nope"));
        Assert.Null(c.FindGroup(null));
    }
}

public class NodePolicyEngineTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private const long Mb = 1024L * 1024L;

    private static string Unit(string group) => "mempilot-" + group + "-20261222120000-111-abcd1234.scope";

    private static ScopeStats Scope(string group, bool? frozen = false, bool? populated = true, long? memory = null)
        => new() { Unit = Unit(group), Frozen = frozen, Populated = populated, MemoryCurrentBytes = memory };

    private static PolicyConfig Config(bool autoFreeze = true, int minMb = 1024, int hysteresisMb = 256, int maxPerTick = 2,
        params (string Name, int Priority, bool Freezable)[] groups)
    {
        var c = new PolicyConfig
        {
            AutoFreeze = autoFreeze,
            MinAvailableMb = minMb,
            HysteresisMb = hysteresisMb,
            MaxFreezePerTick = maxPerTick,
            MaxFrozenMinutes = 10
        };
        foreach (var (name, priority, freezable) in groups)
            c.Groups[name] = new PolicyGroup { Name = name, Priority = priority, Freezable = freezable };
        return c;
    }

    private static List<PolicyDecision> Decide(PolicyConfig config, ScopeStats[] scopes, long? available,
        Dictionary<string, DateTime>? frozenSince = null, string? selfUnit = null)
        => PolicyEngine.Decide(scopes, config, available, frozenSince ?? new Dictionary<string, DateTime>(), Now, selfUnit);

    [Fact]
    public void NoPressure_DoesNothing()
    {
        var d = Decide(Config(groups: new[] { ("low", 2, true) }), new[] { Scope("low") }, 4 * 1024 * Mb);
        Assert.Empty(d);
    }

    [Fact]
    public void UnderPressure_FreezesLowestPriorityFirst_UpToLimit()
    {
        var config = Config(maxPerTick: 2,
            groups: new[] { ("high", 8, true), ("mid", 5, true), ("low", 2, true) });
        var d = Decide(config, new[] { Scope("high"), Scope("mid"), Scope("low") }, 512 * Mb);

        Assert.Equal(new[] { Unit("low"), Unit("mid") }, d.Select(x => x.Unit).ToArray());
        Assert.All(d, x => Assert.Equal(PolicyAction.Freeze, x.Action));
        Assert.Equal("memory pressure", d[0].Reason);
    }

    [Fact]
    public void NeverFreezesHighestPriorityGroup_OrSelf_OrUnconfigured_OrAlreadyFrozen()
    {
        var config = Config(groups: new[] { ("high", 8, true), ("low", 2, true) });
        var d = Decide(config, new[] { Scope("high") }, 1);
        Assert.Empty(d);   // high 是最高优先级

        d = Decide(config, new[] { Scope("low") }, 1, selfUnit: Unit("low"));
        Assert.Empty(d);   // 自我保护

        d = Decide(Config(groups: new[] { ("low", 2, true) }), new[] { Scope("other") }, 1);
        Assert.Empty(d);   // 未配置的组 freezable=false

        d = Decide(config, new[] { Scope("low", frozen: true) }, 1);
        Assert.Empty(d);   // 已冻结不重复冻
    }

    [Fact]
    public void AutoFreezeDisabled_NeverFreezes()
    {
        var d = Decide(Config(autoFreeze: false, groups: new[] { ("low", 2, true) }), new[] { Scope("low") }, 1);
        Assert.Empty(d);
    }

    [Fact]
    public void FrozenGroup_StaysUntilHysteresisIsCleared()
    {
        var config = Config(groups: new[] { ("low", 2, true) });
        var since = new Dictionary<string, DateTime> { [Unit("low")] = Now.AddMinutes(-1) };

        var mid = Decide(config, new[] { Scope("low", frozen: true) }, (1024 + 100) * Mb, since);
        Assert.Empty(mid);   // 未达 min+hysteresis，保持冻结

        var clear = Decide(config, new[] { Scope("low", frozen: true) }, (1024 + 256) * Mb, since);
        Assert.Single(clear);
        Assert.Equal(PolicyAction.Unfreeze, clear[0].Action);
        Assert.Equal("memory pressure relieved", clear[0].Reason);
    }

    [Fact]
    public void FrozenGroup_UnfreezesOnTimeout_OrWhenEmpty()
    {
        var config = Config(groups: new[] { ("low", 2, true) });
        var since = new Dictionary<string, DateTime> { [Unit("low")] = Now.AddMinutes(-11) };

        var timedOut = Decide(config, new[] { Scope("low", frozen: true) }, 1024 * Mb - 100, since);
        Assert.Single(timedOut);
        Assert.Equal("max frozen time reached", timedOut[0].Reason);

        var empty = Decide(config, new[] { Scope("low", frozen: true, populated: false) }, null, since);
        Assert.Single(empty);
        Assert.Equal("group has no processes", empty[0].Reason);
    }

    [Fact]
    public void ForeignFrozenScope_IsNeverTouched_EvenWhenRelievedOrEmpty()
    {
        // v0.84.0（R-05）：只有本工具冻结的 scope（在 frozenSince 里）才允许解冻。
        // observe-only 默认不得替用户或别的工具解冻。
        var config = Config(autoFreeze: false, groups: new[] { ("low", 2, true) });
        var none = new Dictionary<string, DateTime>();

        Assert.Empty(Decide(config, new[] { Scope("low", frozen: true) }, 4096 * Mb, none));
        Assert.Empty(Decide(config, new[] { Scope("low", frozen: true, populated: false) }, null, none));
    }

    [Fact]
    public void ObserveOnly_StillTimesOutOwnFrozenScope()
    {
        // 默认关闭自动冻结不等于放弃自己的恢复义务：自有 scope 超时仍要解冻。
        var config = Config(autoFreeze: false, groups: new[] { ("low", 2, true) });
        var since = new Dictionary<string, DateTime> { [Unit("low")] = Now.AddMinutes(-11) };

        var d = Decide(config, new[] { Scope("low", frozen: true) }, 1024 * Mb - 100, since);
        Assert.Single(d);
        Assert.Equal(PolicyAction.Unfreeze, d[0].Action);
        Assert.Equal("max frozen time reached", d[0].Reason);
    }

    [Fact]
    public void UnknownAvailableMemory_DoesNotFreezeOrRelieve()
    {
        var config = Config(groups: new[] { ("low", 2, true) });
        Assert.Empty(Decide(config, new[] { Scope("low") }, null));
        Assert.Empty(Decide(config, new[] { Scope("low", frozen: true) }, null));
    }

    // v0.106.0（D32）：单组配置下 AutoFreeze 永不生效（该组即最高优先级）——保留安全语义，但给出显式告警。
    [Fact]
    public void SingleGroup_AutoFreeze_YieldsNoCandidates_AndReportsWarning()
    {
        var single = Config(groups: new[] { ("only", 5, true) });
        Assert.Empty(Decide(single, new[] { Scope("only") }, 512 * Mb));
        Assert.NotEmpty(PolicyConfigFile.AutoFreezeWarnings(single));

        var multi = Config(groups: new[] { ("high", 8, true), ("low", 2, true) });
        Assert.NotEmpty(Decide(multi, new[] { Scope("low") }, 512 * Mb));
        Assert.Empty(PolicyConfigFile.AutoFreezeWarnings(multi));

        // 只有最高优先级组 freezable=true → 同样无可冻结候选 → 告警
        var noLower = Config(groups: new[] { ("high", 8, true), ("low", 2, false) });
        Assert.NotEmpty(PolicyConfigFile.AutoFreezeWarnings(noLower));
        // autoFreeze 关闭时不告警
        Assert.Empty(PolicyConfigFile.AutoFreezeWarnings(Config(autoFreeze: false, groups: new[] { ("only", 5, true) })));
    }
}

public class NodePolicyUnitNameTests
{
    [Fact]
    public void UnitNameWithGroup_RoundTripsThroughParse()
    {
        var t = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        var unit = SystemdRunArgs.MakeUnitName(t, 4321, "abcd1234", "batch-low");
        Assert.Equal("mempilot-batch-low-20261222120000-4321-abcd1234.scope", unit);
        Assert.True(SystemdRunArgs.IsValidUnitName(unit));
        Assert.Equal("batch-low", SystemdRunArgs.ParseGroupFromUnit(unit));
    }

    [Fact]
    public void ParseGroupFromUnit_OldFormatIsDefault_AndGarbageIsDefault()
    {
        Assert.Equal("default", SystemdRunArgs.ParseGroupFromUnit("mempilot-20261222120000-1234-abcd1234.scope"));
        Assert.Equal("default", SystemdRunArgs.ParseGroupFromUnit("mempilot-x.scope"));
        Assert.Equal("default", SystemdRunArgs.ParseGroupFromUnit("not-a-unit"));
        Assert.Equal("default", SystemdRunArgs.ParseGroupFromUnit(null));
        Assert.Equal("default", SystemdRunArgs.ParseGroupFromUnit("mempilot-BAD!-20261222120000-1234-abcd1234.scope"));
    }

    [Fact]
    public void GroupNameValidation_AndPriorityMapping()
    {
        Assert.True(SystemdRunArgs.IsValidGroupName("default"));
        Assert.True(SystemdRunArgs.IsValidGroupName("batch-low_2"));
        Assert.False(SystemdRunArgs.IsValidGroupName("Bad Name"));
        Assert.False(SystemdRunArgs.IsValidGroupName(""));
        Assert.False(SystemdRunArgs.IsValidGroupName("-leading"));
        Assert.False(SystemdRunArgs.IsValidGroupName(new string('a', 33)));

        Assert.Equal(100, SystemdRunArgs.PriorityToCpuWeight(1));
        Assert.Equal(800, SystemdRunArgs.PriorityToCpuWeight(8));
        Assert.Equal(1000, SystemdRunArgs.PriorityToCpuWeight(10));
        Assert.Equal(1000, SystemdRunArgs.PriorityToCpuWeight(99));   // 钳制到 10
    }
}

public class NodePolicyStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-policy-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Today = new(2026, 12, 22, 13, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void AppendReadAndPrunePolicyEvents()
    {
        var store = new SessionStore(_dir);
        store.AppendPolicyEvent(new PolicyEvent { T = Today, Action = "freeze", Unit = "u1.scope", Result = "ok" }, Today);
        store.AppendPolicyEvent(new PolicyEvent { T = Today.AddMinutes(1), Action = "unfreeze", Unit = "u1.scope", Result = "ok" }, Today);
        File.AppendAllText(SessionStore.PolicyHistoryPathFor(_dir, Today), "{bad\n");

        var events = store.ReadPolicyEvents(1, Today);
        Assert.Equal(new[] { "freeze", "unfreeze" }, events.Select(e => e.Action).ToArray());
        Assert.Equal("u1.scope", events[0].Unit);

        File.WriteAllText(SessionStore.PolicyHistoryPathFor(_dir, Today.AddDays(-20)), "{}\n");
        Assert.Equal(1, store.PrunePolicyHistory(14, Today));
        Assert.False(File.Exists(SessionStore.PolicyHistoryPathFor(_dir, Today.AddDays(-20))));
        Assert.True(File.Exists(SessionStore.PolicyHistoryPathFor(_dir, Today)));
    }
}

public class NodePolicyRunnerTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-policy-run-" + Guid.NewGuid().ToString("N"));
    private const string Manager = "/user.slice/user-1000.slice/user@1000.service";
    private static readonly DateTime Now = new(2026, 12, 22, 13, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string SliceDir => Path.Combine(_dir, "cgroup", "user.slice", "user-1000.slice", "user@1000.service", "mempilot.slice");

    private string WriteScope(string unit, string frozen = "0", string populated = "1")
    {
        var dir = Path.Combine(SliceDir, unit);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "cgroup.freeze"), frozen);
        File.WriteAllText(Path.Combine(dir, "cgroup.events"), "populated " + populated + "\nfrozen " + frozen + "\n");
        File.WriteAllText(Path.Combine(dir, "memory.current"), "1000");
        return dir;
    }

    private static PolicyConfig Config()
    {
        var c = new PolicyConfig { AutoFreeze = true, MinAvailableMb = 1024, HysteresisMb = 256, MaxFreezePerTick = 2 };
        c.Groups["low"] = new PolicyGroup { Name = "low", Priority = 2, Freezable = true };
        c.Groups["high"] = new PolicyGroup { Name = "high", Priority = 8, Freezable = true };
        return c;
    }

    [Fact]
    public void Tick_WritesFreezeFileAndLedger_UnfreezeAllRestores()
    {
        var unit = "mempilot-low-20261222130000-111-abcd1234.scope";
        var scope = WriteScope(unit);
        WriteScope("mempilot-high-20261222130000-112-abcd1234.scope");
        var cg = new CgroupV2(Path.Combine(_dir, "cgroup"), Manager);
        var store = new SessionStore(Path.Combine(_dir, "data"));
        var runner = new PolicyRunner(cg, store);

        var events = runner.Tick(Config(), dryRun: false, Now, Now, availableBytes: 1);
        var ev = Assert.Single(events);
        Assert.Equal("freeze", ev.Action);
        Assert.Equal("ok", ev.Result);
        Assert.Equal("1", File.ReadAllText(Path.Combine(scope, "cgroup.freeze")));
        Assert.Single(runner.FrozenByUs);

        var ledger = store.ReadPolicyEvents(1, Now);
        Assert.Single(ledger);
        Assert.Equal(unit, ledger[0].Unit);

        Assert.Equal(1, runner.UnfreezeAll(Now, Now));
        Assert.Equal("0", File.ReadAllText(Path.Combine(scope, "cgroup.freeze")));
        Assert.Empty(runner.FrozenByUs);
        Assert.Equal(2, store.ReadPolicyEvents(1, Now).Count);
    }

    [Fact]
    public void Tick_DryRun_DoesNotWriteCgroupOrLedger()
    {
        var unit = "mempilot-low-20261222130000-111-abcd1234.scope";
        var scope = WriteScope(unit);
        WriteScope("mempilot-high-20261222130000-112-abcd1234.scope");
        var cg = new CgroupV2(Path.Combine(_dir, "cgroup"), Manager);
        var store = new SessionStore(Path.Combine(_dir, "data"));
        var runner = new PolicyRunner(cg, store);

        var events = runner.Tick(Config(), dryRun: true, Now, Now, availableBytes: 1);
        Assert.Single(events);
        Assert.Equal("dry-run", events[0].Result);
        Assert.Equal("0", File.ReadAllText(Path.Combine(scope, "cgroup.freeze")));
        Assert.Empty(runner.FrozenByUs);
        Assert.Empty(store.ReadPolicyEvents(1, Now));
    }

    [Fact]
    public void RestoreFromLedger_UnfreezesOnlyOurFrozenScope_UnlessOrphansForced()
    {
        var ours = "mempilot-low-20261222130000-111-abcd1234.scope";
        var other = "mempilot-high-20261222130000-112-abcd1234.scope";
        var oursDir = WriteScope(ours, frozen: "1");
        var otherDir = WriteScope(other, frozen: "1");
        var cg = new CgroupV2(Path.Combine(_dir, "cgroup"), Manager);
        var store = new SessionStore(Path.Combine(_dir, "data"));
        store.AppendPolicyEvent(new PolicyEvent { T = Now.AddMinutes(-1), Action = "freeze", Unit = ours, Result = "ok" }, Now);
        var runner = new PolicyRunner(cg, store);

        // 压力仍高且未超时 → 不恢复
        var none = runner.RestoreFromLedger(Config(), dryRun: false, restoreOrphans: false, Now, Now, availableBytes: 1);
        Assert.Empty(none);
        Assert.Equal("1", File.ReadAllText(Path.Combine(oursDir, "cgroup.freeze")));

        // 压力解除 → 只恢复账本内的 ours
        var restored = runner.RestoreFromLedger(Config(), dryRun: false, restoreOrphans: false, Now, Now, availableBytes: 4096L * 1024 * 1024);
        Assert.Single(restored);
        Assert.Equal(ours, restored[0].Unit);
        Assert.Equal("0", File.ReadAllText(Path.Combine(oursDir, "cgroup.freeze")));
        Assert.Equal("1", File.ReadAllText(Path.Combine(otherDir, "cgroup.freeze")));
        // 假 cgroup 树不会像内核那样同步 events，手动反映解冻后的状态
        File.WriteAllText(Path.Combine(oursDir, "cgroup.events"), "populated 1\nfrozen 0\n");

        // --restore-orphans 强制恢复账本外的
        var orphans = runner.RestoreFromLedger(Config(), dryRun: false, restoreOrphans: true, Now, Now, availableBytes: 4096L * 1024 * 1024);
        Assert.Single(orphans);
        Assert.Equal(other, orphans[0].Unit);
        Assert.Equal("0", File.ReadAllText(Path.Combine(otherDir, "cgroup.freeze")));
    }

    [Fact]
    public void Restart_RebuildsOwnership_AndStillTimesOut()
    {
        // v0.84.0（R-05）：daemon 重启后不能丢掉「这是本工具冻结的」与冻结起始时间，
        // 否则 maxFrozenMinutes 永远不再生效。
        var ours = "mempilot-low-20261222130000-111-abcd1234.scope";
        var oursDir = WriteScope(ours, frozen: "1");
        var cg = new CgroupV2(Path.Combine(_dir, "cgroup"), Manager);
        var store = new SessionStore(Path.Combine(_dir, "data"));
        var frozenAt = Now.AddMinutes(-5);
        store.AppendPolicyEvent(new PolicyEvent { T = frozenAt, Action = "freeze", Unit = ours, Result = "ok" }, Now);

        var runner = new PolicyRunner(cg, store);   // 新的 runner = 重启后的 daemon
        var none = runner.RestoreFromLedger(Config(), dryRun: false, restoreOrphans: false, Now, Now, availableBytes: 1);

        Assert.Empty(none);                          // 未到解冻条件
        Assert.Equal(frozenAt, runner.FrozenByUs[ours]);   // 但所有权与计时已重建

        var later = Now.AddMinutes(Config().MaxFrozenMinutes + 1);
        var events = runner.Tick(Config(), dryRun: false, later, later, availableBytes: 1);
        Assert.Contains(events, e => e.Unit == ours && e.Action == "unfreeze");
        Assert.Equal("0", File.ReadAllText(Path.Combine(oursDir, "cgroup.freeze")));
    }

    // ---------- v0.88.0（R23-05）：策略失败路径与 7 天窗口 ----------

    [Fact]
    public void RestoreFromLedger_ReadsOlderThanSevenDays_AndUnfreezesOnTimeout()
    {
        // 旧实现只读最近 7 天账本：超过 7 天的旧冻结被当成 orphan，默认永不解冻。
        var ours = "mempilot-low-20261222130000-111-abcd1234.scope";
        var oursDir = WriteScope(ours, frozen: "1");
        var cg = new CgroupV2(Path.Combine(_dir, "cgroup"), Manager);
        var store = new SessionStore(Path.Combine(_dir, "data"));
        var tenDaysAgo = Now.AddDays(-10);
        store.AppendPolicyEvent(new PolicyEvent { T = tenDaysAgo, Action = "freeze", Unit = ours, Result = "ok" }, tenDaysAgo);

        var runner = new PolicyRunner(cg, store);
        var events = runner.RestoreFromLedger(Config(), dryRun: false, restoreOrphans: false, Now, Now, availableBytes: 1);

        var ev = Assert.Single(events);
        Assert.Equal(ours, ev.Unit);
        Assert.Equal("ok", ev.Result);
        Assert.Equal("max frozen time reached", ev.Reason);
        Assert.Equal("0", File.ReadAllText(Path.Combine(oursDir, "cgroup.freeze")));
    }

    [Fact]
    public void RestoreFromLedger_WriteFailure_KeepsOwnership_AndRetries()
    {
        var ours = "mempilot-low-20261222130000-111-abcd1234.scope";
        var oursDir = WriteScope(ours, frozen: "1");
        var freezeFile = Path.Combine(oursDir, "cgroup.freeze");
        var cg = new CgroupV2(Path.Combine(_dir, "cgroup"), Manager);
        var store = new SessionStore(Path.Combine(_dir, "data"));
        var frozenAt = Now.AddMinutes(-5);
        store.AppendPolicyEvent(new PolicyEvent { T = frozenAt, Action = "freeze", Unit = ours, Result = "ok" }, Now);
        var runner = new PolicyRunner(cg, store);

        File.SetAttributes(freezeFile, FileAttributes.ReadOnly);
        try
        {
            var failed = runner.RestoreFromLedger(Config(), dryRun: false, restoreOrphans: false, Now, Now,
                availableBytes: 4096L * 1024 * 1024);
            var ev = Assert.Single(failed);
            Assert.StartsWith("error", ev.Result);
            Assert.True(runner.FrozenByUs.ContainsKey(ours));   // 写失败保留所有权
            Assert.Equal(frozenAt, runner.FrozenByUs[ours]);
        }
        finally { File.SetAttributes(freezeFile, FileAttributes.Normal); }

        // 条件仍在（压力解除）→ 下一次恢复成功并移除所有权。
        var retried = runner.RestoreFromLedger(Config(), dryRun: false, restoreOrphans: false, Now, Now,
            availableBytes: 4096L * 1024 * 1024);
        var ok = Assert.Single(retried);
        Assert.Equal("ok", ok.Result);
        Assert.Equal("0", File.ReadAllText(freezeFile));
        Assert.False(runner.FrozenByUs.ContainsKey(ours));
    }

    [Fact]
    public void Apply_LedgerWriteFailure_ReportsError()
    {
        var unit = "mempilot-low-20261222130000-111-abcd1234.scope";
        var scope = WriteScope(unit);
        var cg = new CgroupV2(Path.Combine(_dir, "cgroup"), Manager);
        var blocker = Path.Combine(_dir, "ledger-blocker");
        File.WriteAllText(blocker, "x");
        var badStore = new SessionStore(blocker);

        var report = PolicyActions.Apply(cg, badStore, freeze: true, group: "low", all: false,
            reason: "test", dryRun: false, utcNow: Now, localNow: Now);

        var r = Assert.Single(report.Results);
        Assert.Equal("error: ledger_write_failed", r.Result);
        Assert.True(PolicyActions.HasErrors(report));
        // v0.103.0（D20）：冻结成功但账本写失败时必须回滚冻结，避免重启后永久挂起。
        Assert.Equal("0", File.ReadAllText(Path.Combine(scope, "cgroup.freeze")));
    }
}
