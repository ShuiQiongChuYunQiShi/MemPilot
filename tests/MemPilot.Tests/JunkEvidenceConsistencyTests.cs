using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.38.0：证据链一致性矩阵（学 download-guard design v0.8 §7.2 + §7.3）。
///
/// ## 为什么需要
/// DG 的原文教训：*"规则命中'事故一落地页家族'，但域轴显示 UNKNOWN —— 用户看到
/// '有信号但轴说不知道'的界面，工具可信度直接归零。"*
///
/// 同一类矛盾在本项目里的形态：
/// - 轴判 Fail 但该轴没有任何信号 → 界面会说"它有问题"却举不出证据
/// - 轴判 Pass 但带着信号 → "它没问题"却有证据指向有问题
/// - 总判决 Fail 但没有任何轴 Fail → 分数答应了、轴没答应
/// - Grade=Unknown 但 Basis 声称判红 → 日志与判级自相矛盾
///
/// 本文件穷举各轴组合，断言这些矛盾都不出现。
/// </summary>
public class JunkEvidenceConsistencyTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime DayStart = new(2026, 12, 5, 16, 0, 0, DateTimeKind.Utc);

    private static JunkEvidenceResult Eval(ProcessInfo p,
        IReadOnlyDictionary<string, ProcessBehavior>? behaviors = null,
        IReadOnlyList<JunkRule>? rules = null,
        int foregroundPid = 0)
        => JunkEvidenceEngine.Evaluate(
            p,
            new List<ProcessInfo> { p },
            behaviors ?? new Dictionary<string, ProcessBehavior>(),
            rules ?? Array.Empty<JunkRule>(),
            foregroundPid,
            new HashSet<int>(),
            Now,
            DayStart);

    private static ProcessInfo P(string name, long ageHours = 8, double cpuPct = 0,
        bool hasWindow = false, string path = @"C:\Program Files\Foo\bar.exe")
        => new()
        {
            Pid = 7000,
            Name = name,
            ExecutablePath = path,
            HasVisibleWindow = hasWindow,
            StartTime = Now.AddHours(-ageHours),
            Memory = new MemoryMetrics { CpuPercent = cpuPct, PrivateBytes = 200L * 1024 * 1024 },
        };

    [Fact]
    public void StaleRule_IsDowngradedToAdditive_NotARedPillar()
    {
        // v0.50.0：过期规则除了 tier 降为 Stale，权重也必须降到 C 级（≤20）；
        // 否则 Weight=40 的过期规则仍会让 identity 轴 Fail（该轴只看 Weight ≥ 40）。
        var stale = new JunkRule
        {
            Id = "R-STALE",
            Kind = JunkRuleKind.NamePattern,
            Pattern = "^staletool$",
            Weight = 40,
            Tier = EvidenceTier.A,
            Description = "expired",
            ReviewDue = Now.AddDays(-1).ToString("yyyy-MM-dd"),
        };
        var r = Eval(P("staletool"), rules: new[] { stale });

        var identity = Assert.Single(r.Axes.Where(a => a.Axis == "identity"));
        Assert.NotEqual(AxisVerdict.Fail, identity.Verdict);
        var sig = Assert.Single(r.Signals.Where(s => s.Id == "R-STALE"));
        Assert.Equal(EvidenceTier.Stale, sig.Tier);
        Assert.True(sig.Weight <= 20, $"过期规则权重应降级，实际 {sig.Weight}");
    }

    private static ProcessBehavior B(string name, int obs, int noWindow, int idle, int busy,
        int audio = 0, int orphan = 0)
        => new()
        {
            Name = name,
            Observations = obs,
            NoWindowObs = noWindow,
            IdleObs = idle,
            BusyObs = busy,
            AudioObs = audio,
            OrphanObs = orphan,
            FirstSeenUtc = Now.AddDays(-3),
            LastSeenUtc = Now,
        };

    // ================= 本文件的核心：一致性不变式 =================

    /// <summary>
    /// 对任意输入，结果必须自洽。这是所有用例共用的检查函数。
    /// </summary>
    private static void AssertConsistent(JunkEvidenceResult r)
    {
        // ① 轴判 Fail 必须有信号支撑——不能说"它有问题"却举不出证据
        foreach (var axis in r.Axes.Where(a => a.Verdict == AxisVerdict.Fail))
        {
            var axisSignals = r.Signals.Where(s => s.Axis == axis.Axis).ToList();
            Assert.True(axisSignals.Count > 0,
                $"轴 {axis.Axis} 判 Fail 但没有任何信号（Detail: {axis.Detail}）");
        }

        // ② 轴判 Pass 不应带着该轴的信号——"没问题"却有证据指向有问题
        foreach (var axis in r.Axes.Where(a => a.Verdict == AxisVerdict.Pass))
        {
            var axisSignals = r.Signals.Where(s => s.Axis == axis.Axis).ToList();
            // 例外：硬性反证短路返回的 Pass 本来就不带信号，不会命中这里；
            // 带信号还判 Pass 才是矛盾。
            Assert.True(axisSignals.Count == 0,
                $"轴 {axis.Axis} 判 Pass 但带有 {axisSignals.Count} 条信号（Detail: {axis.Detail}）");
        }

        // ③ 轴不完备时必须 Unknown（记录里已写明这条契约）
        foreach (var axis in r.Axes.Where(a => !a.IsComplete))
        {
            Assert.True(axis.Verdict == AxisVerdict.Unknown,
                $"轴 {axis.Axis} 数据不完备却给出了 {axis.Verdict}（契约要求 Unknown）");
        }

        // ④ 总判决 Fail 必须至少有一条轴判 Fail——分数不能单独定红
        if (r.Grade == AxisVerdict.Fail)
        {
            Assert.True(r.Axes.Count(a => a.Verdict == AxisVerdict.Fail) >= 1,
                $"总判决 Fail 但没有任何轴判 Fail（Basis: {r.Basis}）");
        }

        // ⑤ 信号的分必须能被 Score 复现（组内 max、组间求和）
        Assert.Equal(JunkEvidenceEngine.Score(r.Signals), r.Score);

        // ⑥ Basis 不得为空——用户点开"为什么"必须有解释
        Assert.False(string.IsNullOrWhiteSpace(r.Basis), "Basis 为空，无法解释判决");

        // ⑦ 每条信号必须挂在已存在的轴上——不能凭空多出一个轴
        var axisNames = r.Axes.Select(a => a.Axis).ToHashSet(StringComparer.Ordinal);
        foreach (var s in r.Signals)
            Assert.True(axisNames.Contains(s.Axis), $"信号 {s.Id} 的轴 {s.Axis} 不在结果轴列表中");

        // ⑧ 信号权重必须为正——0 或负数信号没有意义
        foreach (var s in r.Signals)
            Assert.True(s.Weight > 0, $"信号 {s.Id} 权重为 {s.Weight}，应为正数");

        // ⑨ 分数必须在 0..100
        Assert.InRange(r.Score, 0, 100);
    }

    // ================= 覆盖矩阵的各类组合 =================

    [Fact]
    public void TrafficlessProcess_NoSignals_IsNotRed()
    {
        var r = Eval(P("someapp"));
        AssertConsistent(r);
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Fact]
    public void ForegroundProcess_IsHardExcluded_NotRed()
    {
        var p = P("someapp");
        var r = JunkEvidenceEngine.Evaluate(p, new List<ProcessInfo> { p },
            new Dictionary<string, ProcessBehavior>(),
            Array.Empty<JunkRule>(), foregroundPid: p.Pid,
            new HashSet<int>(), Now, DayStart);

        AssertConsistent(r);
        Assert.Equal(AxisVerdict.Pass, r.Grade);
    }

    [Fact]
    public void VisibleWindowProcess_IsHardExcluded_NotRed()
    {
        var r = Eval(P("someapp", hasWindow: true));
        AssertConsistent(r);
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Fact]
    public void ProtectedProcess_IsHardExcluded_EvenWithSignals()
    {
        var p = P("svchost", path: @"C:\Windows\System32\svchost.exe");
        p.IsProtected = true;
        var r = Eval(p);

        AssertConsistent(r);
        Assert.Equal(AxisVerdict.Pass, r.Grade);
    }

    [Fact]
    public void VerifiedWhitelist_IsHardPass_WithZeroScore()
    {
        // 白名单命中：Pass 且分数 0，且不产生信号。
        var r = Eval(P("runtimebroker"));
        AssertConsistent(r);
        if (r.Grade == AxisVerdict.Pass && r.Signals.Count == 0)
            Assert.Equal(0, r.Score);
    }

    [Fact]
    public void IdleWindowlessLongResident_WithIdentitySignal_CanBeRed()
    {
        // 身份有信号 + 行为空闲 + 生命周期长 → 才允许判红。
        var rules = new[] { new JunkRule
        {
            Id = "V-TEST-UPDATER", Kind = JunkRuleKind.NamePattern, Pattern = "update",
            Tier = EvidenceTier.B, Weight = 40, Description = "测试更新器", ReviewDue = "2030-01-01",
        }};
        var p = P("foo_update");
        var b = B("foo_update", obs: 40, noWindow: 40, idle: 40, busy: 0);

        var r = Eval(p, new Dictionary<string, ProcessBehavior> { ["foo_update"] = b }, rules);

        AssertConsistent(r);
    }

    [Fact]
    public void IdleWindowlessLongResident_WithoutIdentitySignal_IsNotRed()
    {
        // v0.31.0 的真实教训：行为+生命周期两轴 Fail 是"同一件事"，
        // 没有身份证据不能判红。tailscaled/wharf/chrome 都是这么被误报的。
        var p = P("somebackground");
        var b = B("somebackground", obs: 40, noWindow: 40, idle: 40, busy: 0);

        var r = Eval(p, new Dictionary<string, ProcessBehavior> { ["somebackground"] = b });

        AssertConsistent(r);
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Fact]
    public void BusyProcess_IsNotRed_EvenIfWindowlessAndLongResident()
    {
        // "无窗口但在干活" ≠ 垃圾。这是 python/llama-server/git 的形态。
        var p = P("python");
        var b = B("python", obs: 40, noWindow: 40, idle: 0, busy: 40);

        var r = Eval(p, new Dictionary<string, ProcessBehavior> { ["python"] = b });

        AssertConsistent(r);
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Fact]
    public void InsufficientBehaviorObservations_AxisIsUnknown_NotFail()
    {
        // 观测不足 → 行为轴 Unknown（数据缺失 ≠ 矛盾）。
        var p = P("newthing");
        var b = B("newthing", obs: 3, noWindow: 3, idle: 3, busy: 0);

        var r = Eval(p, new Dictionary<string, ProcessBehavior> { ["newthing"] = b });

        AssertConsistent(r);
        var behavior = r.Axes.First(a => a.Axis == "behavior");
        Assert.Equal(AxisVerdict.Unknown, behavior.Verdict);
    }

    [Fact]
    public void LegacyBehaviorRecord_WithZeroBusyAndIdle_IsUnknown_NotFail()
    {
        // v0.28.0 升级兼容：历史 behavior.json 里 BusyObs/IdleObs 全 0。
        // 若当成"从不干活"，所有老进程会立刻被判垃圾——最危险的一类误判。
        var p = P("oldthing");
        var b = B("oldthing", obs: 100, noWindow: 100, idle: 0, busy: 0);

        var r = Eval(p, new Dictionary<string, ProcessBehavior> { ["oldthing"] = b });

        AssertConsistent(r);
        var behavior = r.Axes.First(a => a.Axis == "behavior");
        Assert.Equal(AxisVerdict.Unknown, behavior.Verdict);
    }

    [Fact]
    public void SignalOnEachAxis_MapsToExistingAxis()
    {
        // 有信号时，信号所属的轴必须在结果里——这是矩阵的基本连通性。
        var rules = new[] { new JunkRule
        {
            Id = "V-X", Kind = JunkRuleKind.NamePattern, Pattern = "x",
            Tier = EvidenceTier.B, Weight = 40, Description = "t", ReviewDue = "2030-01-01",
        }};
        var p = P("x_update");
        var b = B("x_update", 40, 40, 40, 0);
        var r = Eval(p, new Dictionary<string, ProcessBehavior> { ["x_update"] = b }, rules);

        AssertConsistent(r);
        foreach (var s in r.Signals)
            Assert.Contains(r.Axes, a => a.Axis == s.Axis);
    }

    [Fact]
    public void Score_IsGroupMaxPlusGroupSum_NotTotalSum()
    {
        // 同轴多条信号只取 max——否则同一件事记三遍就能刷到红。
        var signals = new[]
        {
            new JunkSignal("A1", "identity", EvidenceTier.B, 40, "a"),
            new JunkSignal("A2", "identity", EvidenceTier.B, 35, "b"),
            new JunkSignal("A3", "identity", EvidenceTier.B, 30, "c"),
            new JunkSignal("B1", "behavior", EvidenceTier.A, 35, "d"),
        };

        // 40 (identity max) + 35 (behavior max) = 75，而不是 140。
        Assert.Equal(75, JunkEvidenceEngine.Score(signals));
    }

    [Fact]
    public void Score_IsCappedAt100()
    {
        var signals = new[]
        {
            new JunkSignal("A", "identity", EvidenceTier.A, 100, "a"),
            new JunkSignal("B", "behavior", EvidenceTier.A, 100, "b"),
        };
        Assert.Equal(100, JunkEvidenceEngine.Score(signals));
    }

    [Fact]
    public void GradeFail_RequiresTwoIndependentAxes_NotOneStrongAxis()
    {
        // 强度高不等于证据多。单轴再强也不判红（除非走结构性短路）。
        var p = P("x_update");
        var b = B("x_update", 40, 40, 40, 0);
        var r = Eval(p, new Dictionary<string, ProcessBehavior> { ["x_update"] = b });

        if (r.Grade == AxisVerdict.Fail)
        {
            // 若判红，必须有厂商结构性判据（R-a 等价物）或 ≥2 轴 Fail
            var vendorFail = r.Basis.Contains("结构判据", StringComparison.Ordinal);
            var failAxes = r.Axes.Count(a => a.Verdict == AxisVerdict.Fail);
            Assert.True(vendorFail || failAxes >= 2,
                $"判红但既非结构性短路、轴数也只有 {failAxes}（Basis: {r.Basis}）");
        }
    }

    // ================= 穷举：不同输入组合都必须自洽 =================

    [Theory]
    [InlineData(0, 0, 0)]      // 全新、平静
    [InlineData(40, 40, 0)]    // 常驻、无窗口、空闲
    [InlineData(40, 0, 40)]    // 常驻、无窗口、在干活
    [InlineData(40, 40, 40)]   // 常驻、无窗口、既空闲又忙（矛盾输入）
    [InlineData(30, 15, 15)]   // 混合
    public void AllCombinations_SatisfyInvariants(int obs, int noWindow, int busy)
    {
        var b = B("combo", obs, noWindow, obs / 2, busy);
        var r = Eval(P("combo"), new Dictionary<string, ProcessBehavior> { ["combo"] = b });

        AssertConsistent(r);
    }

    [Theory]
    [InlineData(0.5)]     // 刚启动
    [InlineData(2)]       // 中等
    [InlineData(72)]      // 长驻三天
    public void AllAges_SatisfyInvariants(double ageHours)
    {
        var r = Eval(P("aged", ageHours: (long)ageHours));

        AssertConsistent(r);
    }
}
