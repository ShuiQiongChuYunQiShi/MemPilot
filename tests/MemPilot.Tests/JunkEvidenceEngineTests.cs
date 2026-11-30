using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 垃圾证据引擎（v0.28.0）。移植自 download-guard 的判定范式，
/// 重点是**负例**：数据不足不能判清白、硬性反证不能判红、受保护永不红。
/// </summary>
public class JunkEvidenceEngineTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly IReadOnlyList<JunkRule> Rules = JunkRuleSet.BuiltinRules;

    private static ProcessInfo Proc(
        string name,
        string path = @"C:\Program Files\Vendor\app.exe",
        string desc = "",
        string product = "",
        string subject = "Vendor Corp",
        bool signed = true,
        bool hasWindow = false,
        bool audio = false,
        int parentPid = 0,
        bool startup = false,
        bool scheduledTask = false,
        double uptimeHours = 5,
        double cpuTotalHours = 0.001,
        long growthMb = 0,
        int pid = 1000)
        => new()
        {
            Pid = pid,
            Name = name,
            ExecutablePath = path,
            FileDescription = desc,
            ProductName = product,
            SignatureSubject = subject,
            IsSigned = signed,
            SignatureVerified = signed,
            HasVisibleWindow = hasWindow,
            AudioActive = audio,
            ParentPid = parentPid,
            IsStartupItem = startup,
            IsScheduledTask = scheduledTask,
            StartTime = Now.AddHours(-uptimeHours).ToLocalTime(),
            Memory = new MemoryMetrics
            {
                TotalCpuTime = TimeSpan.FromHours(cpuTotalHours),
                PrivateBytes = 200L * 1024 * 1024,
            },
            MemoryGrowthBytes = growthMb * 1024 * 1024,
        };

    private static ProcessBehavior Beh(
        string name,
        int observations = 100,
        double noWindowRatio = 1.0,
        double idleRatio = 0.95,
        int audioObs = 0,
        int transient = 0,
        int orphan = 0,
        double busyRatio = 0.0)
        => new()
        {
            Name = name,
            Observations = observations,
            NoWindowObs = (int)(observations * noWindowRatio),
            IdleObs = (int)(observations * idleRatio),
            AudioObs = audioObs,
            TransientWindowObs = transient,
            OrphanObs = orphan,
            BusyObs = (int)(observations * busyRatio),
        };

    private static JunkEvidenceResult Eval(
        ProcessInfo p,
        ProcessBehavior? behavior = null,
        IReadOnlyList<ProcessInfo>? procs = null,
        int foregroundPid = 0,
        IReadOnlySet<int>? audioPids = null)
    {
        var list = procs ?? new List<ProcessInfo> { p };
        var dict = new Dictionary<string, ProcessBehavior>(StringComparer.OrdinalIgnoreCase);
        if (behavior != null) dict[behavior.Name] = behavior;
        return JunkEvidenceEngine.Evaluate(p, list, dict, Rules, foregroundPid,
            audioPids ?? new HashSet<int>(), Now);
    }

    // ---------------- 完备性守卫：数据不足 ≠ 清白 ----------------

    [Fact]
    public void NoBehaviorData_BehaviorAxisIsUnknown_NotPass()
    {
        var r = Eval(Proc("someapp"));
        var behavior = r.Axes.Single(a => a.Axis == "behavior");
        Assert.Equal(AxisVerdict.Unknown, behavior.Verdict);
        Assert.False(behavior.IsComplete, "无观测数据时行为轴必须标记为不完备");
        Assert.Contains("behavior", r.UnknownAxes);
    }

    [Fact]
    public void InsufficientObservations_IsUnknown_NotPass()
    {
        // 只有 5 次观测（阈值 20）——不能因此认为它没问题
        var r = Eval(Proc("someapp"), Beh("someapp", observations: 5));
        var behavior = r.Axes.Single(a => a.Axis == "behavior");
        Assert.Equal(AxisVerdict.Unknown, behavior.Verdict);
        Assert.Contains("观测不足", behavior.Detail);
    }

    [Fact]
    public void ShortUptime_LifecycleIsUnknown()
    {
        var r = Eval(Proc("someapp", uptimeHours: 0.2), Beh("someapp"));
        var lifecycle = r.Axes.Single(a => a.Axis == "lifecycle");
        Assert.Equal(AxisVerdict.Unknown, lifecycle.Verdict);
        Assert.False(lifecycle.IsComplete);
    }

    [Fact]
    public void UnknownAxes_AreExplainedInBasis()
    {
        var r = Eval(Proc("someapp"));
        Assert.Contains("数据不足", r.Basis);
    }

    // ---------------- 硬性反证：绝不可能判垃圾 ----------------

    [Fact]
    public void ForegroundProcess_NeverRed()
    {
        var p = Proc("wpsupdate", pid: 42);
        var r = Eval(p, Beh("wpsupdate"), foregroundPid: 42);
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
        Assert.Equal(AxisVerdict.Pass, r.Axes.Single(a => a.Axis == "behavior").Verdict);
    }

    [Fact]
    public void AudioProcess_NeverRed()
    {
        var p = Proc("wpsupdate", audio: true, pid: 43);
        var r = Eval(p, Beh("wpsupdate"));
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
        Assert.Equal(AxisVerdict.Pass, r.Axes.Single(a => a.Axis == "behavior").Verdict);
    }

    [Fact]
    public void VisibleWindow_NeverRed()
    {
        var p = Proc("wpsupdate", hasWindow: true);
        var r = Eval(p, Beh("wpsupdate"));
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
        Assert.Equal(AxisVerdict.Pass, r.Axes.Single(a => a.Axis == "behavior").Verdict);
    }

    // ---------------- 正向：证据充分时能识别 ----------------

    [Fact]
    public void KnownUpdater_WithStrongBehavior_IsRed()
    {
        // WPS 更新器：签名厂商 + 无窗口 100% + 空闲 95% + 零 CPU + 启动项
        var p = Proc("wpsupdate", desc: "WPS Update", subject: "Kingsoft Office Software",
            startup: true, uptimeHours: 8);
        var r = Eval(p, Beh("wpsupdate", transient: 5),
            procs: new List<ProcessInfo> { p, Proc("explorer", pid: 1) });
        Assert.Equal(AxisVerdict.Fail, r.Grade);
        Assert.True(r.Score >= JunkEvidenceEngine.RedThreshold, $"分数应达红级，实际 {r.Score}");
        Assert.Contains(r.Signals, s => s.Id.StartsWith("V-"));
        Assert.Contains(r.Signals, s => s.Id == "BH-NO-WINDOW");
    }

    [Fact]
    public void BehaviorOnly_WithoutIdentity_StaysBelowRed()
    {
        // 只有行为证据、身份无信号：不能只凭"无窗口"就判红
        var p = Proc("unknownapp", subject: "", signed: false, path: "");
        var r = Eval(p, Beh("unknownapp", transient: 10));
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Fact]
    public void SingleAxisFail_IsNotEnoughForRed()
    {
        // 同源信号取 max、不叠加：一个轴再强也不能单独判红
        var p = Proc("someapp", desc: "", subject: "Unknown Vendor");
        var r = Eval(p, Beh("someapp", noWindowRatio: 1.0, idleRatio: 1.0,
            transient: 20, orphan: 20, audioObs: 0));
        int failAxes = r.Axes.Count(a => a.Verdict == AxisVerdict.Fail);
        if (failAxes < 2) Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Fact]
    public void ExplorerParent_RelationAxisPasses()
    {
        var parent = Proc("explorer", pid: 1);
        var child = Proc("myapp", parentPid: 1);
        var r = Eval(child, Beh("myapp"), procs: new List<ProcessInfo> { parent, child });
        Assert.Equal(AxisVerdict.Pass, r.Axes.Single(a => a.Axis == "relation").Verdict);
    }

    [Fact]
    public void ServiceHostParent_RelationAxisPasses()
    {
        var parent = Proc("services", pid: 4);
        var child = Proc("svcapp", parentPid: 4);
        var r = Eval(child, Beh("svcapp"), procs: new List<ProcessInfo> { parent, child });
        Assert.Equal(AxisVerdict.Pass, r.Axes.Single(a => a.Axis == "relation").Verdict);
    }

    [Fact]
    public void PromoDescription_RaisesIdentitySignal()
    {
        var p = Proc("helper", desc: "推广服务", subject: "Some Vendor");
        var r = Eval(p, Beh("helper"));
        Assert.Contains(r.Signals, s => s.Id == "ID-SELF-DESCRIBED-PROMO");
    }

    [Fact]
    public void WindowlessButBusy_IsNotJunk()
    {
        // 真实数据回放暴露的误判：python / llama-server / git / node 100% 无窗口，
        // 但它们在编译、推理、跑服务。无窗口只说明"没有界面"，不说明"没在干活"。
        var p = Proc("python");
        var r = Eval(p, Beh("python", noWindowRatio: 1.0, idleRatio: 0.2, busyRatio: 0.8));
        var behavior = r.Axes.Single(a => a.Axis == "behavior");
        Assert.Equal(AxisVerdict.Pass, behavior.Verdict);
        Assert.Contains("在干活", behavior.Detail);
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Fact]
    public void WindowlessAndIdle_IsJunkEvidence()
    {
        // 真正的垃圾画像：无窗口 + 从不干活 + 空闲
        var p = Proc("wpsupdate", desc: "WPS Update", subject: "Kingsoft Office Software",
            startup: true, uptimeHours: 8);
        var r = Eval(p, Beh("wpsupdate", busyRatio: 0.0, transient: 3));
        var behavior = r.Axes.Single(a => a.Axis == "behavior");
        Assert.Equal(AxisVerdict.Fail, behavior.Verdict);
        Assert.Contains(r.Signals, s => s.Id == "BH-NO-WORK");
    }

    [Fact]
    public void Score_IsGroupedMax_NotSummed()
    {
        // 同一轴三条信号：只取最大值，不叠加
        var signals = new List<JunkSignal>
        {
            new("A1", "behavior", EvidenceTier.A, 35, ""),
            new("A2", "behavior", EvidenceTier.A, 30, ""),
            new("A3", "behavior", EvidenceTier.A, 25, ""),
            new("B1", "identity", EvidenceTier.B, 40, ""),
        };
        Assert.Equal(75, JunkEvidenceEngine.Score(signals));   // max(35,30,25)=35 + 40
    }

    [Fact]
    public void Score_CapsAt100()
    {
        var signals = new List<JunkSignal>
        {
            new("A", "behavior", EvidenceTier.A, 80, ""),
            new("B", "identity", EvidenceTier.A, 80, ""),
            new("C", "relation", EvidenceTier.A, 80, ""),
        };
        Assert.Equal(100, JunkEvidenceEngine.Score(signals));
    }
}
