using System.Diagnostics;
using System.Runtime.InteropServices;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>自动动作：模式驱动的清理、系统列表优化、垃圾常驻清扫。</summary>
public partial class ResidentEngine
{

    // ---- per-process auto cleanup (mode CleanPatterns), capped at L1 trim / L3 close ----

    private void AutoCleanup(List<ProcessInfo> procs)
    {
        var cfg = _config.Config;
        var profile = cfg.ModeProfiles.TryGetValue(cfg.CurrentMode, out var pr)
            ? pr
            : new ModeProfile { Mode = cfg.CurrentMode, Name = cfg.CurrentMode.ToString() };
        if (profile.CleanPatterns.Count == 0) return;

        // v0.30.0：统一网关上下文。自动清理是最激进的路径（会 L3 优雅关闭），
        // 必须在游戏/AI 任务运行时停手——旧实现完全没有这个判断。
        var audio = new HashSet<int>(procs.Where(x => x.AudioActive).Select(x => x.Pid));
        var autoCtx = new DisposalContext
        {
            ForegroundPid = _lastForegroundPid,
            AudioPids = audio,
            Whitelist = cfg.Whitelist,
            LeaseExcludedPids = LeaseExcluded(procs),
            GameActive = IsGameActive(procs),
            AiActive = IsAiActive(procs),
            MinAgeSeconds = cfg.MinProcessAgeSeconds,
            Now = DateTime.Now,
            LastPostTrimBytes = p => _cleanup.TrimFeedback.LastPostTrimBytes(p.Name),
            // v0.40.2：自动清理是最激进的路径（L3 优雅关闭），今天用过的绝不能碰。
            TodayActiveNames = _behaviors?.TodayActiveNames(),
        };

        var now = DateTime.UtcNow;
        foreach (var p in procs)
        {
            bool matches = profile.CleanPatterns.Any(pat =>
                p.Name.Contains(pat, StringComparison.OrdinalIgnoreCase) ||
                p.ExecutablePath.Contains(pat, StringComparison.OrdinalIgnoreCase));
            if (!matches) continue;

            // evaluate guards in order; the first hit explains the skip (logged at most once/10min/pid)
            //
            // v0.30.0：改走单一安全网关。旧实现手写排除列表，缺 Game/GameLauncher/
            // AiImageVideo/ContainerVm，也不看 Workload、不检查游戏态——
            // Game 模式的 CleanPatterns 含 ollama/comfyui，AI 模式含 steam/epicgames，
            // 这些进程会在游戏/AI 任务运行中被优雅关闭。
            var guardVerdict = DisposalGuard.Check(p, DisposalKind.L3Close, autoCtx);
            string? skip = guardVerdict.Allowed ? null : guardVerdict.Detail;

            if (skip != null)
            {
                if (!_lastSkipLogUtc.TryGetValue(p.Pid, out var lastSkip) || (now - lastSkip).TotalMinutes >= 10)
                {
                    _lastSkipLogUtc[p.Pid] = now;
                    _decisions.Log(new DecisionEntry
                    {
                        Kind = "AutoCleanup",
                        Target = $"{p.Name} (PID {p.Pid})",
                        Decision = "跳过",
                        Reason = skip,
                        Code = "auto_cleanup.skipped",
                        Args = new[] { p.Name, skip }
                    });
                }
                continue;
            }

            // per-process cooldown: at most one auto action per 10 minutes
            if (_lastAutoActionUtc.TryGetValue(p.Pid, out var last) && (now - last).TotalMinutes < 10) continue;

            if (cfg.AutoCloseCleanMatches && p.HasVisibleWindow)
            {
                // v0.9.1（复盘 P1）：L3 会内部 Thread.Sleep 轮询到 gracefulTimeout（默认 8s/个），
                // 在 tick 线程同步执行 = N×8s 的刷新停摆，期间全屏/压力守卫全部失明。
                // 改投递到线程池，本 tick 只记账"已提交"。
                _lastAutoActionUtc[p.Pid] = now;
                var target = p;
                var profileName = profile.Name;
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    var r = _cleanup.Execute(target, CleanupActionLevel.L3GracefulClose,
                        _config.Config.GracefulCloseTimeoutSeconds, autoCtx, escalateToKill: false);
                    _decisions.Log(new DecisionEntry
                    {
                        Kind = "AutoCleanup",
                        Target = $"{target.Name} (PID {target.Pid})",
                        Decision = "执行 L3 优雅关闭",
                        Reason = $"模式[{profileName}]清理名单命中，有窗口；结果: {r.Message}",
                        Code = "auto_cleanup.close",
                        Args = new[] { target.Name, profileName, r.Message }
                    });
                });
            }
            else
            {
                _cleanup.Execute(p, CleanupActionLevel.L1Trim, 0, autoCtx);
                _lastAutoActionUtc[p.Pid] = now;
                _decisions.Log(new DecisionEntry
                {
                    Kind = "AutoCleanup",
                    Target = $"{p.Name} (PID {p.Pid})",
                    Decision = "执行 L1 回收工作集",
                    Reason = $"模式[{profile.Name}]清理名单命中",
                    Code = "auto_cleanup.trim",
                    Args = new[] { p.Name, profile.Name }
                });
            }
        }
        if (_lastAutoActionUtc.Count > 2048) _lastAutoActionUtc.Clear();
        if (_lastSkipLogUtc.Count > 2048) _lastSkipLogUtc.Clear();
    }

    // ---- 垃圾进程建议 + 定时挂起到期恢复（v0.15.0）----

    /// <summary>
    /// 每日一次：找出"整天未使用"的垃圾进程，交给用户决定挂起/结束。
    ///
    /// v0.17.0 三处修正（运行数据驱动）：
    /// ① **19:00 之后才评估**——实测午夜 00:00 触发时"今天还没用"对所有进程都成立，
    ///    天然产出 8 个候选（含用户白天会用的），且报告是"一整天没用到"就该在黄昏说。
    /// ② **每日标记持久化**（JunkAdviceStore.AdviceDayKey），重启不重复建议。
    /// ③ **交付确认**：引擎只发事件；弹卡与冷却由 VM 在真正展示时决定。
    ///    托盘模式没显示 → VM 调 RejectJunkAdvice() 回滚当日标记，窗口可见后还能再弹。
    /// </summary>
    private bool MaybeAdviseJunk(List<ProcessInfo> procs, bool force = false)
    {
        if (!_config.Config.JunkAdviceEnabled) return false;
        // force=true（设置页「立即检查」）跳过时间窗、重试冷却与当日标记，安全过滤与学习冷却照常
        if (!force && !ShouldEvaluateJunkAdvice(DateTime.Now, JunkAdviceEarliestHour,
                JunkAdvice?.AdviceDayKey, JunkAdvice?.RetryAfterUtc ?? default, UiActive, TodayAdviceDelivered()))
            return false;
        try
        {
            var audio = new HashSet<int>(procs.Where(p => p.AudioActive).Select(p => p.Pid));
            var advice = JunkAdvisor.Recommend(
                procs, _behaviors?.Entries ?? new Dictionary<string, ProcessBehavior>(),
                _lastForegroundPid, audio, _config.Config.Whitelist,
                _config.Config.MinProcessAgeSeconds, JunkAdvice, DateTime.UtcNow,
                MarkedCleanableProvider?.Invoke(),
                JunkRules?.Rules,   // v0.31.0：证据通道需要规则集
                // v0.38.0：判红即落语料，供将来做阈值标定（docs/JUNK-CALIBRATION.md）
                EvidenceCorpus == null
                    ? null
                    : (p, r) => EvidenceCorpus.Record(p, r, CorpusLabel.AutoRedUnconfirmed));
            if (advice == null) return false;   // 没有候选：不消费当日标记，晚些再评估
            JunkAdvice?.MarkAdviceDelivered(DateTime.Now.ToString("yyyyMMdd"));
            // v0.20.0：这里不再写决策日志——只有 VM 真正弹卡才写（见 MainViewModel.JunkAdvice.cs）。
            JunkAdvised?.Invoke(advice);
            return true;
        }
        catch (Exception ex) { Helpers.Diag.Record("junk-advice", ex); return false; }
    }

    /// <summary>建议最早评估时刻（本地小时）。19 点后"一整天没用过"才有意义。</summary>
    public const int JunkAdviceEarliestHour = 19;

    /// <summary>
    /// 是否到了评估垃圾建议的时候（v0.17.0，纯函数便于测试）：
    /// ① 窗口必须可见（v0.20.0）——托盘模式不评估、不发事件，从源头掐掉每 tick 空转；
    /// ② 本地时间 ≥ earliestHour（默认 19 点——午夜评估等于把所有进程都算"今天未使用"）；
    /// ③ 当天尚未交付（deliveredDayKey 持久化在 junk-advice.json，跨重启有效）；
    /// ④ 重试冷却已过期（v0.20.0：交付失败后 15 分钟内不再评估，避免每 tick 空转）；
    /// ⑤ 另一种建议今天没交付过（v0.21.0：垃圾建议与长驻未用建议共用一张卡片位）。
    /// </summary>
    public static bool ShouldEvaluateJunkAdvice(DateTime nowLocal, int earliestHour, string? deliveredDayKey,
        DateTime retryAfterUtc = default, bool uiActive = true, bool anotherAdviceDeliveredToday = false)
    {
        if (!uiActive) return false;
        if (anotherAdviceDeliveredToday) return false;
        if (nowLocal.Hour < earliestHour) return false;
        if (retryAfterUtc != default && retryAfterUtc > nowLocal.ToUniversalTime()) return false;
        if (string.Equals(deliveredDayKey, nowLocal.ToString("yyyyMMdd"), StringComparison.Ordinal))
            return false;
        return true;
    }

    /// <summary>
    /// 今天是否已经交付过（仍在启用的）建议（v0.21.0）：每天最多一张建议卡。
    /// 按开关过滤——用户关掉垃圾建议后，它今天的历史标记不该阻塞长驻建议。
    /// </summary>
    private bool TodayAdviceDelivered()
    {
        var today = DateTime.Now.ToString("yyyyMMdd");
        var cfg = _config.Config;
        return (cfg.JunkAdviceEnabled && string.Equals(JunkAdvice?.AdviceDayKey, today, StringComparison.Ordinal))
               || (cfg.LongResidentAdviceEnabled && string.Equals(JunkAdvice?.LongResidentDayKey, today, StringComparison.Ordinal));
    }

    /// <summary>交付失败后的默认重试冷却（v0.20.0）。15 分钟：够用户回到电脑，又不至于整天不再提。</summary>
    public static readonly TimeSpan JunkAdviceRetryCooldown = TimeSpan.FromMinutes(15);

    /// <summary>
    /// VM 报告"没能交付"（窗口不可见）：回滚当日标记并设 15 分钟冷却（v0.20.0）。
    /// 不烧任何进程的 7 天冷却——冷却只在真正弹卡时由 VM 写入。
    /// </summary>
    public void DeferJunkAdvice(TimeSpan cooldown)
    {
        try { JunkAdvice?.DeferDelivery(cooldown); }
        catch (Exception ex) { Helpers.Diag.Record("junk-advice-defer", ex); }
    }

    /// <summary>旧入口（v0.17.0）：回滚当日标记，下一次 tick 立即可重试。v0.20.0 起委托给 DeferJunkAdvice。</summary>
    public void RejectJunkAdvice() => DeferJunkAdvice(JunkAdviceRetryCooldown);

    /// <summary>设置页「立即检查」：忽略时间窗与当日标记，安全过滤与冷却照常。</summary>
    public void ForceJunkAdviceNow(List<ProcessInfo> procs)
    {
        try { JunkAdvice?.ClearAdviceDay(); } catch { }
        bool delivered = MaybeAdviseJunk(procs, force: true);
        if (!delivered)
            // v0.21.0：垃圾无候选时再试一次长驻未用（用户开了开关就能立刻验证有没有候选）
            delivered = MaybeAdviseLongResident(procs, force: true);
        if (!delivered)
        {
            // v0.17.0：立即检查无果也要留痕——否则用户点了按钮"没反应"，无法判断是没候选还是坏了
            _decisions.Log(new DecisionEntry
            {
                Kind = "JunkAdvice",
                Target = "-",
                Decision = DecisionLogFilter.DecisionNoCandidate,
                Reason = "立即检查：没有符合条件的目标（今日有活动 / 当前有窗口 / 运行时长不足 / 学习中冷却）；"
                         + "长驻未用建议需在设置里开启",
                Code = "junk_advice.no_candidate",
                Args = Array.Empty<string>()
            });
        }
    }

    // ---- 长驻未用建议（v0.21.0，默认关闭）----

    /// <summary>
    /// 每天一次：找出"跑了一整天、一次都没用过、但占着大内存"的非垃圾进程，**只建议挂起**。
    /// 数据依据（11-23 复盘）：vmmemWSL / ArmouryCrate / MSPC 这类进程没有垃圾证据，
    /// JunkAdvisor 覆盖不到，但它们确实长期占用内存；挂起 2/8 小时是零成本的回收。
    /// 与垃圾建议共用每日一次 + 19 点后 + 15 分钟冷却 + 学习账本，且两者互斥交付。
    /// </summary>
    private bool MaybeAdviseLongResident(List<ProcessInfo> procs, bool force = false)
    {
        if (!_config.Config.LongResidentAdviceEnabled) return false;
        if (!force && !ShouldEvaluateJunkAdvice(DateTime.Now, JunkAdviceEarliestHour,
                JunkAdvice?.LongResidentDayKey, JunkAdvice?.RetryAfterUtc ?? default, UiActive, TodayAdviceDelivered()))
            return false;
        try
        {
            var audio = new HashSet<int>(procs.Where(p => p.AudioActive).Select(p => p.Pid));
            var advice = LongResidentAdvisor.Recommend(
                procs, _behaviors?.Entries ?? new Dictionary<string, ProcessBehavior>(),
                _lastForegroundPid, audio, _config.Config.Whitelist, JunkAdvice, DateTime.UtcNow);
            if (advice == null) return false;   // 没有候选：不消费当日标记
            JunkAdvice?.MarkLongResidentDelivered(DateTime.Now.ToString("yyyyMMdd"));
            JunkAdvised?.Invoke(advice);
            return true;
        }
        catch (Exception ex) { Helpers.Diag.Record("long-resident-advice", ex); return false; }
    }

    // ---- WSL 常驻提示（v0.22.0，默认开启）----

    /// <summary>
    /// 每天一次：vmmemWSL 占用 ≥ 阈值且今天零活动 → 提示可以 `wsl --shutdown`。
    /// 与垃圾/长驻建议**不互斥**：vmmem 的正确动作是退出 WSL（不是挂起/结束），
    /// 这条提示不占"每天一张建议卡"的名额。
    /// 硬约束：只发事件，不执行任何动作（VM 只提供复制命令）。
    /// </summary>
    private bool MaybeAdviseWsl(List<ProcessInfo> procs)
    {
        var cfg = _config.Config;
        if (!cfg.WslShutdownHintEnabled) return false;
        if (!UiActive) return false;   // 托盘不评估（与 v0.20 的教训一致）

        var today = DateTime.Now.ToString("yyyyMMdd");
        if (string.Equals(JunkAdvice?.WslHintDayKey, today, StringComparison.Ordinal)) return false;

        try
        {
            var hint = WslHintAdvisor.Recommend(procs, cfg.WslShutdownHintMinMb * 1048576L,
                cfg.WslShutdownHintMinAgeMinutes, DateTime.Now);
            if (hint == null) return false;
            // 学习降噪：用户忽略过就 7/30/90 天不再提（与垃圾建议共用账本）
            if (JunkAdvice != null && !JunkAdvice.ShouldSuggest(hint.Process.Name, DateTime.UtcNow)) return false;
            JunkAdvice?.MarkWslHintDelivered(today);
            WslHintAdvised?.Invoke(hint);
            return true;
        }
        catch (Exception ex) { Helpers.Diag.Record("wsl-hint", ex); return false; }
    }

    /// <summary>
    /// 定时挂起到期恢复的最大重试次数（v0.42.0）。
    ///
    /// 为什么需要上限：旧实现无上限，只要 `IsAliveSame` 为真就一直重试——
    /// 权限永远不够的场景下会无限重试，每 5 分钟一次，且每次把说明追加进 Reason
    /// （字符串无界增长）。3 次 ≈ 15 分钟，超时说明不是瞬态问题，该让用户知道了。
    /// </summary>
    private const int MaxResumeRetry = 3;

    /// <summary>定时挂起到期自动恢复（每 tick 检查；Start 时也补跑一次覆盖关闭期间到期）。</summary>
    internal void ResumeExpiredSuspends()
    {
        try
        {
            // v0.68.0（Q04）：ClaimExpired 只标记领取、**不删除记录**。
            // 旧实现 TakeExpired 先把记录从账本删掉再恢复——"领取后、恢复前"崩溃即义务消失。
            // 现在每条记录在明确终态（成功/已退出/PID 复用）之前都留在账本里。
            var due = _cleanup.Suspended.ClaimExpired(DateTime.UtcNow);
            foreach (var rec in due)
            {
                try
                {
                    ResumeExpiredOne(rec);
                }
                catch (Exception ex)
                {
                    // 单条失败：记录仍在（Claim 不删）；按重试上限安排重试或转人工待办。
                    try
                    {
                        if (rec.RetryCount < MaxResumeRetry)
                            _cleanup.Suspended.MarkRestoreFailed(rec.Pid, DateTime.UtcNow.AddMinutes(5));
                        else
                            _cleanup.Suspended.MarkPendingVerify(rec.Pid);
                    }
                    catch { }
                    Helpers.Diag.Record("junk-resume:one",
                        $"{rec.Name} (PID {rec.Pid}) 到期恢复抛出 {ex.GetType().Name}：{ex.Message}；记录已保留待重试");
                }
            }
        }
        catch (Exception ex) { Helpers.Diag.Record("junk-resume", ex); }
    }

    /// <summary>单条到期记录的处理（v0.42.0 从 ResumeExpiredSuspends 拆出，便于逐条 try）。</summary>
    private void ResumeExpiredOne(SuspendRecord rec)
    {
                var r = _cleanup.ResumeRecord(rec);
                // v0.17.0：恢复失败时**重新挂回**（5 分钟后重试）。
                // v0.42.0（P1）：**不再改写 Reason，改用 RetryCount**。
                // 旧写法 `rec.Reason + "（恢复失败，5 分钟后重试）"` 有两个后果：
                //   ① 字符串无界增长；
                //   ② 更致命——改写后孤儿恢复按 reason 匹配就认不出来了，
                //      租约挂起变成永远无人恢复的孤儿（v0.17 的重试让 v0.24 的孤儿恢复失效）。
                // v0.68.0（Q04）：状态在记录里更新，不再用 Add 重建（原挂起时间不再被重置）；
                // 重试耗尽转"待核对"保留为人工待办，不再静默清除。
                bool alive = CleanupEngine.IsAliveSame(rec.Pid, rec.StartTime);
                bool retry = !r.Success && alive && rec.RetryCount < MaxResumeRetry;
                bool gaveUp = !r.Success && alive && !retry;
                if (r.Success)
                    _cleanup.Suspended.Complete(rec.Pid);          // 幂等：Resume 成功时已删
                else if (retry)
                    _cleanup.Suspended.MarkRestoreFailed(rec.Pid, DateTime.UtcNow.AddMinutes(5));
                else if (gaveUp)
                    _cleanup.Suspended.MarkPendingVerify(rec.Pid);  // 人工待办，可见可恢复
                else
                    _cleanup.Suspended.Complete(rec.Pid);          // 已退出/PID 复用/身份未知：结清
                _decisions.Log(new DecisionEntry
                {
                    Kind = "JunkAdvice",
                    Target = $"{rec.Name} (PID {rec.Pid})",
                    Decision = r.Success ? "自动恢复" : (retry ? "恢复重试" : (gaveUp ? "待人工核对" : "恢复取消")),
                    Reason = r.Success
                        ? $"定时挂起到期，已自动恢复（挂起于 {rec.SuspendedAtUtc.ToLocalTime():HH:mm}）"
                        : (retry ? $"定时挂起到期但恢复失败：{r.Message}；已安排 5 分钟后重试（第 {rec.RetryCount + 1} 次）"
                                 : gaveUp ? $"定时挂起到期但恢复失败：{r.Message}；已重试 {rec.RetryCount} 次，保留为待人工核对"
                                          : $"定时挂起到期但{r.Message}，已结清记录"),
                    Code = r.Success ? "junk_advice.resume_ok"
                         : retry ? "junk_advice.resume_retry"
                         : gaveUp ? "junk_advice.resume_gaveup"
                         : "junk_advice.resume_cancel",
                    Args = r.Success
                        ? new[] { rec.Name, rec.SuspendedAtUtc.ToLocalTime().ToString("HH:mm") }
                        : new[] { rec.Name, r.Message }
                });

                // v0.41.0：**恢复失败时额外写 audit**。
                //
                // 为什么决策日志不够：decision log 有配额/去重，而"某个进程到底恢复了没有"
                // 是排查「进程永久挂起」的关键事实。audit 是无条件追加的必经之路 ——
                // 11-14 那次成功恢复就是靠 audit 里的 Resume 记录才查出来的。
                //
                // 成功的情况不用重复写：`Resume` 内部已经记了一条 `Action="Resume"`。
                // 只有失败/取消是 audit 看不到的（Resume 的失败文案也被记成 Resume，
                // 但重试/取消这两条分支不产生 Resume 记录），所以要补。
                if (!r.Success)
                {
                    _audit.Log(new AuditEntry
                    {
                        Action = retry ? "L2ResumeRetry" : (gaveUp ? "L2ResumeGaveUp" : "L2ResumeCancelled"),
                        Target = $"{rec.Name} (PID {rec.Pid})",
                        Level = "Resume",
                        Result = retry
                            ? $"定时挂起到期但恢复失败：{r.Message}；已安排 5 分钟后重试（第 {rec.RetryCount + 1} 次）"
                            : gaveUp
                                ? $"定时挂起到期但恢复失败：{r.Message}；已重试 {rec.RetryCount} 次仍未成功（通常是权限不足），"
                                  + "记录保留为待人工核对——请在「已挂起」页手动恢复"
                                : $"定时挂起到期但{r.Message}，已结清记录（进程可能已退出或 PID 被复用）"
                    });
                }
    }

    // ---- junk resident sweep (auto mode, opt-in) ----

    private void AutoJunkSweep(List<ProcessInfo> procs)
    {
        try
        {
            // v0.30.0：旧的 `if (ForegroundFullscreen) return;` 注释写着"与提交兜底一致"，
            // 但提交兜底早已改用 IsGameActive（窗口化/无边框全屏都算游戏活跃），
            // 这里却一直只看独占全屏——游戏窗口化时自动清扫照常 L3/L1。
            if (IsGameActive(procs)) return;
            var audio = new HashSet<int>(procs.Where(p => p.AudioActive).Select(p => p.Pid));
            var plan = JunkSweeper.BuildPlan(procs, _lastForegroundPid, audio,
                _config.Config.Whitelist, _config.Config.MinProcessAgeSeconds,
                _config.Config.AutoJunkSweepOrphansOnly);
            // v0.30.0：清扫动作也必须过网关（JunkSafetyFilter 已封装网关，这里再兜一层，
            // 因为 BuildPlan 之后进程状态可能已经变了）。
            var sweepCtx = new DisposalContext
            {
                ForegroundPid = _lastForegroundPid,
                AudioPids = audio,
                Whitelist = _config.Config.Whitelist,
                LeaseExcludedPids = LeaseExcluded(procs),
                GameActive = false,          // 已在上面整体跳过
                MinAgeSeconds = _config.Config.MinProcessAgeSeconds,
                Now = DateTime.Now,
                // v0.40.2：清扫同样是自动路径，今天用过的不能碰
                TodayActiveNames = _behaviors?.TodayActiveNames(),
            };
            var now = DateTime.UtcNow;
            foreach (var item in plan)
            {
                var key = item.Process.StateKey;
                if (_lastJunkSweepUtc.TryGetValue(key, out var last) && (now - last).TotalMinutes < 30) continue;
                _lastJunkSweepUtc[key] = now;
                var r = _cleanup.Execute(item.Process, item.Action, _config.Config.GracefulCloseTimeoutSeconds,
                    guard: sweepCtx);
                _decisions.Log(new DecisionEntry
                {
                    Kind = "JunkSweep",
                    Target = $"{item.Process.Name} (PID {item.Process.Pid})",
                    Decision = r.Success ? "已处置" : "失败",
                    Reason = $"[证据:{item.Evidence}] {item.Reason} → {item.Action}: {r.Message}",
                    Code = r.Success ? "junk_sweep.done" : "junk_sweep.failed",
                    Args = new[] { item.Process.Name, item.Action.ToString(), r.Message }
                });
            }
            if (_lastJunkSweepUtc.Count > 2048) _lastJunkSweepUtc.Clear();
        }
        catch { }
    }
}
