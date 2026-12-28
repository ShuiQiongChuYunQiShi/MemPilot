using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using MemPilot.Helpers;
using MemPilot.Localization;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>
/// 「租约」页（v0.92.0 队列；v0.93.0 master-detail 详情与证据视图）：
/// 活跃/占位租约、服务端排队队列、租约账本（终态租约 + 排队终态）与右侧验证链详情；
/// 只读观测 + 取消选中排队 + 导出租约账本；不提供释放/续期/处置入口（释放/续期仍走 API/CLI）。
/// </summary>
public partial class MainViewModel
{
    private bool _refreshingLeases;

    public ObservableCollection<LeaseActiveRow> LeaseActiveRows { get; private set; } = new();
    public ObservableCollection<LeaseQueueRow> LeaseQueueRows { get; private set; } = new();
    public ObservableCollection<LeaseLedgerRow> LeaseLedgerRows { get; private set; } = new();
    public ObservableCollection<LeaseSuspendedRow> LeaseDetailSuspendedRows { get; private set; } = new();
    /// <summary>v0.94.0：事件时间线（最近 50 条，新→旧）。</summary>
    public ObservableCollection<LeaseEventRow> LeaseEventRows { get; private set; } = new();

    public bool HasNoLeaseActiveRows => LeaseActiveRows.Count == 0;
    public bool HasNoLeaseQueueRows => LeaseQueueRows.Count == 0;
    public bool HasNoLeaseLedgerRows => LeaseLedgerRows.Count == 0;
    public bool HasNoLeaseEventRows => LeaseEventRows.Count == 0;
    public bool HasNoLeaseDetailSuspended => LeaseDetailSuspendedRows.Count == 0;
    public bool HasLeaseDetailSuspended => LeaseDetailSuspendedRows.Count > 0;

    private string _leaseEventSummary = "";
    public string LeaseEventSummary
    {
        get => _leaseEventSummary;
        private set { if (_leaseEventSummary == value) return; _leaseEventSummary = value; OnPropertyChanged(); }
    }

    private string _leasePageSummary = "";
    public string LeasePageSummary
    {
        get => _leasePageSummary;
        private set { if (_leasePageSummary == value) return; _leasePageSummary = value; OnPropertyChanged(); }
    }

    private string _leaseHolderText = "";
    public string LeaseHolderText
    {
        get => _leaseHolderText;
        private set { if (_leaseHolderText == value) return; _leaseHolderText = value; OnPropertyChanged(); }
    }

    private string _leaseYieldText = "";
    public string LeaseYieldText
    {
        get => _leaseYieldText;
        private set { if (_leaseYieldText == value) return; _leaseYieldText = value; OnPropertyChanged(); }
    }

    private LeaseQueueRow? _selectedLeaseQueue;
    private string? _selectedLeaseQueueId;
    public LeaseQueueRow? SelectedLeaseQueue
    {
        get => _selectedLeaseQueue;
        set
        {
            // ItemsSource 整体替换时 WPF DataGrid 会回推 null；按 Id 的选中状态由
            // RebuildLeasesPage 维护，这里忽略这种"伪取消选中"。
            if (value == null && _selectedLeaseQueue != null) return;
            if (ReferenceEquals(_selectedLeaseQueue, value)) return;
            _selectedLeaseQueue = value;
            _selectedLeaseQueueId = value?.Id;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedLeaseQueue));
        }
    }
    public bool HasSelectedLeaseQueue => _selectedLeaseQueue != null;

    private LeaseActiveRow? _selectedLeaseActive;
    private string? _selectedLeaseActiveId;
    public LeaseActiveRow? SelectedLeaseActive
    {
        get => _selectedLeaseActive;
        set
        {
            if (value == null && (_selectedLeaseActive != null || _selectedLeaseActiveId != null)) return;
            if (ReferenceEquals(_selectedLeaseActive, value)) return;
            _selectedLeaseActive = value;
            _selectedLeaseActiveId = value?.Id;
            if (value != null)
            {
                _selectedLeaseLedger = null;
                _selectedLeaseLedgerId = null;
                OnPropertyChanged(nameof(SelectedLeaseLedger));
                OnPropertyChanged(nameof(HasSelectedLeaseLedger));
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedLeaseActive));
            RebuildLeaseDetail();
        }
    }
    public bool HasSelectedLeaseActive => _selectedLeaseActive != null;

    private LeaseLedgerRow? _selectedLeaseLedger;
    private string? _selectedLeaseLedgerId;
    public LeaseLedgerRow? SelectedLeaseLedger
    {
        get => _selectedLeaseLedger;
        set
        {
            if (value == null && (_selectedLeaseLedger != null || _selectedLeaseLedgerId != null)) return;
            if (ReferenceEquals(_selectedLeaseLedger, value)) return;
            _selectedLeaseLedger = value;
            _selectedLeaseLedgerId = value?.Id;
            if (value != null)
            {
                _selectedLeaseActive = null;
                _selectedLeaseActiveId = null;
                OnPropertyChanged(nameof(SelectedLeaseActive));
                OnPropertyChanged(nameof(HasSelectedLeaseActive));
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedLeaseLedger));
            RebuildLeaseDetail();
        }
    }
    public bool HasSelectedLeaseLedger => _selectedLeaseLedger != null;

    // ---- 详情与证据面板（v0.93.0）----
    private bool _hasLeaseDetail;
    public bool HasLeaseDetail
    {
        get => _hasLeaseDetail;
        private set
        {
            if (_hasLeaseDetail == value) return;
            _hasLeaseDetail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoLeaseDetail));
        }
    }
    public bool HasNoLeaseDetail => !_hasLeaseDetail;

    private string _leaseDetailTitle = "", _leaseDetailMeta = "", _leaseDetailVerdict = "";
    private string _leaseDetailPlanText = "", _leaseDetailAcquireText = "", _leaseDetailReliefText = "";
    private string _leaseDetailReleaseText = "", _leaseDetailBudgetText = "", _leaseDetailRestoreText = "";
    private string _leaseDetailEventsText = "";
    public string LeaseDetailTitle { get => _leaseDetailTitle; private set => SetLeaseDetailProp(ref _leaseDetailTitle, value, nameof(LeaseDetailTitle)); }
    public string LeaseDetailMeta { get => _leaseDetailMeta; private set => SetLeaseDetailProp(ref _leaseDetailMeta, value, nameof(LeaseDetailMeta)); }
    public string LeaseDetailVerdict { get => _leaseDetailVerdict; private set => SetLeaseDetailProp(ref _leaseDetailVerdict, value, nameof(LeaseDetailVerdict)); }
    public string LeaseDetailPlanText { get => _leaseDetailPlanText; private set => SetLeaseDetailProp(ref _leaseDetailPlanText, value, nameof(LeaseDetailPlanText)); }
    public string LeaseDetailAcquireText { get => _leaseDetailAcquireText; private set => SetLeaseDetailProp(ref _leaseDetailAcquireText, value, nameof(LeaseDetailAcquireText)); }
    public string LeaseDetailReliefText { get => _leaseDetailReliefText; private set => SetLeaseDetailProp(ref _leaseDetailReliefText, value, nameof(LeaseDetailReliefText)); }
    public string LeaseDetailReleaseText { get => _leaseDetailReleaseText; private set => SetLeaseDetailProp(ref _leaseDetailReleaseText, value, nameof(LeaseDetailReleaseText)); }
    public string LeaseDetailBudgetText { get => _leaseDetailBudgetText; private set => SetLeaseDetailProp(ref _leaseDetailBudgetText, value, nameof(LeaseDetailBudgetText)); }
    public string LeaseDetailRestoreText { get => _leaseDetailRestoreText; private set => SetLeaseDetailProp(ref _leaseDetailRestoreText, value, nameof(LeaseDetailRestoreText)); }
    public string LeaseDetailEventsText { get => _leaseDetailEventsText; private set => SetLeaseDetailProp(ref _leaseDetailEventsText, value, nameof(LeaseDetailEventsText)); }

    private void SetLeaseDetailProp(ref string field, string value, string propertyName)
    {
        var v = value ?? "";
        if (field == v) return;
        field = v;
        OnPropertyChanged(propertyName);
    }

    /// <summary>进入租约页 / 点刷新：重建三张表、摘要与详情（纯内存快照 + 账本内存缓存，不扫盘）。</summary>
    public void RefreshLeasesPage() => RebuildLeasesPage();

    private void RebuildLeasesPage()
    {
        if (_refreshingLeases) return;
        _refreshingLeases = true;
        try
        {
            var now = DateTime.UtcNow;
            var leases = LeaseManager.List(now);
            var queue = LeaseManager.QueueSnapshot(now);
            var holder = LeaseManager.CurrentReserving(now);
            var yield = LeaseManager.YieldSuggestions(now);
            var ledger = LeaseLedger.Query(50);
            var events = LeaseEventLog.QueryRecent(50);

            var activeRows = leases.Select(l => new LeaseActiveRow
            {
                Id = l.Id,
                Requester = string.IsNullOrEmpty(l.Requester) ? "—" : l.Requester,
                ProjectText = string.IsNullOrEmpty(l.Project) ? "—" : l.Project,
                PriorityText = $"P{l.Priority}",
                DomainText = string.IsNullOrEmpty(l.Domain) ? ResourceDomain.Project : l.Domain,
                ResourceText = BuildLeaseResourceText(l),
                Preemptible = l.Preemptible,
                PreemptibleText = UiStrings.Get(l.Preemptible ? "Leases_PreemptibleYes" : "Leases_PreemptibleNo"),
                PolicyText = l.Policy,
                MemoryText = UiStrings.F("Leases_MemoryFmt", l.AchievedAvailableGb, l.TargetAvailableGb)
                             + (l.ShortfallGb > 0.05 ? UiStrings.F("Leases_ShortfallFmt", l.ShortfallGb) : ""),
                StateText = UiStrings.Get(l.State == "reserving" ? "Leases_State_reserving" : "Leases_State_active"),
                ExpiresText = UiStrings.F("Leases_RemainingFmt",
                    l.ExpiresUtc.ToLocalTime().ToString("HH:mm:ss"),
                    Math.Max(0, (l.ExpiresUtc - now).TotalSeconds)),
                SuspendedText = l.Suspended.Count.ToString(),
                RenewText = l.RenewCount.ToString(),
            }).ToList();

            var queueRows = queue.Select(l => new LeaseQueueRow
            {
                Id = l.Id,
                PositionText = "#" + l.QueuePosition,
                StateText = UiStrings.Get("Leases_State_queued"),
                Requester = string.IsNullOrEmpty(l.Requester) ? "—" : l.Requester,
                ProjectText = string.IsNullOrEmpty(l.Project) ? "—" : l.Project,
                PriorityText = $"P{l.Priority}",
                DomainText = string.IsNullOrEmpty(l.Domain) ? ResourceDomain.Project : l.Domain,
                Preemptible = l.Preemptible,
                PreemptibleText = UiStrings.Get(l.Preemptible ? "Leases_PreemptibleYes" : "Leases_PreemptibleNo"),
                PolicyText = l.Policy,
                TargetText = UiStrings.F("Leases_TargetFmt", l.TargetAvailableGb),
                WaitText = UiStrings.F("Leases_WaitFmt", l.WaitedSeconds, l.QueueTimeoutSeconds),
                DeadlineText = (l.QueueDeadlineUtc ?? l.EnqueuedUtc)?.ToLocalTime().ToString("HH:mm:ss") ?? "—",
            }).ToList();

            var ledgerRows = ledger.Select(e => new LeaseLedgerRow
            {
                Id = e.Id,
                Kind = e.Kind,
                Outcome = e.Outcome,
                OutcomeText = UiStrings.Get("Leases_Outcome_" + e.Outcome),
                Verdict = e.Verdict,
                VerdictText = UiStrings.Get("Leases_Verdict_" + e.Verdict),
                Requester = string.IsNullOrEmpty(e.Requester) ? "—" : e.Requester,
                ProjectText = string.IsNullOrEmpty(e.Project) ? "—" : e.Project,
                TargetText = UiStrings.F("Leases_TargetFmt", e.TargetAvailableGb),
                RestoreText = e.Restore == null || e.Restore.Total == 0
                    ? "—"
                    : UiStrings.F("Leases_RestoreColFmt", e.Restore.Restored + e.Restore.Exited, e.Restore.Total),
                TimeText = (e.EndUtc ?? e.RecordedUtc).ToLocalTime().ToString("HH:mm:ss"),
                Entry = e
            }).ToList();

            var eventRows = events.AsEnumerable().Reverse().Select(e => new LeaseEventRow
            {
                Seq = e.Seq,
                Cursor = e.Cursor,
                Type = e.Type,
                TypeText = LeaseEventTypeText(e.Type),
                LeaseId = e.LeaseId ?? "",
                TaskId = e.TaskId,
                ObjectText = !string.IsNullOrEmpty(e.LeaseId)
                    ? e.LeaseId
                    : (string.IsNullOrEmpty(e.Entity?.Id) ? "—" : e.Entity.Id),
                Requester = string.IsNullOrEmpty(e.Requester) ? "—" : e.Requester,
                ProjectText = string.IsNullOrEmpty(e.Project) ? "—" : e.Project,
                DetailText = BuildLeaseEventDetail(e),
                TimeText = e.TimeUtc.ToLocalTime().ToString("HH:mm:ss"),
                Event = e
            }).ToList();

            LeaseActiveRows = new ObservableCollection<LeaseActiveRow>(activeRows);
            LeaseQueueRows = new ObservableCollection<LeaseQueueRow>(queueRows);
            LeaseLedgerRows = new ObservableCollection<LeaseLedgerRow>(ledgerRows);
            LeaseEventRows = new ObservableCollection<LeaseEventRow>(eventRows);
            OnPropertyChanged(nameof(LeaseActiveRows));
            OnPropertyChanged(nameof(LeaseQueueRows));
            OnPropertyChanged(nameof(LeaseLedgerRows));
            OnPropertyChanged(nameof(LeaseEventRows));
            OnPropertyChanged(nameof(HasNoLeaseActiveRows));
            OnPropertyChanged(nameof(HasNoLeaseQueueRows));
            OnPropertyChanged(nameof(HasNoLeaseLedgerRows));
            OnPropertyChanged(nameof(HasNoLeaseEventRows));
            LeaseEventSummary = UiStrings.F("Leases_EventCursorFmt", LeaseEventLog.Count, LeaseEventLog.LatestCursor);

            // 选中保持：队列项按 Id；活跃租约若已终态并进入账本，自动转为选中同 Id 的账本行。
            var match = _selectedLeaseQueueId == null ? null
                : queueRows.FirstOrDefault(r => string.Equals(r.Id, _selectedLeaseQueueId, StringComparison.Ordinal));
            _selectedLeaseQueue = match;
            if (match == null) _selectedLeaseQueueId = null;
            OnPropertyChanged(nameof(SelectedLeaseQueue));
            OnPropertyChanged(nameof(HasSelectedLeaseQueue));

            var activeId = _selectedLeaseActiveId;
            var ledgerId = _selectedLeaseLedgerId;
            var activeMatch = activeId == null ? null
                : activeRows.FirstOrDefault(r => string.Equals(r.Id, activeId, StringComparison.Ordinal));
            var ledgerMatch = ledgerId == null ? null
                : ledgerRows.FirstOrDefault(r => string.Equals(r.Id, ledgerId, StringComparison.Ordinal));
            if (activeMatch == null && activeId != null && ledgerMatch == null)
            {
                var moved = ledgerRows.FirstOrDefault(r => string.Equals(r.Id, activeId, StringComparison.Ordinal));
                if (moved != null) { ledgerMatch = moved; ledgerId = moved.Id; activeId = null; }
                else activeId = null;
            }
            else if (activeMatch == null) activeId = null;
            if (ledgerMatch == null) ledgerId = null;
            _selectedLeaseActive = activeMatch;
            _selectedLeaseActiveId = activeId;
            _selectedLeaseLedger = ledgerMatch;
            _selectedLeaseLedgerId = ledgerId;
            OnPropertyChanged(nameof(SelectedLeaseActive));
            OnPropertyChanged(nameof(HasSelectedLeaseActive));
            OnPropertyChanged(nameof(SelectedLeaseLedger));
            OnPropertyChanged(nameof(HasSelectedLeaseLedger));

            LeasePageSummary = UiStrings.F("Leases_Summary", activeRows.Count, queueRows.Count,
                LeaseManager.MaxQueueWaitSeconds, LeaseManager.MaxQueueLength);
            LeaseHolderText = holder == null
                ? UiStrings.Get("Leases_HolderNone")
                : UiStrings.F("Leases_HolderLine", string.IsNullOrEmpty(holder.Requester) ? "—" : holder.Requester,
                    UiStrings.Get(holder.State == "reserving" ? "Leases_State_reserving" : "Leases_State_active"),
                    Math.Max(0, (holder.ExpiresUtc - now).TotalSeconds));
            var yieldSeparator = UiStrings.Get("Common_ListSeparator");
            if (!yieldSeparator.EndsWith(" ", StringComparison.Ordinal)) yieldSeparator += " ";
            LeaseYieldText = yield.Count == 0
                ? UiStrings.Get("Leases_YieldNone")
                : string.Join(yieldSeparator, yield.Select(y =>
                    UiStrings.F("Leases_YieldLine", string.IsNullOrEmpty(y.Requester) ? "—" : y.Requester,
                        y.Priority, y.AchievedAvailableGb)));

            RebuildLeaseDetail();
        }
        finally { _refreshingLeases = false; }
    }

    /// <summary>构造所选活跃租约或账本记录的详情文本与挂起进程行（v0.93.0）。</summary>
    private void RebuildLeaseDetail()
    {
        LeaseEvidenceEntry? entry = null;
        if (_selectedLeaseActive != null)
        {
            var live = LeaseManager.FindById(_selectedLeaseActive.Id);
            if (live != null) entry = LeaseVerification.ToLiveEntry(live, DateTime.UtcNow);
        }
        if (entry == null && _selectedLeaseLedger != null)
            entry = _selectedLeaseLedger.Entry ?? LeaseLedger.Find(_selectedLeaseLedger.Id);

        if (entry == null)
        {
            HasLeaseDetail = false;
            LeaseDetailTitle = "";
            LeaseDetailMeta = "";
            LeaseDetailVerdict = "";
            LeaseDetailPlanText = "";
            LeaseDetailAcquireText = "";
            LeaseDetailReliefText = "";
            LeaseDetailReleaseText = "";
            LeaseDetailBudgetText = "";
            LeaseDetailRestoreText = "";
            LeaseDetailEventsText = "";
            LeaseDetailSuspendedRows = new ObservableCollection<LeaseSuspendedRow>();
            OnPropertyChanged(nameof(LeaseDetailSuspendedRows));
            OnPropertyChanged(nameof(HasNoLeaseDetailSuspended));
            OnPropertyChanged(nameof(HasLeaseDetailSuspended));
            return;
        }

        var requester = string.IsNullOrEmpty(entry.Requester) ? "—" : entry.Requester;
        var project = string.IsNullOrEmpty(entry.Project) ? "—" : entry.Project;
        var preemptible = UiStrings.Get(entry.Preemptible ? "Leases_PreemptibleYes" : "Leases_PreemptibleNo");
        var stateText = UiStrings.Get("Leases_Outcome_" + entry.Outcome);
        var verdictText = UiStrings.Get("Leases_Verdict_" + entry.Verdict);
        LeaseDetailTitle = UiStrings.F("Leases_DetailTitleFmt", entry.Id, requester);
        LeaseDetailMeta = UiStrings.F("Leases_DetailMetaFmt", requester, project,
            entry.Priority, entry.Policy, preemptible, stateText);
        LeaseDetailVerdict = UiStrings.F("Leases_DetailVerdictFmt", verdictText);

        // 1. 预演
        if (entry.Plan != null)
        {
            var p = entry.Plan;
            var feasible = UiStrings.Get(p.Feasible ? "Leases_PlanFeasible" : "Leases_PlanShortfall");
            LeaseDetailPlanText = UiStrings.F("Leases_DetailPlanFmt", p.PlanId, feasible,
                p.ProjectedAvailableGb, entry.TargetAvailableGb, p.ProjectionBasis,
                p.WouldSuspendCount, p.ExcludedTotal);
        }
        else
        {
            LeaseDetailPlanText = UiStrings.Get("Leases_DetailPlanNone");
        }

        // 2. 申请与实测 + 结构化腾挪
        if (string.Equals(entry.Kind, "queue", StringComparison.Ordinal))
        {
            LeaseDetailAcquireText = UiStrings.F("Leases_DetailQueueOnlyFmt", entry.TargetAvailableGb, stateText);
            LeaseDetailReliefText = UiStrings.Get("Leases_DetailReliefNone");
        }
        else
        {
            LeaseDetailAcquireText = UiStrings.F("Leases_DetailAcquireFmt", entry.TargetAvailableGb,
                entry.BeforeAvailableGb, entry.AchievedAvailableGb, entry.ShortfallGb);
            var r = entry.Relief;
            if (r == null)
            {
                LeaseDetailReliefText = UiStrings.Get("Leases_DetailReliefNone");
            }
            else if (string.Equals(r.Action, "failed", StringComparison.OrdinalIgnoreCase)
                     || !string.IsNullOrEmpty(r.Error))
            {
                LeaseDetailReliefText = UiStrings.F("Leases_DetailReliefFailedFmt",
                    string.IsNullOrEmpty(r.Error) ? r.Details : r.Error, r.RollbackRestored, r.RollbackFailed);
            }
            else if (string.Equals(r.Action, "observe-only", StringComparison.OrdinalIgnoreCase))
            {
                LeaseDetailReliefText = UiStrings.F("Leases_DetailReliefObserveFmt",
                    string.IsNullOrEmpty(r.ObserveReason) ? "—" : r.ObserveReason);
            }
            else
            {
                LeaseDetailReliefText = UiStrings.F("Leases_DetailReliefFmt", r.Action, r.Purged,
                    r.Trimmed, r.TrimAttempted, r.Failed, r.Skipped, r.TrimFreedBytes / 1048576.0,
                    r.Suspended, r.SuspendCandidates, r.SuspendBytes / 1048576.0, r.Excluded, r.Denied);
            }
        }

        // 3. 归还与生命周期
        var started = (entry.StartUtc ?? entry.RequestedUtc).ToLocalTime().ToString("HH:mm:ss");
        if (entry.Outcome is "active" or "reserving" or "queued")
        {
            var expires = entry.ExpiresUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "—";
            LeaseDetailReleaseText = UiStrings.F("Leases_DetailActiveFmt", started, expires,
                entry.RenewCount, entry.WaitedSeconds);
        }
        else
        {
            var ended = (entry.EndUtc ?? entry.RecordedUtc).ToLocalTime().ToString("HH:mm:ss");
            LeaseDetailReleaseText = UiStrings.F("Leases_DetailReleaseFmt", stateText, ended,
                entry.RenewCount, entry.WaitedSeconds);
        }

        // 4. 预算
        if (entry.Budget != null && entry.Budget.Scopes.Count > 0)
        {
            var sep = UiStrings.Get("Common_ListSeparator");
            if (!sep.EndsWith(" ", StringComparison.Ordinal)) sep += " ";
            LeaseDetailBudgetText = string.Join(sep, entry.Budget.Scopes.Select(s =>
                UiStrings.F("Leases_DetailBudgetScopeFmt", s.Kind, s.Target, s.BudgetMb,
                    s.CommittedAfterGb, s.BudgetMb / 1024.0, s.RemainingAfterGb,
                    s.Exceeded ? UiStrings.Get("Leases_BudgetExceededSuffix") : "")));
        }
        else
        {
            LeaseDetailBudgetText = UiStrings.Get("Leases_DetailBudgetNone");
        }

        // 5. 恢复验证 + 挂起进程行
        var restore = entry.Restore ?? new LeaseRestoreSummary();
        var restoreVerdict = UiStrings.Get("Leases_RestoreVerdict_" + restore.Verdict);
        LeaseDetailRestoreText = UiStrings.F("Leases_DetailRestoreFmt", restore.Total, restore.Restored,
            restore.Exited, restore.Failed, restore.Pending, restoreVerdict);
        var suspendedRows = entry.Suspended.Select(s =>
        {
            var outcome = LeaseVerification.OutcomeOf(s);
            return new LeaseSuspendedRow
            {
                PidText = s.Pid.ToString(),
                Name = string.IsNullOrEmpty(s.Name) ? "—" : s.Name,
                SizeText = UiStrings.F("Leases_SizeMbFmt", s.PrivateBytes / 1048576.0),
                Outcome = outcome,
                OutcomeText = UiStrings.Get("Leases_SuspOutcome_" + outcome),
                Note = s.RestoreNote ?? ""
            };
        }).ToList();
        LeaseDetailSuspendedRows = new ObservableCollection<LeaseSuspendedRow>(suspendedRows);
        OnPropertyChanged(nameof(LeaseDetailSuspendedRows));
        OnPropertyChanged(nameof(HasNoLeaseDetailSuspended));
        OnPropertyChanged(nameof(HasLeaseDetailSuspended));

        // v0.94.0：该租约/排队对象的事件时间线（升序；取最近 200 条事件中匹配项）
        var eventLines = LeaseEventLog.QueryRecent(200)
            .Where(e => string.Equals(e.LeaseId, entry.Id, StringComparison.Ordinal))
            .Select(e => UiStrings.F("Leases_DetailEventLineFmt", e.TimeUtc.ToLocalTime().ToString("HH:mm:ss"),
                LeaseEventTypeText(e.Type), BuildLeaseEventDetail(e)))
            .ToList();
        LeaseDetailEventsText = eventLines.Count == 0
            ? UiStrings.Get("Leases_DetailEventsNone")
            : string.Join("\n", eventLines);
        HasLeaseDetail = true;
    }

    private static string BuildLeaseResourceText(LeaseInfo l)
    {
        var parts = new List<string>();
        if (l.Service) parts.Add("service");
        if (l.CpuPercent is { } cpu) parts.Add($"CPU {cpu}%");
        if (l.GpuVramMb is { } vram)
            parts.Add($"GPU {vram}MB{(string.IsNullOrEmpty(l.GpuMode) ? "" : " " + l.GpuMode)}" +
                      (l.GpuIndex is { } gi ? $"#{gi}" : ""));
        if (l.MaxMemoryMb is { } max) parts.Add($"Job {max}MB");
        return parts.Count == 0 ? "—" : string.Join(" · ", parts);
    }

    private static string LeaseEventTypeText(string? type)
    {
        var key = "Leases_Event_" + (type ?? "").Replace('.', '_');
        return UiStrings.TryGet(key, out var text) ? text : UiStrings.Get("Leases_Event_unknown");
    }

    private static string BuildLeaseEventDetail(LeaseEventEntry e)
    {
        var sep = " · ";
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(e.TaskId)) parts.Add(UiStrings.F("Leases_EventTaskFmt", e.TaskId));
        var detail = e.Detail ?? "";
        if (detail is "started" or "queued" or "promoted" or "renewed" or "released" or "expired"
            or "queue_timeout" or "queue_cancelled" or "queue_failed") detail = "";
        if (detail.Length > 0) parts.Add(detail);
        if (!string.IsNullOrEmpty(e.Verdict) && string.IsNullOrEmpty(detail)
            && e.Type != LeaseEventTypes.QueuedTimeout && e.Type != LeaseEventTypes.QueuedCancelled)
            parts.Add(UiStrings.Get("Leases_Verdict_" + e.Verdict));
        if (e.TargetAvailableGb > 0 && e.Type is LeaseEventTypes.Started or LeaseEventTypes.Renewed
                or LeaseEventTypes.Promoted or LeaseEventTypes.Released or LeaseEventTypes.Expired
                or LeaseEventTypes.Failed or LeaseEventTypes.GuardAlert)
            parts.Add(UiStrings.F("Leases_MemoryFmt", e.AchievedAvailableGb, e.TargetAvailableGb));
        return parts.Count == 0 ? "—" : string.Join(sep, parts);
    }

    /// <summary>取消选中的排队项（只影响 queued；不碰已授予/腾挪中的租约）。</summary>
    public bool CancelSelectedQueuedLease()
    {
        var selected = SelectedLeaseQueue;
        if (selected == null)
        {
            SetActionStatus(UiStrings.Get("Leases_SelectQueueFirst"));
            return false;
        }
        var cancelled = LeaseManager.CancelQueued(selected.Id, DateTime.UtcNow);
        if (cancelled == null)
        {
            SetActionStatus(UiStrings.Get("Leases_CancelGone"));
            RebuildLeasesPage();
            return false;
        }
        SetActionStatus(UiStrings.F("Leases_Cancelled",
            string.IsNullOrEmpty(cancelled.Requester) ? cancelled.Id : cancelled.Requester));
        RebuildLeasesPage();
        return true;
    }

    /// <summary>导出租约账本（由界面保存对话框或测试调用；CSV 带 BOM，JSON 不带）。</summary>
    public bool ExportLeaseLedger(string path)
    {
        try
        {
            var csv = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            var text = csv ? LeaseLedger.ExportCsv() : LeaseLedger.ExportJson();
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: csv));
            SetActionStatus(UiStrings.F("Leases_Exported", LeaseLedger.Count, path));
            return true;
        }
        catch (Exception ex)
        {
            try { Diag.Record("leases:export", ex); } catch { }
            SetActionStatus(UiStrings.Get("Leases_ExportFailed") + ex.Message);
            return false;
        }
    }
}
