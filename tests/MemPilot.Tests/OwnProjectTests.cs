using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.89.0（T02）：「自有项目」第三种状态（独立归属：不是垃圾也不是普通保留）。
/// 覆盖：按 exe 路径/目录前缀登记、持久化、分类标记、候选排除（可清理/复核/自动处置/
/// 垃圾清扫/租约候选/批量压缩）、手动可越过、取消标记、复核队列聚合。
/// </summary>
public class OwnProjectTests : IDisposable
{
    private readonly string _dir;
    private readonly FeedbackStore _feedback;

    public OwnProjectTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "own-project-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _feedback = new FeedbackStore(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo P(int pid, string name, string path, ProcessCategory cat = ProcessCategory.ThirdPartyApp,
        long wsMb = 20, bool own = false) => new()
    {
        Pid = pid,
        Name = name,
        ExecutablePath = path,
        StartTime = DateTime.Now.AddMinutes(-30),
        Category = cat,
        Workload = WorkloadKind.Unknown,
        IsOwnProject = own,
        Memory = new MemoryMetrics
        {
            WorkingSetBytes = wsMb * 1024 * 1024,
            PrivateWorkingSetBytes = wsMb * 1024 * 1024,
            PrivateBytes = wsMb * 1024 * 1024,
            CommitBytes = wsMb * 1024 * 1024,
        },
    };

    // ================= FeedbackStore：登记/匹配/持久化/取消 =================

    [Fact]
    public void SetOwnProject_ProcessPath_MatchesSamePathAnyName_AndNotOtherPath()
    {
        const string path = @"D:\work\guiyi\bin\guiyi.exe";
        Assert.True(_feedback.SetOwnProject("guiyi", path));

        var reloaded = new FeedbackStore(_dir);   // 持久化后重新加载
        Assert.NotNull(reloaded.FindOwnProject("guiyi", path));
        Assert.NotNull(reloaded.FindOwnProject("other-name-same-path", path)); // 同路径覆盖全部进程
        Assert.Null(reloaded.FindOwnProject("guiyi", @"D:\work\other\guiyi.exe")); // 不同路径不误伤
        Assert.Single(reloaded.OwnProjects());
    }

    [Fact]
    public void SetOwnProject_Directory_MatchesPrefixOnly_WithBoundary()
    {
        Assert.True(_feedback.SetOwnProject("guiyi", @"D:\work\guiyi", directory: true));

        var reloaded = new FeedbackStore(_dir);
        Assert.NotNull(reloaded.FindOwnProject("guiyi", @"D:\work\guiyi\bin\guiyi.exe"));
        Assert.NotNull(reloaded.FindOwnProject("worker", @"D:\work\guiyi\sub\worker.exe"));
        Assert.Null(reloaded.FindOwnProject("guiyi", @"D:\work\guiyi2\bin\guiyi.exe"));   // 前缀兄弟目录不误伤
        Assert.Null(reloaded.FindOwnProject("guiyi", @"D:\work\other\guiyi.exe"));
        Assert.Equal("directory", reloaded.OwnProjects().Single().Scope);
    }

    [Fact]
    public void ClearOwnProject_RemovesExact_AndCoveringDirectoryEntry()
    {
        const string path = @"D:\work\guiyi\bin\guiyi.exe";
        _feedback.SetOwnProject("guiyi", path);
        Assert.Equal(1, _feedback.ClearOwnProject("guiyi", path));
        Assert.Null(_feedback.FindOwnProject("guiyi", path));
        Assert.Empty(new FeedbackStore(_dir).OwnProjects());

        _feedback.SetOwnProject("guiyi", @"D:\work\guiyi", directory: true);
        Assert.Equal(1, _feedback.ClearOwnProject("guiyi", path));   // 从目录内的进程取消 → 移除目录登记
        Assert.Null(_feedback.FindOwnProject("guiyi", path));
        Assert.Empty(_feedback.OwnProjects());
    }

    [Fact]
    public void SetOwnProject_EmptyPath_FallsBackToName_AndDirectoryRequiresPath()
    {
        Assert.True(_feedback.SetOwnProject("guiyi", ""));
        var reloaded = new FeedbackStore(_dir);
        Assert.NotNull(reloaded.FindOwnProject("guiyi", @"D:\some\where\guiyi.exe"));
        Assert.Null(reloaded.FindOwnProject("other", @"D:\some\where\other.exe"));

        Assert.False(_feedback.SetOwnProject("", "", directory: true));
        Assert.False(_feedback.SetOwnProject("", ""));
    }

    [Fact]
    public void SetOwnProject_Deduplicates_AndLegacyLoadKeepsIt()
    {
        _feedback.SetOwnProject("guiyi", @"D:\work\guiyi\bin\guiyi.exe");
        _feedback.SetOwnProject("guiyi", @"D:\work\guiyi\bin\guiyi.exe");
        Assert.Single(_feedback.OwnProjects());

        // 旧数据没有 MarkOwnProject 字段 → false；带该字段的空路径条目不会被 Load 清掉
        var legacyDir = Path.Combine(TestTmp.Dir, "own-legacy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(legacyDir);
        try
        {
            File.WriteAllText(Path.Combine(legacyDir, "feedback.json"), """
            [
              { "ProcessName": "oldkeep", "ExecutablePath": "C:\\old.exe", "MarkKeep": true },
              { "ProcessName": "guiyi", "ExecutablePath": "", "MarkOwnProject": true, "Scope": "process" }
            ]
            """);
            var store = new FeedbackStore(legacyDir);
            Assert.Equal(2, store.All().Count);
            Assert.NotNull(store.FindOwnProject("guiyi", @"D:\x\guiyi.exe"));
            Assert.Null(store.FindOwnProject("oldkeep", @"C:\old.exe"));
        }
        finally { try { Directory.Delete(legacyDir, true); } catch { } }
    }

    [Fact]
    public void OwnProjectHasPriority_OverKeepAndCleanableLabels()
    {
        const string path = @"D:\work\guiyi\bin\guiyi.exe";
        _feedback.Add(new FeedbackEntry { ProcessName = "guiyi", ExecutablePath = path, MarkCleanable = true });
        _feedback.SetOwnProject("guiyi", path);

        var reloaded = new FeedbackStore(_dir);
        Assert.NotNull(reloaded.FindOwnProject("guiyi", path));

        var engine = new ClassificationEngine(reloaded);
        var p = P(9001, "guiyi", path);
        engine.Classify(p, new(), new HashSet<string>());
        Assert.True(p.IsOwnProject, "自有项目独立归属必须生效");
        Assert.True(p.IsBlacklisted, "其他既有标签仍可展示，但不得改变自有项目语义");
    }

    // ================= 分类与执行时刻快照 =================

    [Fact]
    public void Classification_SetsIsOwnProject_ForPathAndDirectory_AndKeepsHardSafety()
    {
        _feedback.SetOwnProject("guiyi", @"D:\work\guiyi\bin\guiyi.exe");
        var engine = new ClassificationEngine(_feedback);

        var hit = P(9101, "guiyi", @"D:\work\guiyi\bin\guiyi.exe");
        engine.Classify(hit, new(), new HashSet<string>());
        Assert.True(hit.IsOwnProject);

        var miss = P(9102, "guiyi", @"D:\work\other\guiyi.exe");
        engine.Classify(miss, new(), new HashSet<string>());
        Assert.False(miss.IsOwnProject);

        _feedback.SetOwnProject("devdir", @"D:\work\dev", directory: true);
        var dirHit = P(9103, "worker", @"D:\work\dev\bin\worker.exe");
        engine.Classify(dirHit, new(), new HashSet<string>());
        Assert.True(dirHit.IsOwnProject);

        // 硬安全路径仍优先（系统进程受保护），同时保留自有项目展示标记
        _feedback.SetOwnProject("svchost", @"C:\Windows\System32\svchost.exe");
        var sys = P(9104, "svchost", @"C:\Windows\System32\svchost.exe", ProcessCategory.Unknown);
        engine.Classify(sys, new(), new HashSet<string>());
        Assert.True(sys.IsSystemProcess);
        Assert.True(sys.IsProtected);
        Assert.True(sys.IsOwnProject);
    }

    [Fact]
    public void WithClassification_PreservesIsOwnProject()
    {
        var start = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);
        var old = P(9200, "guiyi", @"D:\work\guiyi\bin\guiyi.exe");
        old.StartTime = start;
        old.IsOwnProject = true;
        var fresh = P(9200, "guiyi", @"D:\work\guiyi\bin\guiyi.exe");
        fresh.StartTime = start.AddMilliseconds(500);

        var merged = MainViewModel.WithClassification(fresh, new[] { old });
        Assert.True(merged.IsOwnProject);
    }

    // ================= 候选排除 & 手动可越过 =================

    [Fact]
    public void DisposalGuard_RejectsOwnProjectOnAutomatic_ButAllowsManualOverride()
    {
        var p = P(9300, "guiyi", @"D:\work\guiyi\bin\guiyi.exe", own: true);
        DisposalContext Ctx(bool manual) => new()
        {
            ForegroundPid = 0,
            AudioPids = new HashSet<int>(),
            MinAgeSeconds = 0,
            Now = DateTime.Now,
            ManualOverride = manual,
        };

        var auto = DisposalGuard.Check(p, DisposalKind.L1Trim, Ctx(false));
        Assert.False(auto.Allowed);
        Assert.Equal(DisposalReject.OwnProject, auto.Reason);

        var autoSuspend = DisposalGuard.Check(p, DisposalKind.L2Suspend, Ctx(false));
        Assert.False(autoSuspend.Allowed);
        Assert.Equal(DisposalReject.OwnProject, autoSuspend.Reason);

        Assert.True(DisposalGuard.Check(p, DisposalKind.L1Trim, Ctx(true)).Allowed);
        Assert.True(DisposalGuard.Check(p, DisposalKind.L2Suspend, Ctx(true)).Allowed);

        // TrimSelection 映射回既有粒度（/api/plan 的 excluded.byReason 契约不变）
        var reject = TrimSelection.ExplainUnsafe(p, 0, new HashSet<int>(), DateTime.Now,
            minAgeSeconds: 0);
        Assert.Equal(TrimSelection.TrimReject.Protected, reject);
    }

    [Fact]
    public void UnusedDetector_ExcludesOwnProject_ButStillFindsControl()
    {
        var detector = new UnusedDetector
        {
            Config = new AppConfig
            {
                UnusedCpuThresholdPercent = 100,
                UnusedIdleMinutes = 0,
                RequiredIdleObservations = 1,
                MinProcessAgeSeconds = 0,
                UnusedNoIoSeconds = 0,
                Whitelist = new List<string>(),
                Blacklist = new List<string>(),
            },
        };
        var control = P(9400, "dummyidle", @"D:\tools\dummyidle.exe");
        var own = P(9401, "guiyi", @"D:\work\guiyi\bin\guiyi.exe", own: true);

        var candidates = detector.DetectCore(new List<ProcessInfo> { control, own }, new SystemMemoryInfo(),
            foregroundPid: 0, audioPids: new HashSet<int>(), suspendedPids: new HashSet<int>(),
            ratesAlreadySampled: true);

        Assert.Contains(candidates, c => c.Process.Pid == 9400);
        Assert.DoesNotContain(candidates, c => c.Process.Pid == 9401);
    }

    [Fact]
    public void JunkSweeper_And_TrimSelection_And_LeasePlanner_ExcludeOwnProject()
    {
        var control = P(9500, "junkapp", @"C:\apps\junkapp.exe", ProcessCategory.Bloatware);
        var own = P(9501, "junkapp", @"C:\work\junkapp.exe", ProcessCategory.Bloatware, own: true);
        var procs = new List<ProcessInfo> { control, own };

        var plan = JunkSweeper.BuildPlan(procs, foregroundPid: 0, audioPids: new HashSet<int>(),
            whitelist: Array.Empty<string>(), minAgeSeconds: 0);
        Assert.Contains(plan, i => i.Process.Pid == 9500);
        Assert.DoesNotContain(plan, i => i.Process.Pid == 9501);

        var trim = TrimSelection.BuildSafeTrimSet(procs, foregroundPid: 0, audioPids: new HashSet<int>(),
            whitelist: Array.Empty<string>(), nowOverride: DateTime.Now);
        Assert.Contains(trim, i => i.Pid == 9500);
        Assert.DoesNotContain(trim, i => i.Pid == 9501);

        var suspend = LeaseHardPlanner.PickSuspendCandidates(procs, foregroundPid: 0,
            audioPids: new HashSet<int>(), now: DateTime.Now, whitelist: Array.Empty<string>(), minAgeSeconds: 0);
        Assert.Contains(suspend, i => i.Pid == 9500);
        Assert.DoesNotContain(suspend, i => i.Pid == 9501);
    }

    // ================= 复核队列聚合 =================

    [Fact]
    public void ReviewQueueBuilder_AggregatesSamePath_AndExcludesOwnProject()
    {
        var procs = new List<ProcessInfo>
        {
            P(9601, "guiyi", @"D:\work\guiyi\bin\guiyi.exe", ProcessCategory.Unknown, wsMb: 15),
            P(9602, "guiyi", @"D:\work\guiyi\bin\guiyi.exe", ProcessCategory.Unknown, wsMb: 15),
            P(9603, "guiyi", @"D:\work\guiyi\bin\guiyi.exe", ProcessCategory.Unknown, wsMb: 15),
            P(9604, "guiyi", @"D:\work\guiyi\bin\guiyi.exe", ProcessCategory.Unknown, wsMb: 15),
            P(9605, "other", @"D:\work\other\other.exe", ProcessCategory.Unknown, wsMb: 10),
            P(9606, "notunknown", @"D:\work\x\notunknown.exe", ProcessCategory.ThirdPartyApp, wsMb: 99),
        };

        var rows = ReviewQueueBuilder.Build(procs);
        Assert.Equal(2, rows.Count);
        var guiyi = rows.Single(r => r.ExecutablePath == @"D:\work\guiyi\bin\guiyi.exe");
        Assert.Equal(4, guiyi.ProcessCount);
        Assert.Equal("guiyi ×4", guiyi.DisplayName);
        Assert.Equal(60L * 1024 * 1024, guiyi.TotalWorkingSetBytes);
        Assert.Equal(new[] { 9601, 9602, 9603, 9604 }, guiyi.Processes.Select(p => p.Pid).ToArray());
        Assert.DoesNotContain(rows, r => r.Name == "notunknown");

        // 自有项目不进复核队列
        foreach (var p in procs.Take(4)) p.IsOwnProject = true;
        var afterOwn = ReviewQueueBuilder.Build(procs);
        Assert.DoesNotContain(afterOwn, r => r.Name == "guiyi");
        Assert.Single(afterOwn);
    }

    [Fact]
    public void ReviewQueueBuilder_EmptyPathFallsBackToName_AndCapsRows()
    {
        var byName = ReviewQueueBuilder.Build(new List<ProcessInfo>
        {
            P(9701, "noname", "", ProcessCategory.Unknown, wsMb: 5),
            P(9702, "noname", "", ProcessCategory.Unknown, wsMb: 7),
        });
        var row = Assert.Single(byName);
        Assert.Equal("noname ×2", row.DisplayName);
        Assert.Equal(12L * 1024 * 1024, row.TotalWorkingSetBytes);

        var many = new List<ProcessInfo>();
        for (int i = 0; i < 20; i++)
            many.Add(P(9800 + i, "app" + i, $@"D:\apps\app{i}\app{i}.exe", ProcessCategory.Unknown, wsMb: 100 - i));
        var capped = ReviewQueueBuilder.Build(many);
        Assert.Equal(ReviewQueueBuilder.MaxRows, capped.Count);
        Assert.Equal("app0", capped[0].Name);   // 合计工作集降序
    }

    // ================= VM：登记/取消/设置页管理 =================

    [Fact]
    public void MainViewModel_MarkAndClearOwnProject_UpdatesEntriesAndStore()
    {
        var dir = Path.Combine(TestTmp.Dir, "own-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var vm = new MainViewModel(new ConfigStore(dir), new AuditLogger(dir), new FeedbackStore(dir), backgroundScan: false);
        try
        {
            Assert.True(vm.HasNoOwnProjects);
            var p = P(9900, "guiyi", @"D:\work\guiyi\bin\guiyi.exe");
            Assert.True(vm.MarkOwnProject(p));
            Assert.True(p.IsOwnProject);
            Assert.False(vm.HasNoOwnProjects);
            Assert.Single(vm.OwnProjectEntries);
            Assert.NotNull(vm.Feedback.FindOwnProject(p.Name, p.ExecutablePath));

            Assert.True(vm.ClearOwnProject(p));
            Assert.False(p.IsOwnProject);
            Assert.True(vm.HasNoOwnProjects);
            Assert.Empty(vm.OwnProjectEntries);
            Assert.Null(vm.Feedback.FindOwnProject(p.Name, p.ExecutablePath));

            // 设置页按条目移除（程序未运行也可撤销）
            Assert.True(vm.MarkOwnProject(p));
            var entry = vm.OwnProjectEntries.Single();
            Assert.True(vm.RemoveOwnProjectEntry(entry));
            Assert.True(vm.HasNoOwnProjects);
        }
        finally
        {
            try { vm.Shutdown(); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
