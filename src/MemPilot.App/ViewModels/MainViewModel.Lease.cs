using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

public partial class MainViewModel
{
    private readonly NativeMemoryCleanerService _memCleanerForLease = new();

    /// <summary>重新生成租约令牌（设置页按钮）。</summary>
    public void RegenerateLeaseToken()
    {
        _leaseToken = LeaseTokenStore.Regenerate(ConfigStore.DataDirectory);
        OnPropertyChanged(nameof(LeaseToken));
    }

    /// <summary>租约 API 开关变更/端口变更后重启监听（设置保存时调用）。绝不抛异常。</summary>
    public void RestartLeaseApi()
    {
        try
        {
            LeaseApi.Stop();
            if (!ConfigStore.Config.LeaseApiEnabled)
            {
                LeaseApiStatus = UiStrings.Get("Lease_StatusOff");
                return;
            }
            // v0.70.0：构造时关闭 API 不建令牌；首次启用/重启监听时按需生成。
            if (string.IsNullOrEmpty(_leaseToken))
            {
                _leaseToken = LeaseTokenStore.LoadOrCreate(ConfigStore.DataDirectory);
                OnPropertyChanged(nameof(LeaseToken));
            }
            if (LeaseApi.Start())
                LeaseApiStatus = UiStrings.F("Lease_StatusListening", LeaseApi.BoundPort);
            else
                LeaseApiStatus = UiStrings.F("Lease_StatusNotStartedBody", LeaseApi.LastError);
        }
        catch (Exception ex)
        {
            // 兜底：这个方法会被 async void Loaded 与设置保存调用，任何异常都不能外泄。
            LeaseApiStatus = UiStrings.Get("Lease_StatusNotStarted") + ex.Message;
            try { Diag.Record("lease:start", ex); } catch { }
        }
    }

    // ================= v0.99.0：三域/多维准入/服务租约/影子租约接线 =================

    /// <summary>宿主 GPU 快照 → 准入输入（探测不可用/用量不可读时返回 null/未知，准入 fail-closed）。</summary>
    private IReadOnlyList<LeaseGpuDevice>? SnapshotGpuDevices()
    {
        try
        {
            var adapters = new GpuInfoService().GetAdapters(_lastGpuMem);
            if (adapters == null || adapters.Count == 0) return null;
            var list = new List<LeaseGpuDevice>(adapters.Count);
            for (int i = 0; i < adapters.Count; i++)
            {
                var a = adapters[i];
                long? used = a.DedicatedVideoMemoryBytes > 0
                             && (a.UsedVideoMemoryBytes > 0 || !string.IsNullOrEmpty(a.UsageSource))
                    ? Math.Max(0, a.UsedVideoMemoryBytes)
                    : null;
                list.Add(new LeaseGpuDevice(i, a.Name ?? "", Math.Max(0, a.DedicatedVideoMemoryBytes), used));
            }
            return list;
        }
        catch (Exception ex)
        {
            try { Diag.Record("lease:gpu-probe", ex); } catch { }
            return null;
        }
    }

    /// <summary>服务租约根进程存活判定（PID + 启动时间 ±2s 防复用）。</summary>
    private static bool IsProcessAlive(int pid, DateTime? startTimeUtc)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            if (p.HasExited) return false;
            if (startTimeUtc is { } st)
            {
                try
                {
                    if (Math.Abs((p.StartTime.ToUniversalTime() - st.ToUniversalTime()).TotalSeconds) > 2)
                        return false;
                }
                catch { /* 无法读取启动时间时不据此判死 */ }
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>租约优先级解析（v0.99.0）：显式 priority 时不覆盖；否则按项目/应用规则/外部清单回落。</summary>
    private int? ResolveLeasePriority(LeaseRequest req)
    {
        try
        {
            var rules = Policies.Rules();
            int? externalPriority = null;
            if (!string.IsNullOrWhiteSpace(req.Project))
                externalPriority = _externalProjectStore.FindById(req.Project)?.Priority;
            string? requesterName = null, requesterPath = null;
            if (req.RequesterPid > 0)
            {
                var proc = _lastProcs.FirstOrDefault(p => p.Pid == req.RequesterPid);
                if (proc != null)
                {
                    requesterName = proc.Name;
                    requesterPath = proc.ExecutablePath;
                }
            }
            return LeasePriorityPolicy.ResolveRequestPriority(req, rules, externalPriority,
                requesterName, requesterPath);
        }
        catch (Exception ex)
        {
            try { Diag.Record("lease:priority-resolve", ex); } catch { }
            return null;
        }
    }

    /// <summary>进程有效优先级解析委托（供 TrimSelection / LeaseHardPlanner 候选排序）。</summary>
    private Func<ProcessInfo, int>? LeaseProcessPriorityResolver()
    {
        try { return LeasePriorityPolicy.Resolver(Policies.Rules(), ProjectByPidMap()); }
        catch { return null; }
    }

    /// <summary>项目资源账本（v0.61.0）：归组 + 声明/实测资源 + 用户偏好。</summary>
    public ProjectCatalogService ProjectCatalog { get; }

    private string _projectListSummary = "";
    /// <summary>项目摘要（v0.61.0，设置页展示；只读观测，不承诺分配 GPU/CPU）。</summary>
    public string ProjectListSummary
    {
        get => _projectListSummary;
        private set { _projectListSummary = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 用最新快照重建项目账本（v0.61.0）。纯内存聚合，不写盘；
    /// 声明来源是活跃租约，归组依据交给 ProgramCatalog 的安装目录索引。
    /// </summary>
    private void RefreshProjectCatalog()
    {
        try
        {
            // v0.69.0（A03）：按稳定项目标识 + 根进程身份传递归属；无根声明不绑定同名进程。
            var declarations = LeaseManager.List(DateTime.UtcNow)
                .Select(l => new LeaseDeclaration(
                    l.Project ?? l.Requester, l.RequesterPid, l.TargetAvailableGb,
                    l.Priority, l.Id, l.RequesterStartTime))
                .ToList();
            Func<string?, InstalledProgram?>? find = null;
            if (ProgramCatalog != null) find = ProgramCatalog.FindByPath;
            var projects = ProjectCatalog.Observe(_lastProcs, null, find, _lastGpuMem, DateTime.UtcNow,
                declarations);

            var lines = projects.Take(10).Select(p =>
            {
                var mem = (p.ObservedMemoryBytes ?? 0) / 1073741824.0;
                var gpu = p.ObservedGpuBytes is { } g ? $" · GPU {g / 1073741824.0:F1} GB" : "";
                var cpu = p.ObservedCpuPct is { } c ? $" · CPU {c:F0}%" : "";
                // 请求优先级与用户偏好分开显示（同项目多请求逐条列出，不覆盖偏好）。
                var pri = p.PriorityRequests.Count > 0
                    ? "请求 " + string.Join("/", p.PriorityRequests.Select(r => $"P{r.Priority}"))
                    : $"P{p.Priority}";
                if (p.PreferencePriority is { } pref) pri += $" · 项目偏好 P{pref}";
                return $"{p.Name} · {pri} · {p.ProcessCount} proc · {mem:F1} GB{gpu}{cpu} · {p.Source}";
            });
            var summary = string.Join("\n", lines);
            // 只在变化时推 UI：这个函数每 tick 都会跑，无变化的重绑是纯噪音。
            if (summary != ProjectListSummary) SetUi(() => ProjectListSummary = summary);
        }
        catch (Exception ex) { Diag.Record("project:observe", ex); }
    }

    private string _leaseListSummary = "";
    /// <summary>活跃租约摘要（v0.60.0，多租约；设置页展示，每行一个租约）。</summary>
    public string LeaseListSummary
    {
        get => _leaseListSummary;
        private set { _leaseListSummary = value; OnPropertyChanged(); }
    }

    /// <summary>刷新活跃租约摘要。整体替换字符串，不做逐项集合事件。</summary>
    private void RefreshLeaseList()
    {
        var leases = LeaseManager.List(DateTime.UtcNow);
        LeaseListSummary = string.Join("\n", leases.Select(l =>
            $"{(string.IsNullOrEmpty(l.Project) ? l.Requester : l.Project)} · P{l.Priority} · " +
            $"{l.AchievedAvailableGb:F1}/{l.TargetAvailableGb:F1} GB · " +
            $"{l.ExpiresUtc.ToLocalTime():HH:mm} · {l.Suspended.Count} suspended"));
    }

    private string _leaseApiStatus = UiStrings.Get("Lease_StatusDisabled");
    /// <summary>租约 API 的运行状态（设置页显示；失败时是红字原因，不是静默）。</summary>
    public string LeaseApiStatus
    {
        get => _leaseApiStatus;
        private set { _leaseApiStatus = value; OnPropertyChanged(); }
    }

    private readonly Dictionary<string, DateTime> _planLogTimes = new();

    /// <summary>
    /// 生效的排除集（v0.23.0）= 内置默认（挂起即断网：代理/VPN 内核）+ 调用方 denyNames。
    /// 默认名单总是生效——它防的是"挂起后连 agent 自己的 API 调用都断了"这类事故。
    /// </summary>
    private static HashSet<string> DenySet(LeaseRequest req)
        => LeaseHardPlanner.MergeDenyNames(req.DenyNames);

    /// <summary>
    /// 零动作预演（v0.23.0，POST /api/plan）。只读 _lastProcs + 实时内存、只跑纯函数，
    /// **绝不调用 Cleanup/ProcessService 的处置原语**——plan 一旦能动作就不叫预演了。
    /// </summary>
    private LeasePlan BuildLeasePlan(LeaseRequest req, LeasePolicy policy)
    {
        var mem = ProcessService.GetSystemMemory();
        double currentGb = mem.AvailablePhysicalBytes / 1073741824.0;
        var procs = _lastProcs;                        // 不拷贝：plan 只读
        var audio = new HashSet<int>(procs.Where(p => p.AudioActive).Select(p => p.Pid));
        // v0.68.0：排除 = 全部有效租约申请方 + 本次请求（保护是并集，不是首项）。
        var excluded = LeaseExcludedSubtree(procs, req.RequesterPid);
        double age = _lastProcsUtc == DateTime.MinValue
            ? -1
            : (DateTime.UtcNow - _lastProcsUtc).TotalSeconds;

        var plan = LeasePlanner.Build(procs, Engine.LastForegroundPid, audio, DateTime.Now,
            req.TargetAvailableGb, policy, currentGb, age, excluded, req.DenyNames,
                // 前两次枚举的 CPU/IO 差值没有基线，会虚高成"忙" → 候选集为空
                samplingWarm: _enumerationCount >= 2,
                // v0.57.0：与真实执行（ExecuteLeaseRelief）同口径，否则 wouldSuspend 会撒谎。
                gameActive: TrimSelection.IsGameActive(procs, Engine.LastForegroundPid, Engine.LastGpuPercent),
                aiActive: TrimSelection.IsAiActive(procs, Engine.LastGpuPercent),
                lastPostTrimBytes: name => Cleanup.TrimFeedback.LastPostTrimBytes(name),
                todayActiveNames: Behaviors.TodayActiveNames(),
                minAgeSeconds: ConfigStore.Config.MinProcessAgeSeconds,
                whitelist: ConfigStore.Config.Whitelist,
                activeLeases: LeaseManager.List(DateTime.UtcNow),
                extraRequesterPid: req.RequesterPid,
                extraRequesterStartTime: req.RequesterStartTime,
                priorityOf: LeaseProcessPriorityResolver(),
                pressureRules: Policies.Rules(),
                projectByPid: ProjectByPidMap());

        LogLeasePlanOnce(req, plan);
        return plan;
    }

    /// <summary>
    /// 同一 (requester, 目标, 策略) 30 秒内只记一条。agent 可能每次工具调用前都 plan 一次，
    /// 不去重会把决策日志刷成 plan 流水账——plan 是预演不是处置，不该挤掉真实处置记录。
    /// 注意 "LeasePlan" **不在** DecisionLog.ImportantKinds 里：它有总量上限、但没有配额保护，
    /// 这样 800 条重要配额仍然只留给"真的发生了什么"。
    /// </summary>
    private void LogLeasePlanOnce(LeaseRequest req, LeasePlan plan)
    {
        var key = $"{req.Requester}|{req.TargetAvailableGb:F1}|{plan.Policy}";
        lock (_planLogTimes)
        {
            var nowUtc = DateTime.UtcNow;
            if (_planLogTimes.TryGetValue(key, out var last) && (nowUtc - last).TotalSeconds < 30) return;
            if (_planLogTimes.Count > 64) _planLogTimes.Clear();
            _planLogTimes[key] = nowUtc;
        }
        Decisions.Log(new DecisionEntry
        {
            Kind = "LeasePlan",
            Target = req.Requester ?? "",
            Decision = plan.Feasible ? "可行" : "缺口",
            Code = plan.Feasible ? "lease.plan_feasible" : "lease.plan_shortfall",
            Args = new[] { req.TargetAvailableGb.ToString("F1"), plan.Policy.ToString(),
                           plan.CurrentAvailableGb.ToString("F1"), plan.ProjectedAvailableGb.ToString("F1"),
                           plan.ProjectionBasis ?? "", plan.WouldSuspend.Count.ToString(),
                           plan.Excluded.Total.ToString() },
            Reason = $"预演 {req.TargetAvailableGb:F1} GB（{plan.Policy}）：当前 {plan.CurrentAvailableGb:F1}，" +
                     $"预计 {plan.ProjectedAvailableGb:F1}（{plan.ProjectionBasis}），" +
                     $"将挂起 {plan.WouldSuspend.Count} 个；安全边界排除 {plan.Excluded.Total} 个"
        });
    }

    // ---- 为 AI 任务自动预留（v0.25.0，v0.27.0 改为进程内）----

    private AutoLeaseCoordinator _autoLease = null!;

    /// <summary>
    /// AI 会话开始 → 申请软租约；结束 → 归还。
    ///
    /// v0.27.0 不再走本机 HTTP：旧实现要求「租约 API + 自动预留」两个开关同时打开，
    /// 只开自动预留会静默无效（死开关），而且会话在 HTTP 返回前结束会留下 12h 游离租约。
    /// 现在直接复用同一个 LeaseManager 与**腾挪执行器**，竞态由 AutoLeaseCoordinator 处理。
    ///
    /// 为什么只做 **soft**：hard 会挂起进程，而"自动挂起"离"只观察不处置"的原则太远。
    /// soft 只清备用列表 + 压缩空闲后台，完全可逆、不改任何进程状态。
    ///
    /// 为什么 TTL 12 小时且不续期：实测最长 AI 会话 212 分钟，12h 足够；自动续期只会
    /// 多一条要维护的路径（租约有 RenewCount 可查，真不够再加）。
    ///
    /// v0.60.0 多租约后自动预留不再被手动申请挤掉：它以固定低优先级（20）与手动租约共存，
    /// 只在"另一个腾挪正在执行"时跳过（relief 串行）。
    /// </summary>
    private AutoLeaseOutcome? HandleAutoLeaseForAi(bool started)
    {
        var cfg = ConfigStore.Config;
        if (!started)
            return _autoLease.SessionEnded(cfg.AutoLeaseForAiEnabled ? "AI 会话结束" : "自动预留已关闭");

        if (!cfg.AutoLeaseForAiEnabled) return null;

        _autoLease.SessionStarted();
        double gb = Math.Clamp(cfg.AutoLeaseForAiGb, 1, 64);
        var req = new LeaseRequest
        {
            TargetAvailableGb = gb,
            TtlSeconds = 12 * 3600,
            Policy = "soft",
            Requester = "auto:ai-session",
            // v0.60.0：自动预留固定低优先级、可让位，与手动租约共存。
            Priority = 20,
            Project = "auto:ai-session",
            Preemptible = true
        };
        _ = Task.Run(() =>
        {
            var outcome = _autoLease.Acquire(req);
            SetUi(() => LogAutoLeaseOutcome(outcome, gb));
        });
        return null;
    }

    /// <summary>自动预留结果 → 决策日志。成功/跳过/取消/失败各一条，绝不静默。</summary>
    private void LogAutoLeaseOutcome(AutoLeaseOutcome outcome, double gb)
    {
        var decision = outcome.Kind switch
        {
            AutoLeaseOutcomeKind.Acquired => "开始",
            AutoLeaseOutcomeKind.Skipped => "跳过",
            AutoLeaseOutcomeKind.Cancelled => "取消",
            AutoLeaseOutcomeKind.Failed => "失败",
            _ => "跳过"
        };
        var code = outcome.Kind switch
        {
            AutoLeaseOutcomeKind.Acquired => "lease.auto_acquired",
            AutoLeaseOutcomeKind.Skipped => "lease.auto_skipped",
            AutoLeaseOutcomeKind.Cancelled => "lease.auto_cancelled",
            AutoLeaseOutcomeKind.Failed => "lease.auto_failed",
            _ => "lease.auto_skipped"
        };
        Decisions.Log(new DecisionEntry
        {
            Kind = "Lease", Target = "AI 自动预留", Decision = decision, Code = code,
            Args = new[] { gb.ToString("0.#"), outcome.LeaseId ?? "" },
            Reason = outcome.Kind == AutoLeaseOutcomeKind.Acquired
                ? $"检测到 AI 任务，进程内自动预留 {gb:0.#} GB（soft，12h）；{outcome.Detail}；租约 {outcome.LeaseId}"
                : $"自动预留未生效：{outcome.Detail}"
        });
    }

    /// <summary>
    /// 生效的排除集与预算解析（v0.23.0 / v0.93.0）。
    /// 预算是宿主侧解析：项目规则（policies.json 的 project 规则 BudgetMb）优先于外部清单
    /// memoryBudgetMb；应用预算按 requesterPid 的映像匹配 path/directory/name 策略规则。
    /// 解析器故障不阻断租约（返回空作用域 = 无预算）。
    /// </summary>
    private IReadOnlyList<LeaseBudgetScope> ResolveLeaseBudgets(LeaseRequest req)
    {
        try
        {
            var rules = Policies.Rules();
            double? externalBudgetMb = null;
            if (!string.IsNullOrWhiteSpace(req.Project))
            {
                var spec = _externalProjectStore.FindById(req.Project);
                externalBudgetMb = spec?.MemoryBudgetMb;
            }
            string? requesterName = null, requesterPath = null;
            if (req.RequesterPid > 0)
            {
                var proc = _lastProcs.FirstOrDefault(p => p.Pid == req.RequesterPid);
                if (proc != null)
                {
                    requesterName = proc.Name;
                    requesterPath = proc.ExecutablePath;
                }
            }
            return LeaseBudgetPolicy.ResolveScopes(req.Project, rules, externalBudgetMb,
                requesterName, requesterPath);
        }
        catch (Exception ex)
        {
            try { Diag.Record("lease:budget-resolve", ex); } catch { }
            return Array.Empty<LeaseBudgetScope>();
        }
    }

    private (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended) ExecuteLeaseRelief(
        LeaseRequest req, LeasePolicy policy)
    {
        var suspendedAttempt = new List<LeaseSuspendedProcess>();
        try
        {
            return ExecuteLeaseReliefCore(req, policy, suspendedAttempt);
        }
        catch (Exception ex)
        {
            // v0.93.0：未预期异常不得让已挂起进程随异常丢失——先同步回滚，再返回失败结果
            // （Action=failed → 服务端 FailReservation 记账本并返回 500 relief_failed + 回滚计数）。
            try { Diag.Record("lease:relief", ex); } catch { }
            var rollback = RollbackSuspended(suspendedAttempt);
            double gb = 0;
            try { gb = ProcessService.GetSystemMemory().AvailablePhysicalBytes / 1073741824.0; } catch { }
            var text = "腾挪失败：" + ex.Message
                       + (suspendedAttempt.Count > 0
                           ? $"（回滚恢复 {rollback.Restored}，失败 {rollback.Failed}）" : "");
            return (new LeaseReliefResult(gb, gb, text,
                    Failed: rollback.Failed,
                    Action: "failed", Error: ex.Message,
                    RollbackRestored: rollback.Restored, RollbackFailed: rollback.Failed),
                rollback.Unresolved);
        }
    }

    private sealed record ReliefRollback(int Restored, int Failed, List<LeaseSuspendedProcess> Unresolved);

    /// <summary>同步回滚本次腾挪已挂起的进程（v0.93.0）；返回已恢复/失败计数与仍未解决列表。</summary>
    private ReliefRollback RollbackSuspended(List<LeaseSuspendedProcess> suspended)
    {
        if (suspended.Count == 0) return new ReliefRollback(0, 0, new List<LeaseSuspendedProcess>());
        var temp = new LeaseInfo { Id = "relief-rollback", State = "failed", Suspended = suspended };
        try { RestoreLeaseSuspended(temp); }
        catch (Exception ex) { try { Diag.Record("lease:rollback", ex); } catch { } }
        int restored = 0, failed = 0;
        var unresolved = new List<LeaseSuspendedProcess>();
        foreach (var s in suspended)
        {
            switch (LeaseVerification.OutcomeOf(s))
            {
                case "restored":
                case "exited": restored++; break;
                default: failed++; unresolved.Add(s); break;
            }
        }
        return new ReliefRollback(restored, failed, unresolved);
    }

    private (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended) ExecuteLeaseReliefCore(
        LeaseRequest req, LeasePolicy policy, List<LeaseSuspendedProcess> suspended)
    {
        // v0.24.1：腾挪一开始就把申请方告诉引擎。reserving 阶段（占位后、完成前）也可能撞上
        // FloorTrim，而 FloorTrim 是独立路径、不读租约账本。
        // v0.68.0：并集写入；v0.69.0：按快照身份校验后的并集写入，并在租约响应里输出匿名保护依据。
        var protectionSnap = ComputeLeaseProtection(_lastProcs, req.RequesterPid, req.RequesterStartTime);
        Engine.LeaseRequesterPids = protectionSnap.Roots;
        Engine.LeaseProtectedPids = protectionSnap.Pids;

        // v0.69.0（A03）：无法确认根身份 / 快照过旧 / 无根自动会话 → 只观察，不执行任何腾挪。
        var gate = LeaseActionGate.Evaluate(req, _lastProcsUtc, DateTime.UtcNow, _lastProcs);
        if (gate.ObserveOnly)
        {
            var memNow = ProcessService.GetSystemMemory();
            double gbNow = memNow.AvailablePhysicalBytes / 1073741824.0;
            Decisions.Log(new DecisionEntry
            {
                Kind = "Lease", Target = req.Requester ?? "",
                Decision = "仅观察", Code = "lease.observed_only",
                Args = new[] { gate.Reason, gbNow.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) },
                Reason = $"租约 {req.Requester} 仅观察（{gate.Reason}）：未执行清理/压缩/挂起"
            });
            return (new LeaseReliefResult(gbNow, gbNow, $"仅观察（{gate.Reason}）：未执行清理/压缩/挂起",
                    Protection: protectionSnap.Basis,
                    Action: "observe-only", ObserveReason: gate.Reason),
                new List<LeaseSuspendedProcess>());
        }

        var before = ProcessService.GetSystemMemory();
        var audio = new HashSet<int>(_lastProcs.Where(p => p.AudioActive).Select(p => p.Pid));
        var fg = Engine.LastForegroundPid;

        // 一级：清低优先级备用列表（零风险）。
        // v0.10.0：检查权限与返回值——非提权时 NtSetSystemInformation 会失败，
        // 若不检查就会在租约响应里宣称"已清备用列表"而实际什么也没做。
        string purgeNote;
        bool purgeOk = false;
        if (!_memCleanerForLease.IsAdmin())
        {
            purgeNote = UiStrings.Get("Lease_SkipPurgeNoAdmin");
        }
        else
        {
            var purge = _memCleanerForLease.CleanAreas(new List<MemoryArea> { MemoryArea.StandbyListLowPriority });
            purgeOk = purge.TryGetValue(MemoryArea.StandbyListLowPriority, out var pr) && pr.success;
            purgeNote = purgeOk ? UiStrings.Get("Lease_Purged")
                : UiStrings.F("Lease_PurgeFailed", pr.message ?? UiStrings.Get("Common_Unknown"));
        }

        // v0.23.0 硬不变式：调用方自身及其子树永不处置。
        // agent 的 worker 往往"无窗口 + 空闲"，恰好是硬租约的候选画像——
        // 不排除就会把自己挂起，然后一直等一个永远不会返回的任务。
        // v0.68.0：同时排除其他并存租约的申请方子树（并集）。
        var excluded = LeaseExcludedSubtree(_lastProcs, req.RequesterPid, req.RequesterStartTime);
        int excludedHits = excluded == null ? 0 : _lastProcs.Count(p => excluded.Contains(p.Pid));
        var deny = DenySet(req);

        // 二级：安全子集压缩
        // v0.31.0：补传游戏态与生长迟滞（此前 BuildSafeTrimSet 的上下文里两者都没传，
        // 租约腾挪在游戏运行时照压、且反复压没涨回来的进程）。
        bool leaseGameActive = TrimSelection.IsGameActive(_lastProcs, fg, Engine.LastGpuPercent);
        var safe = TrimSelection.BuildSafeTrimSet(_lastProcs, fg, audio, excluded,
            Cleanup.TrimFeedback.RatioOf, leaseGameActive,
            name => Cleanup.TrimFeedback.LastPostTrimBytes(name),
            aiActive: TrimSelection.IsAiActive(_lastProcs, Engine.LastGpuPercent),
            todayActiveNames: Behaviors.TodayActiveNames(),   // v0.40.2
            configuredMinAgeSeconds: ConfigStore.Config.MinProcessAgeSeconds,
            whitelist: ConfigStore.Config.Whitelist,
            priorityOf: LeaseProcessPriorityResolver());
        int safeBefore = safe.Count;
        safe.RemoveAll(p => !string.IsNullOrEmpty(p.Name) && deny.Contains(p.Name));
        int deniedCount = safeBefore - safe.Count;

        var trim = Cleanup.TrimWorkingSets(safe);
        var detail = UiStrings.F("Lease_TrimDetail", purgeNote, trim.Trimmed, _lastProcs.Count - safe.Count);
        if (excluded != null)
            detail += UiStrings.F("Lease_RequesterExcluded", excludedHits);
        if (deniedCount > 0)
            detail += UiStrings.F("Lease_DeniedDetail", deniedCount);

        int suspendCandidates = 0, suspendFailed = 0;
        long suspendBytes = 0;
        if (policy == LeasePolicy.Hard)
        {
            // 三级：还不够目标额度就挂起安全子集里"足够闲"的进程（可恢复，归还时逐个恢复）
            double availGb = ProcessService.GetSystemMemory().AvailablePhysicalBytes / 1073741824.0;
            double needGb = req.TargetAvailableGb - availGb;
            if (needGb > 0)
            {
                long needBytes = (long)(needGb * 1073741824.0);
                // v0.68.0（Q03）：预演与执行共用同一份资格上下文（游戏/AI/今日活跃/最小年龄/迟滞）。
                bool aiActiveNow = TrimSelection.IsAiActive(_lastProcs, Engine.LastGpuPercent);
                var todayActive = Behaviors.TodayActiveNames();
                Func<string, long> postTrim = name => Cleanup.TrimFeedback.LastPostTrimBytes(name);
                var candidates = LeaseHardPlanner.PickSuspendCandidates(_lastProcs, fg, audio, DateTime.Now, excluded, deny,
                    gameActive: leaseGameActive,
                    aiActive: aiActiveNow,
                    lastPostTrimBytes: postTrim,
                    todayActiveNames: todayActive,
                    minAgeSeconds: ConfigStore.Config.MinProcessAgeSeconds,
                    whitelist: ConfigStore.Config.Whitelist,
                    priorityOf: LeaseProcessPriorityResolver(),
                    pressureRules: Policies.Rules(),
                    projectByPid: ProjectByPidMap());
                var picked = LeaseHardPlanner.TakeForShortfall(candidates, needBytes);
                suspendCandidates = candidates.Count;
                // v0.31.0：租约挂起必须过网关，且必须排除调用方子树（硬不变式）。
                // v0.68.0：网关上下文补 AI/今日活跃/生长迟滞——与候选选择同一口径。
                var leaseGuard = new DisposalContext
                {
                    ForegroundPid = fg,
                    AudioPids = audio,
                    Whitelist = ConfigStore.Config.Whitelist,
                    LeaseExcludedPids = excluded,
                    GameActive = leaseGameActive,
                    AiActive = aiActiveNow,
                    TodayActiveNames = todayActive,
                    LastPostTrimBytes = p => postTrim(p.Name),
                    MinAgeSeconds = ConfigStore.Config.MinProcessAgeSeconds,
                    Now = DateTime.Now,
                };
                int ok = 0;
                foreach (var p in picked)
                {
                    try
                    {
                        var sr = Cleanup.Execute(p, CleanupActionLevel.L2Suspend, 0, leaseGuard,
                            suspendReason: "租约挂起");
                        if (!sr.Success) continue;
                        suspended.Add(new LeaseSuspendedProcess
                        {
                            Pid = p.Pid, StartTime = p.StartTime, Name = p.Name,
                            PrivateBytes = p.Memory.PrivateBytes
                        });
                        ok++;
                    }
                    catch (Exception ex) { Diag.Record("lease:suspend", ex); }
                }
                suspendFailed = Math.Max(0, picked.Count - ok);
                suspendBytes = suspended.Sum(s => s.PrivateBytes);
                detail += UiStrings.F("Lease_SuspendDetail", ok);
            }
        }

        var after = ProcessService.GetSystemMemory();
        detail = UiStrings.F("Lease_AvailableDetail", detail,
            before.AvailablePhysicalBytes / 1073741824.0,
            after.AvailablePhysicalBytes / 1073741824.0);
        return (new LeaseReliefResult(
            before.AvailablePhysicalBytes / 1073741824.0,
            after.AvailablePhysicalBytes / 1073741824.0,
            detail,
            Purged: purgeOk ? 1 : 0,
            PurgeOk: purgeOk,
            Trimmed: trim.Trimmed,
            Excluded: excludedHits,
            Denied: deniedCount,
            Suspended: suspended.Count,
            Failed: trim.Failed,
            Skipped: trim.Skipped,
            ReadFailed: trim.ReadFailed,
            Protection: protectionSnap.Basis,
            Action: "full",
            TrimAttempted: trim.Attempted,
            TrimFreedBytes: trim.FreedBytes,
            TrimSignedFreedBytes: trim.SignedFreedBytes,
            SuspendCandidates: suspendCandidates,
            SuspendFailed: suspendFailed,
            SuspendBytes: suspendBytes), suspended);
    }

    /// <summary>
    /// 启动 30 秒后恢复"租约孤儿"（v0.24.0；v0.42.0 改为按恢复义务分流）。
    ///
    /// 为什么需要：租约账本（<see cref="LeaseManager"/> 的当前租约）只在内存，而挂起记录
    /// 落盘在 suspended.json。MemPilot 在租约期间崩溃或重启时账本丢了、RestoreHook 也没了，
    /// 那批进程被标成"租约挂起"却永远没人恢复——用户只能自己发现再手动恢复。
    ///
    /// ## v0.42.0：不再按 reason 精确匹配
    /// 旧实现 <c>ResumeOrphans("租约挂起")</c> 用字符串相等，导致 2026-11-26 那批
    /// Reason 为「手动挂起」的 8 个进程永远进不了自动恢复（见
    /// <see cref="CleanupEngine.ResumeOrphansOnStartup"/> 的说明）。
    /// 现在按"有没有人负责叫醒它"分流：有义务的恢复，无义务的留证据。
    ///
    /// 为什么延迟 30 秒：崩溃后原任务可能还在跑（它也吃内存），立刻唤醒 8 个进程会去抢。
    /// 30 秒够系统稳定，又不至于让用户盯着"已挂起"页困惑太久。
    /// </summary>
    private void ScheduleOrphanLeaseResume()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30));
                var (restored, failed, orphaned) = Cleanup.ResumeOrphansOnStartup();
                if (restored + failed + orphaned == 0) return;      // 没有孤儿，安静退出
                Decisions.Log(new DecisionEntry
                {
                    Kind = "Lease",
                    Target = "孤儿恢复",
                    Decision = "恢复",
                    Code = "lease.orphan_resume",
                    Args = new[] { restored.ToString(), failed.ToString(), orphaned.ToString() },
                    Reason = $"上次运行遗留挂起：有恢复义务的 {restored + failed} 个（成功 {restored}，失败 {failed}），"
                           + $"无义务的 {orphaned} 个已保留待你手动处理"
                });
                SetUi(() => SetActionStatus(UiStrings.F("Lease_OrphanRestored", restored, failed)));
            }
            catch (Exception ex) { Diag.Record("lease:orphan-resume", ex); }
        });
    }
}
