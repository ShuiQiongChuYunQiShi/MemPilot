using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.40.2（P0）：**保护是特权，必须有可信证据**。
///
/// ## 已实测的冒充链
/// 往一个 exe 里塞自签名证书、Subject 写 <c>CN=Norton</c>，放进临时目录：
/// <code>
/// C:\Users\...\Temp\evil\evil.exe  Subject="CN=Norton"  Verified=false
///   → Category=SecuritySoftware, IsProtected=true
/// </code>
/// 后果是**永久免疫** L1/L2/L3/L4 全部处置路径，UI 显示为「受保护（系统强制）」，
/// 用户连移除按钮都没有。
///
/// ## 根因（不是漏了一个 if）
/// 同一个 <c>SignatureSubject</c> 字段，两侧标准不一致：
/// <list type="table">
/// <item><term>处置侧</term><description>PublisherRules 要求 <c>SignatureVerified</c>（严）</description></item>
/// <item><term>保护侧</term><description>只做 <c>Subject.Contains("norton")</c>（松）</description></item>
/// </list>
/// 而 TrustVerifier 在**链验证失败时也会填 Subject**（为让垃圾证据引擎的身份轴能工作），
/// 所以 Subject 只证明"文件带签名"，不证明"签名可信"。
///
/// ## 修复的两个半边（缺一不可）
/// <list type="number">
/// <item>保护：只有 <c>SignatureVerified</c> 才 <c>Grant</c>。</item>
/// <item>分类：未验证时**同时降级 Category**——DisposalGuard 对 SecuritySoftware 是硬拒绝，
///       只去掉 IsProtected 而保留分类，冒充者依然免疫。</item>
/// </list>
/// </summary>
public class ProtectionEvidenceTests : IDisposable
{
    private readonly string _dir;
    private readonly ClassificationEngine _engine;
    private readonly FeedbackStore _feedback;

    public ProtectionEvidenceTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-protection-" + Guid.NewGuid().ToString("N"));
        _feedback = new FeedbackStore(_dir);
        _engine = new ClassificationEngine(_feedback);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo P(string name, string path, bool verified = false, string subject = "")
        => new()
        {
            Pid = 4000,
            Name = name,
            ExecutablePath = path,
            SignatureVerified = verified,
            SignatureSubject = subject,
        };

    private void Classify(ProcessInfo p) => _engine.Classify(p, new(), new HashSet<string>());

    // ================= 依据 x 证据 的完整矩阵 =================

    [Theory]
    // 本身就是硬证据的依据：签名不影响
    [InlineData(ProtectionBasis.UserProtectedName, false, true)]
    [InlineData(ProtectionBasis.ServiceDriver, false, true)]
    [InlineData(ProtectionBasis.SystemCriticalName, false, true)]
    [InlineData(ProtectionBasis.SystemShellSigned, false, true)]
    [InlineData(ProtectionBasis.AntiCheat, false, true)]
    [InlineData(ProtectionBasis.DriverPath, false, true)]
    [InlineData(ProtectionBasis.UserMarkedSystem, false, true)]
    // 需要签名验证的依据
    [InlineData(ProtectionBasis.SecuritySoftwareVerified, false, false)]
    [InlineData(ProtectionBasis.SecuritySoftwareVerified, true, true)]
    [InlineData(ProtectionBasis.SystemPathMicrosoftSigned, false, false)]
    [InlineData(ProtectionBasis.SystemPathMicrosoftSigned, true, true)]
    // 未授予
    [InlineData(ProtectionBasis.None, false, false)]
    public void IsSufficient_Matrix(ProtectionBasis basis, bool verified, bool expected)
    {
        // 枚举每新增一个值都必须在这张表里有明确期望，否则"默认 true"会悄悄放行。
        var p = P("x", @"C:\Windows\System32\x.exe", verified,
            verified ? "CN=Microsoft Corporation" : "");
        Assert.Equal(expected, ProtectionEvidence.IsSufficient(p, basis));
    }

    // ================= P0：冒充杀软必须失败 =================

    [Theory]
    [InlineData("CN=Norton")]                       // 计划里实测的那条
    [InlineData("CN=NortonLifeLock Inc., O=NortonLifeLock Inc.")]
    [InlineData("CN=Kaspersky Lab")]
    [InlineData("CN=Bitdefender SRL")]
    [InlineData("CN=AVG Technologies")]
    [InlineData("CN=北京火绒网络科技有限公司, O=Huorong")]
    public void ForgedVendorSubject_WithoutVerifiedSignature_IsNotProtected(string subject)
    {
        // 临时目录 = 不是系统路径、不是 Program Files，最可疑的位置
        var p = P("evil", @"C:\Users\me\AppData\Local\Temp\evil\evil.exe",
            verified: false, subject: subject);

        Classify(p);

        Assert.False(p.IsProtected, $"未验证签名（{subject}）不得授予保护——否则任意 exe 都能免疫处置");
        Assert.Equal(ProtectionBasis.None, p.ProtectionBasis);
    }

    [Theory]
    [InlineData("CN=Norton")]
    [InlineData("CN=Kaspersky Lab")]
    public void ForgedVendorSubject_IsAlsoDowngradedFromSecuritySoftware(string subject)
    {
        // **这一条比"不保护"更关键**：DisposalGuard 的 Category 分支对 SecuritySoftware
        // 是硬拒绝。只去掉 IsProtected 而保留 Category=SecuritySoftware，
        // 冒充者照样免疫全部处置路径——修一半等于没修（这正是本项目的经典返工形态）。
        var p = P("evil", @"C:\Users\me\AppData\Local\Temp\evil\evil.exe",
            verified: false, subject: subject);

        Classify(p);

        Assert.NotEqual(ProcessCategory.SecuritySoftware, p.Category);
        Assert.Equal("security_software_unverified", p.CategoryReason);
    }

    [Fact]
    public void ForgedVendorSubject_LosesTheProtectionPrivilegeEntirely()
    {
        // 冒充者的正确归宿：**不是 Protected**，也不是「受保护的安全软件」。
        // Category 落到 Unknown（DisposalGuard 的 Category 分支对 Unknown 同样是硬拒绝，
        // 这是既有设计："看不懂的不碰"）。关键差别在于——
        //   · IsProtected=false → UI 不挂「系统强制保护」的锁，用户有控制权
        //   · Category≠SecuritySoftware → 不会被展示成杀软，也不会走杀软专属逻辑
        //   · 手动处置路径（右键结束）不经 DisposalGuard，用户仍能处理它
        var p = P("evil", @"C:\Users\me\AppData\Local\Temp\evil\evil.exe",
            verified: false, subject: "CN=Norton");
        Classify(p);

        var v = DisposalGuard.Check(p, DisposalKind.L1Trim, new DisposalContext
        {
            ForegroundPid = 1,
            AudioPids = new HashSet<int>(),
            MinAgeSeconds = 0,
            Now = DateTime.Now,
            ManualOverride = true,
        });

        Assert.False(p.IsProtected);
        Assert.NotEqual(DisposalReject.Protected, v.Reason);
    }

    // ================= 不误伤：真杀软仍然受保护 =================

    [Theory]
    [InlineData("CN=NortonLifeLock Inc.")]
    [InlineData("CN=Kaspersky Lab")]
    [InlineData("CN=Bitdefender SRL")]
    public void VerifiedVendorSignature_IsStillProtected(string subject)
    {
        // 修复不能过头：链验证通过时，杀软必须仍被保护。否则用户就被暴露了。
        // 注意：这里只列 **SecurityVendors 名单内** 的厂商——Microsoft 不在其中，
        // Defender 是靠 SecurityNames 里的进程名命中的（见下一条测试）。
        var p = P("avproduct", @"C:\Program Files\AV\avproduct.exe",
            verified: true, subject: subject);

        Classify(p);

        Assert.True(p.IsProtected, $"已验证签名的杀软必须受保护（{subject}）");
        Assert.Equal(ProcessCategory.SecuritySoftware, p.Category);
        Assert.Equal(ProtectionBasis.SecuritySoftwareVerified, p.ProtectionBasis);
    }

    [Fact]
    public void KnownSecurityName_WithVerifiedSignature_IsProtected()
    {
        // 名单命中 + 签名可信 = 双证据，必须保护（msmpeng 是 Defender 真实进程名）
        var p = P("msmpeng", @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe",
            verified: true, subject: "CN=Microsoft Corporation, O=Microsoft Corporation");

        Classify(p);

        Assert.True(p.IsProtected);
        Assert.Equal(ProcessCategory.SecuritySoftware, p.Category);
    }

    [Fact]
    public void KnownSecurityName_WithUnverifiedSignature_IsNotProtected()
    {
        // 名字在名单里也不是证据——名字可以随便改（把病毒命名成 msmpeng.exe）。
        // 这是本项目已有的教训：名单式判定对"冒充"零防御。
        var p = P("msmpeng", @"C:\Users\me\Desktop\msmpeng.exe", verified: false);

        Classify(p);

        Assert.False(p.IsProtected);
        Assert.NotEqual(ProcessCategory.SecuritySoftware, p.Category);
    }

    // ================= 其他依据不受影响 =================

    [Fact]
    public void SystemCriticalName_IsStillProtected_RegardlessOfSignature()
    {
        // 系统关键名是硬证据（csrss/lsass 不可能在别处跑），不受签名门控影响。
        var p = P("lsass", @"C:\Windows\System32\lsass.exe");
        Classify(p);
        Assert.True(p.IsProtected);
        Assert.Equal(ProtectionBasis.SystemCriticalName, p.ProtectionBasis);
    }

    [Fact]
    public void UserProtectedName_IsStillProtected_AndCarriesItsBasis()
    {
        // 用户明确意图是最高优先。v0.40.2 起要能审计到"依据是用户名单"。
        var p = P("game", @"C:\Games\game.exe");
        _engine.Classify(p, new(), new HashSet<string> { "game" });

        Assert.True(p.IsProtected);
        Assert.True(p.UserProtected);
        Assert.Equal(ProtectionBasis.UserProtectedName, p.ProtectionBasis);
    }

    [Fact]
    public void AntiCheat_IsStillProtected_AndCarriesItsBasis()
    {
        var p = P("SGuard64", @"C:\Program Files\ACE\SGuard64.exe");
        Classify(p);
        Assert.True(p.IsProtected);
        Assert.Equal(ProtectionBasis.AntiCheat, p.ProtectionBasis);
    }

    [Fact]
    public void DriverPath_IsStillProtected_AndCarriesItsBasis()
    {
        var p = P("mydriver", @"C:\Windows\System32\drivers\mydriver.sys");
        Classify(p);
        Assert.True(p.IsProtected);
        Assert.Equal(ProtectionBasis.DriverPath, p.ProtectionBasis);
    }

    // ================= 不变式：没有依据不得 IsProtected =================

    [Fact]
    public void OrdinaryApp_IsNotProtected_AndBasisIsNone()
    {
        var p = P("notepad", @"C:\Windows\System32\notepad.exe", verified: true,
            subject: "CN=Microsoft Windows");
        Classify(p);

        Assert.False(p.IsProtected);
        Assert.Equal(ProtectionBasis.None, p.ProtectionBasis);
    }

    [Fact]
    public void Grant_RejectsInsufficientBasis_AndDoesNotSetFlag()
    {
        // 直接测网关：依据不足时 Grant 必须返回 false **且不写 IsProtected**。
        // 这防的是"先无条件写 IsProtected 再补依据"的错误用法。
        var p = P("evil", @"C:\Temp\evil.exe", verified: false, subject: "CN=Norton");

        Assert.False(ProtectionEvidence.Grant(p, ProtectionBasis.SecuritySoftwareVerified));
        Assert.False(p.IsProtected);
        Assert.Equal(ProtectionBasis.None, p.ProtectionBasis);
    }

    [Fact]
    public void IsSufficient_RequiresVerifiedForSecurityVendor()
    {
        var unverified = P("x", @"C:\Temp\x.exe", verified: false, subject: "CN=Norton");
        var verified = P("x", @"C:\Temp\x.exe", verified: true, subject: "CN=Norton");

        Assert.False(ProtectionEvidence.IsSufficient(unverified, ProtectionBasis.SecuritySoftwareVerified));
        Assert.True(ProtectionEvidence.IsSufficient(verified, ProtectionBasis.SecuritySoftwareVerified));
    }

    [Fact]
    public void IsSufficient_RequiresMicrosoftForSystemPathBasis()
    {
        var otherVendor = P("x", @"C:\Windows\System32\x.exe", verified: true, subject: "CN=Norton");
        var ms = P("x", @"C:\Windows\System32\x.exe", verified: true, subject: "CN=Microsoft Corporation");

        Assert.False(ProtectionEvidence.IsSufficient(otherVendor, ProtectionBasis.SystemPathMicrosoftSigned));
        Assert.True(ProtectionEvidence.IsSufficient(ms, ProtectionBasis.SystemPathMicrosoftSigned));
    }

    [Fact]
    public void IsSufficient_HardEvidenceBasesNeedNoExtraCheck()
    {
        // 这些依据本身就是硬证据，不该被额外门控卡住（否则会误伤真保护）
        var bare = P("x", @"C:\x.exe");
        Assert.True(ProtectionEvidence.IsSufficient(bare, ProtectionBasis.UserProtectedName));
        Assert.True(ProtectionEvidence.IsSufficient(bare, ProtectionBasis.ServiceDriver));
        Assert.True(ProtectionEvidence.IsSufficient(bare, ProtectionBasis.SystemCriticalName));
        Assert.True(ProtectionEvidence.IsSufficient(bare, ProtectionBasis.AntiCheat));
        Assert.True(ProtectionEvidence.IsSufficient(bare, ProtectionBasis.DriverPath));
        Assert.False(ProtectionEvidence.IsSufficient(bare, ProtectionBasis.None));
    }

    // ================= 源码守卫：不得再有裸 IsProtected = true =================

    private static string RepoRoot() => Directory.GetParent(TestTmp.Dir)!.FullName;

    [Fact]
    public void ClassificationEngine_HasNoBareIsProtectedAssignment()
    {
        // 结构性守卫：ClassificationEngine 里所有授予保护的地方都必须走
        // ProtectionEvidence.Grant（这样"依据够不够硬"只有一个地方判定）。
        // 只允许 Models.cs 里的属性定义与测试代码出现裸赋值。
        var path = Path.Combine(RepoRoot(), "src", "MemPilot.Core", "Services", "ClassificationEngine.cs");
        var src = File.ReadAllText(path);
        Assert.DoesNotContain("IsProtected = true", src);
    }
}
