using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 名单类集合断言的公共口径（v0.47.0）。
///
/// 为什么需要：保护名单散落在 DisposalGuard / LeaseHardPlanner / ProcessFamilyMap，
/// 每新增一处"手工 foreach + Assert.True"就多一种口径。统一成同一对断言，
/// 失败信息里直接列出漂移的元素。
/// </summary>
internal static class CollectionGuards
{
    /// <summary>集合里每个元素都必须被 <paramref name="accepts"/> 认。</summary>
    public static void AssertAllAccepted(IEnumerable<string> names, Func<string, bool> accepts, string because)
    {
        var offenders = names.Where(n => !accepts(n)).ToList();
        Assert.True(offenders.Count == 0, $"{because}：{string.Join(", ", offenders)}");
    }

    /// <summary><paramref name="a"/> 里每个元素都不得落入 <paramref name="inB"/>。</summary>
    public static void AssertDisjoint(IEnumerable<string> a, Func<string, bool> inB, string because)
        => AssertAllAccepted(a, n => !inB(n), because);
}
