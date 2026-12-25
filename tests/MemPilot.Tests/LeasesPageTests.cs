using System.Text.RegularExpressions;
using MemPilot.Localization;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.92.0/v0.93.0：租约页 VM——活跃/排队/账本行、空态布尔、选中保持、取消排队、摘要/腾挪 holder/让位建议、
/// 详情与证据面板、账本导出。不触真实 API/进程（直接操作 LeaseManager 账本 + 临时数据目录）。
/// </summary>
[Collection("Localization")]
public class LeasesPageTests : IDisposable
{
    private readonly string _dir;
    private readonly FeedbackStore _feedback;
    private readonly MainViewModel _vm;

    public LeasesPageTests()
    {
        // 注入中文词典让 UiStrings.F 真正做格式化（否则测试宿主未注入 Resolver 只返回 key）。
        var text = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "Resources", "Strings.zh-CN.xaml"));
        var dict = Regex.Matches(text, "<sys:String\\s+x:Key=\"([^\"]+)\">(.*?)</sys:String>", RegexOptions.Singleline)
            .ToDictionary(m => m.Groups[1].Value, m => System.Net.WebUtility.HtmlDecode(m.Groups[2].Value));
        UiStrings.Resolver = k => dict.TryGetValue(k, out var v) ? v : null;

        _dir = Path.Combine(TestTmp.Dir, "leases-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _feedback = new FeedbackStore(_dir);
        _vm = new MainViewModel(new ConfigStore(_dir), new AuditLogger(_dir), _feedback, backgroundScan: false);
        _vm.ConfigStore.Config.PriorityReliefEnabled = false;   // 避免测试中触发后台优先级建议
    }

    public void Dispose()
    {
        try { _vm.Shutdown(); } catch { }
        try { _vm.Audit.Flush(); } catch { }
        try { Directory.Delete(_dir, true); } catch { }
        UiStrings.ResetForTests();
    }

    private static LeaseRequest Req(string requester = "job", double gb = 6, int priority = 50,
        bool preemptible = true, int wait = 60, string? project = null, string? taskId = null) => new()
        {
            Requester = requester,
            TargetAvailableGb = gb,
            Priority = priority,
            Preemptible = preemptible,
            WaitSeconds = wait,
            Project = project,
            TaskId = taskId,
            TtlSeconds = 600
        };

    private static LeaseReliefResult Relief(double before = 2, double after = 8)
        => new(before, after, "fake relief");

    [Fact]
    public void EmptyStatesAndSummary()
    {
        _vm.RefreshLeasesPage();

        Assert.Empty(_vm.LeaseActiveRows);
        Assert.Empty(_vm.LeaseQueueRows);
        Assert.Empty(_vm.LeaseLedgerRows);
        Assert.True(_vm.HasNoLeaseActiveRows);
        Assert.True(_vm.HasNoLeaseQueueRows);
        Assert.True(_vm.HasNoLeaseLedgerRows);
        Assert.True(_vm.HasNoLeaseDetail);
        Assert.False(_vm.HasLeaseDetail);
        Assert.False(_vm.HasSelectedLeaseQueue);
        Assert.True(_vm.HasNoLeaseDetailSuspended);
        Assert.Equal(UiStrings.F("Leases_Summary", 0, 0, LeaseManager.MaxQueueWaitSeconds, LeaseManager.MaxQueueLength),
            _vm.LeasePageSummary);
        Assert.Equal(UiStrings.Get("Leases_HolderNone"), _vm.LeaseHolderText);
        Assert.Equal(UiStrings.Get("Leases_YieldNone"), _vm.LeaseYieldText);
    }

    [Fact]
    public void ActiveRows_ReflectLeaseFields_AndReservingHolder()
    {
        var now = DateTime.UtcNow;
        var hard = _vm.LeaseManager.Acquire(Req("comfyui", gb: 8, priority: 70, preemptible: false, project: "demo"),
            Relief(2, 6.5), now, LeasePolicy.Hard,
            new List<LeaseSuspendedProcess> { new() { Pid = 123, Name = "idle.exe", StartTime = now } })!;
        var reserving = _vm.LeaseManager.TryReserve(Req("relief-job", gb: 4, priority: 60), now)!;
        Assert.NotNull(reserving);

        _vm.RefreshLeasesPage();

        Assert.Equal(2, _vm.LeaseActiveRows.Count);
        Assert.False(_vm.HasNoLeaseActiveRows);
        var row = _vm.LeaseActiveRows.Single(r => r.Id == hard.Id);
        Assert.Equal("comfyui", row.Requester);
        Assert.Equal("demo", row.ProjectText);
        Assert.Equal("P70", row.PriorityText);
        Assert.False(row.Preemptible);
        Assert.Equal(UiStrings.Get("Leases_PreemptibleNo"), row.PreemptibleText);
        Assert.Equal("hard", row.PolicyText);
        Assert.Contains("6.5", row.MemoryText);
        Assert.Contains("8.0", row.MemoryText);
        Assert.Contains("1.5", row.MemoryText);                     // 缺口
        Assert.Equal(UiStrings.Get("Leases_State_active"), row.StateText);
        Assert.Equal("1", row.SuspendedText);
        Assert.Equal("0", row.RenewText);
        Assert.Contains("s", row.ExpiresText);

        var reserveRow = _vm.LeaseActiveRows.Single(r => r.Id == reserving.Id);
        Assert.Equal(UiStrings.Get("Leases_State_reserving"), reserveRow.StateText);
        Assert.Equal(UiStrings.Get("Leases_PreemptibleYes"), reserveRow.PreemptibleText);
        Assert.Contains("relief-job", _vm.LeaseHolderText);
        Assert.Contains(UiStrings.Get("Leases_State_reserving"), _vm.LeaseHolderText);

        // 摘要：活跃/占位 2 · 排队 0
        Assert.Equal(UiStrings.F("Leases_Summary", 2, 0, LeaseManager.MaxQueueWaitSeconds, LeaseManager.MaxQueueLength),
            _vm.LeasePageSummary);
    }

    [Fact]
    public void QueueRows_OrderedWithPositions_SelectionPreserved_AndCancel()
    {
        var now = DateTime.UtcNow;
        var low = _vm.LeaseManager.TryEnqueue(Req("low", priority: 10, wait: 60), now)!;
        var high = _vm.LeaseManager.TryEnqueue(Req("high", priority: 90, preemptible: false, wait: 60), now.AddSeconds(1))!;

        _vm.RefreshLeasesPage();

        Assert.Equal(2, _vm.LeaseQueueRows.Count);
        Assert.False(_vm.HasNoLeaseQueueRows);
        Assert.Equal("high", _vm.LeaseQueueRows[0].Requester);
        Assert.Equal("#1", _vm.LeaseQueueRows[0].PositionText);
        Assert.Equal(UiStrings.Get("Leases_PreemptibleNo"), _vm.LeaseQueueRows[0].PreemptibleText);
        Assert.Equal("low", _vm.LeaseQueueRows[1].Requester);
        Assert.Equal("#2", _vm.LeaseQueueRows[1].PositionText);
        Assert.Equal(UiStrings.Get("Leases_State_queued"), _vm.LeaseQueueRows[1].StateText);
        Assert.Contains("s / 60s", _vm.LeaseQueueRows[1].WaitText);

        // 选中低优先级行；刷新后按 Id 保持选中
        _vm.SelectedLeaseQueue = _vm.LeaseQueueRows[1];
        Assert.True(_vm.HasSelectedLeaseQueue);
        Assert.Equal(low.Id, _vm.SelectedLeaseQueue!.Id);

        _vm.RefreshLeasesPage();
        Assert.NotNull(_vm.SelectedLeaseQueue);
        Assert.Equal(low.Id, _vm.SelectedLeaseQueue!.Id);

        // 取消选中排队项
        Assert.True(_vm.CancelSelectedQueuedLease());
        Assert.Single(_vm.LeaseQueueRows);
        Assert.Equal(high.Id, _vm.LeaseQueueRows[0].Id);
        Assert.Null(_vm.SelectedLeaseQueue);
        Assert.False(_vm.HasSelectedLeaseQueue);
        Assert.Contains("已取消排队", _vm.ActionStatus);
        Assert.Equal("cancelled", _vm.LeaseLedgerRows[0].Outcome);
        Assert.Equal("cancelled", _vm.LeaseLedgerRows[0].Verdict);
        Assert.Equal(UiStrings.Get("Leases_Outcome_cancelled"), _vm.LeaseLedgerRows[0].OutcomeText);

        // 再点取消：未选中 → 提示；选中后取消剩下的 high → 队列空
        Assert.False(_vm.CancelSelectedQueuedLease());
        Assert.Contains("请先在排队表中选中", _vm.ActionStatus);

        _vm.SelectedLeaseQueue = _vm.LeaseQueueRows[0];
        Assert.True(_vm.CancelSelectedQueuedLease());
        Assert.Empty(_vm.LeaseQueueRows);
        Assert.True(_vm.HasNoLeaseQueueRows);
        Assert.Equal(2, _vm.LeaseLedgerRows.Count);                 // 最新在前：high 刚取消
        Assert.Equal("high", _vm.LeaseLedgerRows[0].Requester);
        Assert.Equal("low", _vm.LeaseLedgerRows[1].Requester);
        Assert.Equal("cancelled", _vm.LeaseManager.FindQueueResult(high.Id)!.State);
    }

    [Fact]
    public void LedgerRows_NewestFirst_WithTimedOutAndCancelled()
    {
        var now = DateTime.UtcNow;
        var a = _vm.LeaseManager.TryEnqueue(Req("timeout-job", wait: 1), now)!;
        var b = _vm.LeaseManager.TryEnqueue(Req("cancel-job", wait: 60), now)!;
        Assert.NotNull(_vm.LeaseManager.CancelQueued(b.Id, now.AddSeconds(2)));
        Assert.Single(_vm.LeaseManager.ExpireQueued(now.AddSeconds(60)));
        Assert.Equal(a.Id, _vm.LeaseManager.FindQueueResult(a.Id)!.Id);

        _vm.RefreshLeasesPage();

        Assert.True(_vm.HasNoLeaseQueueRows);
        Assert.Equal(2, _vm.LeaseLedgerRows.Count);
        Assert.Equal(UiStrings.Get("Leases_Outcome_timed_out"), _vm.LeaseLedgerRows[0].OutcomeText);
        Assert.Equal("timed_out", _vm.LeaseLedgerRows[0].Outcome);
        Assert.Equal(UiStrings.Get("Leases_Outcome_cancelled"), _vm.LeaseLedgerRows[1].OutcomeText);
        Assert.Equal("cancel-job", _vm.LeaseLedgerRows[1].Requester);
        Assert.False(_vm.HasNoLeaseLedgerRows);
    }

    [Fact]
    public void YieldSuggestions_ListLowPriorityPreemptibleActiveLeases_ReadOnly()
    {
        var now = DateTime.UtcNow;
        var low = _vm.LeaseManager.Acquire(Req("low-preemptible", priority: 20, preemptible: true), Relief(), now)!;
        var high = _vm.LeaseManager.Acquire(Req("high-active", priority: 80, preemptible: true), Relief(), now)!;
        _vm.LeaseManager.TryEnqueue(Req("waiter", priority: 60, preemptible: false, wait: 60), now.AddSeconds(1));

        _vm.RefreshLeasesPage();

        Assert.Contains("low-preemptible", _vm.LeaseYieldText);
        Assert.Contains("P20", _vm.LeaseYieldText);
        Assert.Contains("可让位", _vm.LeaseYieldText);
        Assert.DoesNotContain("high-active", _vm.LeaseYieldText);
        // 只读建议：两条活跃租约都还在
        Assert.Equal("active", _vm.LeaseManager.FindById(low.Id)!.State);
        Assert.Equal("active", _vm.LeaseManager.FindById(high.Id)!.State);
    }

    // ---- v0.93.0：详情与证据视图 / 导出 ----

    [Fact]
    public void SelectedActiveLease_ShowsEvidenceDetail_AndMovesToLedgerOnRelease()
    {
        var now = DateTime.UtcNow;
        var relief = new LeaseReliefResult(2, 8, "fake relief",
            Purged: 1, PurgeOk: true, Trimmed: 3, Excluded: 2, Denied: 1,
            Suspended: 0, Failed: 0, Skipped: 1, ReadFailed: 0,
            Action: "full", TrimAttempted: 4, TrimFreedBytes: 5 * 1048576, TrimSignedFreedBytes: 5 * 1048576);
        var lease = _vm.LeaseManager.Acquire(Req("evidence-job", gb: 8, project: "demo"), relief, now)!;
        _vm.RefreshLeasesPage();

        Assert.Empty(_vm.LeaseLedgerRows);
        _vm.SelectedLeaseActive = _vm.LeaseActiveRows.Single(r => r.Id == lease.Id);
        Assert.True(_vm.HasSelectedLeaseActive);
        Assert.True(_vm.HasLeaseDetail);
        Assert.False(_vm.HasNoLeaseDetail);
        Assert.Contains(lease.Id, _vm.LeaseDetailTitle);
        Assert.Contains("evidence-job", _vm.LeaseDetailTitle);
        Assert.Contains(UiStrings.Get("Leases_Verdict_active"), _vm.LeaseDetailVerdict);
        Assert.Equal(UiStrings.Get("Leases_DetailPlanNone"), _vm.LeaseDetailPlanText);
        Assert.Contains("8.0", _vm.LeaseDetailAcquireText);
        Assert.Contains("压缩", _vm.LeaseDetailReliefText);
        Assert.Contains("5.0 MB", _vm.LeaseDetailReliefText);
        Assert.Equal(UiStrings.Get("Leases_DetailBudgetNone"), _vm.LeaseDetailBudgetText);
        Assert.Contains(UiStrings.Get("Leases_RestoreVerdict_not-required"), _vm.LeaseDetailRestoreText);
        Assert.True(_vm.HasNoLeaseDetailSuspended);

        // 归还 → 账本入账；原先选中的活跃租约自动转为选中同 Id 的账本行
        _vm.LeaseManager.Release(lease.Id, now.AddSeconds(5));
        _vm.RefreshLeasesPage();
        Assert.Empty(_vm.LeaseActiveRows);
        var ledgerRow = Assert.Single(_vm.LeaseLedgerRows);
        Assert.Equal(lease.Id, ledgerRow.Id);
        Assert.Equal("released", ledgerRow.Outcome);
        Assert.Equal("verified", ledgerRow.Verdict);
        Assert.Equal(UiStrings.Get("Leases_Outcome_released"), ledgerRow.OutcomeText);
        Assert.Equal(UiStrings.Get("Leases_Verdict_verified"), ledgerRow.VerdictText);
        Assert.Equal(lease.Id, _vm.SelectedLeaseLedger!.Id);
        Assert.False(_vm.HasSelectedLeaseActive);
        Assert.True(_vm.HasLeaseDetail);
        Assert.Contains(UiStrings.Get("Leases_Verdict_verified"), _vm.LeaseDetailVerdict);
        Assert.Contains(UiStrings.Get("Leases_Outcome_released"), _vm.LeaseDetailReleaseText);
    }

    [Fact]
    public void SelectedHardLease_ShowsSuspendedOutcomes_AndRestoreSummary()
    {
        var now = DateTime.UtcNow;
        _vm.LeaseManager.RestoreHook = l =>
        {
            foreach (var s in l.Suspended)
            {
                if (s.Pid == 1) { s.Restored = true; s.Outcome = "restored"; s.RestoreNote = "进程已恢复"; }
                else { s.Outcome = "exited"; s.RestoreNote = "进程已退出"; }
            }
            return (1, 0);
        };
        var lease = _vm.LeaseManager.Acquire(Req("hard-job", gb: 8), new LeaseReliefResult(2, 8, "hard relief"),
            now, LeasePolicy.Hard, new List<LeaseSuspendedProcess>
            {
                new() { Pid = 1, Name = "idle-a.exe", StartTime = now, PrivateBytes = 256 * 1048576 },
                new() { Pid = 2, Name = "idle-b.exe", StartTime = now, PrivateBytes = 512 * 1048576 }
            })!;
        _vm.RefreshLeasesPage();
        _vm.SelectedLeaseActive = _vm.LeaseActiveRows.Single(r => r.Id == lease.Id);

        Assert.False(_vm.HasNoLeaseDetailSuspended);
        Assert.Equal(2, _vm.LeaseDetailSuspendedRows.Count);
        Assert.All(_vm.LeaseDetailSuspendedRows, r => Assert.Equal("pending", r.Outcome));
        Assert.Contains(UiStrings.Get("Leases_SuspOutcome_pending"), _vm.LeaseDetailSuspendedRows[0].OutcomeText);
        Assert.Contains(UiStrings.Get("Leases_RestoreVerdict_pending"), _vm.LeaseDetailRestoreText);

        _vm.LeaseManager.Release(lease.Id, now.AddSeconds(5));
        _vm.RefreshLeasesPage();

        Assert.NotNull(_vm.SelectedLeaseLedger);
        Assert.Equal("restored", _vm.LeaseDetailSuspendedRows[0].Outcome);
        Assert.Equal(UiStrings.Get("Leases_SuspOutcome_restored"), _vm.LeaseDetailSuspendedRows[0].OutcomeText);
        Assert.Equal("exited", _vm.LeaseDetailSuspendedRows[1].Outcome);
        Assert.Equal(UiStrings.Get("Leases_SuspOutcome_exited"), _vm.LeaseDetailSuspendedRows[1].OutcomeText);
        Assert.Contains(UiStrings.Get("Leases_RestoreVerdict_ok"), _vm.LeaseDetailRestoreText);
        var entry = _vm.LeaseLedger.Find(lease.Id)!;
        Assert.Equal(2, entry.Restore.Total);
        Assert.Equal(1, entry.Restore.Restored);
        Assert.Equal(1, entry.Restore.Exited);
        Assert.Equal(0, entry.Restore.Failed);
        Assert.Equal("ok", entry.Restore.Verdict);
        Assert.Equal("verified", entry.Verdict);
    }

    [Fact]
    public void ExportLeaseLedger_WritesJsonAndCsv()
    {
        var now = DateTime.UtcNow;
        var queued = _vm.LeaseManager.TryEnqueue(Req("export-job", wait: 60), now)!;
        _vm.LeaseManager.CancelQueued(queued.Id, now.AddSeconds(1));
        _vm.RefreshLeasesPage();

        var jsonPath = Path.Combine(_dir, "leases.json");
        Assert.True(_vm.ExportLeaseLedger(jsonPath));
        var json = File.ReadAllText(jsonPath);
        Assert.Contains("\"schemaVersion\": 1", json);
        Assert.Contains(queued.Id, json);
        Assert.Contains("\"verdict\": \"cancelled\"", json);
        Assert.Contains("已导出租约账本", _vm.ActionStatus);

        var csvPath = Path.Combine(_dir, "leases.csv");
        Assert.True(_vm.ExportLeaseLedger(csvPath));
        var csv = File.ReadAllText(csvPath);
        Assert.StartsWith("id,kind,outcome,verdict,requester", csv);
        Assert.Contains(queued.Id, csv);
        Assert.Contains(",queue,cancelled,cancelled,", csv);
    }

    // ---- v0.94.0：事件时间线 / 详情事件段 ----

    [Fact]
    public void EventTimeline_ShowsLifecycleEvent_WithTaskIdAndCursor()
    {
        var now = DateTime.UtcNow;
        var lease = _vm.LeaseManager.Acquire(Req("event-job", taskId: " job-42 "), Relief(), now)!;
        _vm.RefreshLeasesPage();

        var row = Assert.Single(_vm.LeaseEventRows);
        Assert.Equal("lease.started", row.Type);
        Assert.Equal(UiStrings.Get("Leases_Event_lease_started"), row.TypeText);
        Assert.Equal(lease.Id, row.ObjectText);
        Assert.Equal("event-job", row.Requester);
        Assert.Equal("—", row.ProjectText);
        Assert.Contains("task job-42", row.DetailText);
        Assert.Contains(UiStrings.Get("Leases_Verdict_active"), row.DetailText);
        Assert.Contains("8.0/6.0 GB", row.DetailText);
        Assert.Contains("evt-000000000001", row.Cursor);
        Assert.False(string.IsNullOrEmpty(row.TimeText));
        Assert.False(_vm.HasNoLeaseEventRows);
        Assert.Contains("事件 1 条", _vm.LeaseEventSummary);
        Assert.Contains("evt-000000000001", _vm.LeaseEventSummary);
        Assert.True(File.Exists(Path.Combine(_dir, "lease-events.jsonl")));
    }

    [Fact]
    public void EventTimeline_NewestFirst_AndDetailShowsChronologicalEvents()
    {
        var now = DateTime.UtcNow;
        var lease = _vm.LeaseManager.Acquire(Req("release-job", taskId: "t-rel"), Relief(), now)!;
        _vm.RefreshLeasesPage();
        _vm.SelectedLeaseActive = _vm.LeaseActiveRows.Single();
        Assert.Contains(UiStrings.Get("Leases_Event_lease_started"), _vm.LeaseDetailEventsText);
        Assert.Contains("task t-rel", _vm.LeaseDetailEventsText);

        _vm.LeaseManager.Release(lease.Id, now.AddSeconds(2));
        _vm.RefreshLeasesPage();

        Assert.Equal(2, _vm.LeaseEventRows.Count);
        Assert.Equal("lease.released", _vm.LeaseEventRows[0].Type);    // 新→旧
        Assert.Equal("lease.started", _vm.LeaseEventRows[1].Type);
        Assert.Equal(UiStrings.Get("Leases_Event_lease_released"), _vm.LeaseEventRows[0].TypeText);
        Assert.Equal("release-job", _vm.LeaseEventRows[0].Requester);

        // 活跃租约结束后自动选中同 Id 账本行 → 详情事件段按时间升序
        Assert.NotNull(_vm.SelectedLeaseLedger);
        Assert.Equal(lease.Id, _vm.SelectedLeaseLedger!.Id);
        var detail = _vm.LeaseDetailEventsText;
        int startedIdx = detail.IndexOf(UiStrings.Get("Leases_Event_lease_started"), StringComparison.Ordinal);
        int releasedIdx = detail.IndexOf(UiStrings.Get("Leases_Event_lease_released"), StringComparison.Ordinal);
        Assert.True(startedIdx >= 0, detail);
        Assert.True(releasedIdx > startedIdx, detail);
        Assert.Contains("task t-rel", detail);
        Assert.Contains(UiStrings.Get("Leases_Verdict_verified"), detail);
    }

    [Fact]
    public void EventTimeline_EmptyState_BudgetRejectedTaskEntity_AndUnknownTypeFallback()
    {
        _vm.RefreshLeasesPage();
        Assert.Empty(_vm.LeaseEventRows);
        Assert.True(_vm.HasNoLeaseEventRows);
        Assert.Contains("事件 0 条", _vm.LeaseEventSummary);
        Assert.Contains("evt-000000000000", _vm.LeaseEventSummary);
        Assert.False(_vm.HasLeaseDetail);
        Assert.Equal("", _vm.LeaseDetailEventsText);

        var req = Req("budget-job", gb: 12, taskId: "t-budget", project: "demo");
        var eval = new LeaseBudgetEvaluation
        {
            Exceeded = true,
            Scopes = new List<LeaseBudgetScopeUsage>
            {
                new() { Kind = "project", Target = "demo", BudgetMb = 8192, RequestedGb = 12,
                        CommittedAfterGb = 12, Exceeded = true }
            }
        };
        _vm.LeaseManager.RecordBudgetRejected(req, eval, DateTime.UtcNow);
        _vm.LeaseEventLog.Append(new LeaseEventEntry
        {
            Type = "lease.future_event", Entity = new LeaseEventEntity { Kind = "lease", Id = "future-1" },
            LeaseId = "future-1", Requester = "future-job", State = "active"
        });
        _vm.RefreshLeasesPage();

        Assert.Equal(2, _vm.LeaseEventRows.Count);
        Assert.Equal("lease.future_event", _vm.LeaseEventRows[0].Type);
        Assert.Equal(UiStrings.Get("Leases_Event_unknown"), _vm.LeaseEventRows[0].TypeText);
        var budgetRow = _vm.LeaseEventRows[1];
        Assert.Equal("lease.budget_rejected", budgetRow.Type);
        Assert.Equal(UiStrings.Get("Leases_Event_lease_budget_rejected"), budgetRow.TypeText);
        Assert.Equal("t-budget", budgetRow.ObjectText);
        Assert.Equal("budget-job", budgetRow.Requester);
        Assert.Equal("demo", budgetRow.ProjectText);
        Assert.Contains("task t-budget", budgetRow.DetailText);
        Assert.Contains("project:demo", budgetRow.DetailText);
        Assert.Contains("事件 2 条", _vm.LeaseEventSummary);
    }
}
