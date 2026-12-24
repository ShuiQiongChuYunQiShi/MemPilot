using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>可清理页：候选重建、单条/批量处置、垃圾清扫、腾挪兜底与挂起恢复。</summary>
public partial class MainViewModel
{
    private void RebuildUnused()
    {
        UnusedCandidates.Clear();
        // 垃圾常驻置顶（Bloatware 在候选里优先展示），其余按可回收量降序；并附上驻留分
        foreach (var u in _lastUnused.OrderByDescending(x => x.Process.Category == ProcessCategory.Bloatware)
                                     .ThenByDescending(x => x.EstimatedReclaimableBytes))
        {
            u.JunkScore = Behaviors.JunkScore(u.Process.Name);
            UnusedCandidates.Add(u);
        }
        // v0.89.0：集合是原地 Clear+Add，必须显式通知空状态布尔属性（绑定集合本身在启动为空后永不刷新）。
        OnPropertyChanged(nameof(HasNoUnusedCandidates));
        RebuildReviewQueue();
    }

    /// <summary>
    /// 构造处置网关上下文（v0.30.0）。所有处置入口共用——避免每个入口各拼一份
    /// 前台/音频/游戏态/租约信息（那正是 2026-11-30 事故的成因）。
    /// </summary>
    public DisposalContext BuildGuardContext(bool manualOverride)
    {
        var procs = _lastProcs;
        var audio = new HashSet<int>(procs.Where(p => p.AudioActive).Select(p => p.Pid));
        return new DisposalContext
        {
            ForegroundPid = Engine.LastForegroundPid,
            AudioPids = audio,
            Whitelist = ConfigStore.Config.Whitelist,
            LeaseExcludedPids = LeaseExcludedSubtree(procs),
            GameActive = TrimSelection.IsGameActive(procs, Engine.LastForegroundPid, Engine.LastGpuPercent),
            // v0.50.0：与自动路径（ResidentEngine.AutoActions.cs:32,37）同口径。
            // 此前 UI/批量路径漏填这两项，DisposalReject.AiActive 与 RecentlyActive 在这条路上不生效。
            AiActive = Engine.IsAiActive(procs),
            TodayActiveNames = Behaviors.TodayActiveNames(),
            MinAgeSeconds = ConfigStore.Config.MinProcessAgeSeconds,
            Now = DateTime.Now,
            LastPostTrimBytes = p => Cleanup.TrimFeedback.LastPostTrimBytes(p.Name),
            ManualOverride = manualOverride,
        };
    }

    // ================= v0.51.0：启动项管理（只建议，禁用需用户点按） =================

    /// <summary>启动项全景（Run/RunOnce/启动文件夹/计划任务/自动服务）。</summary>
    public ObservableCollection<StartupEntry> StartupEntries { get; } = new();

    /// <summary>
    /// 重新枚举启动项。只读注册表；不禁用、不删除任何东西。
    /// </summary>
    public void RefreshStartupEntries()
    {
        var entries = new StartupService().EnumerateDetailed(_lastProcs);
        StartupEntries.Clear();
        foreach (var e in entries) StartupEntries.Add(e);
    }

    /// <summary>
    /// 可逆禁用单个启动项（写 StartupApproved，任务管理器同款开关）。
    /// 账本写失败则不动系统。返回给用户看的一句话。
    /// </summary>
    public string DisableStartupEntry(StartupEntry entry)
    {
        var ledger = new StartupActionLedger(ConfigStore.DataDirectory);
        var outcome = ledger.Disable(entry, DateTime.UtcNow);
        switch (outcome)
        {
            case StartupActionOutcome.Disabled:
                RefreshStartupEntries();
                return UiStrings.F("Startup_Disabled", entry.Name);
            case StartupActionOutcome.AlreadyDisabled:
                return UiStrings.F("Startup_AlreadyDisabled", entry.Name);
            case StartupActionOutcome.Rejected:
                return UiStrings.F("Startup_CannotDisable", entry.Name);
            default:
                return UiStrings.F("Startup_DisableFailed", entry.Name);
        }
    }

    /// <summary>按账本恢复所有本工具禁用过的启动项（v0.68.0：成功/失败/冲突/待同步分开报）。</summary>
    public string RestoreStartupEntries()
    {
        var ledger = new StartupActionLedger(ConfigStore.DataDirectory);
        int ok = 0, failed = 0, conflict = 0, pending = 0;
        foreach (var rec in ledger.List())
        {
            switch (ledger.Restore(rec.Id))
            {
                case StartupActionOutcome.RestoreSucceeded:
                    ok++;
                    break;
                case StartupActionOutcome.RestorePendingSync:
                    ok++;
                    pending++;
                    break;
                case StartupActionOutcome.Conflict:
                    conflict++;
                    break;
                case StartupActionOutcome.Rejected:
                    break;
                default:
                    failed++;
                    break;
            }
        }
        RefreshStartupEntries();
        return UiStrings.F("Startup_RestoreSummary", ok, failed, conflict, pending);
    }

    // ================= v0.52.0：开机垃圾清理（默认关；开启后默认影子） =================

    private int _startupJunkScheduled;

    /// <summary>首次枚举后触发一次（每次运行最多一次），延迟执行以避开开机高峰。</summary>
    internal void MaybeScheduleStartupJunkPolicy()
    {
        if (System.Threading.Interlocked.Exchange(ref _startupJunkScheduled, 1) == 1) return;
        if (!ConfigStore.Config.StartupJunkPolicyEnabled) return;

        int delaySec = Math.Clamp(ConfigStore.Config.StartupJunkDelaySeconds, 10, 600);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySec)).ConfigureAwait(false);
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(RunStartupJunkPolicyOnce);
            }
            catch (Exception ex) { MemPilot.Helpers.Diag.Record("startup-junk:schedule", ex); }
        });
    }

    /// <summary>
    /// 跑一次判定。影子模式只写决策日志；非影子模式仍逐条经过 DisposalGuard。
    /// </summary>
    private void RunStartupJunkPolicyOnce()
    {
        try
        {
            var procs = _lastProcs;
            if (procs == null || procs.Count == 0) return;

            var startup = new StartupService().EnumerateDetailed(procs);
            var byPid = new Dictionary<int, StartupEntry>();
            foreach (var e in startup)
                if (e.RunningPid is int pid && !byPid.ContainsKey(pid)) byPid[pid] = e;

            var ctx = BuildGuardContext(manualOverride: false);
            bool shadow = ConfigStore.Config.StartupJunkShadowMode;

            var actions = StartupJunkPolicy.Decide(procs, byPid, (p, tier) =>
            {
                var verdict = DisposalGuard.Check(p, GuardKind(tier), ctx);
                return (verdict.Allowed, verdict.Allowed ? "" : $"{verdict.Reason}：{verdict.Detail}");
            });

            foreach (var a in actions)
            {
                Decisions.Log(new DecisionEntry
                {
                    Kind = "StartupJunk",
                    Target = $"{a.Name} (PID {a.Pid})",
                    Decision = shadow ? $"影子：会 {a.Tier}"
                        : a.Allowed ? $"执行 {a.Tier}" : $"拦住 {a.Tier}",
                    Reason = string.Join("；", a.Reasons) + (a.Allowed ? "" : $"；网关拒绝：{a.BlockedBy}"),
                    Code = shadow ? "startup_junk.shadow"
                        : a.Allowed ? "startup_junk.execute" : "startup_junk.blocked",
                });
            }
            if (shadow) return;

            int executed = 0;
            // 影子模式为空；默认只执行 Trim/Close，Kill 需显式放开（见 ExecutableActions）。
            foreach (var a in StartupJunkPolicy.ExecutableActions(
                         actions, shadow, ConfigStore.Config.StartupJunkAllowKill))
            {
                var p = procs.FirstOrDefault(x => x.Pid == a.Pid);
                if (p == null) continue;
                Cleanup.Execute(p, ActionLevel(a.Tier), ConfigStore.Config.GracefulCloseTimeoutSeconds,
                    guard: ctx, escalateToKill: false, suspendReason: "开机清理");
                executed++;
            }
            if (executed > 0) ReloadAudit();
        }
        catch (Exception ex) { MemPilot.Helpers.Diag.Record("startup-junk:run", ex); }
    }

    private static DisposalKind GuardKind(StartupJunkTier t) => t switch
    {
        StartupJunkTier.Trim => DisposalKind.L1Trim,
        StartupJunkTier.Suspend => DisposalKind.L2Suspend,
        StartupJunkTier.Close => DisposalKind.L3Close,
        _ => DisposalKind.L4Kill,
    };

    private static CleanupActionLevel ActionLevel(StartupJunkTier t) => t switch
    {
        StartupJunkTier.Trim => CleanupActionLevel.L1Trim,
        StartupJunkTier.Suspend => CleanupActionLevel.L2Suspend,
        StartupJunkTier.Close => CleanupActionLevel.L3GracefulClose,
        _ => CleanupActionLevel.L4ForceKill,
    };

    /// <param name="manualOverride">
    /// v0.42.0：**用户明确点击**的处置传 true，批量/推荐/自动路径传 false。
    ///
    /// 缺陷现场：旧实现把这里硬编码成 <c>manualOverride: false</c>，于是
    /// 「手动操作可越过偏好性拒绝」这条设计承诺在真实 UI 上根本不成立——
    /// 用户右键「挂起」拿到的仍是 false，v0.41.0 加的「多进程应用禁止挂起」
    /// 会真的挡住用户的手。而当时的测试只直调
    /// <c>DisposalGuard.Check(manual: true)</c>，测不到这条路径，所以测试绿着而行为是错的。
    ///
    /// **安全不变式不受影响**：受保护/系统/服务/分类/租约/前台/发声这些判断
    /// 在 DisposalGuard 里位于 manualOverride 之前，手动也越不过。
    /// </param>
    // v0.45.0：manualOverride **必填**（无默认值）。
    // 默认值 false 曾让"用户点击"路径静默走成自动动作（v0.42.0 修复）。
    // 去掉默认值后，每个调用点都必须显式表态，编译器会把漏传点全部列出来。
    public async Task PerformCleanupAsync(UnusedCandidate cand, CleanupActionLevel level,
        bool manualOverride)
    {
        // v0.30.0：批量/推荐路径必须过安全网关。
        // 旧实现直接 Cleanup.Execute，零保护检查——UnusedDetector 的候选列表
        // 不排除 Game/AiImageVideo/Workload，导致 AI 进程、游戏被压缩。
        var guard = BuildGuardContext(manualOverride);
        await Task.Run(() => Cleanup.Execute(cand.Process, level,
            ConfigStore.Config.GracefulCloseTimeoutSeconds, escalateToKill: false, guard: guard)).ConfigureAwait(true);
        ReloadAudit();
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            DisposalRecords.Clear();
            foreach (var r in Cleanup.Disposals.All()) DisposalRecords.Add(r);
        });
        await Task.Delay(600).ConfigureAwait(true);
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            SysMem = ProcessService.GetSystemMemory());
    }

    /// <summary>
    /// 一键压缩低负载后台的工作集（只压缩、不结束任何进程）。
    /// v0.9.2：改为只压安全子集——原来传全部进程，会把游戏/AI/工作进程一起压（与 README 承诺矛盾）。
    /// </summary>
    private DateTime _lastBatchTrimUtc = DateTime.MinValue;

    public async Task<string> TrimAllWorkingSetsAsync()
    {
        // v0.14：双发去重——实测连续两次调用第二次仅 +19~419 MB（第一次已把可回收的都收了）
        if ((DateTime.UtcNow - _lastBatchTrimUtc).TotalMinutes < 10)
        {
            var dup = UiStrings.Get("Cleanup_BatchCooldown");
            Status = dup;
            return dup;
        }
        var all = _lastProcs.ToList();

        // v0.29.0（P0）：游戏运行时不批量压缩。
        // 2026-11-30 的事故里，91 个进程的 L1TrimAll 发生在游戏对局中，
        // 导致工作集被大量换出 → IO 风暴 → 心跳超时掉线。
        // 手动入口（首页「立即腾内存」）此前完全没有游戏态判断。
        if (TrimSelection.IsGameActive(all, Engine.LastForegroundPid, Engine.LastGpuPercent))
        {
            var guard = UiStrings.Get("Cleanup_SkippedGameRunning");
            Status = guard;
            Decisions.Log(new DecisionEntry
            {
                Kind = "CommitRelief", Target = "L1TrimAll", Decision = "跳过",
                Code = "trim.skipped_game_running",
                Reason = "游戏/反作弊进程活跃中，跳过批量工作集压缩（避免卡顿与掉线）"
            });
            return guard;
        }

        var audio = new HashSet<int>(all.Where(p => p.AudioActive).Select(p => p.Pid));
        // v0.31.0：一键腾内存也补传游戏态与生长迟滞。上面的 IsGameActive 是"整批跳过"，
        // 这里传进去让网关在游戏态下收紧到 CPU<1%/IO<256KB 并只放行无窗口进程。
        var procs = TrimSelection.BuildSafeTrimSet(all, Engine.LastForegroundPid, audio,
            releaseRatio: Cleanup.TrimFeedback.RatioOf,
            gameActive: false,   // 已在上方整体跳过，这里不必再收紧
            lastPostTrimBytes: name => Cleanup.TrimFeedback.LastPostTrimBytes(name),
            aiActive: Engine.IsAiActive(all),
            todayActiveNames: Behaviors.TodayActiveNames(),   // v0.40.2
            configuredMinAgeSeconds: ConfigStore.Config.MinProcessAgeSeconds,
            whitelist: ConfigStore.Config.Whitelist);
        if (procs.Count == 0)
        {
            var none = UiStrings.Get("Cleanup_NoSafe");
            Status = none;
            return none;
        }
        var r = await Task.Run(() => Cleanup.TrimWorkingSets(procs)).ConfigureAwait(true);
        ReloadAudit();
        await Task.Delay(400).ConfigureAwait(true);
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            SysMem = ProcessService.GetSystemMemory());
        var msg = UiStrings.F("Cleanup_TrimSummary", r.Trimmed, r.Failed, all.Count - procs.Count, r.FreedBytes / 1048576.0);
        _lastBatchTrimUtc = DateTime.UtcNow;
        Status = msg;
        return msg;
    }

    /// <summary>垃圾驻守清扫计划（Bloatware + 宿主已退出的孤儿残留，硬安全边界见 JunkSweeper）。</summary>
    public List<JunkSweepItem> BuildJunkSweepPlan(bool orphansOnly = false)
    {
        var procs = _lastProcs.ToList();
        var audio = new HashSet<int>(procs.Where(p => p.AudioActive).Select(p => p.Pid));
        return JunkSweeper.BuildPlan(procs, Engine.LastForegroundPid, audio,
            ConfigStore.Config.Whitelist, ConfigStore.Config.MinProcessAgeSeconds, orphansOnly);
    }

    /// <summary>执行垃圾驻守清扫计划，返回摘要。</summary>
    public async Task<string> ExecuteJunkSweepAsync(List<JunkSweepItem> plan)
    {
        int kills = 0, trims = 0, failed = 0;
        if (plan.Count > 0)
        {
            // v0.31.0：清扫执行必须过网关（BuildJunkSweepPlan 里的 JunkSweeper 已过滤一次，
            // 但计划生成到执行之间进程状态会变）。
            var guard = BuildGuardContext(manualOverride: false);
            await Task.Run(() =>
            {
                foreach (var item in plan)
                {
                    var r = Cleanup.Execute(item.Process, item.Action, ConfigStore.Config.GracefulCloseTimeoutSeconds, guard);
                    if (!r.Success) failed++;
                    else if (item.Action == CleanupActionLevel.L4ForceKill) kills++;
                    else trims++;
                }
            }).ConfigureAwait(true);
        }
        ReloadAudit();
        await Task.Delay(400).ConfigureAwait(true);
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            SysMem = ProcessService.GetSystemMemory());
        var summary = plan.Count == 0
            ? UiStrings.Get("Cleanup_NoJunk")
            : UiStrings.F("Cleanup_JunkSweepSummary", kills, trims, failed);
        Status = summary;
        return summary;
    }

    /// <summary>批量处置候选：levelOverride 为 null 时按各自建议级别执行。</summary>
    public async Task<(int done, int failed, string summary)> BatchCleanupAsync(
        IReadOnlyList<UnusedCandidate> cands, CleanupActionLevel? levelOverride = null)
    {
        int done = 0, failed = 0;
        // v0.31.0：批量处置必须过网关（此前零保护检查）。
        var guard = BuildGuardContext(manualOverride: false);
        await Task.Run(() =>
        {
            foreach (var c in cands)
            {
                var level = levelOverride ?? c.SuggestedLevel;
                var r = Cleanup.Execute(c.Process, level, ConfigStore.Config.GracefulCloseTimeoutSeconds, guard, escalateToKill: false);
                if (r.Success) done++; else failed++;
            }
        }).ConfigureAwait(true);
        ReloadAudit();
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            DisposalRecords.Clear();
            foreach (var r in Cleanup.Disposals.All()) DisposalRecords.Add(r);
        });
        await Task.Delay(600).ConfigureAwait(true);
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            SysMem = ProcessService.GetSystemMemory());
        var summary = UiStrings.F("Cleanup_BatchSummary", done, failed);
        Status = summary;
        return (done, failed, summary);
    }

    public void ResumeSuspended(SuspendRecord rec)
    {
        Cleanup.Resume(rec.Pid, rec.Name);
        ReloadAudit();
        SuspendedProcesses.Remove(rec);
    }

    public void ResumeAllSuspended()
    {
        foreach (var rec in Cleanup.Suspended.LiveRecords())
            Cleanup.Resume(rec.Pid, rec.Name);
        ReloadAudit();
        SuspendedProcesses.Clear();
    }

    /// <summary>Relaunch a previously closed/killed exe (the closest thing to an L4 undo).</summary>
    public bool RestartDisposal(DisposalRecord rec)
    {
        try
        {
            if (string.IsNullOrEmpty(rec.ExePath) || !File.Exists(rec.ExePath)) return false;
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = rec.ExePath,
                WorkingDirectory = Path.GetDirectoryName(rec.ExePath) ?? "",
                UseShellExecute = true
            };
            System.Diagnostics.Process.Start(psi);
            return true;
        }
        catch { return false; }
    }
}
