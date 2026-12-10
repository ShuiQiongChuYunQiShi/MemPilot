using System.Text.RegularExpressions;

namespace MemPilot.Services;

/// <summary>
/// 进程家族映射（v0.31.0）——download-guard 的 <c>NameNormalizer</c> 在进程域的等价物。
///
/// ## 为什么不能照搬安装包归一化
/// DG 的归一化目标是"把官方版本化命名还原成可精确匹配的声称名"
/// （<c>钉钉_7.6.0-Release.exe</c> → <c>钉钉</c>）。进程名通常已经干净
/// （<c>wpscloudsvr.exe</c>），真正的问题是**同一厂商的不同变体各叫各的**：
/// wps / wpscenter / wpscloudsvr / wpsupdate / wpsnotify 是同一个东西的不同组件。
///
/// 后果有两个，都很实际：
/// 1. **规则要写很多条**：`^(wpscenter|wpscloudsvr|wpscloudlaunch|wpsupdate|wpsnotify|wpsdeskmatting)$`
///    ——新增一个变体就得改规则、发版。
/// 2. **行为账本攒不够观测**：每个变体单独计数，`MinBehaviorObservations = 20` 的门槛
///    对"一天只出现几次"的变体永远达不到，行为轴永远是 Unknown。
///
/// ## 设计约束（对应 DG 的"过宽风险"防护）
/// 1. **白名单式枚举，不做前缀贪婪匹配**。`wps` 前缀会吞掉 `wpswiz`（另一个产品），
///    所以家族成员必须逐个列出，不用 `<c>StartsWith("wps")</c>`。
/// 2. **每个家族必须有反例测试**。新增家族时同步补"不得合并"的例子。
/// 3. **未知进程原样返回**，不猜。
/// 4. **v0.40.0：区分"主程序"与"附属组件"**。见 <c>FlagshipByMember</c> 与 <see cref="IsFlagship"/>。
/// </summary>
public static partial class ProcessFamilyMap
{
    /// <summary>
    /// 家族名 → 成员名（不含 .exe，小写）。
    /// </summary>
    private static readonly Dictionary<string, string[]> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        // 金山办公：更新器/云服务/推广位/内置浏览器宿主
        ["wps"] = new[]
        {
            "wps", "wpscenter", "wpscloudsvr", "wpscloudlaunch", "wpsupdate",
            "wpsnotify", "wpsdeskmatting", "promecefpluginhost", "wpsoffice",
        },
        // 微信输入法
        // v0.43.0：补上 wetype_service（管理服务）。此前漏了它，而
        // ClassificationEngine.ImeNames 与 ResidualDetector.HostMap 都认这个名字——
        // 三处不一致，任何按家族维度的判定都会漏掉管理服务。
        ["wetype"] = new[] { "wetype_update", "wetype_server", "wetype_renderer", "wetype_service", "wetype" },
        // 罗技 G HUB
        ["lghub"] = new[] { "lghub", "lghub_updater", "lghub_agent", "lghub_system_tray" },
        // 阿里保护（支付宝/阿里旺旺捆绑）
        ["alibaba-protect"] = new[] { "alibabaprotect", "alipaladin", "alipaladin64" },
        // 华硕 Armoury Crate
        ["armoury-crate"] = new[]
        {
            "armourycrate", "armourycrate.service", "armourycrate.usersessionhelper",
            "armourysocketserver", "armouryhtmldebugserver",
        },
        // vivo 办公套件
        ["vivo-office"] = new[] { "vivoesservice_x64", "vivosyncservice" },
    };

    /// <summary>成员名 → 家族名（反向索引，构造时建一次）。</summary>
    private static readonly Dictionary<string, string> ByMember = BuildReverseIndex();

    private static Dictionary<string, string> BuildReverseIndex()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (family, members) in Families)
            foreach (var m in members)
                map[m] = family;
        return map;
    }

    /// <summary>
    /// 取进程所属家族名。未知进程原样返回（转小写、去 .exe）。
    ///
    /// 用途：规则匹配用家族名（一条规则覆盖全部变体）、行为账本聚合到家族维度。
    /// </summary>
    public static string FamilyOf(string? processName)
    {
        var name = Normalize(processName);
        if (name.Length == 0) return "";
        return ByMember.TryGetValue(name, out var family) ? family : name;
    }

    /// <summary>去扩展名、去常见后缀、转小写。空输入返回空串。</summary>
    /// <param name="stripCopySuffix">
    /// 是否去掉 " (1)" 这类副本后缀。家族匹配需要（同一程序的副本仍是同一家族）；
    /// 而"进程名是否属于多进程应用"这类集合查询不需要，保持更窄的语义（v0.54.0）。
    /// </param>
    public static string Normalize(string? processName, bool stripCopySuffix = true)
    {
        if (string.IsNullOrWhiteSpace(processName)) return "";
        var s = processName.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        if (stripCopySuffix) s = CopySuffix().Replace(s, "");   // 去掉 " (1)" 这类副本后缀
        return s.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// 家族名 → 该家族的**主程序**（用户日常会打开的那个）。
    ///
    /// v0.40.0 新增。为什么必须有它：
    /// 家族折叠让"一条规则覆盖全部变体"变方便，但也带来一个真实误伤——
    /// 2026-12-06 实测：`wps.exe`（用户在写文档）、`wetype`（用户在用微信输入法）、
    /// `lghub`（G HUB 主程序）都被"更新器/云服务"规则命中，Score=95 判红。
    ///
    /// 主程序与附属组件的区别是本质的：
    /// - 附属组件（wpsupdate / wetype_update / lghub_updater）是**为了自己活着而活着**；
    /// - 主程序是**用户主动打开来干活的**。
    /// 把两者混在一条规则里，等于把"用户正在用的东西"当垃圾。
    ///
    /// 纪律：主程序永远不会因为"属于这个家族"而被判垃圾。
    /// 若它确实有问题，应该由独立的、更具体的证据指出，而不是靠家族名连带。
    /// </summary>
    private static readonly Dictionary<string, string[]> Flagships = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wps"] = new[] { "wps", "wpsoffice" },
        ["wetype"] = new[] { "wetype" },
        ["lghub"] = new[] { "lghub" },
        // 阿里保护没有"用户会主动打开"的主程序——它本身就是捆绑组件。
        // vivo 办公套件同理。这两个家族不设 flagship。
    };

    private static readonly Dictionary<string, string> FlagshipByMember = BuildFlagshipIndex();

    private static Dictionary<string, string> BuildFlagshipIndex()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (family, members) in Flagships)
            foreach (var m in members)
                map[m] = family;
        return map;
    }

    /// <summary>
    /// 该进程是否是其家族的**主程序**（v0.40.0）。
    /// 规则匹配时应排除它们——主程序不该被"家族连带"判成垃圾。
    /// </summary>
    public static bool IsFlagship(string? processName)
    {
        var name = Normalize(processName);
        return name.Length > 0 && FlagshipByMember.ContainsKey(name);
    }

    [GeneratedRegex(@"\s*\(\d+\)$", RegexOptions.CultureInvariant)]
    private static partial Regex CopySuffix();

    /// <summary>已知家族清单（供规则卫生审计/诊断展示）。</summary>
    public static IReadOnlyCollection<string> KnownFamilies => Families.Keys;
}
