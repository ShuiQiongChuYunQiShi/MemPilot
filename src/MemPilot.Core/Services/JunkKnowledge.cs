namespace MemPilot.Services;

/// <summary>
/// 垃圾组件名的单一来源（v0.54.0）。
///
/// 此前同一批 WPS/阿里/罗技组件名分别存在于：
/// - <c>ClassificationEngine.JunkNames</c>
/// - <c>ProcessFamilyMap.Families</c>（家族成员）
/// - <c>JunkRuleSet.BuiltinRules</c>（正则规则）
/// 三处各写一份、没有任何一致性守卫。v0.40/v0.43/v0.50 的误伤都源于这种漂移。
///
/// 现在名单只在这里定义；分类器引用它，家族表与规则集由
/// <c>JunkKnowledgeConsistencyTests</c> 交叉对齐。
/// </summary>
public static class JunkKnowledge
{
    /// <summary>已知垃圾常驻组件（推广位/云助手/常驻更新器等）。</summary>
    public static readonly IReadOnlyList<string> KnownComponentNames = new[]
    {
        "wpscenter", "wpscloudsvr", "wpscloudlaunch", "wpsupdate", "wpsnotify", "wpsdeskmatting", "promecefpluginhost",
        "alibabaprotect", "alipaladin", "alipaladin64", "wetype_update", "lghub_updater",
    };

    /// <summary>已知以捆绑/推广著称的签名厂商（与 JunkRuleSet 的 SignerVendor 规则对齐）。</summary>
    public static readonly IReadOnlyList<string> KnownVendorSubjects = new[]
    {
        "kingsoft office",
    };
}
