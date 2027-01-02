using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>处置动作级别（与 CleanupActionLevel 对应，但只保留"会动进程"的四档）。</summary>
public enum DisposalKind
{
    L1Trim,
    L2Suspend,
    L3Close,
    L4Kill,
    /// <summary>
    /// 降低内存优先级（v0.107.0）：右键菜单「降低内存优先级」。
    /// 输入法组件硬拒绝——与 L1 压缩同一机理（热路径读回），且菜单项看起来无害、容易误点。
    /// </summary>
    LowerMemoryPriority,
    /// <summary>
    /// 开启 EcoQoS（v0.107.0）：右键菜单「开启 EcoQoS」。
    /// 输入法组件硬拒绝——持久调度降级，进程重启才复位。
    /// </summary>
    EcoOn,
    /// <summary>
    /// 挂起线程（v0.107.0）：线程窗口 TID 级挂起。
    /// 输入法组件硬拒绝——挂起输入法线程 = 打字卡死。
    /// </summary>
    ThreadSuspend
}

/// <summary>
/// 拒绝原因。稳定枚举（不是字符串）：UI 可本地化，日志可统计，
/// 新增原因不会破坏既有数据。
/// </summary>
public enum DisposalReject
{
    None = 0,
    Invalid,
    /// <summary>MemPilot 自己。</summary>
    Self,
    /// <summary>租约调用方及其子树（硬不变式）。</summary>
    LeaseCaller,
    /// <summary>受保护 / 系统进程 / 服务 / 用户保护名单。</summary>
    Protected,
    /// <summary>分类上不能动：系统/驱动/安全/反作弊/游戏/容器/未识别。</summary>
    Category,
    /// <summary>用途是工作/娱乐/AI。</summary>
    Workload,
    /// <summary>当前模式 KeepPattern 命中。</summary>
    ModeKeep,
    /// <summary>白名单 / 已挂起。</summary>
    Whitelisted,
    /// <summary>当前正在使用：前台 / 发声 / 刚启动 / CPU 或 IO 忙。</summary>
    InUse,
    /// <summary>游戏/反作弊活跃，本轮只允许最保守的 L1。</summary>
    GameActive,
    /// <summary>AI 生成活跃（v0.37.0），本轮只允许最保守的 L1。</summary>
    AiActive,
    /// <summary>
    /// 网络基础设施（v0.40.1，P0）：代理/VPN/虚拟网卡内核。
    /// 压缩它们的工作集 = 网络卡顿甚至断连。见 <see cref="DisposalGuard.NetworkInfraNames"/>。
    /// </summary>
    NetworkInfra,
    /// <summary>
    /// 用户今天用过它（v0.40.2）：压缩/挂起会让"切回去"卡一顿。
    ///
    /// 属**偏好性**拒绝（手动可越过）。判据是 <c>ProcessInfo.IdleMinutes</c>——
    /// 它由 <see cref="UnusedDetector"/> 每轮按"最近一次真实使用"回填，
    /// 是仓库里唯一"用户真的用过"的证据源。见 <see cref="DisposalGuard.Check"/> 第 ⑤ 问。
    /// </summary>
    RecentlyActive,
    /// <summary>生长迟滞：上次压完没涨回来，无需重复压。</summary>
    GrowthHysteresis,
    /// <summary>
    /// 多进程应用（v0.41.0）：浏览器/聊天软件的整族挂起会让应用无响应。
    /// 只拒绝 L2/L3/L4，**L1 压缩仍然允许**（见 <see cref="DisposalGuard.Check"/>）。
    /// </summary>
    MultiProcessApp,
    /// <summary>
    /// 输入法组件（v0.43.0）：引擎/候选窗渲染器/管理服务。
    ///
    /// 与 <see cref="MultiProcessApp"/> 不同——它拒绝**全部四档** L1/L2/L3/L4。
    /// 为什么连 L1 压缩也要拒：输入法引擎的工作集被换出后，**每一次击键**都要
    /// 从页面文件把候选词模型读回来，表现为"打字卡"。这正是 v0.40.1 网络内核
    /// 的同一个机理（压缩 → 热路径读回 → 体感卡顿），只是热路径从"收发包"变成"敲键盘"。
    ///
    /// 见 <see cref="DisposalGuard.InputMethodNames"/>。
    /// </summary>
    InputMethod,
    /// <summary>
    /// 自有项目（v0.89.0）：独立归属状态（不是垃圾、不是普通保留）。
    ///
    /// 与 <see cref="Whitelisted"/> 同属**偏好性**拒绝：自动路径（清理/自动处置/
    /// 租约候选/腾内存计划）一律排除；手动明确选择（ManualOverride=true）仍可越过，
    /// 由 UI 确认框标注「自有项目」。不是安全不变式——受保护/系统/分类/租约仍在它之前。
    /// </summary>
    OwnProject,
    /// <summary>
    /// 策略规则（v0.91.0）：按应用/项目的保护·白名单·仅自动压缩。
    ///
    /// 与 <see cref="OwnProject"/> 同属**偏好性**拒绝（手动可越过）：
    /// - <see cref="PolicyMode.Whitelist"/> / <see cref="PolicyMode.Protect"/>：自动路径一律拒绝；
    /// - <see cref="PolicyMode.TrimOnly"/>：自动路径只允许 L1 压缩，L2/L3/L4 自动拒绝；
    /// - <see cref="PolicyMode.AllowAuto"/> / <see cref="PolicyMode.TrimOnly"/> 在
    ///   <see cref="DisposalContext.PolicyOptIn"/> 为 true（自动清理/垃圾清扫/开机清理）时
    ///   放宽 <see cref="Workload"/> 与 <see cref="RecentlyActive"/> 两条偏好拒绝；安全不变式不放宽。
    /// </summary>
    Policy
}

/// <summary>一次处置判定的上下文。所有字段都是"调用方已知的事实"，Guard 本身不读系统状态。</summary>
public sealed class DisposalContext
{
    /// <summary>当前前台 PID（0 = 未知）。</summary>
    public int ForegroundPid { get; init; }
    /// <summary>正在发声的 PID 集合。</summary>
    public IReadOnlySet<int> AudioPids { get; init; } = new HashSet<int>();
    /// <summary>白名单（进程名/路径子串）。</summary>
    public IReadOnlyCollection<string> Whitelist { get; init; } = Array.Empty<string>();
    /// <summary>租约调用方子树（硬不变式，优先于一切）。</summary>
    public IReadOnlySet<int>? LeaseExcludedPids { get; init; }
    /// <summary>游戏/反作弊是否活跃（由 TrimSelection.IsGameActive 计算）。</summary>
    public bool GameActive { get; init; }
    /// <summary>
    /// AI 生成任务是否活跃（v0.37.0，由 <see cref="TrimSelection.IsAiActive"/> 计算）。
    ///
    /// 为什么需要：游戏有"活跃态收紧"，AI 没有——同一个风险只保护了一半。
    /// 跑扩散模型时 CPU 常很低（在等 GPU），恰好落进"看起来没在干活"的区间；
    /// 压它的工作集会让模型/张量从页面文件重新读回，直接拖慢出图。
    /// </summary>
    public bool AiActive { get; init; }
    /// <summary>最小存活秒数（0 = 不检查）。</summary>
    public int MinAgeSeconds { get; init; }
    /// <summary>当前本地时间（判定"刚启动"用）。</summary>
    public DateTime Now { get; init; } = DateTime.Now;
    /// <summary>该进程上次压完后的工作集（0 = 无记录，不做迟滞）。</summary>
    public Func<ProcessInfo, long>? LastPostTrimBytes { get; init; }
    /// <summary>
    /// 用户显式手动操作（右键菜单）。会越过"用途/模式/生长迟滞/游戏态收紧"这类**偏好性**拒绝，
    /// 但绝不越过安全不变式（受保护/系统/服务/分类/租约调用方/前台/发声）。
    /// </summary>
    public bool ManualOverride { get; init; }

    /// <summary>
    /// 自动清理上下文（v0.91.0）：仅模式自动清理 / 垃圾清扫 / 开机清理置 true。
    /// 为 true 时，策略模式 <see cref="PolicyMode.AllowAuto"/> / <see cref="PolicyMode.TrimOnly"/>
    /// 可放宽 Workload 与 RecentlyActive 两条**偏好性**拒绝（安全不变式不受影响）。
    /// 租约、批量压缩、项目强制结束等上下文保持 false（不放开）。
    /// </summary>
    public bool PolicyOptIn { get; init; }

    /// <summary>
    /// **今天被用户真实使用过**的进程名（v0.40.2）。
    ///
    /// 数据来源：<see cref="BehaviorLedger"/> 的 <c>LastActiveUtc</c>（本地日界），
    /// 由调用方填充（自动路径必须填，否则这条守卫静默失效——见下）。
    ///
    /// 为什么不能改用 <c>ProcessInfo.IdleMinutes</c>：那个字段只在
    /// <see cref="UnusedDetector.Detect"/> 里填，而 <see cref="ResidentEngine"/> 的自动处置
    /// 路径（AutoCleanup / CommitRelief / FloorTrim / JunkSweep）**从不调用它**，
    /// 于是 IdleMinutes 在自动路径上恒为 0 → "今天用过"永远判不出来 →
    /// 守卫看起来加了，实际一次都不会触发。这正是本项目反复返工的形态。
    ///
    /// 判据语义刻意保守：**今天只要有过一次可见活动就算"用过"**。
    /// 代价是"今天用过但已闲置 8 小时"的进程也不压；收益是用户切回微信/浏览器时不会卡。
    /// 这个取舍是明确的：内存晚一点释放的代价，远小于用户体感卡顿。
    /// </summary>
    public IReadOnlySet<string>? TodayActiveNames { get; init; }

    /// <summary>生长迟滞阈值：压完涨回超过这个量才值得再压（对齐 TrimFlow 的 +8MB）。</summary>
    public const long GrowthHysteresisBytes = 8L * 1024 * 1024;

    /// <summary>游戏态下 L1 的 CPU 上限（比平时的 5% 严得多）。</summary>
    public const double GameActiveMaxCpuPercent = 1.0;
    /// <summary>游戏态下 L1 的 IO 上限。</summary>
    public const long GameActiveMaxIoBytesPerSec = 256 * 1024;
}

/// <summary>判定结果。Allowed=false 时 Reason 说明为什么。</summary>
public readonly record struct DisposalVerdict(bool Allowed, DisposalReject Reason, string Detail)
{
    public static DisposalVerdict Ok() => new(true, DisposalReject.None, "");
    public static DisposalVerdict Reject(DisposalReject reason, string detail)
        => new(false, reason, detail);
}

/// <summary>
/// **单一处置安全网关**（v0.30.0）。
///
/// ## 为什么必须收敛到一个函数
/// 2026-11-30 的事故暴露的不是"漏了某条规则"，而是**架构问题**：安全判定散落在每个
/// 处置入口，各自手写一份排除列表。当时的状态是——
///
/// | 入口 | 排除游戏 | 排除 AI | 看 Workload | 看 ModeKeep |
/// |---|---|---|---|---|
/// | 一键腾内存 | 是 | 是 | 是 | 是 |
/// | FloorTrim | 是 | 是 | 是 | 是 |
/// | 腾内存计划 | **否** | **否** | **否** | **否** |
/// | 首页一键回收 | **否** | **否** | **否** | 是 |
/// | 模式自动清理 | **否** | **否** | **否** | 是 |
/// | 自动清扫 | 只看全屏 | **否** | **否** | **否** |
///
/// 修一条路，旁边还有四条。这不是打补丁能解决的——**新入口出现时必然会再漏一次**。
///
/// ## 设计约束
/// 1. **纯函数**：不读系统、不写日志、不处置。所有输入来自 <see cref="DisposalContext"/>，
///    因此每个判定组合都能单测（包括"游戏态 + 有窗口 + L1"这种现实组合）。
/// 2. **顺序即优先级**：安全不变式（身份/分类/租约）永远在偏好（用途/模式/迟滞）之前。
///    手动操作可以越过偏好，不能越过不变式。
/// 3. **单一实现**：<see cref="TrimSelection.ExplainUnsafe"/> 与
///    <see cref="JunkSafetyFilter.IsEligible"/> 都改为对它的封装，不再各写一份。
/// </summary>
public static class DisposalGuard
{
    /// <summary>
    /// 网络基础设施进程名（v0.40.1，P0 事故修复）。
    ///
    /// ## 事故（2026-12-06）
    /// 用户玩微信麻将在中途断连。审计日志显示代理内核被反复压缩过：
    /// ```
    /// 2026-12-02 04:07  L1TrimAll  压缩: ..., FlClashCore×2, FlClash, ..., tailscaled, ...
    /// 2026-12-02 12:16  L1TrimAll  压缩: ..., FlClashCore×2, tailscaled×2, ...
    /// 2026-12-03 01:44 / 02:01 / 02:28 / 04:30  同上
    /// ```
    /// 压缩把代理内核的工作集换出到页面文件；它处理网络包时要读回，
    /// 期间请求堆积 → 表现为"网络卡了一下"。浏览器有重试能掩盖，实时对战游戏会直接掉线。
    ///
    /// ## 为什么必须放在 DisposalGuard
    /// 名单原本只存在于 `LeaseHardPlanner.DefaultDenyNames`（硬租约路径）。
    /// 但 L1/L2/L3/L4 的**全部**处置入口都走 `DisposalGuard.Check`——
    /// 只有放在这里才能覆盖「一键腾内存」「低可用兜底」「自动清扫」等所有路径。
    ///
    /// ## 为什么是"软"拒绝
    /// 用户手动操作可以越过它（见 <see cref="DisposalContext.ManualOverride"/>）——
    /// 那是明确的人工意图，不该被工具否决。但它不能被自动路径越过。
    /// </summary>
    public static readonly IReadOnlyList<string> NetworkInfraNames = new[]
    {
        // 代理 / 分流内核
        "FlClashCore", "FlClash", "clash", "clash-meta", "mihomo", "verge-mihomo",
        "clash-verge", "clash-win64", "sing-box", "v2ray", "v2rayN", "xray",
        "hysteria", "hysteria2", "trojan", "naive", "naiveproxy",
        // VPN / 远程访问 / Mesh
        "tailscaled", "tailscale", "tailscale-ipn", "wireguard", "wg",
        "openvpn", "openvpnserv", "zerotier-one", "zerotier", "netbird", "cloudflared",
        // 虚拟网卡 / 桥接 / 隧道
        "wintun", "tap-windows", "tun2socks", "proxifier", "proxifierstd",
    };

    private static readonly HashSet<string> NetworkInfraSet =
        new(NetworkInfraNames, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 该进程是否为网络基础设施（v0.40.1）。名字去扩展名后精确匹配，
    /// 不做子串匹配——避免把 `clashy-notepad` 之类误挡。
    /// </summary>
    public static bool IsNetworkInfra(string? processName)
    {
        var n = ProcessFamilyMap.Normalize(processName);
        return n.Length > 0 && NetworkInfraSet.Contains(n);
    }

    /// <summary>
    /// 输入法组件进程名（v0.43.0，P1）。
    ///
    /// ## 缺陷现场（2026-12-07）
    /// 用户报告"用微信输入法有时候感觉它很卡"。真机实测：
    /// <code>
    /// wetype_server    Private 632 MB / WorkingSet 183 MB   ← 449 MB 被换出到页面文件
    /// wetype_service   内存优先级 NORMAL(5)
    /// wetype_renderer  内存优先级 NORMAL(5)
    /// wetype_server    内存优先级 LOW(2)                    ← 只有引擎被降级
    /// </code>
    /// 输入法引擎的工作集一旦被换出，**每一次击键**都要从页面文件把候选词模型读回来。
    /// 这与 v0.40.1 的网络内核是同一个机理：压缩 → 热路径读回 → 体感卡顿。
    ///
    /// ## 为什么必须放在 DisposalGuard
    /// 与 <see cref="NetworkInfraNames"/> 同理：L1/L2/L3/L4 的**全部**处置入口都走
    /// <see cref="Check"/>。此前输入法只有 <see cref="LongResidentAdvisor.IsSuspendUnsafe"/>
    /// 挡**挂起**，压缩路径完全没有防护。
    ///
    /// 另外 <see cref="CleanupEngine.IsEcoQosSafe"/> 只看"有没有可见窗口"——
    /// 而输入法后台服务**天然没有窗口**，会被打上 EcoQoS + MEMORY_PRIORITY_VERY_LOW。
    /// 那是持久状态改变（进程重启才复位），比压缩本身后果更重。
    ///
    /// ## 收录边界
    /// 只收**输入法引擎/渲染器/管理服务/主程序**，不含更新器——
    /// 更新器（如 `wetype_update`）是为了自己活着而活着，清理它不影响打字。
    /// 判错的代价是"少清理一个更新器"，安全方向。
    /// </summary>
    public static readonly IReadOnlyList<string> InputMethodNames = new[]
    {
        // 微信输入法：引擎 / 候选窗渲染 / 管理服务 / 主程序
        "wetype_server", "wetype_renderer", "wetype_service", "wetype",
        // 搜狗拼音（引擎 + 服务）
        "sogouimebs", "sogouinput", "sgim_srv", "sgim_ime", "sgtool",
        // QQ 拼音
        "QQPinyin", "qpysvc", "qqpyconfig", "qqpytray",
        // 百度输入法
        "BaiduPinyinIME", "baiduime", "bdime",
        // 讯飞输入法
        "iFlyIME", "iflyinput", "iflyime",
        // 微软拼音（ctfmon 已在 SystemShellNames 里，这里补 IME 进程）
        "ChsIME", "InputPersonalization",
    };

    private static readonly HashSet<string> InputMethodSet =
        new(InputMethodNames, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 该进程是否为输入法组件（v0.43.0）。名字去扩展名后精确匹配，
    /// 不做子串匹配——避免把 `wetype_updater` 之类误挡。
    /// </summary>
    public static bool IsInputMethod(string? processName)
    {
        var n = ProcessFamilyMap.Normalize(processName);
        return n.Length > 0 && InputMethodSet.Contains(n);
    }

    /// <summary>判定一个进程是否允许执行指定处置。</summary>
    public static DisposalVerdict Check(ProcessInfo p, DisposalKind kind, DisposalContext ctx)
    {
        if (p == null || ctx == null) return DisposalVerdict.Reject(DisposalReject.Invalid, "无效参数");

        // ---------- ① 安全不变式（手动操作也不能越过） ----------

        // MemPilot 自己：托盘模式下它"无窗口、低 CPU"，任何路径都不该动它
        if (p.Pid == Environment.ProcessId)
            return DisposalVerdict.Reject(DisposalReject.Self, "MemPilot 自身");

        // 租约调用方子树：无论分类如何都不例外（v0.23.0 硬不变式）
        if (ctx.LeaseExcludedPids != null && ctx.LeaseExcludedPids.Contains(p.Pid))
            return DisposalVerdict.Reject(DisposalReject.LeaseCaller, "租约调用方及其子树");

        // 保护身份
        if (p.IsProtected || p.IsSystemProcess || p.IsService)
            return DisposalVerdict.Reject(DisposalReject.Protected,
                p.UserProtected ? "用户保护名单" : "受保护/系统/服务进程");

        // v0.107.0：输入法组件不得被降低内存优先级 / 开启 EcoQoS / 挂起线程——即使手动。
        //
        // 与「手动结束输入法」（ManualOverride 可越过）不同：这三个菜单项看起来无害，
        // 但直接命中 v0.43.0 的机理（工作集/调度被降级 → 每次击键从页面文件读回 → 打字卡）。
        // 真机现场（2027-01-02）：wetype_server 被降为 LOW(2) 后私有 665 MB 只留 36–120 MB 工作集。
        if (kind is (DisposalKind.LowerMemoryPriority or DisposalKind.EcoOn or DisposalKind.ThreadSuspend)
            && IsInputMethod(p.Name))
            return DisposalVerdict.Reject(DisposalReject.InputMethod,
                $"{p.Name} 是输入法组件，{kind} 会让打字卡顿（即使手动也拒绝）");

        // 分类：这些类别"可能正在被使用"，或处置会破坏子系统
        switch (p.Category)
        {
            case ProcessCategory.SystemCritical:
            case ProcessCategory.SystemService:
            case ProcessCategory.Driver:
            case ProcessCategory.SecuritySoftware:
            case ProcessCategory.AntiCheat:
            case ProcessCategory.Game:
            case ProcessCategory.GameLauncher:
            case ProcessCategory.AiImageVideo:
            case ProcessCategory.ContainerVm:   // vmmemWSL 等：压缩 = 把整个 WSL 换出
            case ProcessCategory.Unknown:       // 看不懂的，不碰
                return DisposalVerdict.Reject(DisposalReject.Category, $"分类 {p.Category}");
        }

        // 正在使用（前台 / 发声）：手动操作也不越过——用户此刻正在用它的窗口
        if (p.Pid == ctx.ForegroundPid)
            return DisposalVerdict.Reject(DisposalReject.InUse, "当前前台进程");
        if (p.AudioActive || ctx.AudioPids.Contains(p.Pid))
            return DisposalVerdict.Reject(DisposalReject.InUse, "正在发声");

        // ---------- ② 偏好性拒绝（手动操作可越过） ----------

        if (!ctx.ManualOverride)
        {
            // v0.89.0：自有项目独立归属——自动路径全部排除；手动操作（manualOverride=true）可越过，
            // 由 UI 确认框标注「自有项目」。放在偏好层最前，属于候选排除而不是新的安全不变式。
            if (p.IsOwnProject)
                return DisposalVerdict.Reject(DisposalReject.OwnProject, "自有项目（仅自动路径排除；手动操作可越过）");
            // v0.91.0：策略规则（按应用/项目）——只加偏好层，不动上面任何安全不变式。
            // 白名单/保护：自动路径全拒（手动可越过，Protect 由 UI 确认框标注）；
            // 仅自动压缩：自动路径最多 L1；允许自动/仅压缩在自动清理上下文（PolicyOptIn）放宽两条偏好拒绝。
            if (p.PolicyMode is PolicyMode.Whitelist or PolicyMode.Protect)
                return DisposalVerdict.Reject(DisposalReject.Policy,
                    p.PolicyMode == PolicyMode.Protect ? "策略保护（仅自动路径排除；手动操作可越过）" : "策略白名单");
            if (p.PolicyMode == PolicyMode.TrimOnly && kind != DisposalKind.L1Trim)
                return DisposalVerdict.Reject(DisposalReject.Policy, "策略：自动路径仅允许 L1 压缩");
            // v0.100.0：压力动作矩阵（策略规则显式配置；L4 强杀永不自动，由各自动路径与双确认保证）。
            var pressureAction = string.IsNullOrWhiteSpace(p.PolicyPressureAction)
                ? PolicyPressureActions.Inherit
                : p.PolicyPressureAction;
            if (pressureAction == PolicyPressureActions.None)
                return DisposalVerdict.Reject(DisposalReject.Policy, "策略：压力动作排除（none）");
            if (pressureAction == PolicyPressureActions.Trim && kind != DisposalKind.L1Trim)
                return DisposalVerdict.Reject(DisposalReject.Policy, "策略：压力动作仅允许 L1 压缩");
            if (pressureAction == PolicyPressureActions.Suspend && kind is DisposalKind.L3Close or DisposalKind.L4Kill)
                return DisposalVerdict.Reject(DisposalReject.Policy, "策略：压力动作最多允许 L2 挂起");
            bool policyAutoOptIn = ctx.PolicyOptIn
                && (p.PolicyMode is PolicyMode.AllowAuto or PolicyMode.TrimOnly);
            if (p.IsWhitelisted)
                return DisposalVerdict.Reject(DisposalReject.Whitelisted, "白名单");
            if (p.IsSuspended)
                return DisposalVerdict.Reject(DisposalReject.Whitelisted, "已挂起");
            if (p.ModeKeep)
                return DisposalVerdict.Reject(DisposalReject.ModeKeep, "当前模式保留");
            if (ctx.Whitelist.Any(w => !string.IsNullOrWhiteSpace(w)
                    && (p.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrEmpty(p.ExecutablePath)
                            && p.ExecutablePath.Contains(w, StringComparison.OrdinalIgnoreCase)))))
                return DisposalVerdict.Reject(DisposalReject.Whitelisted, "白名单（配置）");

            // v0.40.1（P0）：网络基础设施不得被自动压缩。
            //
            // 事故依据见 <see cref="NetworkInfraNames"/> 的注释——代理内核被 L1TrimAll
            // 反复压过之后，网络请求要等它把页面读回，表现为断网/掉线。
            //
            // 放在这里（偏好性拒绝段）而不是安全不变式段，是有意的：
            // 用户手动点「结束」/「挂起」时应当能越过（那是明确意图），
            // 但**任何自动路径**都不能碰它。
            if (IsNetworkInfra(p.Name))
                return DisposalVerdict.Reject(DisposalReject.NetworkInfra,
                    $"{p.Name} 是网络基础设施（代理/VPN 内核），压缩会导致网络卡顿");

            // v0.43.0（P1）：输入法组件不得被自动压缩/挂起/关闭/结束。
            //
            // 缺陷现场（2026-12-07 真机实测）见 <see cref="InputMethodNames"/>：
            // wetype_server 的 Private 632 MB 而 WorkingSet 只有 183 MB——449 MB 被换出。
            // 输入法引擎每次击键都要读回候选词模型，压一次就是一次"打字卡"。
            //
            // 与 NetworkInfra 一样放在偏好层：用户手动点「结束」是明确意图，可以越过；
            // 但任何自动路径（一键腾内存 / 低可用兜底 / CommitRelief / 租约 / 自动清扫）
            // 都不能碰它。
            //
            // 与 MultiProcessApp 的区别：那个只禁 L2+（压缩照常，因为浏览器是大内存户），
            // 这里**连 L1 也禁**——输入法的热路径就是"击键"，压缩代价直接落在体感上。
            if (IsInputMethod(p.Name))
                return DisposalVerdict.Reject(DisposalReject.InputMethod,
                    $"{p.Name} 是输入法组件，压缩会让打字卡顿");

            // v0.41.0（P1）：多进程应用不得整族挂起/关闭/结束。
            //
            // 缺陷现场（2026-11 实证）：审计日志里 msedge 一次挂 8 个、QQ 一次挂 4 个，
            // 全部落在同一秒（间隔不到 20ms）。逐进程判定看不出问题——每个进程单独看
            // 都是「无窗口、低 CPU、空闲」。缺的那一问是「这些进程是一个整体吗」。
            //
            // 为什么要区分动作级别：
            //   · L1 压缩 = 换出工作集，进程仍响应，用户切回只是卡一下 → **仍然允许**
            //   · L2 挂起 = 线程全停，进程不响应 → 主进程挂起 = 整个应用死掉
            //   · L3 关闭 / L4 结束 = 直接丢用户的标签页/聊天窗口 → 更不行
            // 只禁后三档，避免过度收紧（浏览器是大内存户，L1 压缩是主要收益来源）。
            //
            // 与 NetworkInfra 一样放在偏好层：用户手动挂起是明确意图，可以越过。
            if (kind is DisposalKind.L2Suspend or DisposalKind.L3Close or DisposalKind.L4Kill
                && MultiProcessApps.IsMember(p.Name))
            {
                var family = MultiProcessApps.FamilyOf(p.Name) ?? p.Name;
                return DisposalVerdict.Reject(DisposalReject.MultiProcessApp,
                    $"{p.Name} 属于多进程应用（{family}），{kind} 会让应用无响应或丢掉用户的工作；只允许压缩工作集");
            }

            // 用途：工作/娱乐/AI 都是"用户正在用"的东西
            // v0.91.0：策略「允许自动/仅压缩」在自动清理上下文（PolicyOptIn）可放宽这条偏好拒绝。
            if (!policyAutoOptIn && p.Workload is (WorkloadKind.Work or WorkloadKind.Ai or WorkloadKind.Entertainment))
                return DisposalVerdict.Reject(DisposalReject.Workload, $"用途 {p.Workload}");

            // 刚启动（可能正在初始化/编译/加载模型）
            if (ctx.MinAgeSeconds > 0 && p.StartTime != DateTime.MinValue
                && (ctx.Now - p.StartTime).TotalSeconds < ctx.MinAgeSeconds)
                return DisposalVerdict.Reject(DisposalReject.InUse, "刚启动");

            // ⑤ 今天用过它（v0.40.2）——「这动作对当前场景有用吗」的反向检验。
            //
            // 缺口现场：微信 / ZCode / Chrome 这类"无窗口、低 CPU、空闲"的应用
            // 完全符合压缩画像，被反复 L1 之后用户切回窗口要等页面从页面文件读回。
            // 前四问（是不是自己/租约/身份/分类、是不是前台/发声中、是不是在干活、
            // 有没有被压过没涨回）都答"可以"，但没有一问关心"用户今天还打算用它吗"。
            //
            // 放在偏好层（手动可越过）：用户明确点「压缩」时不否决人工判断。
            if (!policyAutoOptIn && ctx.TodayActiveNames != null && !string.IsNullOrEmpty(p.Name)
                && ctx.TodayActiveNames.Contains(p.Name))
                return DisposalVerdict.Reject(DisposalReject.RecentlyActive,
                    $"{p.Name} 今天被使用过，压缩会让切回窗口时卡顿");
        }

        // ---------- ③ 游戏态：只允许最保守的 L1 ----------

        if (ctx.GameActive && !ctx.ManualOverride)
        {
            if (kind != DisposalKind.L1Trim)
                return DisposalVerdict.Reject(DisposalReject.GameActive,
                    $"游戏活跃中不允许 {kind}");

            // 即使是 L1，也要求"最没风险"：无窗口 + 几乎零 CPU + 几乎零 IO
            if (p.HasVisibleWindow)
                return DisposalVerdict.Reject(DisposalReject.GameActive, "游戏活跃中不压有窗口的进程");
            if (p.Memory.CpuPercent >= DisposalContext.GameActiveMaxCpuPercent)
                return DisposalVerdict.Reject(DisposalReject.GameActive,
                    $"游戏活跃中 CPU {p.Memory.CpuPercent:F1}% ≥ {DisposalContext.GameActiveMaxCpuPercent}%");
            double io = p.Memory.IoReadRateBytesPerSec + p.Memory.IoWriteRateBytesPerSec;
            if (io >= DisposalContext.GameActiveMaxIoBytesPerSec)
                return DisposalVerdict.Reject(DisposalReject.GameActive,
                    $"游戏活跃中 IO {io / 1024:F0} KB/s ≥ {DisposalContext.GameActiveMaxIoBytesPerSec / 1024} KB/s");
        }

        // ---------- ③b AI 生成态：与游戏态对称（v0.37.0） ----------
        //
        // 缺口现场：游戏有收紧档，AI 没有。跑扩散模型时 CPU 常常很低（在等 GPU 算），
        // 恰好落进"看起来没在干活"的区间——压它的工作集会让模型/张量重新从页面文件读回，
        // 出图直接变慢。判据与游戏一致：只允许 L1，且必须无窗口 + 几乎零 CPU/IO。
        if (ctx.AiActive && !ctx.ManualOverride)
        {
            if (kind != DisposalKind.L1Trim)
                return DisposalVerdict.Reject(DisposalReject.AiActive,
                    $"AI 生成活跃中不允许 {kind}");

            if (p.HasVisibleWindow)
                return DisposalVerdict.Reject(DisposalReject.AiActive, "AI 生成活跃中不压有窗口的进程");
            if (p.Memory.CpuPercent >= DisposalContext.GameActiveMaxCpuPercent)
                return DisposalVerdict.Reject(DisposalReject.AiActive,
                    $"AI 生成活跃中 CPU {p.Memory.CpuPercent:F1}% ≥ {DisposalContext.GameActiveMaxCpuPercent}%");
            double aiIo = p.Memory.IoReadRateBytesPerSec + p.Memory.IoWriteRateBytesPerSec;
            if (aiIo >= DisposalContext.GameActiveMaxIoBytesPerSec)
                return DisposalVerdict.Reject(DisposalReject.AiActive,
                    $"AI 生成活跃中 IO {aiIo / 1024:F0} KB/s ≥ {DisposalContext.GameActiveMaxIoBytesPerSec / 1024} KB/s");
        }

        // ---------- ④ 生长迟滞（仅 L1，手动可越过） ----------

        if (kind == DisposalKind.L1Trim && !ctx.ManualOverride && ctx.LastPostTrimBytes != null)
        {
            long lastPost = ctx.LastPostTrimBytes(p);
            if (lastPost > 0 && p.Memory.PrivateWorkingSetBytes <= lastPost + DisposalContext.GrowthHysteresisBytes)
                return DisposalVerdict.Reject(DisposalReject.GrowthHysteresis,
                    $"上次压后 {lastPost / 1048576} MB，当前 {p.Memory.PrivateWorkingSetBytes / 1048576} MB（未涨回 8 MB）");
        }

        // ---------- ⑤ 通用"正在干活"（自动路径） ----------

        if (!ctx.ManualOverride)
        {
            if (p.Memory.CpuPercent >= TrimSelection.MaxCpuPercent)
                return DisposalVerdict.Reject(DisposalReject.InUse, $"CPU {p.Memory.CpuPercent:F1}%");
            double busyIo = p.Memory.IoReadRateBytesPerSec + p.Memory.IoWriteRateBytesPerSec;
            if (busyIo >= TrimSelection.MaxIoBytesPerSec)
                return DisposalVerdict.Reject(DisposalReject.InUse, $"IO {busyIo / 1024:F0} KB/s");
        }

        return DisposalVerdict.Ok();
    }

    /// <summary>布尔投影（供只需要"能不能动"的调用方使用）。</summary>
    public static bool IsAllowed(ProcessInfo p, DisposalKind kind, DisposalContext ctx)
        => Check(p, kind, ctx).Allowed;
}
