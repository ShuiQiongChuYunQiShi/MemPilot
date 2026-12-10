using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.54.0：垃圾知识库的三处表述（JunkKnowledge 名单、家族表、内置规则）必须对齐。
///
/// 历史：wetype_service 在 ClassificationEngine 与 ResidualDetector 里有、家族表里没有（1722171）；
/// WPS 主程序被厂商规则误伤（0ecced2 / fdd80f3 / v0.50）。这类漂移改一份漏两份。
/// </summary>
public class JunkKnowledgeConsistencyTests
{
    [Fact]
    public void EveryKnownComponent_IsInAFamilyTable()
    {
        foreach (var name in JunkKnowledge.KnownComponentNames)
        {
            var family = ProcessFamilyMap.FamilyOf(name);
            Assert.False(string.Equals(family, name, StringComparison.OrdinalIgnoreCase),
                $"{name} 不在任何家族表里——家族维度的判定（旗舰保护/家族连带）会漏掉它");
        }
    }

    [Fact]
    public void EveryKnownComponent_IsCoveredByABuiltinRuleOrTheNameList()
    {
        foreach (var name in JunkKnowledge.KnownComponentNames)
        {
            bool byRule = JunkRuleSet.BuiltinRules.Any(r =>
                r.Kind == JunkRuleKind.NamePattern && RegexSafeMatch(r.Pattern, name));
            bool byList = ClassificationEngine.JunkRuleNames
                .Contains(name, StringComparer.OrdinalIgnoreCase);
            Assert.True(byRule || byList, $"{name} 既不在内置规则里也不在 JunkNames 里");
        }
    }

    [Fact]
    public void EveryKnownVendor_IsCoveredByASignerRule()
    {
        foreach (var vendor in ClassificationEngine.JunkVendorNames)
            Assert.Contains(JunkRuleSet.BuiltinRules, r =>
                r.Kind == JunkRuleKind.SignerVendor
                && vendor.Contains(r.Pattern, StringComparison.OrdinalIgnoreCase));
    }

    private static bool RegexSafeMatch(string pattern, string input)
    {
        try
        {
            return System.Text.RegularExpressions.Regex.IsMatch(input, pattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase,
                TimeSpan.FromMilliseconds(200));
        }
        catch { return false; }
    }
}
