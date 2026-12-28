using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// "安全子集"工作集压缩（v0.5.0）。
///
/// 用户硬约束：**绝不回收正在工作的进程**。提交内存告急时允许压缩的，只能是"低负载后台"，
/// 一切可能在干活的都要排除：工作/娱乐/AI 用途、游戏/反作弊/系统/驱动/安全软件、前台、发声、
/// 最近启动、CPU 或 IO 正在忙、受保护/白名单/模式保留/已挂起、以及仍然 Unknown 的进程。
///
/// 纯函数：只做筛选，不执行压缩（执行在 CleanupEngine），便于把"排除谁"写成测试。
/// </summary>
public static class TrimSelection
{
    /// <summary>CPU ≥ 此值视为"正在干活"。</summary>
    public const double MaxCpuPercent = 5.0;
    /// <summary>读写合计 ≥ 此值视为"正在干活"（1 MB/s）。</summary>
    public const long MaxIoBytesPerSec = 1024 * 1024;
    /// <summary>启动不足此秒数的不碰（默认高于未使用检测的 120s，避免压到刚启动的构建/生成任务）。</summary>
    public const double MinAgeSeconds = 300;

    /// <summary>
    /// 批量构建安全候选集。
    /// </summary>
    /// <param name="todayActiveNames">
    /// v0.40.2：今天被用户真实使用过的进程名（来自 <see cref="BehaviorLedger.TodayActiveNames"/>）。
    /// **自动路径必须传**——不传等于"今天用过就别压"这条守卫不存在。
    /// 见 <see cref="DisposalContext.TodayActiveNames"/> 与 <see cref="DisposalReject.RecentlyActive"/>。
    /// </param>
    public static List<ProcessInfo> BuildSafeTrimSet(
        IEnumerable<ProcessInfo> procs, int foregroundPid, IReadOnlySet<int> audioPids,
        IReadOnlySet<int>? excludedPids = null, Func<string, double>? releaseRatio = null,
        bool gameActive = false, Func<string, long>? lastPostTrimBytes = null,
        bool aiActive = false, IReadOnlySet<string>? todayActiveNames = null,
        DateTime? nowOverride = null,
        int configuredMinAgeSeconds = 0, IReadOnlyCollection<string>? whitelist = null,
        Func<ProcessInfo, int>? priorityOf = null)
    {
        var result = new List<ProcessInfo>();
        if (procs == null) return result;
        // v0.47.0：可注入时钟。MinAgeSeconds 的判定依赖"现在"，测试若拿固定本地时刻
        // 与 DateTime.Now 混用，会在 UTC runner 上必红（84a54f4）。生产调用不传，行为不变。
        var now = nowOverride ?? DateTime.Now;
        // v0.69.0（A02）：用户配置的最小存活期与 L1 原有的 300 秒保守下限取更严格值。
        // 为什么 L1 与 L2 允许差异：L1 压缩会立刻影响用户切回窗口的体感，额外启动中的进程
        // 也可能正在初始化/加载；L2 挂起要经过硬租约/用户确认且带恢复账本，默认沿用用户
        // 配置（120s），两者保护强度不同，不强行统一。
        var effectiveMinAge = Math.Max((int)MinAgeSeconds, configuredMinAgeSeconds);

        foreach (var p in procs)
        {
            if (!IsSafe(p, foregroundPid, audioPids, now, excludedPids, gameActive, lastPostTrimBytes, aiActive,
                    todayActiveNames, minAgeSeconds: effectiveMinAge, whitelist: whitelist)) continue;
            result.Add(p);
        }

        // v0.25.0：按"预计释放"排序，而不是工作集大小。
        // 工作集大 ≠ 可回收多——活跃代码页面压完立刻被读回。实测同规模两轮差 9 倍
        // （1493 MB vs 164 MB），所以用历史释放率加权：expected = 工作集 × 释放率。
        double Ratio(ProcessInfo p) => releaseRatio?.Invoke(p.Name) ?? TrimFeedbackStore.DefaultRatio;
        // v0.99.0：安全边界过滤后先按有效优先级升序（低优先级先压），同优先级再按预计释放降序。
        return result
            .OrderBy(p => priorityOf?.Invoke(p) ?? LeasePriorityPolicy.Default)
            .ThenByDescending(x => x.Memory.PrivateWorkingSetBytes * Ratio(x))
            .ToList();
    }

    /// <summary>
    /// 游戏/反作弊进程是否处于活跃状态（v0.29.0，P0）。
    ///
    /// 为什么放在 Core 纯函数层：手动入口（「一键腾内存」、腾挪计划、租约腾挪）
    /// 也必须在游戏运行时停手，而它们不经过引擎 tick 的 GameBusy 判定。
    /// 2026-11-30 的事故里，91 个进程的 L1TrimAll 就发生在游戏对局中。
    ///
    /// 判据：前台进程是 Game/GameLauncher，或任一 Game/GameLauncher/AntiCheat
    /// 进程有可观 CPU(&gt;5%) 或 GPU(&gt;10%)。误判只会导致"少压一次"，安全方向。
    /// </summary>
    public static bool IsGameActive(
        IEnumerable<ProcessInfo>? procs, int foregroundPid,
        IReadOnlyDictionary<int, double>? gpuPercent = null)
    {
        if (procs == null) return false;
        var list = procs as IReadOnlyList<ProcessInfo> ?? procs.ToList();
        if (list.Count == 0) return false;

        if (foregroundPid > 0)
        {
            foreach (var p in list)
            {
                if (p.Pid != foregroundPid) continue;
                if (p.Category is ProcessCategory.Game or ProcessCategory.GameLauncher) return true;
                break;
            }
        }

        foreach (var p in list)
        {
            if (p.Category is not (ProcessCategory.Game or ProcessCategory.GameLauncher or ProcessCategory.AntiCheat))
                continue;
            if (p.Memory.CpuPercent > 5) return true;
            if (gpuPercent != null && gpuPercent.TryGetValue(p.Pid, out var gpu) && gpu > 10) return true;
        }
        return false;
    }

    /// <summary>
    /// AI 生成任务是否活跃（v0.37.0，与 <see cref="IsGameActive"/> 对称）。
    ///
    /// 为什么需要：游戏有"活跃态收紧"，AI 没有——同一个风险，只保护了一半。
    /// 跑扩散模型时 CPU 常常很低（在等 GPU），恰好落在"看起来没在干活"的区间，
    /// 压缩它的工作集会让模型/张量重新从页面文件读回，直接拖慢出图。
    ///
    /// 判据（任一命中即算活跃）：
    /// - 任一 <see cref="ProcessCategory.AiImageVideo"/> 进程 GPU 利用率 &gt; 10%，或
    /// - 该进程 CPU &gt; 20%，或
    /// - 该进程专用显存 ≥ 2 GB（占着大块显存基本就是在跑）。
    /// 误判只会导致"少压一次"，安全方向。
    /// </summary>
    public static bool IsAiActive(
        IEnumerable<ProcessInfo>? procs,
        IReadOnlyDictionary<int, double>? gpuPercent = null)
    {
        if (procs == null) return false;

        foreach (var p in procs)
        {
            if (p.Category != ProcessCategory.AiImageVideo) continue;
            if (gpuPercent != null && gpuPercent.TryGetValue(p.Pid, out var gpu) && gpu > 10) return true;
            if (p.Memory.CpuPercent > 20) return true;
            if (p.GpuDedicatedMemoryBytes >= 2L * 1024 * 1024 * 1024) return true;
        }
        return false;
    }

    /// <summary>
    /// 进程为什么不能进处置候选。给"预览/诊断"用（v0.23.0 的 /api/plan 要让调用方看到
    /// 有多少进程被安全边界挡住），粒度按"对 agent 有意义"划分，不追求覆盖每个 if。
    ///
    /// 关键：这不是第二份判定。IsSafe 与 ExplainUnsafe 共用同一实现，
    /// 避免 v0.9.2 收敛过的"6 份安全判定互相漂移"重演。
    /// </summary>
    public enum TrimReject
    {
        /// <summary>可以处置。</summary>
        None = 0,
        /// <summary>空对象（防御性，视为不可处置）。</summary>
        Invalid,
        /// <summary>MemPilot 自己。</summary>
        Self,
        /// <summary>租约调用方自身或其子树（硬不变式）。</summary>
        Caller,
        /// <summary>受保护/系统/服务/白名单/模式保留/已挂起。</summary>
        Protected,
        /// <summary>分类上不能动：系统/驱动/安全/反作弊/游戏/容器/Unknown。</summary>
        Category,
        /// <summary>用途是工作/娱乐/AI。</summary>
        Workload,
        /// <summary>当前正在被使用：前台/发声/刚启动/CPU 或 IO 忙。</summary>
        InUse,
    }

    /// <summary>单个进程是否允许被安全压缩（IsSafe 的等价入口，保留旧签名）。</summary>
    public static bool IsSafe(ProcessInfo p, int foregroundPid, IReadOnlySet<int> audioPids, DateTime now,
        IReadOnlySet<int>? excludedPids = null, bool gameActive = false,
        Func<string, long>? lastPostTrimBytes = null, bool aiActive = false,
        IReadOnlySet<string>? todayActiveNames = null,
        int minAgeSeconds = (int)MinAgeSeconds,
        IReadOnlyCollection<string>? whitelist = null)
        => ExplainUnsafe(p, foregroundPid, audioPids, now, excludedPids, gameActive, lastPostTrimBytes, aiActive,
                todayActiveNames, minAgeSeconds, whitelist) == TrimReject.None;

    /// <summary>
    /// 判定并给出拒绝原因。**v0.30.0 起委托给 <see cref="DisposalGuard"/>**——
    /// 这里只做 TrimReject ↔ DisposalReject 的枚举映射，不再有独立判定逻辑。
    ///
    /// 为什么保留这个签名：它是既有测试与调用方的稳定入口（IsSafe 是它的布尔投影）。
    /// 但判定实现必须只有一份——2026-11-30 的事故根因就是"每个入口各写一份排除列表"。
    ///
    /// v0.31.0：补上 <paramref name="gameActive"/> 与 <paramref name="lastPostTrimBytes"/>。
    /// 此前这里构造的上下文**两个都没传**，导致批量压缩路径（一键腾内存 / FloorTrim /
    /// CommitRelief）既不感知游戏态、也不做 +8MB 生长迟滞——v0.30 承诺的两个功能
    /// 在自动路径上等于没做。
    /// </summary>
    public static TrimReject ExplainUnsafe(ProcessInfo p, int foregroundPid, IReadOnlySet<int> audioPids,
        DateTime now, IReadOnlySet<int>? excludedPids = null, bool gameActive = false,
        Func<string, long>? lastPostTrimBytes = null, bool aiActive = false,
        IReadOnlySet<string>? todayActiveNames = null,
        int minAgeSeconds = (int)MinAgeSeconds,
        IReadOnlyCollection<string>? whitelist = null)
    {
        var ctx = new DisposalContext
        {
            ForegroundPid = foregroundPid,
            Whitelist = whitelist ?? Array.Empty<string>(),
            AudioPids = audioPids ?? (IReadOnlySet<int>)new HashSet<int>(),
            LeaseExcludedPids = excludedPids,
            GameActive = gameActive,
            AiActive = aiActive,
            Now = now,
            // DisposalContext 收的是按进程查；调用方手里是"按名字查"的释放率风格委托。
            LastPostTrimBytes = lastPostTrimBytes == null ? null : x => lastPostTrimBytes(x.Name),
            // 必须传：TrimSelection 的既有语义包含"启动不足 300 秒不压"，
            // 不传会被当成"不检查"（DisposalContext 默认 0 = 跳过）。
            MinAgeSeconds = minAgeSeconds,
            // v0.40.2：今天用过的不自动压（见 DisposalReject.RecentlyActive）
            TodayActiveNames = todayActiveNames,
        };
        var v = DisposalGuard.Check(p, DisposalKind.L1Trim, ctx);
        if (v.Allowed) return TrimReject.None;

        // 枚举映射：DisposalReject 的粒度比 TrimReject 细，这里折叠回既有粒度，
        // 保证 /api/plan 的 excluded.byReason 输出不变。
        return v.Reason switch
        {
            DisposalReject.Invalid => TrimReject.Invalid,
            DisposalReject.Self => TrimReject.Self,
            DisposalReject.LeaseCaller => TrimReject.Caller,
            DisposalReject.Protected => TrimReject.Protected,
            DisposalReject.Whitelisted => TrimReject.Protected,
            DisposalReject.ModeKeep => TrimReject.Protected,
            // v0.89.0：自有项目归入 Protected 粒度——保持 /api/plan 的 excluded.byReason 契约不变。
            DisposalReject.OwnProject => TrimReject.Protected,
            // v0.91.0：策略规则（白名单/保护/仅自动压缩）同样归入 Protected 粒度，契约不变。
            DisposalReject.Policy => TrimReject.Protected,
            DisposalReject.Category => TrimReject.Category,
            DisposalReject.Workload => TrimReject.Workload,
            DisposalReject.InUse => TrimReject.InUse,
            // 游戏态收紧与生长迟滞在 TrimReject 里没有对应粒度：
            // 它们只影响"这一轮要不要压"，不影响"能不能动"，归到 InUse（暂缓）。
            DisposalReject.GameActive => TrimReject.InUse,
            DisposalReject.AiActive => TrimReject.InUse,
            // v0.40.1：网络基础设施按"分类保护"呈现——它不该出现在可处置列表里。
            DisposalReject.NetworkInfra => TrimReject.Category,
            // v0.40.2：今天用过 → 暂缓（不是"不能动"，只是这一轮别压）
            DisposalReject.RecentlyActive => TrimReject.InUse,
            // v0.41.0：多进程应用只是禁 L2+ 挂起，L1 压缩照常——
            // 所以它 NEVER 会在 L1 路径上出现。保守映射到 Category（防御式）。
            DisposalReject.MultiProcessApp => TrimReject.Category,
            // v0.43.0：输入法组件（引擎/渲染器/服务）不得出现在可处置列表里。
            // 与 NetworkInfra 同语义：它不是"忙"，是"根本不该动"。
            DisposalReject.InputMethod => TrimReject.Category,
            DisposalReject.GrowthHysteresis => TrimReject.InUse,
            _ => TrimReject.InUse,
        };
    }
}
