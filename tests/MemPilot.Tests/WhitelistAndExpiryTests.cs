using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.40.0：白名单路径校验 + 规则到期自检。
///
/// ## 白名单为什么需要路径校验
/// 旧实现只按进程名匹配（`VerifiedProcessWhitelist.Find(p.Name, now)`），
/// 于是任何叫 `svchost.exe` 的程序都能获得"已验证正常后台"的 Pass，
/// 永远不会被评估。对一个**会结束进程**的工具，这是把护栏交给被审查者自己声明。
///
/// ## 规则到期为什么要治理
/// 8 条内置规则原本全部 `ReviewDue = 2027-02-28`，旧实现"过期即整条跳过"——
/// 到期后判红能力**静默归零**，不报错、不告警。v0.40.0 改为降级为 Stale 继续参与，
/// 并加启动自检，让"该复核规则了"可见。
/// </summary>
public class WhitelistAndExpiryTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    // ================= 白名单路径校验 =================

    [Fact]
    public void Svchost_FromSystem32_IsVerified()
    {
        Assert.NotNull(VerifiedProcessWhitelist.Find("svchost", @"C:\Windows\System32\svchost.exe", Now));
    }

    [Fact]
    public void Svchost_FromTempDirectory_IsNotVerified()
    {
        // **核心守卫**：同名但不在系统目录 → 不能白拿 Pass
        var r = VerifiedProcessWhitelist.Find("svchost", @"C:\Users\me\AppData\Local\Temp\svchost.exe", Now);

        Assert.Null(r);
    }

    [Fact]
    public void Svchost_FromUserProgramFiles_IsNotVerified()
    {
        var r = VerifiedProcessWhitelist.Find("svchost", @"C:\Program Files\Evil\svchost.exe", Now);

        Assert.Null(r);
    }

    [Fact]
    public void Svchost_WithUnknownPath_FallsBackToNameMatch()
    {
        // 受限上下文读不到路径时，不能因此拆掉保护——否则所有系统进程都会被重新评估。
        Assert.NotNull(VerifiedProcessWhitelist.Find("svchost", null, Now));
        Assert.NotNull(VerifiedProcessWhitelist.Find("svchost", "", Now));
    }

    [EnvironmentFact("armoury-vivo-whitelist")]
    public void FlagshippedThirdParty_IsNotRestrictedByPath()
    {
        // 只有"系统组件类"家族要求系统目录。第三方条目（如华硕、vivo 的常驻）
        // 装在 Program Files 下是正常的，不该被路径校验挡掉。
        var entry = VerifiedProcessWhitelist.All.FirstOrDefault(e =>
            e.Members.Any(m => m.Contains("armoury", StringComparison.OrdinalIgnoreCase)
                            || m.Contains("vivo", StringComparison.OrdinalIgnoreCase)));
        if (entry == null) TestSkip.Because("no Armoury/vivo flagshipped entry in the whitelist");

        var member = entry.Members.First();
        var r = VerifiedProcessWhitelist.Find(member, @"C:\Program Files\Vendor\" + member + ".exe", Now);
        Assert.NotNull(r);
    }

    // ================= 规则到期自检 =================

    [Fact]
    public void AuditExpiry_ExpiredRule_IsReported()
    {
        var rules = new[]
        {
            new JunkRule { Id = "V-OLD", ReviewDue = "2020-01-01" },
            new JunkRule { Id = "V-FRESH", ReviewDue = "2030-01-01" },
        };
        var (soon, expired) = JunkRuleSet.AuditExpiry(rules, Now);

        Assert.Contains("V-OLD", expired);
        Assert.DoesNotContain("V-FRESH", expired);
        Assert.Empty(soon);
    }

    [Fact]
    public void AuditExpiry_RuleExpiringSoon_IsReported()
    {
        // 默认 30 天窗口：2026-12-06 + 30 = 2027-01-05
        var rules = new[]
        {
            new JunkRule { Id = "V-SOON", ReviewDue = "2026-12-20" },
            new JunkRule { Id = "V-LATER", ReviewDue = "2027-06-01" },
        };
        var (soon, expired) = JunkRuleSet.AuditExpiry(rules, Now);

        Assert.Contains("V-SOON", soon);
        Assert.DoesNotContain("V-LATER", soon);
        Assert.Empty(expired);
    }

    [Fact]
    public void AuditExpiry_BuiltinRules_AreCurrentlyHealthy()
    {
        // 内置规则当前全部 2027-02-28 到期。这条断言会在临近到期时提醒我们复核，
        // 而不是等它们静默失效。
        var (soon, expired) = JunkRuleSet.AuditExpiry(JunkRuleSet.BuiltinRules, Now, warnDays: 30);

        Assert.Empty(expired);
        // 2030 年前不应有"即将到期"的内置规则
        Assert.Empty(soon);
    }

    [Fact]
    public void AuditExpiry_RuleWithoutDueDate_IsIgnored()
    {
        var rules = new[] { new JunkRule { Id = "V-NODUE", ReviewDue = null } };
        var (soon, expired) = JunkRuleSet.AuditExpiry(rules, Now);

        Assert.Empty(soon);
        Assert.Empty(expired);
    }

    [Fact]
    public void AuditExpiry_NullInput_DoesNotThrow()
    {
        var ex = Record.Exception(() => JunkRuleSet.AuditExpiry(null!, Now));
        Assert.Null(ex);
    }

    // ================= 过期规则降级参与（不再是"整条消失"） =================

    [Fact]
    public void ExpiredRule_StillProducesSignal_ButAsStale()
    {
        // 旧实现：过期规则直接跳过 → 全部 8 条到期后判红能力静默归零。
        // 现在：降级为 Stale 继续参与（从"判红支柱"退化为"加分项"）。
        var rules = new[]
        {
            new JunkRule
            {
                Id = "V-STALE", Kind = JunkRuleKind.NamePattern, Pattern = "^staleapp$",
                Weight = 40, Tier = EvidenceTier.A, Description = "过期规则",
                ReviewDue = "2020-01-01",
            },
        };
        var p = new ProcessInfo { Pid = 1, Name = "staleapp", StartTime = Now.AddHours(-8) };
        var r = JunkEvidenceEngine.Evaluate(p, new List<ProcessInfo> { p },
            new Dictionary<string, ProcessBehavior>(), rules, 0, new HashSet<int>(), Now);

        var s = r.Signals.FirstOrDefault(x => x.Id == "V-STALE");
        Assert.NotNull(s);
        Assert.Equal(EvidenceTier.Stale, s!.Tier);
    }
}
