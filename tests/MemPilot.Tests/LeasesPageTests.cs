using System.Text.RegularExpressions;
using MemPilot.Localization;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.92.0：租约页 VM——活跃/排队/最近行、空态布尔、选中保持、取消排队、摘要/腾挪 holder/让位建议。
/// 不触真实 API/进程（直接操作 LeaseManager 账本）。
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
        bool preemptible = true, int wait = 60, string? project = null) => new()
        {
            Requester = requester,
            TargetAvailableGb = gb,
            Priority = priority,
            Preemptible = preemptible,
            WaitSeconds = wait,
            Project = project,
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
        Assert.Empty(_vm.LeaseRecentRows);
        Assert.True(_vm.HasNoLeaseActiveRows);
        Assert.True(_vm.HasNoLeaseQueueRows);
        Assert.True(_vm.HasNoLeaseRecentRows);
        Assert.False(_vm.HasSelectedLeaseQueue);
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
        Assert.Equal("cancelled", _vm.LeaseRecentRows[0].State);
        Assert.Equal(UiStrings.Get("Leases_Recent_cancelled"), _vm.LeaseRecentRows[0].StateText);

        // 再点取消：未选中 → 提示；选中后取消剩下的 high → 队列空
        Assert.False(_vm.CancelSelectedQueuedLease());
        Assert.Contains("请先在排队表中选中", _vm.ActionStatus);

        _vm.SelectedLeaseQueue = _vm.LeaseQueueRows[0];
        Assert.True(_vm.CancelSelectedQueuedLease());
        Assert.Empty(_vm.LeaseQueueRows);
        Assert.True(_vm.HasNoLeaseQueueRows);
        Assert.Equal(2, _vm.LeaseRecentRows.Count);                 // 最新在前：high 刚取消
        Assert.Equal("high", _vm.LeaseRecentRows[0].Requester);
        Assert.Equal("low", _vm.LeaseRecentRows[1].Requester);
        Assert.Equal("cancelled", _vm.LeaseManager.FindQueueResult(high.Id)!.State);
    }

    [Fact]
    public void RecentRows_NewestFirst_WithTimedOutAndCancelled()
    {
        var now = DateTime.UtcNow;
        var a = _vm.LeaseManager.TryEnqueue(Req("timeout-job", wait: 1), now)!;
        var b = _vm.LeaseManager.TryEnqueue(Req("cancel-job", wait: 60), now)!;
        Assert.NotNull(_vm.LeaseManager.CancelQueued(b.Id, now.AddSeconds(2)));
        Assert.Single(_vm.LeaseManager.ExpireQueued(now.AddSeconds(60)));
        Assert.Equal(a.Id, _vm.LeaseManager.FindQueueResult(a.Id)!.Id);

        _vm.RefreshLeasesPage();

        Assert.True(_vm.HasNoLeaseQueueRows);
        Assert.Equal(2, _vm.LeaseRecentRows.Count);
        Assert.Equal(UiStrings.Get("Leases_Recent_timed_out"), _vm.LeaseRecentRows[0].StateText);
        Assert.Equal("timed_out", _vm.LeaseRecentRows[0].State);
        Assert.Equal(UiStrings.Get("Leases_Recent_cancelled"), _vm.LeaseRecentRows[1].StateText);
        Assert.Equal("cancel-job", _vm.LeaseRecentRows[1].Requester);
        Assert.False(_vm.HasNoLeaseRecentRows);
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
}
