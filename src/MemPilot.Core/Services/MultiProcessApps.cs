using System.Text.RegularExpressions;

namespace MemPilot.Services;

/// <summary>
/// **多进程应用**（v0.41.0）：浏览器 / 聊天软件 / Electron 类桌面应用。
///
/// ## 为什么需要单独的清单
/// 与 <see cref="ProcessFamilyMap"/> 语义**相反**，不能混在一起：
/// <list type="table">
/// <item><term>ProcessFamilyMap</term><description>「垃圾家族」——wps/wetype/lghub 的更新器/云服务，
/// 一条规则覆盖全部变体，用于**识别可清理的东西**。</description></item>
/// <item><term>MultiProcessApps</term><description>「用户正在用的多进程应用」——msedge/chrome/QQ/Weixin，
/// 用于**禁止整族挂起**。</description></item>
/// </list>
///
/// ## 缺陷现场（2026-11 实证）
/// 审计日志里 msedge 一次挂 8 个、QQ 一次挂 4 个，全部落在**同一秒**：
/// <code>
/// 2026-11-26T10:46:50.871  L2Suspend  msedge (PID 21760)
/// 2026-11-26T10:46:50.880  L2Suspend  msedge (PID 15012)
/// ...（共 8 条，间隔不到 20ms）
/// </code>
///
/// 浏览器是多进程架构：主进程（browser）+ 渲染进程（renderer）+ GPU 进程 + utility 进程。
/// <list type="bullet">
/// <item>挂起**主进程** → 整个应用无响应，用户看到的是「浏览器卡死」</item>
/// <item>挂起**渲染进程** → 对应标签页白屏，其他标签页可能连带失效</item>
/// <item>挂起**GPU 进程** → 所有标签页渲染掉帧</item>
/// </list>
/// 逐进程判定看不出这些问题——每个进程单独看都「无窗口、低 CPU、空闲」。
/// 缺的那一问是「这些进程是一个整体吗」。
///
/// ## 判据方向
/// **只用于保护侧**（拒绝挂起），不用于判垃圾。判错的代价是「少挂起一个进程」，
/// 安全方向；反过来的代价是用户丢工作。
/// </summary>
public static class MultiProcessApps
{
    /// <summary>
    /// 族名 → 进程名（不含 .exe，小写）。
    ///
    /// 收录标准：**已知会是多进程架构**、且**用户会长时间开着**的应用。
    /// 只收能确证的——漏掉某个应用只是少一条保护，不会造成误伤。
    /// </summary>
    private static readonly Dictionary<string, string[]> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        // ---- 浏览器（Chromium / Gecko，全是多进程） ----
        ["msedge"] = new[]
        {
            "msedge", "msedgewebview2", "browser_broker", "msedge_proxy",
            "identity_helper", "msedgeupdate", "microsoftedgecp",
        },
        ["chrome"] = new[]
        {
            "chrome", "chrome_proxy", "googleupdate", "googlecrashhandler",
            "googlecrashhandler64",
        },
        ["firefox"] = new[] { "firefox", "plugin-container" },
        ["brave"] = new[] { "brave", "brave_crashpad_handler" },
        ["vivaldi"] = new[] { "vivaldi" },
        ["opera"] = new[] { "opera", "opera_crashreporter", "opera_autoupdate" },

        // ---- 聊天 / 办公（主进程 + 渲染 + 更新器，整族挂起会掉消息） ----
        ["qq"] = new[] { "qq", "qqprotect", "txplatform", "qqexternal", "qqdoctor" },
        ["weixin"] = new[] { "weixin", "wechat", "wechatappex", "wechatocr", "wechatservice" },
        ["dingtalk"] = new[] { "dingtalk" },
        ["wxwork"] = new[] { "wxwork", "wecom", "wxworkhelper" },
        ["feishu"] = new[] { "feishu" },
        ["slack"] = new[] { "slack" },
        ["discord"] = new[] { "discord", "discordptb", "discordcanary" },
        ["telegram"] = new[] { "telegram" },
        ["teams"] = new[] { "teams", "ms-teams" },
        ["zoom"] = new[] { "zoom" },

        // ---- 音乐 / 视频 / 会议（v0.100.0：主进程 + 辅助/更新器，整族挂起会断播/断会） ----
        ["qqmusic"] = new[] { "qqmusic", "qqmusicservice", "qqmusicexternal", "qqmusicup" },
        ["netease_music"] = new[] { "cloudmusic", "cloudmusichelper", "cloudmusicup" },
        ["wemeet"] = new[] { "wemeet", "wemeetapp" },
        ["douyin"] = new[] { "douyin", "douyinhelper" },
        ["jianying"] = new[] { "jianying", "jianyingpro" },
        ["bilibili"] = new[] { "bilibili", "bilibiliservice" },

        // ---- 常驻开发/协作客户端（Electron 类，同样多进程） ----
        ["zcode"] = new[] { "zcode" },
        ["vscode"] = new[] { "code", "code-helper" },
        ["cursor"] = new[] { "cursor" },
    };

    /// <summary>成员名 → 族名（构造时建一次）。</summary>
    private static readonly Dictionary<string, string> ByMember = BuildIndex();

    private static Dictionary<string, string> BuildIndex()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (family, members) in Families)
            foreach (var m in members)
                map[Normalize(m)] = family;
        return map;
    }

    /// <summary>去扩展名、转小写（不剥副本后缀：ProcessFamilyMap 的归一化更严格，按需选择）。</summary>
    private static string Normalize(string? name) => ProcessFamilyMap.Normalize(name, stripCopySuffix: false);

    /// <summary>该进程是否属于已知的多进程应用。</summary>
    public static bool IsMember(string? processName)
    {
        var n = Normalize(processName);
        return n.Length > 0 && ByMember.ContainsKey(n);
    }

    /// <summary>所属族名（诊断/日志用）；不属于任何已知族返回 null。</summary>
    public static string? FamilyOf(string? processName)
    {
        var n = Normalize(processName);
        if (n.Length == 0) return null;
        return ByMember.TryGetValue(n, out var family) ? family : null;
    }

    /// <summary>已知族清单（测试与诊断展示用）。</summary>
    public static IReadOnlyCollection<string> KnownFamilies => Families.Keys;

}
