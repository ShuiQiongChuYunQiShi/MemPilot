using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.40.0：**主程序不得被判成垃圾**（真实误伤回归）。
///
/// ## 缺陷现场（2026-12-06 实测）
///
/// 用真实规则集跑合成数据，得到：
///
/// | 进程 | Grade | Score |
/// |---|---|---|
/// | `wps`（WPS 主程序） | **Fail** | 95 |
/// | `wetype`（微信输入法主程序） | **Fail** | 95 |
/// | `lghub`（G HUB 主程序） | **Fail** | 95 |
///
/// 用户实际在用微信输入法——这不是理论风险，是正在发生的误伤。
///
/// ## 根因（两层叠加）
///
/// 1. `V-WPS-CLOUD` 等规则的 pattern 里含家族根名（`^wps$` / `^wetype$` / `^lghub$`），
///    而引擎同时用原始名与**家族名**匹配 → 主程序拿到"更新器/云服务"信号。
/// 2. `V-KINGSOFT-PROMO` 是**厂商级**规则，命中即触发 `vendorStructuralFail`
///    **直接判红、不看分数** → "金山签名 + 后台无窗口" = 必然垃圾。
///
/// ## 修复（本文件守护）
///
/// - 规则里移除家族根名；
/// - `ProcessFamilyMap.IsFlagship` 让主程序不参与家族连带匹配（双保险）；
/// - 厂商级规则降为加分项，不再硬短路。
///
/// **主程序与附属组件的区别是本质的**：附属组件为了自己活着而活着，
/// 主程序是用户主动打开来干活的。把两者混在一条规则里等于把用户正在用的东西当垃圾。
/// </summary>
public class JunkFlagshipProtectionTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>构造一个"最像垃圾"的主程序：无窗口、长期空闲、签名厂商、开机自启。</summary>
    private static ProcessInfo Flagship(string name, string subject)
        => new()
        {
            Pid = 5000,
            Name = name,
            ExecutablePath = $@"C:\Program Files\Vendor\{name}.exe",
            SignatureSubject = subject,
            IsSigned = true,
            SignatureVerified = true,
            HasVisibleWindow = false,          // 后台运行
            IsStartupItem = true,
            StartTime = Now.AddHours(-8),
            Memory = new MemoryMetrics
            {
                TotalCpuTime = TimeSpan.FromMinutes(2),   // 几乎不耗 CPU
                PrivateBytes = 300L * 1024 * 1024,
            },
        };

    private static ProcessBehavior IdleLedger(string name)
        => new()
        {
            Name = name,
            Observations = 100,
            NoWindowObs = 100,
            IdleObs = 95,
            BusyObs = 0,
            AudioObs = 0,
            FirstSeenUtc = Now.AddDays(-3),
            LastSeenUtc = Now,
        };

    private static JunkEvidenceResult Eval(ProcessInfo p)
        => JunkEvidenceEngine.Evaluate(
            p,
            new List<ProcessInfo> { p, new ProcessInfo { Pid = 1, Name = "explorer" } },
            new Dictionary<string, ProcessBehavior> { [p.Name] = IdleLedger(p.Name) },
            JunkRuleSet.BuiltinRules,     // **真实规则集**
            foregroundPid: 1,
            audioPids: new HashSet<int>(),
            nowUtc: Now);

    // ======================= 主程序不得判红 =======================

    [Theory]
    [InlineData("wps", "Kingsoft Office Software Co., Ltd.")]
    [InlineData("wpsoffice", "Kingsoft Office Software Co., Ltd.")]
    [InlineData("wetype", "Tencent Technology (Shenzhen) Company Limited")]
    [InlineData("lghub", "Logitech Inc")]
    public void FlagshipProgram_IsNeverRed(string name, string subject)
    {
        var r = Eval(Flagship(name, subject));

        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Theory]
    [InlineData("wps")]
    [InlineData("wpsoffice")]
    [InlineData("wetype")]
    [InlineData("lghub")]
    public void FlagshipProgram_GetsNoUpdaterRuleSignal(string name)
    {
        // 即使主程序不该判红，也不该拿到"更新器/云服务"的身份信号——
        // 那说明规则模式仍有家族根名。这条比上一条更严格：是根因守卫。
        var r = Eval(Flagship(name, "Kingsoft Office Software Co., Ltd."));

        Assert.DoesNotContain(r.Signals, s => s.Id is "V-WPS-CLOUD" or "V-WETYPE-UPDATE" or "V-LGHUB-UPDATER");
    }

    [Fact]
    public void Wetype_IsRegisteredAsFlagship()
    {
        // 微信输入法是用户日常在用的输入法，必须被识别为"主程序"
        Assert.True(ProcessFamilyMap.IsFlagship("wetype"));
        Assert.True(ProcessFamilyMap.IsFlagship("wetype.exe"));
        Assert.True(ProcessFamilyMap.IsFlagship("WETYPE"));
    }

    [Theory]
    [InlineData("wpsupdate")]
    [InlineData("wpscloudsvr")]
    [InlineData("wetype_update")]
    [InlineData("wetype_server")]
    [InlineData("lghub_updater")]
    public void UpdaterComponents_AreNotFlagship(string name)
    {
        // 附属组件不是主程序——它们该继续被正常评估
        Assert.False(ProcessFamilyMap.IsFlagship(name));
    }

    // ======================= 更新器仍应判红（不能修过头） =======================

    [Theory]
    [InlineData("wpsupdate", "Kingsoft Office Software Co., Ltd.")]
    [InlineData("wetype_update", "Tencent Technology (Shenzhen) Company Limited")]
    [InlineData("lghub_updater", "Logitech Inc")]
    public void UpdaterComponents_CanStillBeRed(string name, string subject)
    {
        // 修复的目标是"主程序不误伤"，不是"什么都判不了"。
        // 真正的更新器（无窗口、空闲、开机自启）仍应能判红。
        var p = Flagship(name, subject);
        p.IsStartupItem = true;
        var r = Eval(p);

        Assert.Equal(AxisVerdict.Fail, r.Grade);
        Assert.True(r.Score >= JunkEvidenceEngine.RedThreshold);
    }

    // ======================= 厂商级规则不再硬短路 =======================

    [Fact]
    public void VendorRule_IsAdditiveOnly_NotStructuralFail()
    {
        // 一个金山签名、但**没有任何其它垃圾特征**的进程：
        // 旧实现会因 vendorStructuralFail 直接判红；现在只加分不判红。
        var p = new ProcessInfo
        {
            Pid = 6000,
            Name = "kingsoft-something-neutral",
            ExecutablePath = @"C:\Program Files\Kingsoft\helper.exe",
            SignatureSubject = "Kingsoft Office Software Co., Ltd.",
            IsSigned = true,
            SignatureVerified = true,
            StartTime = Now.AddHours(-1),                  // 刚启动，生命周期轴 Unknown
            Memory = new MemoryMetrics { TotalCpuTime = TimeSpan.FromMinutes(30) },
        };
        var r = JunkEvidenceEngine.Evaluate(
            p, new List<ProcessInfo> { p },
            new Dictionary<string, ProcessBehavior>(),      // 无行为账本 → 行为轴 Unknown
            JunkRuleSet.BuiltinRules, 0, new HashSet<int>(), Now);

        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Fact]
    public void SelfDescribedUpdater_Alone_IsNotStrongIdentity()
    {
        // "它说自己是更新器"是声明，不是独立验证的事实。
        // 不能单靠它满足 hasStrongIdentity。
        var p = new ProcessInfo
        {
            Pid = 7000,
            Name = "neutralapp",
            ExecutablePath = @"C:\Program Files\Vendor\neutralapp.exe",
            FileDescription = "Vendor Updater Helper",    // 自述为更新器
            StartTime = Now.AddHours(-8),
            Memory = new MemoryMetrics { TotalCpuTime = TimeSpan.FromMinutes(1) },
        };
        var b = new Dictionary<string, ProcessBehavior> { ["neutralapp"] = IdleLedger("neutralapp") };
        var r = JunkEvidenceEngine.Evaluate(
            p, new List<ProcessInfo> { p }, b,
            JunkRuleSet.BuiltinRules, 0, new HashSet<int>(), Now);

        // 只有自述 + 行为 + 生命周期，没有结构性身份 → 不判红
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    // ================= v0.43.0：输入法引擎不是更新器 =================

    [Theory]
    [InlineData("wetype_server")]      // 输入法引擎
    [InlineData("wetype_renderer")]    // 候选窗渲染器
    [InlineData("wetype_service")]     // 管理服务
    public void ImeEngine_DoesNotMatchUpdaterRule(string name)
    {
        // 缺陷现场（2026-12-07）：V-WETYPE-UPDATE 的 pattern 是
        // `^(wetype_update|wetype_server|wetype_renderer)$`——
        // 把**输入法引擎**和**候选窗渲染器**当成"更新器"一起判垃圾。
        //
        // 它们是打字路径的核心组件，不是"宿主退出后仍驻留的更新器"。
        // 一旦它们拿到身份信号，ThirdPartyApp 类别又能通过 JunkSafetyFilter，
        // 就会进入垃圾建议通道——用户看到的建议是"结束你的输入法"。
        var r = Eval(Flagship(name, "Tencent Technology (Shenzhen) Company Limited"));

        Assert.DoesNotContain(r.Signals, s => s.Id == "V-WETYPE-UPDATE");
    }

    [Fact]
    public void BuiltinUpdaterRule_OnlyMatchesUpdater()
    {
        // 源码守卫（根因层）：直接读规则的 pattern。
        // 上一条测的是"这三个名字不会拿到信号"，这条测的是"规则本身没写错"——
        // 两者互补：如果将来有人给规则加回别的名字，两条都会红。
        var rule = JunkRuleSet.BuiltinRules.First(r => r.Id == "V-WETYPE-UPDATE");

        Assert.Equal(@"^(wetype_update)$", rule.Pattern);
        Assert.DoesNotContain("wetype_server", rule.Pattern);
        Assert.DoesNotContain("wetype_renderer", rule.Pattern);
        Assert.DoesNotContain("wetype_service", rule.Pattern);
    }

    [Fact]
    public void UpdaterStillMatchesItsOwnRule()
    {
        // 收窄不能收过头：更新器本身必须还能拿到这条规则的身份信号。
        var r = Eval(Flagship("wetype_update", "Tencent Technology (Shenzhen) Company Limited"));

        Assert.Contains(r.Signals, s => s.Id == "V-WETYPE-UPDATE");
    }
}
