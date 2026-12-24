using System.Collections.ObjectModel;
using System.Reflection;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.89.0（T01）：空状态可见性必须来自显式布尔属性，且集合原地重建（Clear+Add）后要显式通知。
/// 背景：v0.88.1 之前空状态用 CollEmpty 绑 ObservableCollection，启动为空 → 显示文案后永不隐藏，
/// 已有数据仍被「当前没有可清理候选」遮挡（负责人截图确认）。
/// </summary>
public class EmptyStateTests : IDisposable
{
    private readonly string _dir;
    private readonly ConfigStore _config;
    private readonly MainViewModel _vm;

    public EmptyStateTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "empty-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _config = new ConfigStore(_dir);
        _vm = new MainViewModel(_config, new AuditLogger(_dir), new FeedbackStore(_dir), backgroundScan: false);
    }

    public void Dispose()
    {
        try { _vm.Shutdown(); } catch { }
        try { _vm.Audit.Flush(); } catch { }
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static void InvokePrivate(object target, string method)
    {
        var mi = target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(mi);
        mi!.Invoke(target, null);
    }

    private static void SetField(object target, string field, object value)
    {
        var fi = target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(fi);
        fi!.SetValue(target, value);
    }

    private static ProcessInfo P(int pid, string name, long wsMb = 10) => new()
    {
        Pid = pid,
        Name = name,
        ExecutablePath = $@"D:\tools\{name}.exe",
        StartTime = DateTime.Now.AddMinutes(-30),
        Category = ProcessCategory.ThirdPartyApp,
        Workload = WorkloadKind.Unknown,
        Memory = new MemoryMetrics
        {
            WorkingSetBytes = wsMb * 1024 * 1024,
            PrivateWorkingSetBytes = wsMb * 1024 * 1024,
            PrivateBytes = wsMb * 1024 * 1024,
            CommitBytes = wsMb * 1024 * 1024,
        },
    };

    [Fact]
    public void UnusedCandidates_EmptyStateFlips_WhenCollectionRebuiltInPlace()
    {
        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(_vm.HasNoUnusedCandidates);

        var cand = new UnusedCandidate
        {
            Process = P(4242, "dummyidle"),
            Reasons = new List<string> { "无前台窗口" },
            EstimatedReclaimableBytes = 10 * 1024 * 1024,
            EstimatedCommitReclaimableBytes = 10 * 1024 * 1024,
            SuggestedLevel = CleanupActionLevel.L1Trim,
        };
        SetField(_vm, "_lastUnused", new List<UnusedCandidate> { cand });
        changed.Clear();
        InvokePrivate(_vm, "RebuildUnused");

        Assert.False(_vm.HasNoUnusedCandidates);
        Assert.Single(_vm.UnusedCandidates);
        Assert.Contains(nameof(MainViewModel.HasNoUnusedCandidates), changed);

        SetField(_vm, "_lastUnused", new List<UnusedCandidate>());
        changed.Clear();
        InvokePrivate(_vm, "RebuildUnused");

        Assert.True(_vm.HasNoUnusedCandidates);
        Assert.Empty(_vm.UnusedCandidates);
        Assert.Contains(nameof(MainViewModel.HasNoUnusedCandidates), changed);
    }

    [Fact]
    public void AuditEntries_EmptyStateFlips_AfterReloadAudit()
    {
        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(_vm.HasNoAuditEntries);

        _vm.Audit.Log(new AuditEntry
        {
            Action = "TestAction",
            Target = "dummy (PID 1)",
            Level = "Manual",
            Result = "ok",
        });
        changed.Clear();
        _vm.ReloadAudit();

        Assert.False(_vm.HasNoAuditEntries);
        Assert.Single(_vm.AuditEntries);
        Assert.Contains(nameof(MainViewModel.HasNoAuditEntries), changed);
    }

    [Fact]
    public void FilteredProcesses_EmptyStateFlips_WhenFilteredCollectionChanges()
    {
        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(_vm.HasNoFilteredProcesses);

        var prop = typeof(MainViewModel).GetProperty(nameof(MainViewModel.Processes));
        Assert.NotNull(prop);
        prop!.SetValue(_vm, new ObservableCollection<ProcessInfo> { P(5151, "dummyproc") });
        changed.Clear();
        InvokePrivate(_vm, "ApplyFilter");

        Assert.False(_vm.HasNoFilteredProcesses);
        Assert.Single(_vm.FilteredProcesses);
        Assert.Contains(nameof(MainViewModel.HasNoFilteredProcesses), changed);
    }
}
