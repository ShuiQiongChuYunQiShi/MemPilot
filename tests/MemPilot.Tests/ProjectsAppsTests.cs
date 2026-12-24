using System.Reflection;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.89.0（T03）：项目页「本地项目 / 第三方应用」双分区——第三方应用复用占用账本应用族行，
/// 与主页同一轮快照构建；空状态用布尔属性；行对象按 Key 复用（点击/展开稳定）；选中按 Key 保持。
/// </summary>
public class ProjectsAppsTests : IDisposable
{
    private readonly string _dir;
    private readonly MainViewModel _vm;

    public ProjectsAppsTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "projects-apps-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _vm = new MainViewModel(new ConfigStore(_dir), new AuditLogger(_dir), new FeedbackStore(_dir), backgroundScan: false);
    }

    public void Dispose()
    {
        try { _vm.Shutdown(); } catch { }
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo P(int pid, string name, string path, long wsMb = 100) => new()
    {
        Pid = pid,
        Name = name,
        ExecutablePath = path,
        StartTime = DateTime.Now.AddHours(-1),
        Category = ProcessCategory.ThirdPartyApp,
        Workload = WorkloadKind.Unknown,
        Memory = new MemoryMetrics
        {
            WorkingSetBytes = wsMb * 1024 * 1024,
            PrivateWorkingSetBytes = wsMb * 1024 * 1024,
            PrivateBytes = wsMb * 1024 * 1024,
            CommitBytes = wsMb * 1024 * 1024,
            CpuPercent = 1.0,
        },
    };

    private void SetProcs(List<ProcessInfo> procs)
    {
        var fi = typeof(MainViewModel).GetField("_lastProcs", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(fi);
        fi!.SetValue(_vm, procs);
    }

    private void RebuildOccupancy()
    {
        var mi = typeof(MainViewModel).GetMethod("RebuildOccupancyLedger", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(mi);
        mi!.Invoke(_vm, null);
    }

    [Fact]
    public void ThirdPartyAppRows_AreBuiltFromSameSnapshot_AsAppFamiliesOnly()
    {
        var procs = new List<ProcessInfo>
        {
            P(101, "Weixin.exe", @"C:\apps\weixin\Weixin.exe", 300),
            P(102, "WeChatAppEx.exe", @"C:\apps\weixin\WeChatAppEx.exe", 100),
            P(201, "chrome", @"C:\apps\chrome\chrome.exe", 500),
        };
        SetProcs(procs);
        RebuildOccupancy();

        Assert.False(_vm.HasNoThirdPartyAppRows);
        Assert.True(_vm.HasThirdPartyAppRows);
        Assert.All(_vm.ThirdPartyAppRows, r => Assert.Equal(OccupancyLedger.KindApp, r.Kind));
        Assert.Contains(_vm.ThirdPartyAppRows, r => r.Key == "app:weixin");
        Assert.DoesNotContain(_vm.ThirdPartyAppRows, r => r.Kind == OccupancyLedger.KindProject);

        var weixin = _vm.ThirdPartyAppRows.Single(r => r.Key == "app:weixin");
        Assert.Equal(2, weixin.Processes.Count);
        Assert.Equal(400L * 1024 * 1024, ParseBytes(weixin.MemoryText));
        Assert.NotEmpty(weixin.Processes);
        Assert.False(string.IsNullOrWhiteSpace(_vm.ThirdPartyAppsSummaryText));

        // 与主页同一轮快照：app 行数字一致
        var homeWeixin = _vm.OccupancyRows.Single(r => r.Key == "app:weixin");
        Assert.Equal(weixin.Processes.Count, homeWeixin.Processes.Count);
        Assert.Equal(weixin.MemoryText, homeWeixin.MemoryText);
    }

    [Fact]
    public void ThirdPartyAppRows_ReuseRowObjects_AndKeepSelectionByKey()
    {
        var procs = new List<ProcessInfo>
        {
            P(301, "chrome", @"C:\apps\chrome\chrome.exe", 200),
            P(302, "weixin", @"C:\apps\weixin\weixin.exe", 150),
        };
        SetProcs(procs);
        RebuildOccupancy();

        var row = _vm.ThirdPartyAppRows.Single(r => r.Key == "app:chrome");
        _vm.SelectedThirdPartyApp = row;
        Assert.True(_vm.HasSelectedThirdPartyApp);

        // 行集合重建（ListBox 可能把 SelectedItem 推 null）：按 Key 保持选中
        _vm.SelectedThirdPartyApp = null;
        Assert.Same(row, _vm.SelectedThirdPartyApp);
        Assert.True(_vm.HasSelectedThirdPartyApp);

        // 下一轮重建：同 Key 行对象复用（按钮按下/抬起不跨对象）
        RebuildOccupancy();
        var again = _vm.ThirdPartyAppRows.Single(r => r.Key == "app:chrome");
        Assert.Same(row, again);
        Assert.Same(row, _vm.SelectedThirdPartyApp);
    }

    [Fact]
    public void ThirdPartyAppRows_EmptyState_AndSelectionClearedWhenGone()
    {
        SetProcs(new List<ProcessInfo> { P(401, "chrome", @"C:\apps\chrome\chrome.exe", 200) });
        RebuildOccupancy();
        _vm.SelectedThirdPartyApp = _vm.ThirdPartyAppRows.Single();

        SetProcs(new List<ProcessInfo>());
        RebuildOccupancy();

        Assert.True(_vm.HasNoThirdPartyAppRows);
        Assert.False(_vm.HasThirdPartyAppRows);
        Assert.Empty(_vm.ThirdPartyAppRows);
        Assert.Null(_vm.SelectedThirdPartyApp);
        Assert.False(_vm.HasSelectedThirdPartyApp);
        Assert.Equal("", _vm.ThirdPartyAppsSummaryText);
    }

    [Fact]
    public void ExternalProjectRows_Set_RaisesHasNoExternalProjectsChange()
    {
        File.WriteAllText(Path.Combine(_dir, "external-projects.json"), """
        {"schemaVersion":1,"generatedAt":"2026-12-24T00:00:00Z","source":"test","projects":[{"id":"demo","name":"Demo","kind":"job","root":"D:\\work\\demo","memoryBudgetMb":512,"vramBudgetMb":null,"ports":[],"units":[]}]}
        """);
        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(_vm.HasNoExternalProjects);

        _vm.RefreshExternalProjects();

        Assert.False(_vm.HasNoExternalProjects);
        Assert.Single(_vm.ExternalProjectRows);
        Assert.Contains(nameof(MainViewModel.HasNoExternalProjects), changed);
    }

    private static long ParseBytes(string text)
    {
        // FormatBytes: "400.0 MB"
        var parts = text.Split(' ');
        var v = double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
        var unit = parts[1];
        double mul = unit switch
        {
            "KB" => 1024.0,
            "MB" => 1024.0 * 1024,
            "GB" => 1024.0 * 1024 * 1024,
            "TB" => 1024.0 * 1024 * 1024 * 1024,
            _ => 1.0,
        };
        return (long)Math.Round(v * mul);
    }
}
