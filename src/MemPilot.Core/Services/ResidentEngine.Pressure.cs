using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using MemPilot.Helpers;
using MemPilot.Localization;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>压力观测与提醒：内存增长、提交压力（CommitWatch）、时段画像提醒。</summary>
public partial class ResidentEngine
{

    // ---- 提交内存兜底（v0.5.0）----
    private readonly ProcessService _probe = new();
    private DateTime _lastReliefUtc = DateTime.MinValue;
    private ReliefAction _lastReliefAction = ReliefAction.None;
    /// <summary>
    /// v0.37.0：上次 PurgeStandby 的实测收益（字节）。null = 还没做过。
    ///
    /// 实测依据（2026-11-20~12-06）：13 次 PurgeStandby 中位收益 **-102 MB**，
    /// 而 FloorTrim 113 次中位 +522 MB。清备用列表只动物理页、不动 commit，
    /// 但状态机此前只看"做过什么/多久之前"，不看"有没有效果"——
    /// 于是每次告急都先浪费一轮 2 分钟复查窗口在无效动作上。
    /// 现在零/负收益会被记住，下一次直接走压缩。
    /// </summary>
    private long? _lastPurgeYieldBytes;

    /// <summary>定时系统内存整理（v0.31.0）：把 AutoOptimize* 五项配置真正接上。</summary>
    private readonly AutoMemoryScheduler _autoOptimize = new();

    /// <summary>
    /// 定时/低内存触发的系统内存整理（v0.31.0）。
    ///
    /// 动作只有一件：清**低优先级备用列表**。这是唯一"没有副作用"的整理动作——
    /// 不 trim 任何进程工作集，不改变任何页面驻留，只把已释放但尚未回收的物理页交还系统。
    /// 与 CommitRelief（压力触发、trim 工作集）分工明确，两者不重叠。
    ///
    /// 非提权时 `NtSetSystemInformation` 会失败，此时如实记日志、不假装成功。
    /// </summary>
    private void RunAutoOptimize(SystemMemoryInfo mem, IReadOnlyList<ProcessInfo> procs)
    {
        var cfg = _config.Config;
        double availPct = mem.TotalPhysicalBytes > 0
            ? mem.AvailablePhysicalBytes * 100.0 / mem.TotalPhysicalBytes
            : 100;
        var now = DateTime.UtcNow;
        var d = AutoMemoryScheduler.Decide(cfg, availPct, now, _autoOptimize.LastRunUtc);
        if (!d.ShouldRun) return;

        // v0.106.0（D29）：全屏/游戏/AI 会话活跃时跳过——与 CommitRelief/FloorTrim 的守卫同一口径。
        // 旧实现宣称“全屏跳过”但没有守卫：打游戏/出图时仍会清备用列表，与其它路径不一致。
        bool gameActive = IsGameActive(procs);
        bool aiActive = AiSessionActive || IsAiActive(procs);
        if (gameActive || aiActive)
        {
            _autoOptimize.MarkRan(now);
            _decisions.Log(new DecisionEntry
            {
                Kind = "AutoOptimize",
                Target = "-",
                Decision = "跳过",
                Code = "auto_optimize.skipped_guard",
                Reason = gameActive
                    ? $"游戏/全屏活跃（{d.Reason}），跳过自动优化"
                    : $"AI 会话活跃（{d.Reason}），跳过自动优化"
            });
            return;
        }

        if (!_memCleaner.IsAdmin())
        {
            // 冷却照走：否则非提权用户会每 5 分钟收到一条同样的失败记录
            _autoOptimize.MarkRan(now);
            _decisions.Log(new DecisionEntry
            {
                Kind = "AutoOptimize",
                Target = "-",
                Decision = "跳过",
                Code = "auto_optimize.no_admin",
                Reason = $"自动优化需要管理员权限（{d.Reason}），当前非提权，未执行"
            });
            return;
        }

        var purge = _memCleaner.CleanAreas(new List<MemoryArea> { MemoryArea.StandbyListLowPriority });
        bool ok = purge.TryGetValue(MemoryArea.StandbyListLowPriority, out var r) && r.success;
        _autoOptimize.MarkRan(now);
        _decisions.Log(new DecisionEntry
        {
            Kind = "AutoOptimize",
            Target = "-",
            Decision = ok ? "执行" : "失败",
            Code = ok ? "auto_optimize.purged" : "auto_optimize.failed",
            Args = new[] { availPct.ToString("F0") },
            Reason = ok
                ? $"清理低优先级备用列表（{d.Reason}；可用 {availPct:F0}%）"
                : $"清理低优先级备用列表失败：{r.message ?? "未知原因"}（{d.Reason}）"
        });
        if (ok) _audit.Log(new AuditEntry
        {
            Action = "L0Purge",
            Target = "-",
            Level = "L0Purge",
            Result = $"定时清理低优先级备用列表（可用 {availPct:F0}%）",
            Code = "commit.l0_purge",
            Args = new[] { availPct.ToString("F0", CultureInfo.InvariantCulture) }
        });
    }

    /// <summary>AI 会话是否活跃（由 VM 从 GpuMonitor 会话事件同步过来）；活跃时 CommitRelief 不动作。
    /// **注意**：FloorTrim 例外——低可用兜底在 AI 会话期间仍会执行（此时正是最需要兜底的时刻），
    /// 只是走"温和档"少压一些。旧注释写"活跃时不做任何压缩"，与实现不符（2026-11-26 修正）。</summary>
    public bool AiSessionActive { get; set; }

    /// <summary>
    /// 租约申请方根 PID 集合（v0.68.0）。多租约并存时**全部**申请方及其子树都要排除。
    ///
    /// 为什么需要：LeaseRelief 排除了本次调用方子树，但 **FloorTrim / CommitRelief 是独立路径**——
    /// 租约期间内存告急时，自动兜底若不排除每一个申请方，就可能压缩"为工作让路"的那一方。
    /// 旧实现只同步最高优先级租约的单个 PID（List().FirstOrDefault()），第二个申请方的
    /// worker 可能被压缩或挂起；自动预留 RequesterPid=0 还会把投影归零。
    /// </summary>
    public IReadOnlyCollection<int> LeaseRequesterPids { get; set; } = Array.Empty<int>();

    /// <summary>单值兼容：写入 = 只有一个根；读取不再用于保护判定。</summary>
    public int LeaseRequesterPid
    {
        get => LeaseRequesterPids.FirstOrDefault();
        set => LeaseRequesterPids = value > 0 ? new[] { value } : Array.Empty<int>();
    }

    /// <summary>租约申请方及其子树的 PID 并集（无租约时 null）。两条自动压缩路径共用。</summary>
    /// <summary>
    /// 已解析的租约保护 PID 并集（v0.69.0）：由 ViewModel 按同一快照的身份校验后写入；
    /// 与 <see cref="LeaseRequesterPids"/> 取并集（后者用于新 tick 中补充子树）。
    /// </summary>
    public IReadOnlySet<int> LeaseProtectedPids { get; set; } = new HashSet<int>();

    private IReadOnlySet<int>? LeaseExcluded(IEnumerable<ProcessInfo>? procs)
    {
        var set = new HashSet<int>();
        if (procs != null)
            foreach (var root in LeaseRequesterPids)
                if (root > 0) set.UnionWith(ProcessTreeBuilder.BuildSubtreePids(procs, root));
        foreach (var pid in LeaseProtectedPids) set.Add(pid);
        return set.Count > 0 ? set : null;
    }

    /// <summary>v0.100.0：压力策略规则（由 ViewModel 每 tick 注入；null = 仅沿用默认行为）。</summary>
    public IReadOnlyList<PolicyRule>? PressureRules { get; set; }
    /// <summary>
    /// v0.106.0（D30）：策略文件损坏降级（PolicyStore.LoadDegraded）时由 ViewModel 注入 true。
    /// 自动处置阶段（自动清理/提交兜底/自动优化/低可用兜底/垃圾清扫）保守暂停，避免保护/白名单规则
    /// 丢失时误伤；观测/建议/手动操作/恢复已挂起进程不受影响。
    /// </summary>
    public bool PolicyDataUnreliable { get; set; }
    /// <summary>v0.100.0：PID→项目 id（压力策略项目级规则/域分类用）。</summary>
    public IReadOnlyDictionary<int, string>? ProjectByPid { get; set; }

    /// <summary>
    /// 按游戏态收紧候选集（v0.30.0）。FloorTrim 与 CommitRelief 共用——
    /// 此前只有 FloorTrim 有收紧，CommitRelief 的三处 TrimWorkingSets 直接用全量 safeSet。
    /// </summary>
    private static List<ProcessInfo> TightenForGame(List<ProcessInfo> safeSet, bool gameActive)
    {
        if (!gameActive) return safeSet;
        return safeSet.Where(p =>
                !p.HasVisibleWindow
                && p.Memory.CpuPercent < DisposalContext.GameActiveMaxCpuPercent
                && p.Memory.IoReadRateBytesPerSec + p.Memory.IoWriteRateBytesPerSec
                    < DisposalContext.GameActiveMaxIoBytesPerSec)
            .ToList();
    }

    /// <summary>
    /// 游戏是否处于活跃状态（v0.29.0）。比 `ForegroundFullscreen` 宽：
    /// 窗口化 / 无边框全屏 / 加载中都算——这三种情况下全屏检测为 false，
    /// 但游戏依然在跑，压缩工作集照样会造成卡顿与掉线。
    ///
    /// 判据（任一成立）：
    /// 1. 前台窗口是全屏（原逻辑）；
    /// 2. 前台进程被分类为 Game / GameLauncher；
    /// 3. 任一 Game / GameLauncher / AntiCheat 进程有可观 CPU(&gt;5%) 或 GPU(&gt;10%)。
    ///
    /// 这是**保护性**判定：误判只会导致"少压一次"，不会造成损害。
    /// </summary>
    public bool IsGameActive(IReadOnlyList<ProcessInfo>? procs)
    {
        if (ForegroundFullscreen) return true;
        if (procs == null || procs.Count == 0) return false;

        if (_lastForegroundPid > 0)
        {
            foreach (var p in procs)
            {
                if (p.Pid != _lastForegroundPid) continue;
                if (p.Category is ProcessCategory.Game or ProcessCategory.GameLauncher) return true;
                break;
            }
        }

        foreach (var p in procs)
        {
            if (p.Category is not (ProcessCategory.Game or ProcessCategory.GameLauncher or ProcessCategory.AntiCheat))
                continue;
            if (p.Memory.CpuPercent > 5 || LastGpuPercent.GetValueOrDefault(p.Pid) > 10) return true;
        }
        return false;
    }

    /// <summary>
    /// AI 生成任务是否活跃（v0.37.0，与 <see cref="IsGameActive"/> 对称）。
    ///
    /// 为什么需要：游戏有"活跃态收紧"，AI 没有——同一类风险只保护了一半。
    /// 跑扩散模型时 CPU 常常很低（在等 GPU 算），恰好落进"看起来没在干活"的区间，
    /// 压它的工作集会让模型/张量从页面文件重新读回，出图直接变慢。
    ///
    /// 判据见 <see cref="TrimSelection.IsAiActive"/>。同样是保护性判定，误判只会"少压一次"。
    /// </summary>
    public bool IsAiActive(IReadOnlyList<ProcessInfo>? procs)
        => TrimSelection.IsAiActive(procs, LastGpuPercent);

    /// <summary>提交告急且允许 L3 时，向 UI 请求确认（候选进程, 预计释放提交字节）。UI 决定是否关闭。</summary>
    public event Action<IReadOnlyList<ProcessInfo>, long>? CommitReliefL3Suggested;

    // ---- 低可用兜底的阶段通知（v0.24.0）----
    // 引擎只传数值，文案与 UI 全部在 App 层：引擎侧现有告警标题是硬编码中文，
    // 英文界面会直接坏掉，新路径不重蹈。

    public enum FloorTrimStage
    {
        /// <summary>温和压缩完成（只压了最大的 N 个，读回范围可控）。</summary>
        MildDone,
        /// <summary>全量压缩完成（危急档：不做会 OOM）。</summary>
        FullDone,
        /// <summary>温和压缩后仍有候选，询问是否继续压剩下的。</summary>
        SuggestContinue,
        /// <summary>用户关闭了自动兜底且未到危急档，本次未压缩。</summary>
        SkippedByUser,
        /// <summary>压了 20 个只换来几百 MB 且仍然紧张——继续压收益很低，该提示减负了。</summary>
        LowYield,
    }

    /// <summary>
    /// 一次低可用兜底的阶段快照。
    /// Count = 本次压缩/剩余候选数；FreedMb = 截断后的释放量（兼容旧调用方）；
    /// v0.68.0（Q07）：SignedDeltaMb/BeforeMb/AfterMb/TriggerDimension 保留真实方向与触发维度。
    /// </summary>
    public sealed record FloorTrimNotice(FloorTrimStage Stage, int Count, long FreedMb, double AvailGb,
        int ExcludedCount = 0, long SignedDeltaMb = 0, long BeforeMb = 0, long AfterMb = 0,
        string TriggerDimension = "");

    /// <summary>App 层据此决定提示文案、以及是否弹"继续压缩"确认卡。</summary>
    public event Action<FloorTrimNotice>? FloorTrim;

    /// <summary>危急线：低于此值全量压缩、不再询问——不压的后果是 OOM，比"多压了"更糟。</summary>
    public const double FloorCriticalGb = 1.5;
    /// <summary>温和档每次最多压几个：先缓解压力，又不制造大范围读回。</summary>
    public const int FloorMildTake = 20;

    /// <summary>
    /// 游戏运行中温和档的上限（v0.29.1）。
    /// 从 20 降到 5：游戏对帧时间和 IO 延迟更敏感，一次性换页越少越好；
    /// 且此时只压"无窗口 + 几乎零 CPU + 几乎零 IO"的纯后台，5 个已能覆盖主要可回收量。
    /// </summary>
    public const int FloorGameTake = 5;
    /// <summary>低可用兜底的档位（内部判定用；对外的完成/建议通知见 FloorTrimStage）。</summary>
    public enum FloorTier { Mild, Critical, Skipped }

    /// <summary>
    /// 低可用兜底的档位判定（纯函数，便于单测）。
    /// 返回 null = 不该动手。判定顺序很重要：**危急档先于开关**——
    /// 用户关了自动兜底也照样压，因为不压会 OOM。
    /// </summary>
    public static FloorTier? ClassifyFloor(double availGb, double commitFreePct, bool autoReliefEnabled)
    {
        bool hit = availGb < 3.0 || commitFreePct < 10.0;
        if (!hit) return null;
        if (availGb < FloorCriticalGb) return FloorTier.Critical;
        return autoReliefEnabled ? FloorTier.Mild : FloorTier.Skipped;
    }

    private void RaiseFloorTrim(FloorTrimNotice notice)
    {
        // v0.18.0 纪律：订阅方在 tick 线程外执行，抛异常不能击穿整个阶段
        try { FloorTrim?.Invoke(notice); }
        catch (Exception ex) { Diag.Record("floor-trim:notice", ex); }
    }

    /// <summary>
    /// 提交兜底：数据依据是 11-01 02:30（提交余量 0.3%、物理可用仍 31%）——只看可用% 的旧逻辑不会动手。
    /// 一级清备用列表（零进程风险）；2 分钟后仍 &lt;5% 才降级到"安全子集"压缩（TrimSelection）。
    /// </summary>
    private void WatchCommitRelief(List<ProcessInfo> procs, SystemMemoryInfo mem)
    {
        if (!_config.Config.AutoCommitReliefEnabled) return;
        double limitGb = mem.TotalCommitLimitBytes / 1073741824.0;
        if (limitGb <= 0 || _commitWindow.Count < 2) return;

        double commitFreeGb = (mem.TotalCommitLimitBytes - mem.TotalCommittedBytes) / 1073741824.0;
        double commitFreePct = commitFreeGb / limitGb * 100;
        double freeGb = mem.AvailablePhysicalBytes / 1073741824.0;
        double growthGb = Math.Max(0, (mem.TotalCommittedBytes - _commitWindow[0].Commit) / 1073741824.0);

        // v0.29.0（P0 修复）：旧的 `p.Category is A or B or C && (...)` 有运算符优先级 bug——
        // 实际解析为 `A or B or (C && ...)`，只有 AntiCheat 会检查 CPU/GPU，
        // Game/GameLauncher 恒为 true（只要进程存在就算"忙"）。改用统一的 IsGameActive。
        bool gameBusy = IsGameActive(procs);

        // v0.37.0：判断本次触发是"提交压力"还是"物理内存低"。
        // 提交压力（余量<5% 或 提交量激增）时清备用列表无效——它只动物理页，不动 commit。
        bool commitCritical = commitFreePct < CommitReliefPolicy.CriticalCommitFreePct;
        bool commitSurge = growthGb >= CommitReliefPolicy.SurgeGrowthGb
                           && commitFreePct < CommitReliefPolicy.SurgeCommitFreePct
                           && freeGb < CommitReliefPolicy.SurgeFreeGb;
        var trigger = (commitCritical || commitSurge) ? ReliefTrigger.CommitPressure : ReliefTrigger.PhysicalLow;

        // v0.100.0：统一压力规划器（三域/默认排除/动作矩阵/优先级）。
        var pressureExcluded = LeaseExcluded(procs);
        var pressureDecisions = ResourcePolicyReliefPlanner.ResolveMap(procs, PressureRules, ProjectByPid,
            _lastForegroundPid, pressureExcluded,
            legacyCloseEnabled: _config.Config.CommitReliefL3Enabled);
        bool hasExplicitClose = pressureDecisions.Values.Any(d =>
            d.ExplicitAction && d.Action == PolicyPressureActions.Close && !d.DefaultExcluded);
        bool allowL3 = _config.Config.CommitReliefL3Enabled || hasExplicitClose;

        var action = CommitReliefPolicy.Decide(new ReliefInputs
        {
            CommitFreePct = commitFreePct,
            CommitGrowthGb = growthGb,
            FreeGb = freeGb,
            Confirmed = _commitWindow.Count >= 2,
            NowUtc = DateTime.UtcNow,
            LastActionUtc = _lastReliefUtc,
            LastAction = _lastReliefAction,
            ForegroundFullscreen = ForegroundFullscreen,
            AiSessionActive = AiSessionActive,
            // v0.31.0：只有**场景判定**确认是 AI 才否决。LastSceneDecision 是最近一次
            // EvaluateScene 的结果（同 tick 内先于 commit-relief 执行），
            // 它综合了进程分类/GPU 利用率/输入活跃度/反作弊在场，误判面远小于
            // "显存 ≥8GB"这一个条件。
            AiSceneConfirmed = LastSceneDecision is { Decisive: true, Target: AppMode.AiGeneration },
            GameBusy = gameBusy,
            AllowL3 = allowL3,
            // v0.37.0：上次 PurgeStandby 的实测收益，供"零/负收益就别再选它"用。
            LastPurgeYieldBytes = _lastPurgeYieldBytes,
            Trigger = trigger
        });
        if (action == ReliefAction.None) return;

        long before = mem.AvailablePhysicalBytes;
        var audio = new HashSet<int>(procs.Where(p => p.AudioActive).Select(p => p.Pid));
        // v0.31.0：游戏态必须先算出来再传给 BuildSafeTrimSet——此前它在后面才算，
        // 于是网关判定时 GameActive=false，游戏运行中 CPU/IO 门槛仍是宽松的 5%/1MB，
        // 只在事后被 TightenForGame 收一次。现在两道都生效。
        bool gameActive = IsGameActive(procs);
        var safeSet = TrimSelection.BuildSafeTrimSet(procs, _lastForegroundPid, audio, pressureExcluded,
            _cleanup.TrimFeedback.RatioOf, gameActive,
            name => _cleanup.TrimFeedback.LastPostTrimBytes(name), IsAiActive(procs),
            todayActiveNames: _behaviors?.TodayActiveNames(),   // v0.40.2
            configuredMinAgeSeconds: _config.Config.MinProcessAgeSeconds,
            whitelist: _config.Config.Whitelist,
            priorityOf: ResourcePolicyReliefPlanner.PriorityResolver(pressureDecisions));
        // v0.100.0：统一规划器过滤（none / trim 以外的动作矩阵；安全不变式仍由 DisposalGuard 把守）。
        safeSet = safeSet.Where(p =>
            pressureDecisions.TryGetValue(p.Pid, out var pd) && pd.AllowTrim).ToList();

        // v0.30.0（P0）：CommitRelief 也要按游戏态收紧。此前只有 FloorTrim 做了收紧，
        // 这条路径在游戏运行时仍会压 20 个进程——是 v0.29.0 修复的遗漏。
        if (gameActive)
        {
            int candidatesBefore = safeSet.Count;
            safeSet = TightenForGame(safeSet, true);
            _decisions.Log(new DecisionEntry
            {
                // 用独立 Kind：这是"候选收窄"的记录，不是 CommitRelief 的处置决策。
                // 混在一起会让"CommitRelief 决策是否无条件写执行"的守卫失效。
                Kind = "GameGuard",
                Target = "CommitRelief",
                Decision = "收紧候选",
                Code = "commit_relief.game_guard",
                Args = new[] { safeSet.Count.ToString(), candidatesBefore.ToString() },
                Reason = $"游戏运行中：候选从 {candidatesBefore} 收紧到 {safeSet.Count} 个" +
                         "（只压无窗口、CPU<1%、IO<256KB/s 的纯后台）"
            });
        }

        // v0.10.0（开源前正确性修复）：**先判权限，再说执行**。
        // v0.13.0（第四轮复盘）：**失败不吃冷却**——旧实现 `_lastReliefUtc` 无条件赋值，
        // 一次失败的 PurgeStandby 占住 2 分钟冷却、10 分钟重复周期，救援梯被死动作堵住
        // （实测 11-04 15:53 起连续 4 次 0xC0000061 失败期间，TrimSafe 一次都没跟上）。
        // 现在失败 → 本 tick 立即落到 TrimSafe；只有有正收益的动作才吃冷却。
        string decision;
        string detail;
        string level;
        bool reliefDelivered = false;
        bool l3Suggested = false;
        if (action == ReliefAction.PurgeStandby && !_memCleaner.IsAdmin())
        {
            level = "L0Purge";
            decision = "跳过";
            detail = $"清理低优先级备用列表需要管理员权限（当前非提权），未执行"
                     + $"；提交余量 {commitFreePct:F1}%，可用 {freeGb:F1} GB，10 分钟增长 {growthGb:F1} GB";
        }
        else if (action == ReliefAction.PurgeStandby)
        {
            level = "L0Purge";
            var purge = _memCleaner.CleanAreas(new List<MemoryArea> { MemoryArea.StandbyListLowPriority });
            bool ok = purge.TryGetValue(MemoryArea.StandbyListLowPriority, out var r1) && r1.success;
            decision = ok ? "执行" : "失败";
            reliefDelivered = ok;
            detail = ok
                ? $"清理低优先级备用列表（提交余量 {commitFreePct:F1}%，可用 {freeGb:F1} GB，10 分钟增长 {growthGb:F1} GB）"
                : $"清理低优先级备用列表失败：{(r1.message ?? "未知原因")}（提交余量 {commitFreePct:F1}%，可用 {freeGb:F1} GB）";

            // v0.37.0：**失败或零收益都立即升级**。
            // 旧实现只在 !ok 时升级，而"执行成功但一点没释放"属于 ok=true——
            // 于是状态机认为"一级动作做过了"，白白等 2 分钟复查。
            // 现在把实测收益记下来，下一次 Decide 会直接跳过 PurgeStandby。
            long purgeDelta = Math.Max(0, _probe.GetSystemMemory().AvailablePhysicalBytes - before);
            if (ok)
            {
                _lastPurgeYieldBytes = purgeDelta;
                if (purgeDelta <= 0)
                {
                    detail += $"；实测释放 0 MB（已记入降级：下次告急直接压缩）";
                    _decisions.Log(new DecisionEntry
                    {
                        Kind = "CommitRelief",
                        Target = "PurgeStandby",
                        Decision = "零收益",
                        Code = "commit_relief.purge_zero_yield",
                        Args = new[] { commitFreePct.ToString("F1", CultureInfo.InvariantCulture), freeGb.ToString("F1", CultureInfo.InvariantCulture) },
                        Reason = $"清理备用列表已执行但实测释放 0 MB（提交余量 {commitFreePct:F1}%，可用 {freeGb:F1} GB）；"
                                 + "该动作只影响物理页、不影响提交，后续告急将直接走安全子集压缩"
                    });
                }
            }
            if (!ok || purgeDelta <= 0)
            {
                // 升级 TrimSafe（数据依据：TrimSafe 4/4 生效全持续 >5min；PurgeStandby 9 成功里 8 次 0MB）
                var rEsc = _cleanup.TrimWorkingSets(safeSet);
                detail += $"；已立即升级安全子集压缩 {rEsc.Trimmed} 个（净变化 {SignedMb(rEsc)} MB）";
                level = "L0Purge+L1Trim";
                reliefDelivered = rEsc.Trimmed > 0;
            }
        }
        else if (action == ReliefAction.RequestL3 && CommitReliefL3Suggested != null)
        {
            // 唯一能真正降低提交计数的动作：结束闲置后台。候选限制 8 个、只来自安全子集。
            // v0.13.0：候选必须有可见窗口——无窗口进程对 WM_CLOSE 是空操作
            // （实测 11-05 05:25 关闭 wps/wetype_update/lghub_updater 全部 Exited:false）。
            // v0.100.0：L3 优雅关闭必须显式配置（全局 CommitReliefL3Enabled 或规则 PressureAction=close）；
            // 统一规划器过滤后，none/trim/suspend 规则不会被提议关闭；L4 强杀永不自动。
            var candidates = safeSet.Where(p => p.HasVisibleWindow)
                .Where(p => pressureDecisions.TryGetValue(p.Pid, out var cd) && cd.AllowClose)
                .Take(8).ToList();
            long reclaim = candidates.Sum(p => p.Memory.PrivateBytes);
            if (candidates.Count == 0)
            {
                level = "L1Trim";
                var r0 = _cleanup.TrimWorkingSets(safeSet);
                decision = "执行";
                reliefDelivered = r0.Trimmed > 0;
                detail = $"没有可优雅关闭的闲置后台（候选均无可见窗口），退回安全子集压缩 {r0.Trimmed} 个（净变化 {SignedMb(r0)} MB；注意：压缩不降提交）";
            }
            else
            {
                level = "L3Request";
                decision = "请求确认";
                detail = $"请求确认：优雅关闭 {candidates.Count} 个闲置后台（预计释放提交 {reclaim / 1048576.0:F0} MB；提交余量 {commitFreePct:F1}%）";
                l3Suggested = true;   // v0.103.0：请求也算已处理，占冷却，避免每 tick 重复建议
                // v0.18.0：事件订阅方在 tick 线程外执行，抛异常不能击穿整个阶段
                try { CommitReliefL3Suggested(candidates, reclaim); }
                catch (Exception ex) { Helpers.Diag.Record("commit-relief:l3-suggested", ex); }
            }
        }
        else
        {
            level = "L1Trim";
            var r = _cleanup.TrimWorkingSets(safeSet);
            decision = "执行";
            reliefDelivered = r.Trimmed > 0;
            detail = $"安全子集压缩 {r.Trimmed} 个低负载进程（排除 {procs.Count - safeSet.Count} 个：工作/游戏/前台/忙碌/系统），净变化 {SignedMb(r)} MB（仅物理，不降提交）";
        }

        var after = _probe.GetSystemMemory();
        // v0.68.0（Q07）：与 FloorTrim 同口径——保留带符号净差，负值不再显示成"释放 0"。
        long signedDelta = after.AvailablePhysicalBytes - before;
        long delta = Math.Max(0, signedDelta);
        string signedText = signedDelta / 1048576 >= 0
            ? "+" + (signedDelta / 1048576)
            : (signedDelta / 1048576).ToString();
        if (reliefDelivered || l3Suggested)
        {
            _lastReliefUtc = DateTime.UtcNow;
            _lastReliefAction = action;
        }
        _audit.Log(new AuditEntry
        {
            Action = "CommitRelief",
            Target = action.ToString(),
            Level = level,
            Result = detail,
            Code = level == "L3Request" ? "commit.relief_l3_request" : "commit.relief_trim",
            Args = level == "L3Request"
                ? new[] { commitFreePct.ToString("F1", CultureInfo.InvariantCulture), freeGb.ToString("F1", CultureInfo.InvariantCulture) }
                : new[] { signedText, commitFreePct.ToString("F1", CultureInfo.InvariantCulture) },
            MemoryBeforeBytes = before,
            MemoryAfterBytes = after.AvailablePhysicalBytes,
            Details = $"提交余量 {commitFreePct:F1}% → 可用 {freeGb:F1} GB；净变化 {signedText} MB"
        });
        _decisions.Log(new DecisionEntry
        {
            Kind = "CommitRelief",
            Target = action.ToString(),
            Decision = decision,
            Code = "commit_relief.action",
            // v0.85.0（R-09）：detail 是中文自由文本，模板改为渲染结构化数值。
            Args = new[]
            {
                action.ToString(),
                (signedDelta / 1048576.0).ToString("F0", CultureInfo.InvariantCulture),
                commitFreePct.ToString("F1", CultureInfo.InvariantCulture)
            },
            Reason = detail + (decision == "执行" ? $"；实测可用 {signedText} MB" : "")
        });
    }

    // ---- memory growth watch (leak-ish behavior lands in the decision log, never in actions) ----

    // ---- 低可用兜底（v0.13.0，四轮复盘 P1）----
    private DateTime _lastFloorTrimUtc = DateTime.MinValue;

    /// <summary>
    /// 数据依据：11 天效果审计——L1TrimAll 29/29 成功、中位回收 1924 MB、大额全兑现且 &gt;5min 持续；
    /// 而 11-04 15:53（可用 509MB）与 11-05 05:24（1.94GB）两个危机时刻，救援梯被失败的
    /// PurgeStandby 堵住，什么都没做。本触发器独立于 CommitRelief 状态机：
    /// **可用 &lt;3GB 或 提交余量 &lt;10%**（单采样确认，间隔 10 分钟去重）→ 安全子集压缩。
    /// 前台全屏跳过（与 AutoOptimize/CommitRelief 的守门一致）。
    ///
    /// v0.24.0 三档（真机 18:17 的教训：一次压 152 个让用户体感"清理后变卡"）：
    /// - **&lt; 1.5 GB（危急）**：全量压缩，不问——不压会 OOM；
    /// - **1.5–3 GB（偏紧）**：先温和压前 20 个（立刻缓解、读回范围可控），再问要不要继续；
    /// - **用户关闭了"自动提交兜底"**：偏紧档只通知不动作；危急档仍压，但决策日志记"强制执行"。
    ///   这个开关的注释本来就承诺"不打招呼就不压缩工作集"，旧实现漏了检查。
    /// </summary>
    /// <summary>压缩结果的带符号净变化（MiB，v0.69.0）：负值不再显示成 0/正值。</summary>
    private static string SignedMb(CleanupEngine.BatchTrimResult r)
    {
        long mb = r.SignedFreedBytes / 1048576;
        return mb > 0 ? "+" + mb : mb.ToString();
    }

    private void WatchAvailableFloor(List<ProcessInfo> procs, SystemMemoryInfo mem)
    {
        double availGb = mem.AvailablePhysicalBytes / 1073741824.0;
        double commitFreeGb = (mem.TotalCommitLimitBytes - mem.TotalCommittedBytes) / 1073741824.0;
        double limitGb = mem.TotalCommitLimitBytes / 1073741824.0;
        double commitFreePct = limitGb > 0 ? commitFreeGb / limitGb * 100 : 100;
        var tier = ClassifyFloor(availGb, commitFreePct, _config.Config.AutoCommitReliefEnabled);
        if (tier == null) return;

        // v0.29.0（P0 修复）：游戏态保护，替代原来的 `if (ForegroundFullscreen) return;`
        //
        // 旧实现只看全屏。三角洲这类游戏常见"窗口化 / 无边框全屏 / 加载中"，
        // 三种情况下 ForegroundFullscreen 都是 false，兜底照压不误。
        // 2026-11-30 16:57 压缩 91 个进程（含游戏）导致 4 分钟断网，就是这条。
        //
        // v0.29.1（用户反馈）：游戏运行中不再"完全不动"，而是**只压非游戏、非系统的
        // 纯后台**。理由：安全子集（TrimSelection）本来就排除 Game/GameLauncher/
        // AntiCheat/系统/驱动/Unknown，可回收的那部分是真正的闲置后台
        // （更新器、云同步、残留服务），压它们不会影响游戏。
        // 一刀切跳过等于白白放过几百 MB 可回收内存。
        //
        // 三重收紧（游戏态额外叠加，只压最没风险的）：
        //   ① 数量上限 5 个（vs 平时 20）——减少一次性换页量；
        //   ② 必须无可见窗口；
        //   ③ 必须 CPU &lt; 1% 且 IO &lt; 256 KB/s（比平时的 5%/1MB/s 严得多）。
        //
        // 危急档（可用 &lt; 1.5 GB）不收紧——不压会 OOM，比卡顿更糟。
        bool gameGuard = IsGameActive(procs);

        if ((DateTime.UtcNow - _lastFloorTrimUtc).TotalMinutes < 10) return;   // 去重

        var audio = new HashSet<int>(procs.Where(p => p.AudioActive).Select(p => p.Pid));
        // v0.100.0：统一压力规划器（三域/默认排除/动作矩阵/优先级）。
        var floorExcluded = LeaseExcluded(procs);
        var floorDecisions = ResourcePolicyReliefPlanner.ResolveMap(procs, PressureRules, ProjectByPid,
            _lastForegroundPid, floorExcluded);
        // v0.24.1：自动兜底也绝不能碰租约申请方（及其子树）。
        // 申请方是"为工作让路"付出代价的一方，把它自己的页面换出等于让它替别人买单。
        // v0.31.0：补传游戏态与生长迟滞（此前两者都没传，网关判定时一律按"非游戏 + 无迟滞"）。
        var safeSet = TrimSelection.BuildSafeTrimSet(procs, _lastForegroundPid, audio, floorExcluded,
            _cleanup.TrimFeedback.RatioOf, gameGuard,
            name => _cleanup.TrimFeedback.LastPostTrimBytes(name), IsAiActive(procs),
            todayActiveNames: _behaviors?.TodayActiveNames(),   // v0.40.2
            configuredMinAgeSeconds: _config.Config.MinProcessAgeSeconds,
            whitelist: _config.Config.Whitelist,
            priorityOf: ResourcePolicyReliefPlanner.PriorityResolver(floorDecisions));
        safeSet = safeSet.Where(p =>
            floorDecisions.TryGetValue(p.Pid, out var fd) && fd.AllowTrim).ToList();

        // v0.29.1：游戏运行中只压"最没风险的纯后台"——三重收紧。
        // 安全子集已排除 Game/AntiCheat/系统/驱动/Unknown，这里再叠加：
        // 无窗口 + CPU<1% + IO<256KB/s + 最多 5 个。
        if (gameGuard)
        {
            int candidatesBefore = safeSet.Count;
            safeSet = TightenForGame(safeSet, true);
            _decisions.Log(new DecisionEntry
            {
                Kind = "GameGuard",
                Target = "FloorTrim",
                Decision = "收紧候选",
                Code = "floor_trim.game_guard",
                Args = new[] { safeSet.Count.ToString(), candidatesBefore.ToString() },
                Reason = $"游戏运行中（可用 {availGb:F1} GB）：候选从 {candidatesBefore} 收紧到 {safeSet.Count} 个" +
                         "（只压无窗口、CPU<1%、IO<256KB/s 的纯后台）"
            });
        }

        if (safeSet.Count == 0)
        {
            // v0.68.0（Q07）：空候选也是"触发了一次但没有动作"的事实，必须留下原因，
            // 否则只能看到大量触发信号却无法解释"为什么没执行"。
            _lastFloorTrimUtc = DateTime.UtcNow;   // 同样去重，避免每轮刷屏
            _decisions.Log(new DecisionEntry
            {
                Kind = "CommitRelief",
                Target = "FloorTrim",
                Decision = "无候选",
                Code = "floor_trim.empty_set",
                Args = new[] { (procs.Count - safeSet.Count).ToString(), availGb.ToString("F1", CultureInfo.InvariantCulture) },
                Reason = $"低可用但安全子集为空（候选 0，排除 {procs.Count} 个）；本次不压缩"
            });
            return;
        }

        // v0.68.0（Q07）：危急游戏日志只在**真正要执行**时写（此前在冷却与空候选判断之前，
        // 触发即记"执行"，全窗 122 条这类日志只对应 2 次真实全量压缩）。
        if (gameGuard && tier == FloorTier.Critical)
        {
            _decisions.Log(new DecisionEntry
            {
                Kind = "CommitRelief",
                Target = "FloorTrim",
                Decision = "执行",
                Code = "floor_trim.critical_during_game",
                Args = new[] { availGb.ToString("F1", CultureInfo.InvariantCulture) },
                Reason = $"游戏运行中但可用仅 {availGb:F1} GB（危急档），强制执行全量压缩以防 OOM"
            });
        }

        // v0.68.0（Q07）：结构化触发维度（avail / commit / both）+ 可读文案。
        bool availTight = availGb < 3.0;
        bool commitTight = commitFreePct < 10;
        string triggerDim = availTight && commitTight ? "both" : availTight ? "avail" : "commit";
        string trigger = availTight
            ? $"可用 {availGb:F1} GB < 3 GB" + (commitTight ? " 且提交余量 <10%" : "")
            : "提交余量 <10%";

        if (tier == FloorTier.Skipped)
        {
            _lastFloorTrimUtc = DateTime.UtcNow;                // 同样去重，别每轮都记一条
            _decisions.Log(new DecisionEntry
            {
                Kind = "CommitRelief",
                Target = "FloorTrim",
                Decision = "跳过",
                Code = "floor_trim.skipped_by_user",
                Args = new[] { safeSet.Count.ToString(), availGb.ToString("F1", CultureInfo.InvariantCulture) },
                Reason = $"低可用但已关闭自动兜底（{trigger}；候选 {safeSet.Count} 个）；仅通知，不压缩"
            });
            RaiseFloorTrim(new FloorTrimNotice(FloorTrimStage.SkippedByUser, safeSet.Count, 0, availGb,
                TriggerDimension: triggerDim));
            return;
        }

        // 偏紧走温和档：先压 20 个（sorted 已按私有工作集降序，前 20 就是收益最大的）
        bool critical = tier == FloorTier.Critical;
        var toTrim = critical ? safeSet : safeSet.Take(gameGuard ? FloorGameTake : FloorMildTake).ToList();
        long before = mem.AvailablePhysicalBytes;
        var r = _cleanup.TrimWorkingSets(toTrim);
        _lastFloorTrimUtc = DateTime.UtcNow;
        _lastReliefUtc = DateTime.UtcNow;       // 同时压制 CommitRelief 在同一时刻重复触发
        _lastReliefAction = ReliefAction.TrimSafe;
        var after = _probe.GetSystemMemory();
        // v0.68.0（Q07）：**保留方向**。旧实现 Math.Max(0, ...) 把负净变化显示成 0——
        // 现场 75 次 FloorTrim 中 10 次为负，其中一次 −654.64 MiB 被写成 "释放 0 MB"。
        long signedDeltaMb = (after.AvailablePhysicalBytes - before) / 1048576;
        long freedMb = Math.Max(0, signedDeltaMb);   // 兼容字段：仍是非负"释放量"
        long beforeMb = before / 1048576;
        long afterMb = after.AvailablePhysicalBytes / 1048576;
        string signedText = signedDeltaMb > 0 ? $"+{signedDeltaMb}" : signedDeltaMb.ToString();

        _audit.Log(new AuditEntry
        {
            Action = "CommitRelief",
            Target = "FloorTrim",
            Level = "L1Trim",
            Result = $"低可用兜底{(critical ? "（危急档）" : "（温和档）")}：{trigger}，" +
                     $"安全子集压缩 尝试 {r.Attempted} 个（成功 {r.Trimmed} / 失败 {r.Failed} / 跳过 {r.Skipped}，候选 {safeSet.Count}，排除 {procs.Count - safeSet.Count} 个），" +
                     $"可用 {beforeMb} → {afterMb} MB（净变化 {signedText} MB）" +
                     (!_config.Config.AutoCommitReliefEnabled ? "；自动兜底已关闭，危急档强制执行" : ""),
            Code = critical ? "commit.floor_trim_critical" : "commit.floor_trim_mild",
            Args = new[]
            {
                triggerDim,   // v0.85.0（R-09）：稳定英文维度，不再塞本地化 trigger 文本
                r.Attempted.ToString(CultureInfo.InvariantCulture),
                r.Trimmed.ToString(CultureInfo.InvariantCulture),
                r.Failed.ToString(CultureInfo.InvariantCulture),
                r.Skipped.ToString(CultureInfo.InvariantCulture),
                safeSet.Count.ToString(CultureInfo.InvariantCulture),
                (procs.Count - safeSet.Count).ToString(CultureInfo.InvariantCulture),
                beforeMb.ToString(CultureInfo.InvariantCulture),
                afterMb.ToString(CultureInfo.InvariantCulture),
                signedText
            },
            MemoryBeforeBytes = before,
            MemoryAfterBytes = after.AvailablePhysicalBytes
        });
        _decisions.Log(new DecisionEntry
        {
            Kind = "CommitRelief",
            Target = "FloorTrim",
            Decision = critical ? "执行" : "温和执行",
            Code = critical ? "floor_trim.full" : "floor_trim.mild",
            Args = new[]
            {
                r.Trimmed.ToString(),
                safeSet.Count.ToString(),
                signedDeltaMb.ToString(),
                availGb.ToString("F1", CultureInfo.InvariantCulture)
            },
            Reason = $"低可用兜底触发（{trigger}）；压缩 {r.Trimmed}/{safeSet.Count} 个，" +
                     $"可用 {beforeMb} → {afterMb} MB（净变化 {signedText} MB）" +
                     (!_config.Config.AutoCommitReliefEnabled ? "；自动兜底已关闭，危急档强制执行" : "")
        });

        RaiseFloorTrim(new FloorTrimNotice(
            critical ? FloorTrimStage.FullDone : FloorTrimStage.MildDone, r.Trimmed, freedMb, availGb,
            SignedDeltaMb: signedDeltaMb, BeforeMb: beforeMb, AfterMb: afterMb,
            TriggerDimension: triggerDim));

        int remaining = critical ? 0 : safeSet.Count - toTrim.Count;

        // v0.26.0：压 20 个只换来几百 MB、且仍然紧张 → 继续压的边际收益很低。
        // 与其问"要不要继续"，不如直接说"该减负了"：2026-11-28 的 10 次兜底里，
        // 每次释放 253–480 MB，而每次被安全边界排除 279–351 个。
        double afterAvailGb = after.AvailablePhysicalBytes / 1073741824.0;
        if (!critical && freedMb < 500 && afterAvailGb < 2.5)
        {
            int excluded = procs.Count - safeSet.Count;
            _decisions.Log(new DecisionEntry
            {
                Kind = "CommitRelief",
                Target = "FloorTrim",
                Decision = "低收益",
                Code = "floor_trim.low_yield",
                Args = new[] { r.Trimmed.ToString(), freedMb.ToString(), excluded.ToString() },
                Reason = $"压缩 {r.Trimmed} 个只释放 {freedMb} MB，可用仍 {afterAvailGb:F1} GB；" +
                         $"其余 {excluded} 个在保护名单里，继续自动兜底收益很低"
            });
            RaiseFloorTrim(new FloorTrimNotice(FloorTrimStage.LowYield, r.Trimmed, freedMb,
                afterAvailGb, excluded, signedDeltaMb, beforeMb, afterMb, triggerDim));
        }
        else if (remaining > 0)
        {
            long remainingMb = safeSet.Skip(toTrim.Count)
                .Sum(p => Math.Max(0, p.Memory.PrivateWorkingSetBytes)) / 1048576;
            RaiseFloorTrim(new FloorTrimNotice(FloorTrimStage.SuggestContinue, remaining, remainingMb, availGb,
                TriggerDimension: triggerDim));
        }
    }


    private void WatchMemoryGrowth(List<ProcessInfo> procs)
    {
        const long ThresholdBytes = 800L * 1024 * 1024;   // v0.13.0：512→800MB（23 条/天多为常态波动，无一被跟进）
        var now = DateTime.UtcNow;
        foreach (var p in procs)
        {
            if (p.MemoryGrowthBytes < ThresholdBytes) continue;
            // v0.9.0 降噪：同一进程每天最多 1 条（实测 290 条 GrowthWatch 里同一 PID 重复 18 次，
            // 且从不动作——它只是提示）。想看增长趋势请去历史页。
            if (_lastGrowthLogUtc.TryGetValue(p.StateKey, out var last) && (now - last).TotalHours < 48) continue;   // v0.13.0：1 天→2 天
            _lastGrowthLogUtc[p.StateKey] = now;
            _decisions.Log(new DecisionEntry
            {
                Kind = "GrowthWatch",
                Target = $"{p.Name} (PID {p.Pid})",
                Decision = "提示",
                Code = "growth_watch.grown",
                Args = new[] { p.Name, (p.MemoryGrowthBytes / 1048576.0).ToString("F0") },
                Reason = $"工作集在观察窗口内增长 {p.MemoryGrowthBytes / 1048576.0:F0} MB（仅提示，不自动处置）"
            });
        }
        if (_lastGrowthLogUtc.Count > 2048) _lastGrowthLogUtc.Clear();
    }

    // ---- system commit pressure watch ----
    // Model loading (ollama etc.) lives in commit/pagefile, not working set: on 2026-10-29
    // commit jumped +22 GB in 10 minutes while every per-process WS stayed under the growth
    // threshold, so GrowthWatch missed it. This watches the system-level curve instead.
    //
    // 2026-10-31 误报修正：开机/唤醒时自启风暴会让提交内存在几分钟内涨 10-20GB（实测 07:40
    // 唤醒后 5 分钟 +18.6GB、进程 224→631），但可用内存 14GB 完全健康。增长本身不是问题，
    // 吃光余量才是。因此：① 窗口跨过 >10 分钟的空档时重置基线（睡眠恢复不放大增长率）；
    // ② 增长型告警必须同时满足"可用 <8GB 且提交余量 <25%"，否则不报；③ 文案分级。

    public enum CommitWatchLevel { None, Tight, Critical }

    /// <summary>提交内存告警判定（纯函数，可单测）。growthGb=10 分钟增量；freeGb=可用物理内存；
    /// commitFreeGb=提交余量；commitLimitGb=提交上限。</summary>
    public static CommitWatchLevel EvaluateCommitWatch(double growthGb, double freeGb, double commitFreeGb, double commitLimitGb)
    {
        if (commitLimitGb <= 0) return CommitWatchLevel.None;
        if (commitFreeGb < commitLimitGb * 0.10) return CommitWatchLevel.Critical;      // 真·余量告急
        bool surge = growthGb >= 8 && freeGb < 8 && commitFreeGb < commitLimitGb * 0.25; // 增长且真的在吃余量
        return surge ? CommitWatchLevel.Tight : CommitWatchLevel.None;
    }

    private void WatchCommitPressure(SystemMemoryInfo mem)
    {
        var now = DateTime.UtcNow;
        // 睡眠/关机恢复：上一轮采样已是 >10 分钟前 → 这是一条新基线，不能把「醒来的空闲值」
        // 当作增长起点（否则每次开机都会误报）
        if (_commitWindow.Count > 0 && (now - _commitWindow[^1].Utc).TotalMinutes > 10)
            _commitWindow.Clear();
        _commitWindow.Add((now, mem.TotalCommittedBytes, mem.AvailablePhysicalBytes, mem.TotalCommitLimitBytes));
        _commitWindow.RemoveAll(x => (now - x.Utc).TotalMinutes > 10);
        if (_commitWindow.Count < 2) return;
        if ((now - _lastCommitWatchUtc).TotalMinutes < 30) return;

        double growthGb = (mem.TotalCommittedBytes - _commitWindow[0].Commit) / 1073741824.0;
        long commitFree = mem.TotalCommitLimitBytes - mem.TotalCommittedBytes;
        double freeGb = mem.AvailablePhysicalBytes / 1073741824.0;
        double commitFreeGb = commitFree / 1073741824.0;
        double limitGb = mem.TotalCommitLimitBytes / 1073741824.0;

        var level = EvaluateCommitWatch(growthGb, freeGb, commitFreeGb, limitGb);
        if (level == CommitWatchLevel.None) return;

        _lastCommitWatchUtc = now;
        bool critical = level == CommitWatchLevel.Critical;
        string reason = critical
            ? $"提交内存余量低于总量 10%（可用 {freeGb:F1} GB，提交余量 {commitFreeGb:F1} GB，仅提示，不自动处置）"
            : $"提交内存 10 分钟内增长 {growthGb:F1} GB 且余量吃紧（可用 {freeGb:F1} GB，提交余量 {commitFreeGb:F1} GB，仅提示，不自动处置）";
        _decisions.Log(new DecisionEntry
        {
            Kind = "CommitWatch",
            Target = "-",
            Decision = "提示",
            Code = critical ? "commit_watch.critical" : "commit_watch.growth",
            Args = new[] { freeGb.ToString("F1"), commitFreeGb.ToString("F1"), growthGb.ToString("F1") },
            Reason = reason
        });
        // 触达层：真正会把人叫醒的通道（决策日志之外的托盘气泡/主页横幅）
        if (_config.Config.ShowAlerts)
        {
            try
            {
                // v0.36.0：带 code 发（commit_critical / commit_tight），
                // 订阅方按 code 判断类型，不再比对中文标题。
                RaiseAlert(
                    critical ? "内存告急" : "内存吃紧",
                    critical
                        ? $"提交余量仅 {commitFreeGb:F1} GB（可用 {freeGb:F1} GB）。主页横幅可一键低风险腾内存。"
                        : $"提交内存 10 分钟增长 {growthGb:F1} GB，可用降至 {freeGb:F1} GB。主页横幅可一键低风险腾内存。",
                    critical,
                    critical ? AlertNotice.CodeCommitCritical : AlertNotice.CodeCommitTight,
                    commitFreeGb.ToString("F1"), freeGb.ToString("F1"), growthGb.ToString("F1"));
            }
            catch { }
        }
    }

    // ---- habit profile hint (data-driven, advisory only) ----

    private void CheckHabitHint()
    {
        try
        {
            var nowLocal = DateTime.Now;
            _habit ??= HabitProfile.Build(_usage.ReadWindow(TimeSpan.FromDays(14)), nowLocal);
            if (_habit.Hours.Count == 0) return;
            if (nowLocal.Minute < 30) return;   // hint 30 minutes ahead of the tight window

            int nextHour = (nowLocal.Hour + 1) % 24;
            var hp = _habit.ForHour(nextHour);
            if (hp == null || hp.Level is not (PressureLevel.Tight or PressureLevel.Critical)) return;
            // v0.17.0：**全局**每天 1 条。v0.13 的实现是"每时段 24h"，实测 15 条/天
            // （11-10 数据），与"降为每日 1 条"的意图不符。
            if ((nowLocal - _lastHabitHintUtc).TotalHours < 24) return;

            _lastHabitHintHour = nextHour;
            _lastHabitHintUtc = nowLocal;
            _decisions.Log(new DecisionEntry
            {
                Kind = "HabitHint",
                Target = $"{nextHour:00}:00-{(nextHour + 1) % 24:00}:00",
                Decision = "提示",
                Code = "habit_hint.low_period",
                Args = new[] { nextHour.ToString(), hp.P25AvailGb.ToString("F1"), hp.SampleCount.ToString() },
                Reason = $"历史画像：该时段可用内存常态偏低（P25 {hp.P25AvailGb:F1} GB，{hp.SampleCount} 条样本），可提前腾内存（仅提示，不自动处置）"
            });
            if (_config.Config.ShowAlerts)
            {
                try
                {
                    // v0.36.0：这条以前靠 MainViewModel 比对「时段提醒」四个字来识别，
                    // 切语言后就失效。现在带 habit_hint code。
                    RaiseAlert(UiStrings.Get("Habit_AlertTitle"),
                        UiStrings.F("Habit_AlertBody", nextHour, (nextHour + 1) % 24,
                            hp.P25AvailGb.ToString("F1", CultureInfo.InvariantCulture)),
                        false,
                        AlertNotice.CodeHabitHint,
                        nextHour.ToString(CultureInfo.InvariantCulture),
                        hp.P25AvailGb.ToString("F1", CultureInfo.InvariantCulture));
                }
                catch { }
            }
        }
        catch { }
    }
}
