using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.76.0 应用身份目录：MultiProcessApps 优先、download-guard 身份目录（只读拷贝）别名与签名主体兜底、
/// 过期条目不命中、未知不猜。
/// </summary>
public class AppIdentityCatalogTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void GeneratedDgEntries_ArePresent()
    {
        // 重同步脚本产出 44 条（download-guard VerifiedWhitelist 2026-11-09/11-13 核验）
        Assert.True(AppIdentityCatalog.AllDgEntries.Count >= 40);
        Assert.Contains(AppIdentityCatalog.AllDgEntries, e => e.Id == "wechat");
        Assert.Contains(AppIdentityCatalog.AllDgEntries, e => e.Id == "python");
        Assert.Contains(AppIdentityCatalog.AllDgEntries, e => e.Id == "nodejs");
    }

    [Fact]
    public void Resolve_MultiProcessFamily_IsFirst()
    {
        var m = AppIdentityCatalog.Resolve("Weixin.exe", null, Now);
        Assert.NotNull(m);
        Assert.Equal("weixin", m!.FamilyKey);                      // 统一规范族键（非 DG 的 wechat）
        Assert.Equal(AppIdentitySource.MultiProcess, m.Source);   // 仍被 MultiProcessApps 认作多进程族
        Assert.Equal("微信 / WeChat", m.DisplayName);

        var c = AppIdentityCatalog.Resolve("chrome.exe", null, Now);
        Assert.Equal("chrome", c!.FamilyKey);
        Assert.Equal(AppIdentitySource.MultiProcess, c.Source);
    }

    [Fact]
    public void Resolve_WeChatFamily_MergesAllMemberProcessNames()
    {
        // 冒烟实况：WeChat.exe（DG 别名）/ Weixin.exe / WeChatAppEx.exe 曾被拆成 "WeChat" 与 "微信 / WeChat" 两行。
        Assert.Equal("weixin", AppIdentityCatalog.Resolve("WeChat.exe", null, Now)!.FamilyKey);
        Assert.Equal("weixin", AppIdentityCatalog.Resolve("Weixin.exe", null, Now)!.FamilyKey);
        Assert.Equal("weixin", AppIdentityCatalog.Resolve("WeChatAppEx.exe", null, Now)!.FamilyKey);
        Assert.Equal("weixin", AppIdentityCatalog.Resolve("WeChatService.exe", null, Now)!.FamilyKey);
        Assert.Equal("wxwork", AppIdentityCatalog.Resolve("WXWork.exe", null, Now)!.FamilyKey);
        Assert.Equal("wxwork", AppIdentityCatalog.Resolve("WeCom.exe", null, Now)!.FamilyKey);
    }

    [Fact]
    public void Resolve_DgAlias_ChineseDisplayNames_MapToProcess()
    {
        // 钉钉 / 企业微信的别名来自 DG Names，映射到 MultiProcessApps 已确认的族成员名
        Assert.Equal("dingtalk", AppIdentityCatalog.Resolve("DingTalk.exe", null, Now)!.FamilyKey);
        Assert.Equal("wxwork", AppIdentityCatalog.Resolve("WeCom.exe", null, Now)!.FamilyKey);
        Assert.Equal("feishu", AppIdentityCatalog.Resolve("Feishu.exe", null, Now)!.FamilyKey);
    }

    [Fact]
    public void Resolve_DgEnglishAlias_MapsNonMultiProcessApps()
    {
        var py = AppIdentityCatalog.Resolve("python.exe", null, Now);
        Assert.NotNull(py);
        Assert.Equal("python", py!.FamilyKey);
        Assert.Equal(AppIdentitySource.DownloadGuard, py.Source);
        Assert.Equal("Python", py.DisplayName);

        var node = AppIdentityCatalog.Resolve("node.exe", null, Now);
        Assert.Equal("nodejs", node!.FamilyKey);

        var obs = AppIdentityCatalog.Resolve("obs64.exe", null, Now);
        Assert.Equal("obs", obs!.FamilyKey);

        var qq = AppIdentityCatalog.Resolve("QQMusic.exe", null, Now);
        Assert.Equal("qqmusic", qq!.FamilyKey);

        var git = AppIdentityCatalog.Resolve("git.exe", null, Now);
        Assert.Equal("git", git!.FamilyKey);

        var code = AppIdentityCatalog.Resolve("Code.exe", null, Now);
        Assert.Equal("vscode", code!.FamilyKey);
        Assert.Equal("VS Code", code.DisplayName);
    }

    [Fact]
    public void MultiProcessApps_RecognizesLegacyChatBinaryNames()
    {
        // R-04（v0.84.0）：保护清单按进程名匹配；旧二进制名必须与 DG 规范族键一致，
        // 否则 WeChat.exe / WeCom.exe 在自动 L2/L3 路径不被当作多进程应用。
        Assert.True(MultiProcessApps.IsMember("WeChat.exe"));
        Assert.True(MultiProcessApps.IsMember("WeCom.exe"));
        Assert.Equal("weixin", MultiProcessApps.FamilyOf("WeChat.exe"));
        Assert.Equal("wxwork", MultiProcessApps.FamilyOf("WeCom.exe"));
    }

    [Fact]
    public void Resolve_UnverifiedPublisherText_DoesNotAttribute()
    {
        // R-04（v0.84.0）：Company/SignatureSubject 可能来自未通过的链验证或伪造的 PE 版本信息。
        // 没有 WinVerifyTrust 验证就不允许用发布者文本归族。
        Assert.Null(AppIdentityCatalog.Resolve("some-wrapper.exe",
            "Python Software Foundation", Now));
    }

    [Fact]
    public void Resolve_SignerFallback_WhenProcessNameUnknown()
    {
        // 进程名不认识 → 用签名主体/发布者兜底（签名主体唯一对应一个条目、且不是多进程应用族）
        var m = AppIdentityCatalog.Resolve("some-wrapper.exe", "Python Software Foundation", Now, signatureVerified: true);
        Assert.NotNull(m);
        Assert.Equal("python", m!.FamilyKey);
        Assert.Equal(AppIdentitySource.DownloadGuard, m.Source);

        var bandi = AppIdentityCatalog.Resolve("some-wrapper.exe", "Bandisoft International Inc.", Now, signatureVerified: true);
        Assert.Equal("bandizip", bandi!.FamilyKey);

        // 通用厂商签名（Microsoft / Google / Tencent）覆盖多个产品，不能仅凭签名归属——不猜
        Assert.Null(AppIdentityCatalog.Resolve("WindowsTerminal.exe", "Microsoft Corporation", Now, signatureVerified: true));
        Assert.Null(AppIdentityCatalog.Resolve("gcj_launcher.exe", "Google LLC", Now, signatureVerified: true));
        Assert.Null(AppIdentityCatalog.Resolve("some-wrapper.exe", null, Now));

        // 公司名不在目录里 → 不猜
        Assert.Null(AppIdentityCatalog.Resolve("foo.exe", "Foo Corp", Now, signatureVerified: true));
    }

    [Fact]
    public void Resolve_Unknown_ReturnsNull()
    {
        Assert.Null(AppIdentityCatalog.Resolve("notepad.exe", null, Now));
        Assert.Null(AppIdentityCatalog.Resolve("", null, Now));
        Assert.Null(AppIdentityCatalog.Resolve(null, null, Now));
    }

    [Fact]
    public void IsExpired_RespectsReviewDue()
    {
        var e = new DgIdentity("x", new[] { "X" }, new[] { "Sig" }, "2026-01-01", "2026-02-01");
        Assert.True(e.IsExpired(new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.False(e.IsExpired(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc)));
    }
}
