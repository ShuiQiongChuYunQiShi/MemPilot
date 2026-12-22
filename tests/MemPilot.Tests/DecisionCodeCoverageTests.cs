using System.Text.RegularExpressions;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 守卫（v0.34.1）：每个写入决策日志的 <c>Code</c> 都必须在两种语言里都有文案模板。
///
/// 背景：真机截图发现英文界面的「引擎最近在做什么」露出中文原文。根因是
/// <see cref="DecisionText.Render"/> 找不到模板时**静默回退到 Reason 原文**（中文）——
/// 这个回退本身是对的（老记录没有 Code），但让"忘了加键"变成不可见的缺陷：
/// 编译通过、测试通过、UI 也不报错，只有切到英文才看得见。
///
/// 本测试扫描源码里的所有 <c>Code = "xxx"</c> 字面量，断言
/// <c>Decision_xxx</c> 在 zh-CN 与 en 两个资源字典里都存在。
/// </summary>
public class DecisionCodeCoverageTests
{
    private static string RepoRoot() => TestTmp.RepoRoot;

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    /// <summary>
    /// 源码里所有作为决策 Code 使用的字面量。
    /// 只认 <c>Code = "..."</c> 与三元形式 <c>Code = ok ? "a" : "b"</c>，
    /// 避免把能力列表（如 lease.plan/lease.renew）误当成日志 Code。
    /// </summary>
    private static HashSet<string> CollectDecisionCodes()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var srcDir = Path.Combine(RepoRoot(), "src");
        foreach (var path in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;

            var text = File.ReadAllText(path);
            foreach (Match m in Regex.Matches(text, @"Code\s*=\s*([^,\r\n]+)"))
            {
                // v0.78.0：审计条目的 Code 由 AuditTextTests 守卫（Audit_* 模板），
                // 不能混进决策码集合要求 Decision_* 模板。
                var prefix = text[..m.Index];
                if (prefix.LastIndexOf("new AuditEntry", StringComparison.Ordinal) >
                    prefix.LastIndexOf("new DecisionEntry", StringComparison.Ordinal))
                    continue;
                var expr = m.Groups[1].Value;
                foreach (Match lit in Regex.Matches(expr, "\"([a-z0-9_.\\-]+)\""))
                    codes.Add(lit.Groups[1].Value);
            }
        }
        return codes;
    }

    private static HashSet<string> KeysOf(string file)
    {
        var text = Read("src", "MemPilot.App", "Resources", file);
        return Regex.Matches(text, "x:Key=\"([^\"]+)\"")
                    .Select(m => m.Groups[1].Value)
                    .ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public void EveryDecisionCode_HasZhTemplate()
    {
        var keys = KeysOf("Strings.zh-CN.xaml");
        var missing = CollectDecisionCodes()
            .Where(c => !keys.Contains(DecisionText.KeyOf(c)))
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0,
            "以下决策 Code 缺少中文文案键（Decision_xxx），UI 会回退到硬编码原文：\n"
            + string.Join("\n", missing.Select(c => $"  {c} → 缺 {DecisionText.KeyOf(c)}")));
    }

    [Fact]
    public void EveryDecisionCode_HasEnglishTemplate()
    {
        // 这一条是真机缺陷的直接守卫：英文界面露中文，就是这些键缺失造成的。
        var keys = KeysOf("Strings.en.xaml");
        var missing = CollectDecisionCodes()
            .Where(c => !keys.Contains(DecisionText.KeyOf(c)))
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0,
            "以下决策 Code 缺少英文文案键（Decision_xxx），英文界面会露出中文原文：\n"
            + string.Join("\n", missing.Select(c => $"  {c} → 缺 {DecisionText.KeyOf(c)}")));
    }

    [Fact]
    public void ZhAndEn_HaveIdenticalKeySets()
    {
        // 两个语言字典必须同构，否则某种语言下必然有键缺失
        var zh = KeysOf("Strings.zh-CN.xaml");
        var en = KeysOf("Strings.en.xaml");

        var onlyZh = zh.Except(en).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var onlyEn = en.Except(zh).OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.True(onlyZh.Count == 0 && onlyEn.Count == 0,
            "中英资源键不一致：\n  仅中文有: " + string.Join(", ", onlyZh)
            + "\n  仅英文有: " + string.Join(", ", onlyEn));
    }

    [Fact]
    public void CollectDecisionCodes_FindsKnownCodes()
    {
        // 防止扫描逻辑失效后测试变成永真（假绿）
        var codes = CollectDecisionCodes();
        Assert.Contains("junk_advice.suggested", codes);
        Assert.Contains("floor_trim.mild", codes);
        Assert.Contains("auto_optimize.purged", codes);
        Assert.True(codes.Count >= 20, $"只扫到 {codes.Count} 个 Code，扫描逻辑可能失效");
    }
}
