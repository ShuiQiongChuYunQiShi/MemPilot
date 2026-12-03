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
/// </summary>
public static partial class ProcessFamilyMap
{
    /// <summary>家族名 → 成员名（不含 .exe，小写）。</summary>
    private static readonly Dictionary<string, string[]> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        // 金山办公：更新器/云服务/推广位/内置浏览器宿主
        ["wps"] = new[]
        {
            "wps", "wpscenter", "wpscloudsvr", "wpscloudlaunch", "wpsupdate",
            "wpsnotify", "wpsdeskmatting", "promecefpluginhost", "wpsoffice",
        },
        // 微信输入法
        ["wetype"] = new[] { "wetype_update", "wetype_server", "wetype_renderer", "wetype" },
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
    public static string Normalize(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return "";
        var s = processName.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        // 去掉 " (1)" 这类副本后缀
        s = CopySuffix().Replace(s, "");
        return s.Trim().ToLowerInvariant();
    }

    [GeneratedRegex(@"\s*\(\d+\)$", RegexOptions.CultureInvariant)]
    private static partial Regex CopySuffix();

    /// <summary>已知家族清单（供规则卫生审计/诊断展示）。</summary>
    public static IReadOnlyCollection<string> KnownFamilies => Families.Keys;
}
