namespace MemPilot.Services;

/// <summary>一条"已验证正常后台"记录。</summary>
public sealed record VerifiedProcessEntry(
    string Family,
    string[] Members,
    string Why,
    string VerifiedOn,
    string ReviewDue)
{
    /// <summary>复核到期（到期后该条目不再提供 Pass 保护，回到普通判定）。</summary>
    public bool IsStale(DateTime utcNow)
        => DateOnly.TryParse(ReviewDue, out var due) && due < DateOnly.FromDateTime(utcNow);
}

/// <summary>
/// 已验证正常后台名单（v0.31.0）——download-guard 的 <c>VerifiedWhitelist</c> 在进程域的等价物。
///
/// ## 为什么需要"硬判绿"
/// 四轴证据引擎的默认姿态是"数据不足 → Unknown"，这是对的（不能把"没观测过"当"没问题"）。
/// 但它有个副作用：一个进程只要**不**被判红就一直在候选边缘徘徊，
/// 每次建议评估都要为它算一遍证据、写一遍 Unknown 轴解释。
///
/// DG 的解法是 <c>VerifiedWhitelist</c>：实核过的官方软件直接给 **Pass**（硬反证），
/// 不是"减分"也不是"低风险"，是"这不是垃圾，别再算了"。
///
/// ## 收录纪律（比 DG 更保守）
/// 只收录**能明确溯源到系统或知名驱动/外设厂商**的后台。理由：
/// - 第三方软件随时可能加入推广组件，一旦"整个厂商"被白名单，垃圾也一起被放过；
/// - 系统组件与驱动/外设配套服务的行为高度稳定，误判代价也最高（动了会掉驱动）。
///
/// 用户自己的"偶用服务"（vivo 办公套件等）**不在此列**——它们属于
/// `ClassificationEngine.OnDemandServiceNames`，走"只杀不卸"的另一条路。
///
/// ## 与 DisposalGuard 的关系
/// 本名单只影响**垃圾判定**（证据引擎判 Pass），不影响安全不变式——
/// 即使某个进程在这里，DisposalGuard 的受保护/系统/服务规则照常生效。
/// </summary>
public static class VerifiedProcessWhitelist
{
    /// <summary>核验基准日。</summary>
    public const string VerifiedOn = "2026-12-03";
    /// <summary>复核到期（+90 天）。到期后条目自动失效，回到普通判定。</summary>
    public const string ReviewDue = "2027-03-03";

    private static readonly VerifiedProcessEntry[] Entries =
    {
        new(
            Family: "windows-core",
            Members: new[]
            {
                "svchost", "lsass", "csrss", "wininit", "winlogon", "services", "smss",
                "dwm", "explorer", "fontdrvhost", "ctfmon", "sihost", "taskhostw",
                "runtimebroker", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
                "textinputhost", "systemsettings", "applicationframehost",
            },
            Why: "Windows 自身组件：由 SCM/会话管理器拉起，服务或外壳宿主",
            VerifiedOn: VerifiedOn, ReviewDue: ReviewDue),

        new(
            Family: "windows-maintenance",
            Members: new[]
            {
                "tiworker", "trustedinstaller", "msmpeng", "mpcmdrun", "nissrv",
                "searchindexer", "wuauclt", "usoclient", "srtasks", "msmpeng",
            },
            Why: "Windows 更新/Defender/索引：按计划任务运行，任务结束自行退出",
            VerifiedOn: VerifiedOn, ReviewDue: ReviewDue),

        new(
            Family: "nvidia",
            Members: new[]
            {
                "nvcontainer", "nvdisplay.container.exe", "nvsphelper64", "nvtelemetry",
                "nvidia web helper", "nvcontainer", "nvsmartmax",
            },
            Why: "NVIDIA 驱动配套：容器承载控制面板与遥测，驱动运行必需",
            VerifiedOn: VerifiedOn, ReviewDue: ReviewDue),

        new(
            Family: "realtek",
            Members: new[] { "rtkauduservice64", "rtkngui64", "ravbg64", "rltkupdatetool" },
            Why: "Realtek 音频驱动配套服务",
            VerifiedOn: VerifiedOn, ReviewDue: ReviewDue),

        new(
            Family: "intel",
            Members: new[] { "igfxem", "igfxtray", "ipf_helper", "intelcphdcpsvc", "esrv_svc" },
            Why: "Intel 显卡/芯片组驱动配套",
            VerifiedOn: VerifiedOn, ReviewDue: ReviewDue),

        new(
            Family: "input-method",
            Members: new[] { "ctfmon", "chsime", "textinputhost", "imebroker" },
            Why: "输入法框架：前台无窗口但在为每次击键服务，动了会打不出字",
            VerifiedOn: VerifiedOn, ReviewDue: ReviewDue),
    };

    /// <summary>成员名 → 条目（构造时建一次）。</summary>
    private static readonly Dictionary<string, VerifiedProcessEntry> ByMember = BuildIndex();

    private static Dictionary<string, VerifiedProcessEntry> BuildIndex()
    {
        var map = new Dictionary<string, VerifiedProcessEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries)
            foreach (var m in e.Members)
                map[ProcessFamilyMap.Normalize(m)] = e;
        return map;
    }

    /// <summary>
    /// 该进程是否在已验证正常名单里（且条目未过期）。
    /// 命中即"这不是垃圾"——调用方应直接给 Pass，不再继续算证据。
    /// </summary>
    public static bool IsVerified(string? processName, DateTime utcNow)
    {
        var key = ProcessFamilyMap.Normalize(processName);
        if (key.Length == 0) return false;
        if (!ByMember.TryGetValue(key, out var entry)) return false;
        return !entry.IsStale(utcNow);
    }

    /// <summary>命中的条目（供解释文案）；未命中返回 null。</summary>
    public static VerifiedProcessEntry? Find(string? processName, DateTime utcNow)
        => ByMember.TryGetValue(ProcessFamilyMap.Normalize(processName), out var e) && !e.IsStale(utcNow) ? e : null;

    /// <summary>全部条目（规则卫生审计用）。</summary>
    public static IReadOnlyList<VerifiedProcessEntry> All => Entries;
}
