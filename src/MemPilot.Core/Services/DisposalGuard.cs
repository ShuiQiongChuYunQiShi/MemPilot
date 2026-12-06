using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>处置动作级别（与 CleanupActionLevel 对应，但只保留"会动进程"的四档）。</summary>
public enum DisposalKind
{
    L1Trim,
    L2Suspend,
    L3Close,
    L4Kill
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
    /// <summary>生长迟滞：上次压完没涨回来，无需重复压。</summary>
    GrowthHysteresis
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

            // 用途：工作/娱乐/AI 都是"用户正在用"的东西
            if (p.Workload is WorkloadKind.Work or WorkloadKind.Ai or WorkloadKind.Entertainment)
                return DisposalVerdict.Reject(DisposalReject.Workload, $"用途 {p.Workload}");

            // 刚启动（可能正在初始化/编译/加载模型）
            if (ctx.MinAgeSeconds > 0 && p.StartTime != DateTime.MinValue
                && (ctx.Now - p.StartTime).TotalSeconds < ctx.MinAgeSeconds)
                return DisposalVerdict.Reject(DisposalReject.InUse, "刚启动");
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
