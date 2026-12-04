using System.Text.RegularExpressions;
using MemPilot.App.Localization;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 国际化一致性守卫（v0.35.0）。
///
/// 设计取舍：新增语言**允许部分翻译**——未翻的键由 <see cref="WpfStrings"/> 的
/// 回退链显示英文，绝不显示中文。所以这里不要求"每门语言键数相等"，
/// 而是守三条更重要的性质：
/// 1. 每门语言的键都**存在于英文基准**里（防止拼错键名导致静默失效）
/// 2. 每门语言**没有空值**（空串会渲染成空白，比显示英文更糟）
/// 3. 回退链**永远不指向中文**（非中文用户不该看到中文）
/// </summary>
public class LocalizationParityTests
{
    private static string RepoRoot() => Directory.GetParent(TestTmp.Dir)!.FullName;

    private static Dictionary<string, string> LoadDict(string culture)
    {
        var path = Path.Combine(RepoRoot(), "src", "MemPilot.App", "Resources", $"Strings.{culture}.xaml");
        Assert.True(File.Exists(path), $"缺少语言文件：Strings.{culture}.xaml");
        var text = File.ReadAllText(path);
        return Regex.Matches(text, "<sys:String x:Key=\"([^\"]+)\">(.*?)</sys:String>", RegexOptions.Singleline)
                    .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
    }

    [Fact]
    public void EverySupportedLanguage_HasAResourceFile()
    {
        foreach (var (culture, _) in WpfStrings.Supported)
        {
            var path = Path.Combine(RepoRoot(), "src", "MemPilot.App", "Resources", $"Strings.{culture}.xaml");
            Assert.True(File.Exists(path), $"WpfStrings.Supported 声明了 {culture}，但缺少 Strings.{culture}.xaml");
        }
    }

    [Fact]
    public void EveryTranslatedKey_ExistsInEnglishBaseline()
    {
        var en = LoadDict("en");
        var problems = new List<string>();

        foreach (var (culture, _) in WpfStrings.Supported)
        {
            if (culture == "en") continue;
            foreach (var key in LoadDict(culture).Keys)
            {
                if (!en.ContainsKey(key))
                    problems.Add($"{culture}: {key}（英文基准里没有这个键，拼写错了？）");
            }
        }

        Assert.True(problems.Count == 0, "翻译键与英文基准不一致：\n" + string.Join("\n", problems));
    }

    [Fact]
    public void NoLanguage_HasEmptyValues()
    {
        // 空串会渲染成空白——比回退显示英文更糟，必须禁止
        var problems = new List<string>();
        foreach (var (culture, _) in WpfStrings.Supported)
        {
            foreach (var (k, v) in LoadDict(culture))
                if (string.IsNullOrWhiteSpace(v))
                    problems.Add($"{culture}: {k}");
        }
        Assert.True(problems.Count == 0, "存在空值文案：\n" + string.Join("\n", problems));
    }

    [Fact]
    public void EnglishBaseline_IsTheMostComplete()
    {
        // 英文是回退基准，它必须是最全的——否则回退链本身就会漏
        var en = LoadDict("en");
        foreach (var (culture, _) in WpfStrings.Supported)
        {
            if (culture == "en") continue;
            var other = LoadDict(culture);
            Assert.True(other.Count <= en.Count,
                $"{culture} 有 {other.Count} 个键，多于英文基准 {en.Count}——回退基准必须是最全的");
        }
    }

    [Fact]
    public void Resolve_FallsBackToEnglish_NotChinese()
    {
        // 非中文用户看不懂的语言必须回退英文
        Assert.Equal("en", WpfStrings.Resolve("fr-FR"));
        Assert.Equal("en", WpfStrings.Resolve("es"));
        Assert.Equal("en", WpfStrings.Resolve("th-TH"));
    }

    [Fact]
    public void Resolve_MapsPrefixesToSupportedLanguages()
    {
        Assert.Equal("ja", WpfStrings.Resolve("ja-JP"));
        Assert.Equal("ko", WpfStrings.Resolve("ko-KR"));
        Assert.Equal("de", WpfStrings.Resolve("de-AT"));
        Assert.Equal("ru", WpfStrings.Resolve("ru-RU"));
        Assert.Equal("zh-CN", WpfStrings.Resolve("zh-TW"));   // 繁体暂用简体
        Assert.Equal("en", WpfStrings.Resolve("en-GB"));
    }

    [Fact]
    public void Resolve_HonoursExplicitCulture()
    {
        Assert.Equal("ja", WpfStrings.Resolve("ja"));
        Assert.Equal("de", WpfStrings.Resolve("de"));
        Assert.Equal("zh-CN", WpfStrings.Resolve("zh-CN"));
    }

    [Fact]
    public void CoreNavigationKeys_AreTranslatedInEveryLanguage()
    {
        // 导航栏是首屏第一眼看到的东西，必须全部翻好——
        // 其它键允许回退英文，导航不行。
        string[] mustHave = { "Nav_Home", "Nav_Process", "Nav_Cleanup", "Nav_Settings",
                              "Common_Refresh", "Common_Cancel", "Common_Confirm" };

        var missing = new List<string>();
        foreach (var (culture, _) in WpfStrings.Supported)
        {
            var dict = LoadDict(culture);
            foreach (var k in mustHave)
                if (!dict.ContainsKey(k)) missing.Add($"{culture}: {k}");
        }

        Assert.True(missing.Count == 0, "以下语言缺核心导航文案：\n" + string.Join("\n", missing));
    }
}
