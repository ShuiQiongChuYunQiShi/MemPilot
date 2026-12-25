using System.Collections.ObjectModel;
using MemPilot.Localization;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>
/// 「租约」页（v0.92.0）：活跃/占位租约、服务端排队队列、最近排队记录、让位建议。
/// 只读观测 + 取消选中排队；不提供释放/续期/处置入口（释放/续期仍走 API/CLI；v0.93 再做详情与证据视图）。
/// </summary>
public partial class MainViewModel
{
    private bool _refreshingLeases;

    public ObservableCollection<LeaseActiveRow> LeaseActiveRows { get; private set; } = new();
    public ObservableCollection<LeaseQueueRow> LeaseQueueRows { get; private set; } = new();
    public ObservableCollection<LeaseRecentRow> LeaseRecentRows { get; private set; } = new();

    public bool HasNoLeaseActiveRows => LeaseActiveRows.Count == 0;
    public bool HasNoLeaseQueueRows => LeaseQueueRows.Count == 0;
    public bool HasNoLeaseRecentRows => LeaseRecentRows.Count == 0;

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
            if (ReferenceEquals(_selectedLeaseQueue, value)) return;
            _selectedLeaseQueue = value;
            _selectedLeaseQueueId = value?.Id;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedLeaseQueue));
        }
    }
    public bool HasSelectedLeaseQueue => _selectedLeaseQueue != null;

    /// <summary>进入租约页 / 点刷新：重建三张表与摘要（纯内存快照，不读盘）。</summary>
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
            var recent = LeaseManager.RecentQueue();
            var holder = LeaseManager.CurrentReserving(now);
            var yield = LeaseManager.YieldSuggestions(now);

            var activeRows = leases.Select(l => new LeaseActiveRow
            {
                Id = l.Id,
                Requester = string.IsNullOrEmpty(l.Requester) ? "—" : l.Requester,
                ProjectText = string.IsNullOrEmpty(l.Project) ? "—" : l.Project,
                PriorityText = $"P{l.Priority}",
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
                Preemptible = l.Preemptible,
                PreemptibleText = UiStrings.Get(l.Preemptible ? "Leases_PreemptibleYes" : "Leases_PreemptibleNo"),
                PolicyText = l.Policy,
                TargetText = UiStrings.F("Leases_TargetFmt", l.TargetAvailableGb),
                WaitText = UiStrings.F("Leases_WaitFmt", l.WaitedSeconds, l.QueueTimeoutSeconds),
                DeadlineText = (l.QueueDeadlineUtc ?? l.EnqueuedUtc)?.ToLocalTime().ToString("HH:mm:ss") ?? "—",
            }).ToList();

            var recentRows = recent.AsEnumerable().Reverse().Select(e => new LeaseRecentRow
            {
                Id = e.Id,
                State = e.State,
                StateText = UiStrings.Get("Leases_Recent_" + e.State),
                Requester = string.IsNullOrEmpty(e.Requester) ? "—" : e.Requester,
                PriorityText = $"P{e.Priority}",
                TargetText = UiStrings.F("Leases_TargetFmt", e.TargetAvailableGb),
                WaitText = UiStrings.F("Leases_WaitSecondsFmt", e.WaitedSeconds),
                TimeText = e.ResolvedUtc.ToLocalTime().ToString("HH:mm:ss"),
            }).ToList();

            LeaseActiveRows = new ObservableCollection<LeaseActiveRow>(activeRows);
            LeaseQueueRows = new ObservableCollection<LeaseQueueRow>(queueRows);
            LeaseRecentRows = new ObservableCollection<LeaseRecentRow>(recentRows);
            OnPropertyChanged(nameof(LeaseActiveRows));
            OnPropertyChanged(nameof(LeaseQueueRows));
            OnPropertyChanged(nameof(LeaseRecentRows));
            OnPropertyChanged(nameof(HasNoLeaseActiveRows));
            OnPropertyChanged(nameof(HasNoLeaseQueueRows));
            OnPropertyChanged(nameof(HasNoLeaseRecentRows));

            var match = _selectedLeaseQueueId == null ? null
                : queueRows.FirstOrDefault(r => string.Equals(r.Id, _selectedLeaseQueueId, StringComparison.Ordinal));
            _selectedLeaseQueue = match;
            if (match == null) _selectedLeaseQueueId = null;
            OnPropertyChanged(nameof(SelectedLeaseQueue));
            OnPropertyChanged(nameof(HasSelectedLeaseQueue));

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
        }
        finally { _refreshingLeases = false; }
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
}
