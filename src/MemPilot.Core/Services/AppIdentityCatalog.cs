using System.Text.RegularExpressions;

namespace MemPilot.Services;

/// <summary>应用身份来源（v0.76.0）。</summary>
public enum AppIdentitySource
{
    /// <summary>MemPilot 自己的多进程应用族（MultiProcessApps，v0.41.0）。</summary>
    MultiProcess,
    /// <summary>download-guard 的 A 级核验白名单（只读拷贝；见 Generated 部分与 tools/sync-dg-whitelist.py）。</summary>
    DownloadGuard,
}

/// <summary>一个应用身份的匹配结果（v0.76.0）。</summary>
public sealed record AppIdentityMatch(string FamilyKey, string DisplayName, AppIdentitySource Source);

/// <summary>download-guard 身份目录里的一条（只读拷贝；仅身份字段，不含域名/下载主机等 DG 专用数据）。</summary>
public sealed record DgIdentity(string Id, string[] Names, string[] Signers, string VerifiedOn, string ReviewDue)
{
    public bool IsExpired(DateTime utcNow)
        => DateOnly.TryParse(ReviewDue, out var due) && due < DateOnly.FromDateTime(utcNow.ToUniversalTime());
}

/// <summary>
/// 应用身份目录（v0.76.0，纯数据 + 纯函数，无 IO）。
///
/// 来源（只读拷贝，运行时**不依赖** download-guard）：
/// 1. MemPilot 现有 <see cref="MultiProcessApps"/>（多进程应用族，用于保护挂起）——直接复用；
/// 2. download-guard 的 <c>VerifiedWhitelist</c>（<c>D:\work\download-guard\src\DG.Core\VerifiedWhitelist.cs</c>）：
///    由 <c>tools/sync-dg-whitelist.py</c> 只读解析生成 <see cref="DgEntries"/>（见 AppIdentityCatalog.Generated.cs）。
///
/// 匹配顺序（白名单式枚举，不做前缀贪婪匹配；未知不猜）：
/// ① 进程名归一到 <see cref="MultiProcessApps"/> 的族（规范族键，如 WeChat.exe/Weixin.exe/WeChatAppEx.exe → weixin）；
/// ② 进程名命中 DG 条目的别名（英文名归一后直接相等；中文别名与显示名映射见 AliasProcessNames）；
/// ③ 发布者/签名主体包含 DG 的 Signer 主体名——仅当该签名主体**只对应一个条目**且该条目**不是多进程应用族**
///    （仅凭 Microsoft/Tencent 这类厂商签名无法区分具体产品，会把大量系统进程误归到一个应用，如 VSCode）；
/// 过期条目（ReviewDue 已过）不参与匹配——判定标准与 DG 白名单的复核周期一致。
/// </summary>
public static partial class AppIdentityCatalog
{
    /// <summary>生成片段（tools/sync-dg-whitelist.py 产出）：DG 身份目录只读拷贝。</summary>
    private static readonly DgIdentity[] DgEntries = AppIdentityCatalogData.DgEntries;

    /// <summary>DG 条目的 display name 用：取第一个英文别名（避免把中文名当族键）；找不到就回退第一个别名。</summary>
    private static string DisplayNameOf(DgIdentity e)
    {
        foreach (var n in e.Names)
        {
            if (n.Length > 0 && n.Any(c => c < 0x80)) return n;
        }
        return e.Names.Length > 0 ? e.Names[0] : e.Id;
    }

    /// <summary>
    /// 中文/显示别名 → 进程名（小写、不含 .exe）映射；用于 DG Names 里没有英文进程名的条目。
    /// 只收能确证对应进程名的；漏掉只是少一条匹配（安全方向）。
    /// 值指向 MultiProcessApps 已确认的族成员名（如钉钉→dingtalk），使两者归到同一应用。
    /// </summary>
    private static readonly Dictionary<string, string> DgAliasToProcess = new(StringComparer.OrdinalIgnoreCase)
    {
        ["微信"] = "weixin",
        ["WeChat"] = "weixin",
        ["Weixin"] = "weixin",
        ["wps"] = "wps",
        ["WPS"] = "wps",
        ["wpsoffice"] = "wps",
        ["钉钉"] = "dingtalk",
        ["DingTalk"] = "dingtalk",
        ["Chrome"] = "chrome",
        ["googlechrome"] = "chrome",
        ["Git"] = "git",
        ["VSCode"] = "code",
        ["visualstudiocode"] = "code",
        ["Python"] = "python",
        ["7-Zip"] = "7z",
        ["7zip"] = "7z",
        ["Bandizip"] = "bandizip",
        ["QQ"] = "qq",
        ["腾讯QQ"] = "qq",
        ["企业微信"] = "wxwork",
        ["WeCom"] = "wxwork",
        ["飞书"] = "feishu",
        ["Feishu"] = "feishu",
        ["Lark"] = "feishu",
        ["迅雷"] = "thunder",
        ["Thunder"] = "thunder",
        ["Xunlei"] = "thunder",
        ["百度网盘"] = "baidunetdisk",
        ["BaiduNetdisk"] = "baidunetdisk",
        ["阿里云盘"] = "adrive",
        ["AliyunDrive"] = "adrive",
        ["aDrive"] = "adrive",
        ["夸克"] = "quark",
        ["Quark"] = "quark",
        ["搜狗输入法"] = "sogouinput",
        ["SogouInput"] = "sogouinput",
        ["搜狗拼音"] = "sogouinput",
        ["火绒"] = "huorong",
        ["Huorong"] = "huorong",
        ["火绒安全"] = "huorong",
        ["360安全卫士"] = "360safeguard",
        ["360SafeGuard"] = "360safeguard",
        ["QQ音乐"] = "qqmusic",
        ["QQMusic"] = "qqmusic",
        ["腾讯会议"] = "wemeet",
        ["TencentMeeting"] = "wemeet",
        ["wemeet"] = "wemeet",
        ["微信输入法"] = "wetype",
        ["WeChatInput"] = "wetype",
        ["微信键盘"] = "wetype",
        ["抖音"] = "douyin",
        ["Douyin"] = "douyin",
        ["剪映"] = "jianying",
        ["JianYing"] = "jianying",
        ["CapCut"] = "jianying",
        ["Everything"] = "everything",
        ["千牛"] = "qianniu",
        ["Qianniu"] = "qianniu",
        ["ShareX"] = "sharex",
        ["Rufus"] = "rufus",
        ["Obsidian"] = "obsidian",
        ["Audacity"] = "audacity",
        ["VLC"] = "vlc",
        ["VLCMediaPlayer"] = "vlc",
        ["GIMP"] = "gimp",
        ["CCleaner"] = "ccleaner",
        ["RevoUninstaller"] = "revouninstaller",
        ["Revo Uninstaller"] = "revouninstaller",
        ["网易云音乐"] = "cloudmusic",
        ["NetEaseCloudMusic"] = "cloudmusic",
        ["CloudMusic"] = "cloudmusic",
        ["讯飞输入法"] = "iflyime",
        ["iFlytekInput"] = "iflyime",
        ["讯飞"] = "iflyime",
        ["腾讯电脑管家"] = "qqpcmgr",
        ["TencentPCManager"] = "qqpcmgr",
        ["电脑管家"] = "qqpcmgr",
        ["哔哩哔哩"] = "bilibili",
        ["B站"] = "bilibili",
        ["向日葵"] = "sunlogin",
        ["SunLogin"] = "sunlogin",
        ["向日葵远程控制"] = "sunlogin",
        ["ToDesk"] = "todesk",
        ["有道词典"] = "youdaodict",
        ["YoudaoDict"] = "youdaodict",
        ["有道"] = "youdaodict",
        ["印象笔记"] = "evernote",
        ["Evernote"] = "evernote",
        ["Yinxiang"] = "evernote",
        ["OBS"] = "obs64",
        ["OBSStudio"] = "obs64",
        ["OBS Studio"] = "obs64",
        ["NodeJS"] = "node",
        ["nodejs"] = "node",
        ["Node.js"] = "node",
    };

    private static readonly Dictionary<string, DgIdentity> DgById;
    private static readonly Dictionary<string, DgIdentity> DgByProcessName;
    private static readonly Dictionary<string, List<DgIdentity>> DgBySigner;
    private static readonly Dictionary<string, string> MultiDisplay;
    private static readonly HashSet<string> MultiProcessFamilySet = new(
        MultiProcessApps.KnownFamilies, StringComparer.OrdinalIgnoreCase);

    /// <summary>DG 条目 Id 与 MultiProcessApps 族名的归并映射（同一应用的两种命名 → 同一个规范族键）。</summary>
    private static readonly Dictionary<string, string> DgFamilyCanonical = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wechat"] = "weixin",
        ["wecom"] = "wxwork",
        // v0.100.0：DG 条目 id 与 MultiProcessApps 族键归并（避免同一应用拆两行）
        ["tencent_meeting"] = "wemeet",
    };

    private static string FamilyOfDg(DgIdentity e)
        => DgFamilyCanonical.TryGetValue(e.Id, out var family) ? family : e.Id;

    private static string DisplayOfDg(DgIdentity e)
    {
        var family = FamilyOfDg(e);
        return MultiDisplay.TryGetValue(family, out var d) ? d : DisplayNameOf(e);
    }

    static AppIdentityCatalog()
    {
        DgById = new Dictionary<string, DgIdentity>(StringComparer.OrdinalIgnoreCase);
        DgByProcessName = new Dictionary<string, DgIdentity>(StringComparer.OrdinalIgnoreCase);
        DgBySigner = new Dictionary<string, List<DgIdentity>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in DgEntries)
        {
            DgById[e.Id] = e;
            foreach (var s in e.Signers)
            {
                if (string.IsNullOrWhiteSpace(s)) continue;
                if (!DgBySigner.TryGetValue(s, out var list)) DgBySigner[s] = list = new List<DgIdentity>();
                if (!list.Contains(e)) list.Add(e);
            }
            foreach (var n in e.Names)
            {
                if (DgAliasToProcess.TryGetValue(n, out var proc))
                    DgByProcessName.TryAdd(proc, e);
            }
            // 英文名/数字名的别名本身就是进程名（如 chrome / python）
            foreach (var n in e.Names)
            {
                if (n.Length > 0 && n.All(c => c < 0x80) && Regex.IsMatch(n, @"^[A-Za-z0-9][A-Za-z0-9_.\- ]*$"))
                {
                    var key = ProcessFamilyMap.Normalize(n, stripCopySuffix: false);
                    if (key.Length > 0) DgByProcessName.TryAdd(key, e);
                }
            }
        }

        MultiDisplay = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fam in MultiProcessApps.KnownFamilies)
            MultiDisplay[fam] = fam switch
            {
                "msedge" => "Microsoft Edge",
                "chrome" => "Chrome",
                "firefox" => "Firefox",
                "brave" => "Brave",
                "vivaldi" => "Vivaldi",
                "opera" => "Opera",
                "qq" => "QQ",
                "weixin" => "微信 / WeChat",
                "dingtalk" => "钉钉",
                "wxwork" => "企业微信",
                "feishu" => "飞书",
                "slack" => "Slack",
                "discord" => "Discord",
                "telegram" => "Telegram",
                "teams" => "Microsoft Teams",
                "zoom" => "Zoom",
                "qqmusic" => "QQ音乐 / QQ Music",
                "netease_music" => "网易云音乐 / NetEase Cloud Music",
                "wemeet" => "腾讯会议 / Tencent Meeting",
                "douyin" => "抖音 / Douyin",
                "jianying" => "剪映 / Jianying",
                "bilibili" => "哔哩哔哩 / Bilibili",
                "zcode" => "ZCode",
                "vscode" => "VS Code",
                "cursor" => "Cursor",
                _ => fam
            };
    }

    /// <summary>工具/开发类身份（用于统计与「整族 L4 禁止」判定）。</summary>
    private static readonly HashSet<string> DevToolKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "git", "python", "nodejs", "vscode", "zcode", "cursor", "obs", "vlc", "everything", "sharex",
        "obsidian", "audacity", "gimp", "rufus", "bandizip", "7zip", "ccleaner", "revo_uninstaller",
    };

    /// <summary>通用运行时族的规范族键（v0.87.0，R23-01）：同名进程跨项目归成同一族，
    /// 因此不允许「整族一键 L4」——只能展示/压缩，或按 PID 单独处理。
    /// 只收真正是「运行环境」的键：git / python / nodejs。vscode、zcode、cursor 等
    /// 是单一应用的进程名族，不跨项目，仍走普通确认流程。</summary>
    private static readonly HashSet<string> GenericRuntimeFamilyKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "git", "python", "nodejs",
    };

    /// <summary>该族键是否属于通用运行时（弱归属：仅按进程名，不构成整族 L4 依据）。</summary>
    public static bool IsGenericRuntimeFamily(string? familyKey)
    {
        if (string.IsNullOrWhiteSpace(familyKey)) return false;
        var raw = familyKey.Trim();
        // 调用方传 familyKey（"python" / "nodejs" / "git"）或进程名（"python.exe"）都可以；
        // 归一后再查表，并额外兼容 "nodejs" ↔ "node" 两种写法。
        var norm = ProcessFamilyMap.Normalize(raw, stripCopySuffix: true);
        if (norm == "node") norm = "nodejs";
        return GenericRuntimeFamilyKeys.Contains(norm);
    }

    /// <summary>全部 DG 条目（生成片段 + 只读拷贝；测试与诊断用）。</summary>
    public static IReadOnlyList<DgIdentity> AllDgEntries => DgEntries;

    /// <summary>
    /// 解析一个进程的应用身份。未知返回 null（不猜）。
    /// </summary>
    public static AppIdentityMatch? Resolve(string? processName, string? signatureSubject, DateTime utcNow, bool signatureVerified = false)
    {
        var norm = ProcessFamilyMap.Normalize(processName, stripCopySuffix: true);
        if (norm.Length > 0)
        {
            var mf = MultiProcessApps.FamilyOf(processName);
            var dgHit = DgByProcessName.TryGetValue(norm, out var dg) && !dg.IsExpired(utcNow) ? dg : null;
            if (mf != null)
            {
                // 多进程应用族是规范族键（Weixin.exe / WeChat.exe / WeChatAppEx.exe 归并到同一个 weixin 族）；
                // 显示名优先用统一的 MultiDisplay（"微信 / WeChat"），避免 DG 英文别名把同一应用拆两行。
                return new AppIdentityMatch(mf, MultiDisplay.TryGetValue(mf, out var d) ? d : (dgHit != null ? DisplayNameOf(dgHit) : mf),
                    AppIdentitySource.MultiProcess);
            }
            if (dgHit != null)
            {
                var family = FamilyOfDg(dgHit);
                return new AppIdentityMatch(family, DisplayOfDg(dgHit), AppIdentitySource.DownloadGuard);
            }
        }

        // 发布者/签名主体兜底（仅当进程名未命中；条目未过期；签名主体唯一且不是多进程应用族）
        // v0.84.0（R-04）：只接受 WinVerifyTrust 验证通过的签名主体。Company 是未验证的
        // PE 版本信息，任何人可伪造，不再参与归属。
        var publisher = signatureVerified && !string.IsNullOrWhiteSpace(signatureSubject) ? signatureSubject : "";
        if (publisher.Length > 0)
        {
            foreach (var e in DgEntries)
            {
                if (e.IsExpired(utcNow) || e.Signers.Length == 0) continue;
                // 多进程应用族（Microsoft→VSCode、Tencent→WeChat、Google→Chrome 等）的厂商签名覆盖多个产品，
                // 仅凭签名会把大量系统/其它进程误归到一个应用——不猜。
                if (MultiProcessFamilySet.Contains(FamilyOfDg(e))) continue;
                foreach (var s in e.Signers)
                {
                    if (s.Length < 4) continue;
                    // 同一签名主体对应多个条目时无法区分是哪个应用——不猜。
                    if (!DgBySigner.TryGetValue(s, out var same) || same.Count != 1) continue;
                    if (publisher.Contains(s, StringComparison.OrdinalIgnoreCase))
                        return new AppIdentityMatch(FamilyOfDg(e), DisplayOfDg(e), AppIdentitySource.DownloadGuard);
                }
            }
        }
        return null;
    }

    /// <summary>摘要（诊断/文档用）。</summary>
    public static string Summary
    {
        get
        {
            var total = DgEntries.Length;
            var expired = DgEntries.Count(e => e.IsExpired(DateTime.UtcNow));
            return $"DG whitelist {total} entries ({expired} expired); MultiProcessApps {MultiProcessApps.KnownFamilies.Count} families";
        }
    }
}
