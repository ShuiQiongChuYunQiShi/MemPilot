using System.Reflection;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 名单/家族表的一致性守卫（v0.47.0）。
///
/// 复盘根因 C：同一份知识散落在多个调用点，各自实现。
/// 1722171 的现场：wetype_service 在 ClassificationEngine.ImeNames 和
/// ResidualDetector.HostMap 里都有，ProcessFamilyMap 却漏了 —— 三处不一致。
/// </summary>
public class NameListConsistencyTests
{
    /// <summary>反射读 ProcessFamilyMap 的私有家族表（守卫本来就该绑定实现细节）。</summary>
    private static IEnumerable<(string Family, string[] Members)> Families()
    {
        var field = typeof(ProcessFamilyMap).GetField("Families",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field);
        var map = (Dictionary<string, string[]>)field!.GetValue(null)!;
        return map.Select(kv => (kv.Key, kv.Value));
    }

    [Fact]
    public void FamilyTable_IsSelfConsistent()
    {
        // 每个成员经 Normalize/FamilyOf 必须回到自己的家族；同一成员不得出现在两个家族。
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (family, members) in Families())
        {
            foreach (var member in members)
            {
                Assert.Equal(family, ProcessFamilyMap.FamilyOf(member));
                Assert.False(seen.TryGetValue(member, out var other),
                    $"{member} 同时属于 {other} 与 {family}");
                seen[member] = family;
            }
        }
    }

    [Fact]
    public void ProtectedListEntries_SurviveNormalization()
    {
        // 名单里的名字存的是原始进程名；匹配侧先 Normalize。若某条目 Normalize 后
        // 落进别的家族或变空，精确匹配就永远命中不了它。
        CollectionGuards.AssertAllAccepted(DisposalGuard.NetworkInfraNames,
            n => ProcessFamilyMap.Normalize(n).Length > 0 && DisposalGuard.IsNetworkInfra(n),
            "网络基础设施名单里有条目无法被自身识别");
        CollectionGuards.AssertAllAccepted(DisposalGuard.InputMethodNames,
            n => ProcessFamilyMap.Normalize(n).Length > 0 && DisposalGuard.IsInputMethod(n),
            "输入法名单里有条目无法被自身识别");
    }
}
