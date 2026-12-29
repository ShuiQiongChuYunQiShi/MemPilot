using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.31.0 垃圾识别对标 download-guard 的测试。
///
/// 三条要验证的纪律：
/// 1. **证据引擎真的参与决策**（此前是死代码：3886 条建议 100% 来自内置名单）
/// 2. **启动项本身不是垃圾证据**（需组合判据）
/// 3. **已验证正常后台硬判绿**，不被反复评估
/// </summary>
public class JunkRecognitionV031Tests
{
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime DayStart = new(2026, 12, 2, 16, 0, 0, DateTimeKind.Utc); // 本地今天 00:00

    // ---------------- ProcessFamilyMap ----------------

    [Theory]
    [InlineData("wpscloudsvr", "wps")]
    [InlineData("wpscenter", "wps")]
    [InlineData("wpsupdate", "wps")]
    [InlineData("wpscloudsvr.exe", "wps")]
    [InlineData("WPSUpdate", "wps")]              // 大小写
    [InlineData("wetype_server", "wetype")]
    [InlineData("lghub_updater", "lghub")]
    [InlineData("AlibabaProtect", "alibaba-protect")]
    public void FamilyOf_MapsKnownVariants(string name, string expected)
        => Assert.Equal(expected, ProcessFamilyMap.FamilyOf(name));

    [Theory]
    [InlineData("wpswiz")]      // 另一款金山产品，不得并入 wps 家族
    [InlineData("notepad")]
    [InlineData("python")]
    [InlineData("wpsoffice2")]
    public void FamilyOf_DoesNotOverMerge(string name)
        => Assert.Equal(ProcessFamilyMap.Normalize(name), ProcessFamilyMap.FamilyOf(name));

    [Fact]
    public void FamilyOf_EmptyInput_ReturnsEmpty()
    {
        Assert.Equal("", ProcessFamilyMap.FamilyOf(""));
        Assert.Equal("", ProcessFamilyMap.FamilyOf(null));
    }

    [Fact]
    public void FamilyOf_StripsCopySuffix()
        => Assert.Equal("wps", ProcessFamilyMap.FamilyOf("wpscloudsvr (1).exe"));

    // ---------------- VerifiedProcessWhitelist ----------------

    [Theory]
    [InlineData("svchost")]
    [InlineData("lsass")]
    [InlineData("explorer")]
    [InlineData("TiWorker")]
    [InlineData("MsMpEng")]
    [InlineData("nvcontainer")]
    [InlineData("RtkAudUService64")]
    public void VerifiedWhitelist_RecognizesSystemAndDriverComponents(string name)
        => Assert.True(VerifiedProcessWhitelist.IsVerified(name, Now));

    [Theory]
    [InlineData("wpscloudsvr")]     // 第三方，不该在系统白名单
    [InlineData("alibabaprotect")]
    [InlineData("python")]
    public void VerifiedWhitelist_DoesNotCoverThirdParty(string name)
        => Assert.False(VerifiedProcessWhitelist.IsVerified(name, Now));

    [Fact]
    public void VerifiedWhitelist_StaleEntry_NoLongerProtects()
    {
        // 复核到期后条目自动失效，回到普通判定
        var farFuture = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(VerifiedProcessWhitelist.IsVerified("svchost", farFuture));
    }

    [Fact]
    public void VerifiedWhitelist_AllEntriesHaveReviewDue()
        => Assert.All(VerifiedProcessWhitelist.All, e => Assert.False(string.IsNullOrWhiteSpace(e.ReviewDue)));

    // ---------------- 硬判绿短路 ----------------

    [Fact]
    public void Evaluate_VerifiedProcess_GetsPassWithoutAxisWork()
    {
        var p = MakeProc("svchost", @"C:\Windows\System32\svchost.exe", isService: false);
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, NoBehaviors(), JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);

        Assert.Equal(AxisVerdict.Pass, r.Grade);
        Assert.Equal(0, r.Score);
        Assert.Contains("已验证正常后台", r.Basis);
    }

    [Fact]
    public void Evaluate_VerifiedProcess_NotAffectedBySignedVendorRule()
    {
        // 即使签名主体命中规则，白名单优先（顺序：硬性反证 → 硬判绿 → 硬判红）
        var p = MakeProc("svchost", @"C:\Windows\System32\svchost.exe");
        p.IsSigned = true;
        p.SignatureVerified = true;
        p.SignatureSubject = "kingsoft office";     // 人为制造冲突
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, NoBehaviors(), JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);
        Assert.Equal(AxisVerdict.Pass, r.Grade);
    }

    // ---------------- 硬判红（结构判据） ----------------

    [Fact]
    public void Evaluate_KnownBundleVendorSignature_AloneIsNotRed()
    {
        // v0.40.0 语义变更：厂商级规则**不再硬短路判红**。
        //
        // 旧行为（v0.31.0，学 DG 的 R-a）：签名主体命中"以捆绑推广著称的厂商"
        // → 直接 Fail，不看分数。测试原本断言的正是这个。
        //
        // 为什么改：进程域里这些是**正常厂商**（金山/腾讯/罗技），它们的**主程序**
        // 是用户要用的东西。2026-12-06 实测 WPS 主程序、微信输入法主程序、
        // G HUB 主程序全部 Score=95/Fail——用户在用微信输入法，这是真实误伤。
        //
        // 现在厂商级规则只作加分项（30 分），判红仍需"分数达标 + ≥2 条独立轴 Fail
        // + 该进程自己的结构性身份证据"。
        var p = MakeProc("somecomponent", @"C:\Program Files\Foo\somecomponent.exe");
        p.IsSigned = true;
        p.SignatureVerified = true;
        p.SignatureSubject = "Beijing Kingsoft Office Software Co., Ltd.";
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, NoBehaviors(), JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);

        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
        // 但厂商信号仍应被采集到（它是加分项，不是被删掉）
        Assert.Contains(r.Signals, s => s.Id == "V-KINGSOFT-PROMO");
    }

    [Fact]
    public void Evaluate_VendorRuleWithoutSignature_DoesNotHardFail()
    {
        // 没有签名主体 = 不知道它是谁，谈不上"身份矛盾"
        var p = MakeProc("somecomponent", @"C:\Program Files\Foo\somecomponent.exe");
        p.IsSigned = false;
        p.SignatureVerified = false;
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, NoBehaviors(), JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    // ---------------- 启动项组合判据 ----------------

    [Fact]
    public void StartupItem_AloneIsNotJunkEvidence()
    {
        // 启动项 + 今天用过 → 不产生任何关系信号
        var p = MakeProc("normalapp", @"C:\Program Files\Normal\app.exe");
        p.IsStartupItem = true;
        var behaviors = new Dictionary<string, ProcessBehavior>
        {
            ["normalapp"] = new() { Name = "normalapp", LastActiveUtc = Now.AddHours(-2), Observations = 100 }
        };
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, behaviors, JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);
        Assert.DoesNotContain(r.Signals, s => s.Id == "REL-STARTUP-IDLE");
    }

    [Fact]
    public void StartupItem_PlusNoActivity_IsEvidence()
    {
        var p = MakeProc("updaterhelper", @"C:\Program Files\Foo\updaterhelper.exe");
        p.IsStartupItem = true;
        var behaviors = new Dictionary<string, ProcessBehavior>
        {
            // LastActiveUtc 在昨天之前 → 今天零交互
            ["updaterhelper"] = new() { Name = "updaterhelper", LastActiveUtc = DayStart.AddDays(-1), Observations = 100 }
        };
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, behaviors, JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);
        Assert.Contains(r.Signals, s => s.Id == "REL-STARTUP-IDLE");
    }

    [Fact]
    public void StartupItem_WithoutBehaviorLedger_DoesNotProduceSignal()
    {
        // 缺账本 = 数据不足，不能把"没观测过"当垃圾证据
        var p = MakeProc("mystery", @"C:\Program Files\Foo\mystery.exe");
        p.IsStartupItem = true;
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, NoBehaviors(), JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);
        Assert.DoesNotContain(r.Signals, s => s.Id == "REL-STARTUP-IDLE");
    }

    // ---------------- 证据通道参与建议 ----------------

    [Fact]
    public void Recommend_EvidenceChannel_CanAddCandidatesBeyondBuiltinList()
    {
        // 造一个"不在旧 Bloatware 名单、但证据判红"的进程。
        //
        // v0.40.0：原来靠"厂商签名硬红"达成，现在厂商级规则只加分不判红，
        // 所以改用**名字规则 + 行为 + 生命周期**——这才是证据通道该发现的形态。
        var p = MakeProc("wpsupdate", @"C:\Program Files\Foo\wpsupdate.exe");
        p.IsSigned = true;
        p.SignatureVerified = true;
        p.SignatureSubject = "Beijing Kingsoft Office Software Co., Ltd.";
        p.Category = ProcessCategory.ThirdPartyApp;   // 不是 Bloatware
        p.StartTime = DateTime.Now.AddHours(-5);

        // 行为账本：无窗口 / 空闲 / 从不干活 —— 更新器的典型画像
        var behaviors = new Dictionary<string, ProcessBehavior>
        {
            ["wpsupdate"] = new()
            {
                Name = "wpsupdate",
                Observations = 100,
                NoWindowObs = 100,
                IdleObs = 95,
                BusyObs = 0,
                AudioObs = 0,
                FirstSeenUtc = DateTime.UtcNow.AddDays(-3),
                LastSeenUtc = DateTime.UtcNow,
            },
        };

        var procs = new List<ProcessInfo> { p };
        var advice = JunkAdvisor.Recommend(
            procs, behaviors, foregroundPid: 0, audioPids: new HashSet<int>(),
            whitelist: Array.Empty<string>(), minAgeSeconds: 120,
            adviceStore: null, nowUtc: DateTime.UtcNow,
            markedCleanable: null, rules: JunkRuleSet.BuiltinRules);

        Assert.NotNull(advice);
        Assert.Contains(advice!.Candidates, c => c.Name == "wpsupdate");
        Assert.True(advice.EvidenceCount > 0);
        Assert.Contains("证据判定", advice.Reason);
    }

    [Fact]
    public void Recommend_WithoutRules_EvidenceChannelInactive()
    {
        var p = MakeProc("wpshelper", @"C:\Program Files\Foo\wpshelper.exe");
        p.IsSigned = true;
        p.SignatureVerified = true;
        p.SignatureSubject = "Beijing Kingsoft Office Software Co., Ltd.";
        p.Category = ProcessCategory.ThirdPartyApp;
        p.StartTime = DateTime.Now.AddHours(-5);

        var advice = JunkAdvisor.Recommend(
            new List<ProcessInfo> { p }, NoBehaviors(), 0, new HashSet<int>(),
            Array.Empty<string>(), 120, null, DateTime.UtcNow,
            markedCleanable: null, rules: null);   // 不传规则

        Assert.Null(advice);   // 确定性通道也没有候选
    }

    [Fact]
    public void Recommend_EvidenceChannel_StillRespectsForeground()
    {
        var p = MakeProc("wpshelper", @"C:\Program Files\Foo\wpshelper.exe");
        p.IsSigned = true;
        p.SignatureVerified = true;
        p.SignatureSubject = "Beijing Kingsoft Office Software Co., Ltd.";
        p.Category = ProcessCategory.ThirdPartyApp;
        p.StartTime = DateTime.Now.AddHours(-5);

        var advice = JunkAdvisor.Recommend(
            new List<ProcessInfo> { p }, NoBehaviors(), foregroundPid: p.Pid, audioPids: new HashSet<int>(),
            Array.Empty<string>(), 120, null, DateTime.UtcNow,
            markedCleanable: null, rules: JunkRuleSet.BuiltinRules);

        Assert.Null(advice);   // 前台进程永不被建议
    }

    // ---------------- PathFragment 规则（此前是死枚举） ----------------

    [Fact]
    public void PathFragmentRule_IsHonored()
    {
        var rule = new JunkRule
        {
            Id = "T-PATH", Kind = JunkRuleKind.PathFragment,
            Pattern = @"\Temp\Promo\", Weight = 30, Tier = EvidenceTier.C,
            VerifiedOn = "2026-12-03", ReviewDue = "2099-01-01",
        };
        var p = MakeProc("promohost", @"C:\Users\me\AppData\Local\Temp\Promo\promohost.exe");
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, NoBehaviors(), new[] { rule }, 0, NoAudio(), Now, DayStart);
        Assert.Contains(r.Signals, s => s.Id == "T-PATH");
    }

    // ---------------- BestTier 方向 ----------------

    [Fact]
    public void BestTier_ReturnsStrongestNotWeakest()
    {
        var r = new JunkEvidenceResult(60, AxisVerdict.Fail,
            new[]
            {
                new JunkSignal("a", "identity", EvidenceTier.A, 40, ""),
                new JunkSignal("b", "behavior", EvidenceTier.C, 20, ""),
            },
            Array.Empty<JunkAxis>(), "");
        Assert.Equal(EvidenceTier.A, r.BestTier);   // 旧实现会返回 C
    }

    // ---------------- 签名验证 GUID（v0.31.0 最重要的一处修复） ----------------

    [Fact]
    public void TrustVerifier_UsesGenericVerifyPolicy_NotDriverPolicy()
    {
        // 故障（自签名验证上线起就存在，直到 2026-12-03 才发现）：
        // 代码用的是 00C563FB-7BA5-4AD6-B3C7-C737F60ABC5D（DRIVER_ACTION_VERIFY，
        // 驱动验证策略），不是 WINTRUST_ACTION_GENERIC_VERIFY_V2。
        // 用驱动策略验用户态 exe，对**所有**文件返回 0x800B0109 CERT_E_UNTRUSTEDROOT——
        // 连 svchost.exe 都如此（同一文件 PowerShell Get-AuthenticodeSignature 报 Valid）。
        //
        // 后果：SignatureVerified 恒为 false、SignatureSubject 恒为空，
        // JunkEvidenceEngine 的 identity 轴 100% Unknown，四轴证据永远判不了红。
        // 修复后实测：40 个真实进程里 0 → 29 个能读到签名。
        var src = File.ReadAllText(Path.Combine(
            TestTmp.RepoRoot,
            "src", "MemPilot.Core", "Services", "TrustVerifier.cs"));
        Assert.Contains("00AAC56B-CD44-11D0-8CC2-00C04FC295EE", src, StringComparison.OrdinalIgnoreCase);
        // 旧 GUID 不得出现在代码里（注释里提到它是可以的，所以只查 Guid 构造）
        Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex(
            @"new\(""00C563FB", System.Text.RegularExpressions.RegexOptions.IgnoreCase), src);
    }

    [EnvironmentFact("svchost")]
    public void TrustVerifier_VerifiesRealSystemBinary()
    {
        // 行为测试：系统自带、必然有 Microsoft 签名的二进制必须验得过。
        // 这条测试会随环境变化（极少数精简系统可能没有），失败时先看是不是环境问题。
        var svchost = Path.Combine(Environment.SystemDirectory, "svchost.exe");
        if (!File.Exists(svchost)) TestSkip.Because("svchost.exe not found under SystemDirectory");
        var (verified, subject, _, status, note) = new TrustVerifier().VerifyDetailed(svchost);
        Assert.True(verified, $"svchost.exe 应验签通过；status=0x{status:X8} note={note}");
        Assert.Contains("Microsoft", subject, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- 判红需要身份证据（防误报） ----------------

    [Fact]
    public void BehaviourAndLifecycleAlone_DoNotMakeRed_EvenWithSignature()
    {
        // 真实数据校准的产物（2026-12-03）：一个无窗口、空闲、常驻、**有签名**的进程
        // （tailscaled / wharf / chrome 都是这个画像）不能仅凭"行为+生命周期"判红。
        // 行为轴的"没在干活"和生命周期轴的"驻留很久"是**同一件事**，
        // 必须有身份证据把它们串起来（它自称/签名指向"我是推广组件"）。
        var p = MakeProc("tailscaled", @"C:\Program Files\Tailscale\tailscaled.exe");
        p.IsSigned = true;
        p.SignatureVerified = true;
        p.SignatureSubject = "CN=Tailscale Inc.";
        var behaviors = new Dictionary<string, ProcessBehavior>
        {
            ["tailscaled"] = new()
            {
                Name = "tailscaled", Observations = 200, NoWindowObs = 200,
                IdleObs = 200, BusyObs = 0, AudioObs = 0, LastActiveUtc = DayStart.AddDays(-3),
            }
        };
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, behaviors, JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    // ---------------- 判红需要强证据（Tier A/B） ----------------

    [Fact]
    public void WeakNamingSignal_AloneCannotReachRed()
    {
        // 真实误报（2026-12-03 真机验证）：DefenderSessionHelper 被判红 90 分，
        // 靠的是 N-SERVICE-HELPER（名字含 "helper"，Tier C 推断）
        // + ID-SELF-DESCRIBED-UPDATER + 行为轴。它是 Windows Defender 的组件。
        //
        // 修复：① 从 UpdaterKeywords 里删掉 helper/assistant/助手/守护/维护
        //       （这些词是中性，几乎所有正经软件都有 *Helper.exe）
        //       ② N-SERVICE-HELPER 权重 15 → 10，标注"不可单独支撑判红"
        //       ③ 判红要求至少一条 Tier A/B 的身份信号
        var p = MakeProc("DefenderSessionHelper", @"C:\ProgramData\Microsoft\Windows Defender\Platform\DefenderSessionHelper.exe");
        p.IsSigned = true;
        p.SignatureVerified = true;
        p.SignatureSubject = "CN=Microsoft Windows";
        p.FileDescription = "Microsoft Defender Session Helper";
        p.StartTime = DateTime.Now.AddHours(-30);
        var behaviors = new Dictionary<string, ProcessBehavior>
        {
            ["DefenderSessionHelper"] = new()
            {
                Name = "DefenderSessionHelper", Observations = 3595, NoWindowObs = 3595,
                IdleObs = 3541, BusyObs = 0, AudioObs = 0, LastActiveUtc = DayStart.AddDays(-30),
            }
        };
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, behaviors, JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);
        Assert.NotEqual(AxisVerdict.Fail, r.Grade);
    }

    [Fact]
    public void StrongVendorEvidence_StillReachesRed()
    {
        // 反向：有 Tier A 厂商规则的进程必须仍能判红（不能因为收紧而全灭）
        var p = MakeProc("AlibabaProtect", @"C:\Program Files (x86)\Alibaba\AlibabaProtect\AlibabaProtect.exe");
        p.IsSigned = true;
        p.SignatureVerified = true;
        p.SignatureSubject = "CN=Alibaba (China) Technology Co., Ltd.";
        p.StartTime = DateTime.Now.AddHours(-30);
        var behaviors = new Dictionary<string, ProcessBehavior>
        {
            ["AlibabaProtect"] = new()
            {
                Name = "AlibabaProtect", Observations = 300, NoWindowObs = 300,
                IdleObs = 290, BusyObs = 0, AudioObs = 0, LastActiveUtc = DayStart.AddDays(-30),
            }
        };
        var r = JunkEvidenceEngine.Evaluate(p, new[] { p }, behaviors, JunkRuleSet.BuiltinRules, 0, NoAudio(), Now, DayStart);
        Assert.Equal(AxisVerdict.Fail, r.Grade);
    }

    // ---------------- 辅助 ----------------

    private static ProcessInfo MakeProc(string name, string path, bool isService = false) => new()
    {
        Pid = 1234,
        Name = name,
        ExecutablePath = path,
        IsService = isService,
        StartTime = DateTime.Now.AddHours(-3),
        Memory = new MemoryMetrics { TotalCpuTime = TimeSpan.FromSeconds(1) },
    };

    private static IReadOnlyDictionary<string, ProcessBehavior> NoBehaviors()
        => new Dictionary<string, ProcessBehavior>();

    private static HashSet<int> NoAudio() => new();
}
