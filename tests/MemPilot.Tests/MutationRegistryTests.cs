using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.64.0：注毒注册表的完整性守卫。
///
/// 注册表 <c>tools/mutation-registry.json</c> 是 mutation-check.ps1 与本文的共同数据源。
/// 这些断言防的是注册表本身腐化：锚点漂移（改了代码没改注册表）、锚点不唯一
/// （注毒改错了地方）、类别缺口（某类守卫从来没人注毒验证过）、过滤器指向不存在的测试。
/// </summary>
public class MutationRegistryTests
{
    private static string RepoRoot() => TestTmp.RepoRoot;

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    /// <summary>与 docs/GUARD-GUIDE.md 的类别表同源；新增类别必须两处一起改。</summary>
    private static readonly string[] RequiredCategories =
    {
        "protection-list", "version", "owner", "source-guard",
        "asset-list", "docs", "notify-rank", "clock", "evidence",
    };

    private static List<JsonElement> Registry()
    {
        using var doc = JsonDocument.Parse(Read("tools", "mutation-registry.json"));
        return doc.RootElement.GetProperty("mutations").EnumerateArray()
            .Select(e => e.Clone()).ToList();
    }

    private static string Field(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    [Fact]
    public void EveryEntry_HasAllFields_AndUniqueName()
    {
        var entries = Registry();
        Assert.NotEmpty(entries);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            foreach (var field in new[] { "name", "category", "file", "old", "new", "filter" })
                Assert.False(string.IsNullOrWhiteSpace(Field(e, field)), $"{Field(e, "name")}: '{field}' is empty");
            Assert.True(names.Add(Field(e, "name")), $"duplicate mutation name: {Field(e, "name")}");
        }
    }

    [Fact]
    public void EveryAnchor_ExistsExactlyOnce_InItsFile()
    {
        foreach (var e in Registry())
        {
            var file = Field(e, "file");
            // v0.82.0：.gitattributes 统一 LF，但开发机工作树可能仍是旧 CRLF 检出。
            // 只读比较时统一为 LF，避免同一锚点在两种行尾下表现不同。
            var old = Field(e, "old").Replace("\r\n", "\n");
            var path = Path.Combine(RepoRoot(), file.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"{Field(e, "name")}: missing file {file}");
            var text = File.ReadAllText(path).Replace("\r\n", "\n");
            var first = text.IndexOf(old, StringComparison.Ordinal);
            Assert.True(first >= 0, $"{Field(e, "name")}: anchor not found in {file} (code changed, registry stale?)");
            Assert.True(text.IndexOf(old, first + 1, StringComparison.Ordinal) < 0,
                $"{Field(e, "name")}: anchor is not unique in {file} (would mutate the wrong place)");
        }
    }

    [Fact]
    public void RequiredCategories_AreCovered()
    {
        var categories = Registry().Select(e => Field(e, "category")).ToHashSet(StringComparer.Ordinal);
        Assert.All(RequiredCategories, c => Assert.Contains(c, categories));
    }

    /// <summary>v0.105.0 (D27): GUARD-GUIDE 的类别表必须覆盖注册表里的全部类别。</summary>
    [Fact]
    public void GuardGuide_ListsEveryCategoryInRegistry()
    {
        var guide = Read("docs", "GUARD-GUIDE.md");
        foreach (var c in Registry().Select(e => Field(e, "category")).Distinct(StringComparer.Ordinal))
            Assert.Contains($"| {c} |", guide);
    }

    [Fact]
    public void EveryFilter_NamesAnExistingTestType()
    {
        var testSources = Directory
            .GetFiles(Path.Combine(RepoRoot(), "tests", "MemPilot.Tests"), "*.cs")
            .Select(File.ReadAllText).ToArray();
        foreach (var e in Registry())
        {
            var filter = Field(e, "filter");
            var m = Regex.Match(filter, @"FullyQualifiedName~([A-Za-z0-9_]+)");
            Assert.True(m.Success, $"{Field(e, "name")}: filter must start with FullyQualifiedName~<Type>: {filter}");
            var type = m.Groups[1].Value;
            Assert.True(testSources.Any(s => Regex.IsMatch(s, $@"\bclass {type}\b")),
                $"{Field(e, "name")}: filter names unknown test type '{type}'");
        }
    }
}
