using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.38.0：判据 ID → 契约测试（学 download-guard 的 CriteriaContractTests）。
///
/// ## 为什么需要
/// DG 的复盘把"判据 ID 没有对应测试"列为**最大工程债**：判据只写在文档里，
/// 没有任何用例钉住它的触发条件，于是"文档说有这条判据、代码里其实没生效"能活很久。
///
/// 本项目已经踩过同型的坑：`JunkRuleKind.PathFragment` 一度是**死枚举值**——
/// 配置文件里写了也不生效。本文件给每个信号 ID 一个用例，断言它真的能被触发，
/// 且触发时带上应有的权重与轴归属。
///
/// ## 命名约定
/// 测试名即判据 ID（`Signal_<ID>_Fires`），方便从日志/诊断反查用例。
/// </summary>
public class JunkCriteriaContractTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime DayStart = new(2026, 12, 5, 16, 0, 0, DateTimeKind.Utc);

    private static JunkEvidenceResult Eval(
        ProcessInfo p,
        IReadOnlyList<ProcessInfo>? world = null,
        IReadOnlyDictionary<string, ProcessBehavior>? behaviors = null,
        IReadOnlyList<JunkRule>? rules = null)
        => JunkEvidenceEngine.Evaluate(
            p,
            world ?? new List<ProcessInfo> { p },
            behaviors ?? new Dictionary<string, ProcessBehavior>(),
            rules ?? Array.Empty<JunkRule>(),
            foregroundPid: 0,
            audioPids: new HashSet<int>(),
            nowUtc: Now,
            dayStartUtc: DayStart);

    private static ProcessInfo P(
        string name = "target",
        long ageHours = 8,
        double cpuPct = 0,
        string path = @"C:\Users\me\AppData\Local\Temp\bar.exe",
        int parentPid = 0,
        bool startup = false,
        bool window = false,
        string description = "",
        string product = "",
        string subject = "",
        bool sigVerified = false,
        string commandLine = "")
        => new()
        {
            Pid = 8000,
            Name = name,
            ExecutablePath = path,
            CommandLine = commandLine,
            HasVisibleWindow = window,
            ParentPid = parentPid,
            IsStartupItem = startup,
            StartTime = Now.AddHours(-ageHours),
            FileDescription = description,
            ProductName = product,
            SignatureVerified = sigVerified,
            SignatureSubject = subject,
            Memory = new MemoryMetrics { CpuPercent = cpuPct, PrivateBytes = 200L * 1024 * 1024 },
        };

    private static ProcessBehavior B(string name, int obs = 40, int noWindow = 40, int idle = 40,
        int busy = 0, int audio = 0, int orphan = 0, int transient = 0,
        DateTime? lastActive = null)
        => new()
        {
            Name = name,
            Observations = obs,
            NoWindowObs = noWindow,
            IdleObs = idle,
            BusyObs = busy,
            AudioObs = audio,
            OrphanObs = orphan,
            TransientWindowObs = transient,
            FirstSeenUtc = Now.AddDays(-3),
            LastSeenUtc = Now,
            LastActiveUtc = lastActive ?? Now.AddDays(-2),
        };

    private static JunkRule Rule(string id, JunkRuleKind kind, string pattern, int weight = 40,
        EvidenceTier tier = EvidenceTier.B)
        => new()
        {
            Id = id, Kind = kind, Pattern = pattern, Weight = weight, Tier = tier,
            Description = "契约测试规则", ReviewDue = "2030-01-01",
        };

    private static void HasSignal(JunkEvidenceResult r, string id, string axis)
    {
        var s = r.Signals.FirstOrDefault(x => x.Id == id);
        Assert.True(s != null, $"判据 {id} 未触发。实际信号：{string.Join(", ", r.Signals.Select(x => x.Id))}");
        Assert.Equal(axis, s!.Axis);
        Assert.True(s.Weight > 0, $"判据 {id} 权重应大于 0");
    }

    // ======================= identity 轴 =======================

    [Fact]
    public void Signal_ID_SELF_DESCRIBED_UPDATER_Fires()
    {
        // 文件自述为更新器 —— 它自己说的，比从文件名猜更可信
        var r = Eval(P(description: "WPS Office Updater Helper"));
        HasSignal(r, "ID-SELF-DESCRIBED-UPDATER", "identity");
    }

    [Fact]
    public void Signal_ID_SELF_DESCRIBED_PROMO_Fires()
    {
        var r = Eval(P(product: "推广组件 Widget"));
        HasSignal(r, "ID-SELF-DESCRIBED-PROMO", "identity");
    }

    [Fact]
    public void Signal_ID_TEMP_PATH_Fires()
    {
        var r = Eval(P(path: @"C:\Users\me\AppData\Local\Temp\suspicious.exe"));
        HasSignal(r, "ID-TEMP-PATH", "identity");
    }

    [Fact]
    public void RuleKind_NamePattern_Fires_OnExactName()
    {
        var r = Eval(P(name: "wetype_update"), rules: new[] { Rule("V-WETYPE-UPDATE", JunkRuleKind.NamePattern, "wetype_update") });
        HasSignal(r, "V-WETYPE-UPDATE", "identity");
    }

    [Fact]
    public void RuleKind_SignerVendor_Fires_OnSubject()
    {
        var p = P(subject: "Kingsoft Office Co., Ltd.", sigVerified: true);
        var r = Eval(p, rules: new[] { Rule("V-KINGSOFT-PROMO", JunkRuleKind.SignerVendor, "kingsoft office") });

        HasSignal(r, "V-KINGSOFT-PROMO", "identity");
    }

    [Fact]
    public void RuleKind_PathFragment_Fires_OnInstallPath()
    {
        // v0.31.0 修过的死枚举值：配置里写了 PathFragment 曾完全不生效。
        var p = P(path: @"C:\ProgramData\Vendor\updater.exe");
        var r = Eval(p, rules: new[] { Rule("V-VENDOR-DIR", JunkRuleKind.PathFragment, @"\programdata\vendor\") });

        HasSignal(r, "V-VENDOR-DIR", "identity");
    }

    [Fact]
    public void StaleRule_FiresButDowngradedToStaleTier()
    {
        // v0.40.0 语义变更：过期规则**降级为 Stale 继续参与**，不再整条消失。
        //
        // 旧行为：`!rule.IsActive(UtcNow)` → 整条跳过多，于是 8 条内置规则
        // 全部 `ReviewDue = 2027-02-28`——到期后整个判红能力**静默归零**，
        // 不报错、不告警。这是个定时炸弹。
        //
        // 现在：过期规则仍然产生信号，但 Tier 降为 Stale（最低置信），
        // 从"判红支柱"退化为"加分项"——与 download-guard v0.9 的处理一致。
        var staleRule = new JunkRule
        {
            Id = "V-OLD", Kind = JunkRuleKind.NamePattern, Pattern = "^target$", Weight = 40,
            Tier = EvidenceTier.B, Description = "过期规则", ReviewDue = "2020-01-01",
        };
        var r = Eval(P(name: "target"), rules: new[] { staleRule });

        var s = r.Signals.FirstOrDefault(x => x.Id == "V-OLD");
        Assert.NotNull(s);
        Assert.Equal(EvidenceTier.Stale, s!.Tier);
    }

    // ======================= behavior 轴 =======================

    [Fact]
    public void Signal_BH_NO_WINDOW_Fires()
    {
        var r = Eval(P(), behaviors: new Dictionary<string, ProcessBehavior> { ["target"] = B("target", noWindow: 40) });
        HasSignal(r, "BH-NO-WINDOW", "behavior");
    }

    [Fact]
    public void Signal_BH_IDLE_Fires()
    {
        var r = Eval(P(), behaviors: new Dictionary<string, ProcessBehavior> { ["target"] = B("target", idle: 40) });
        HasSignal(r, "BH-IDLE", "behavior");
    }

    [Fact]
    public void Signal_BH_NO_AUDIO_Fires()
    {
        var r = Eval(P(), behaviors: new Dictionary<string, ProcessBehavior> { ["target"] = B("target", audio: 0) });
        HasSignal(r, "BH-NO-AUDIO", "behavior");
    }

    [Fact]
    public void Signal_BH_NO_WORK_Fires()
    {
        var r = Eval(P(), behaviors: new Dictionary<string, ProcessBehavior> { ["target"] = B("target", busy: 0) });
        HasSignal(r, "BH-NO-WORK", "behavior");
    }

    [Fact]
    public void Signal_BH_TRANSIENT_POPUP_Fires()
    {
        // 瞬态窗口 = 营销弹窗模式（窗口 ≤5 分钟、无音频、低 CPU）
        var r = Eval(P(), behaviors: new Dictionary<string, ProcessBehavior> { ["target"] = B("target", transient: 5) });
        HasSignal(r, "BH-TRANSIENT-POPUP", "behavior");
    }

    [Fact]
    public void Signal_BH_ORPHAN_Fires()
    {
        var r = Eval(P(), behaviors: new Dictionary<string, ProcessBehavior> { ["target"] = B("target", orphan: 8) });
        HasSignal(r, "BH-ORPHAN", "behavior");
    }

    [Fact]
    public void BehaviorAxis_MissingLedger_IsUnknown_NotClean()
    {
        // 没有行为账本 = 不知道，不是"没问题"。
        var r = Eval(P());
        var behavior = r.Axes.First(a => a.Axis == "behavior");
        Assert.Equal(AxisVerdict.Unknown, behavior.Verdict);
        Assert.False(behavior.IsComplete);
    }

    [Fact]
    public void BehaviorAxis_TooFewObservations_IsUnknown()
    {
        var r = Eval(P(), behaviors: new Dictionary<string, ProcessBehavior>
        {
            ["target"] = B("target", obs: 5, noWindow: 5, idle: 5),
        });
        var behavior = r.Axes.First(a => a.Axis == "behavior");
        Assert.Equal(AxisVerdict.Unknown, behavior.Verdict);
    }

    // ======================= relation 轴 =======================

    [Fact]
    public void Signal_REL_STARTUP_IDLE_Fires()
    {
        // 登记为开机启动 + 今天没用过 → 关系信号
        var p = P(startup: true);
        var r = Eval(p, behaviors: new Dictionary<string, ProcessBehavior>
        {
            ["target"] = B("target", lastActive: Now.AddDays(-2)),
        });
        HasSignal(r, "REL-STARTUP-IDLE", "relation");
    }

    [Fact]
    public void Signal_REL_ORPHAN_DAEMON_Fires()
    {
        // 工具链 daemon：规则命中 + 无窗口 + CPU 低 + 够老 + 父进程不存在。
        var daemon = P(name: "javaw", ageHours: 2, parentPid: 99999,
            commandLine: "org.gradle.launcher.daemon GradleDaemon");
        var r = Eval(daemon, world: new List<ProcessInfo> { daemon });
        HasSignal(r, "REL-ORPHAN-DAEMON", "relation");
    }

    [Fact]
    public void Signal_REL_PARENT_GONE_Fires()
    {
        var child = P(name: "child", parentPid: 99999);
        var r = Eval(child, world: new List<ProcessInfo> { child });
        HasSignal(r, "REL-PARENT-GONE", "relation");
    }

    [Fact]
    public void Signal_REL_PARENT_UPDATER_Fires()
    {
        var parent = new ProcessInfo { Pid = 100, Name = "someupdater" };
        var child = P(name: "child", parentPid: 100);
        var r = Eval(child, world: new List<ProcessInfo> { parent, child });
        HasSignal(r, "REL-PARENT-UPDATER", "relation");
    }

    [Fact]
    public void RelationAxis_ExplorerParent_IsPass()
    {
        var explorer = new ProcessInfo { Pid = 100, Name = "explorer" };
        var child = P(name: "child", parentPid: 100);
        var r = Eval(child, world: new List<ProcessInfo> { explorer, child });

        var relation = r.Axes.First(a => a.Axis == "relation");
        Assert.Equal(AxisVerdict.Pass, relation.Verdict);
    }

    [Fact]
    public void RelationAxis_ServiceParent_IsPass()
    {
        var services = new ProcessInfo { Pid = 100, Name = "services" };
        var child = P(name: "child", parentPid: 100);
        var r = Eval(child, world: new List<ProcessInfo> { services, child });

        var relation = r.Axes.First(a => a.Axis == "relation");
        Assert.Equal(AxisVerdict.Pass, relation.Verdict);
    }

    // ======================= lifecycle 轴 =======================

    [Fact]
    public void Signal_LC_NO_CPU_Fires()
    {
        // 驻留 8 小时、CPU 时间几乎为 0
        var p = P(ageHours: 8);
        p.Memory.TotalCpuTime = TimeSpan.FromSeconds(2);
        var r = Eval(p);
        HasSignal(r, "LC-NO-CPU", "lifecycle");
    }

    [Fact]
    public void Signal_LC_LOW_CPU_Fires()
    {
        // CPU 占比 0.1%..1% 之间
        var p = P(ageHours: 8);
        p.Memory.TotalCpuTime = TimeSpan.FromSeconds(8 * 3600 * 0.005);   // 0.5%
        var r = Eval(p);
        HasSignal(r, "LC-LOW-CPU", "lifecycle");
    }

    [Fact]
    public void Signal_LC_MEMORY_GROWTH_Fires()
    {
        var p = P(ageHours: 8);
        p.Memory.TotalCpuTime = TimeSpan.FromHours(2);   // 有 CPU 时间，避免 NO-CPU
        p.MemoryGrowthBytes = 800L * 1024 * 1024;        // 800MB > 512MB 门槛
        var r = Eval(p);
        HasSignal(r, "LC-MEMORY-GROWTH", "lifecycle");
    }

    [Fact]
    public void LifecycleAxis_TooYoung_IsUnknown()
    {
        var p = P(ageHours: 0);   // 刚启动
        p.StartTime = Now.AddMinutes(-10);
        var r = Eval(p);
        var lc = r.Axes.First(a => a.Axis == "lifecycle");
        Assert.Equal(AxisVerdict.Unknown, lc.Verdict);
        Assert.False(lc.IsComplete);
    }

    // ======================= 判据集的完整性守卫 =======================

    [Fact]
    public void AllDeclaredSignalIds_HaveAContractTest()
    {
        // 这是本文件的自检：源码里出现的每个信号 ID 都必须在本文件里有对应用例。
        // 新增判据而忘记补测试时，这条会红——这正是 DG 接手"判据无测试"债务的方式。
        var tested = new[]
        {
            "ID-SELF-DESCRIBED-UPDATER", "ID-SELF-DESCRIBED-PROMO", "ID-TEMP-PATH",
            "BH-NO-WINDOW", "BH-IDLE", "BH-NO-AUDIO", "BH-NO-WORK",
            "BH-TRANSIENT-POPUP", "BH-ORPHAN",
            "REL-STARTUP-IDLE", "REL-PARENT-GONE", "REL-PARENT-UPDATER", "REL-ORPHAN-DAEMON",
            "LC-NO-CPU", "LC-LOW-CPU", "LC-MEMORY-GROWTH",
        };

        // 与源码交叉核对：源码里 new JunkSignal("XXX" 的集合必须被完全覆盖
        var src = File.ReadAllText(Path.Combine(
            Directory.GetParent(TestTmp.Dir)!.FullName, "src", "MemPilot.Core", "Services", "JunkEvidenceEngine.cs"));
        var declared = System.Text.RegularExpressions.Regex
            .Matches(src, @"new\s+JunkSignal\(\s*""([A-Z][A-Z0-9\-]+)""")
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        var missing = declared.Except(tested, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0,
            "以下信号 ID 在源码里存在但没有契约测试：\n  " + string.Join("\n  ", missing));
    }
}
