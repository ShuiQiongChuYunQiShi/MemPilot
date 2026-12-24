using System.Reflection;
using MemPilot.Helpers;
using MemPilot.Localization;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.90.0（程序管理 II）：程序总览——已安装软件清单（programs.json 成页）、
/// Windows 服务只读盘点、启动项增强（来源/影响/恢复账本）、跨页分类/归属统一。
/// 纯函数 + VM 行构建/筛选/选择保持；不碰真实注册表/服务（除 RefreshStartupEntries 的只读枚举）。
/// </summary>
public class ProgramOverviewTests : IDisposable
{
    private readonly string _dir;
    private readonly FeedbackStore _feedback;
    private readonly MainViewModel _vm;

    public ProgramOverviewTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "program-overview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _feedback = new FeedbackStore(_dir);
        _vm = new MainViewModel(new ConfigStore(_dir), new AuditLogger(_dir), _feedback, backgroundScan: false);
    }

    public void Dispose()
    {
        try { _vm.Shutdown(); } catch { }
        try { _vm.Audit.Flush(); } catch { }
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static void SetField(object target, string name, object value)
    {
        var fi = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(fi);
        fi!.SetValue(target, value);
    }

    private static void InvokePrivate(object target, string name)
    {
        var mi = target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(mi);
        mi!.Invoke(target, null);
    }

    private static ProcessInfo P(int pid, string name, string path, long wsMb = 50) => new()
    {
        Pid = pid,
        Name = name,
        ExecutablePath = path,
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

    // ================= 纯函数：归属统一 =================

    [Fact]
    public void ProgramInventory_OwnershipPriority_OwnProjectThenKeepThenCleanableThenSystem()
    {
        const string guiyi = @"D:\work\guiyi\bin\guiyi.exe";
        Assert.True(_feedback.SetOwnProject("guiyi", guiyi));
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "keepme", ExecutablePath = @"D:\apps\keepme.exe", MarkKeep = true, Scope = "process",
        });
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "cleanme", ExecutablePath = @"D:\apps\cleanme.exe", MarkCleanable = true, Scope = "process",
        });
        // 同路径即使同时有可清理标记，自有项目仍是最高优先级（独立归属状态）
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "guiyi", ExecutablePath = guiyi, MarkCleanable = true, Scope = "process",
        });

        Assert.Equal(ProgramOwnership.OwnProject, ProgramInventory.ResolveOwnership("guiyi", guiyi, _feedback));
        Assert.Equal(ProgramOwnership.Keep, ProgramInventory.ResolveOwnership("keepme", @"D:\apps\keepme.exe", _feedback));
        Assert.Equal(ProgramOwnership.Cleanable, ProgramInventory.ResolveOwnership("cleanme", @"D:\apps\cleanme.exe", _feedback));
        Assert.Equal(ProgramOwnership.None, ProgramInventory.ResolveOwnership("other", @"D:\apps\other.exe", _feedback));

        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.True(ProgramInventory.IsSystemPath(Path.Combine(win, "System32", "svchost.exe")));
        Assert.Equal(ProgramOwnership.System,
            ProgramInventory.ResolveOwnership("svchost", Path.Combine(win, "System32", "svchost.exe"), _feedback));
        Assert.False(ProgramInventory.IsSystemPath(@"C:\Program Files\App\app.exe"));
    }

    [Fact]
    public void ProgramInventory_MatchRunning_ExactFirst_ThenDirectoryPrefixWithBoundary()
    {
        var procs = new List<ProcessInfo>
        {
            P(1, "foo", @"C:\apps\foo\foo.exe"),
            P(2, "helper", @"C:\apps\foo\helper\helper.exe"),
            P(3, "other", @"C:\apps\foobar\other.exe"),
        };

        // 目录前缀带分隔符边界：foobar 不算 foo 目录
        var byDir = ProgramInventory.MatchRunning(procs, "", @"C:\apps\foo");
        Assert.Equal(new[] { 1, 2 }, byDir.Select(p => p.Pid).OrderBy(x => x).ToArray());

        // exe 精确优先：只返回 foo.exe，不再纳入目录下其它进程
        var byExe = ProgramInventory.MatchRunning(procs, @"C:\apps\foo\foo.exe", @"C:\apps\foo");
        Assert.Equal(new[] { 1 }, byExe.Select(p => p.Pid).ToArray());

        Assert.Empty(ProgramInventory.MatchRunning(procs, "", ""));
        Assert.Equal("guiyi", ProgramInventory.StemOf(@"D:\work\guiyi\bin\guiyi.exe"));
        Assert.Equal("", ProgramInventory.StemOf(""));

        // v0.90.0：共享目录（System32 / Program Files 根 / 盘符根）不做目录前缀猜测——
        // 否则开始菜单里 InstallLocation=System32 的条目会把上百个系统进程算成自己正在运行。
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.True(ProgramInventory.IsSharedDirectory(Path.Combine(win, "System32")));
        Assert.True(ProgramInventory.IsSharedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.False(ProgramInventory.IsSharedDirectory(@"C:\Program Files\SomeApp"));
        var sysProcs = new List<ProcessInfo>
        {
            P(10, "svchost", Path.Combine(win, "System32", "svchost.exe")),
            P(11, "narrator", Path.Combine(win, "System32", "narrator.exe")),
        };
        Assert.Empty(ProgramInventory.MatchRunning(sysProcs, "", Path.Combine(win, "System32")));
        Assert.Equal(new[] { 11 }, ProgramInventory.MatchRunning(sysProcs, Path.Combine(win, "System32", "narrator.exe"), Path.Combine(win, "System32"))
            .Select(p => p.Pid).ToArray());   // exe 精确匹配仍然有效
        Assert.Empty(ProgramInventory.MatchRunning(procs, "", "C:\\Program Files")); // 共享根不猜
    }

    // ================= 纯函数：服务只读映射 =================

    [Fact]
    public void ServiceInventory_MapsStatesStartTypesAndBinaryPath()
    {
        Assert.Equal("Service_State_Running", ServiceInventory.StateKey(ServiceInventory.StateRunning));
        Assert.Equal("Service_State_Stopped", ServiceInventory.StateKey(ServiceInventory.StateStopped));
        Assert.Equal("Service_State_Paused", ServiceInventory.StateKey(ServiceInventory.StatePaused));
        Assert.Equal("Service_State_Unknown", ServiceInventory.StateKey(9999));
        Assert.Equal("Service_Start_Auto", ServiceInventory.StartTypeKey(ServiceInventory.StartAuto));
        Assert.Equal("Service_Start_Manual", ServiceInventory.StartTypeKey(ServiceInventory.StartDemand));
        Assert.Equal("Service_Start_Disabled", ServiceInventory.StartTypeKey(ServiceInventory.StartDisabled));
        Assert.Equal("Service_Start_Boot", ServiceInventory.StartTypeKey(ServiceInventory.StartBoot));

        var running = new ServiceInfo { State = ServiceInventory.StateRunning, StartType = ServiceInventory.StartAuto };
        Assert.True(ServiceInventory.IsRunning(running));
        Assert.True(ServiceInventory.IsAutoStart(running));
        Assert.False(ServiceInventory.IsManual(running));
        Assert.False(ServiceInventory.IsDisabled(running));

        Assert.True(ServiceInventory.IsManual(new ServiceInfo { StartType = ServiceInventory.StartDemand }));
        Assert.True(ServiceInventory.IsDisabled(new ServiceInfo { StartType = ServiceInventory.StartDisabled }));

        Assert.Equal(@"C:\Program Files\App\svc.exe", ServiceInventory.ResolveBinaryPath(@"""C:\Program Files\App\svc.exe"" -run"));
        Assert.Equal(@"C:\Program Files\App\x.exe", ServiceInventory.ResolveBinaryPath(@"C:\Program Files\App\x.exe /service"));
        Assert.Equal("", ServiceInventory.ResolveBinaryPath(""));
    }

    // ================= 纯函数：启动项影响分类 =================

    [Fact]
    public void StartupImpact_ClassifiesSources_AndReadOnlyKinds()
    {
        var run = new StartupEntry { Source = StartupSource.RunKey, CanDisable = true };
        var folder = new StartupEntry { Source = StartupSource.StartupFolder, CanDisable = true };
        var runOnce = new StartupEntry { Source = StartupSource.RunOnceKey, CanDisable = false };
        var task = new StartupEntry { Source = StartupSource.ScheduledTask };
        var svc = new StartupEntry { Source = StartupSource.Service };

        Assert.Equal(StartupImpactLevel.Reversible, StartupImpact.LevelOf(run));
        Assert.Equal(StartupImpactLevel.Reversible, StartupImpact.LevelOf(folder));
        Assert.Equal(StartupImpactLevel.RunOnce, StartupImpact.LevelOf(runOnce));
        Assert.Equal(StartupImpactLevel.ReadOnlyTask, StartupImpact.LevelOf(task));
        Assert.Equal(StartupImpactLevel.ReadOnlyService, StartupImpact.LevelOf(svc));

        Assert.False(StartupImpact.IsReadOnly(run));
        Assert.True(StartupImpact.IsReadOnly(runOnce));
        Assert.True(StartupImpact.IsReadOnly(task));
        Assert.True(StartupImpact.IsReadOnly(svc));

        Assert.True(StartupImpact.IsSystemEntry(svc));
        Assert.True(StartupImpact.IsSystemEntry(task));
        Assert.Equal("Startup_Impact_Reversible", StartupImpact.LevelTextKey(StartupImpactLevel.Reversible));
        Assert.Equal("Startup_Impact_ReadOnlyTask", StartupImpact.LevelTextKey(StartupImpactLevel.ReadOnlyTask));
        Assert.Equal("Startup_Impact_ReadOnlyService", StartupImpact.LevelTextKey(StartupImpactLevel.ReadOnlyService));
        Assert.Equal("Startup_Impact_RunOnce", StartupImpact.LevelTextKey(StartupImpactLevel.RunOnce));
    }

    // ================= VM：已安装软件行构建 / 搜索筛选 / 选中保持 / 自有项目标记 =================

    [Fact]
    public void ProgramRows_BuildFromCatalog_WithRunningOwnershipAndFilters()
    {
        InvokePrivate(_vm, "RebuildProgramRows");
        Assert.Empty(_vm.ProgramRows);
        Assert.True(_vm.HasNoProgramRows);
        Assert.Equal(UiStrings.Get("Programs_EmptyCatalog"), _vm.ProgramsEmptyText);

        _vm.ProgramCatalog.Index(new InstalledProgram
        {
            DisplayName = "Guiyi", Publisher = "Me", Version = "1.0",
            ExecutablePath = @"D:\work\guiyi\bin\guiyi.exe", InstallLocation = @"D:\work\guiyi",
            Source = "registry", EstimatedSizeBytes = 10 * 1024 * 1024, InstallDate = "20240102",
            UninstallString = "uninst.exe",
        });
        _vm.ProgramCatalog.Index(new InstalledProgram
        {
            DisplayName = "KeepApp", Publisher = "X", ExecutablePath = @"D:\apps\keep\keep.exe", Source = "registry",
        });
        _vm.ProgramCatalog.Index(new InstalledProgram
        {
            DisplayName = "IdleApp", Publisher = "Y", InstallLocation = @"C:\Program Files\Idle", Source = "registry",
        });
        _feedback.SetOwnProject("guiyi", @"D:\work\guiyi\bin\guiyi.exe");
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "keep", ExecutablePath = @"D:\apps\keep\keep.exe", MarkKeep = true, Scope = "process",
        });
        SetField(_vm, "_lastProcs", new List<ProcessInfo>
        {
            P(11, "guiyi", @"D:\work\guiyi\bin\guiyi.exe", 100),
            P(12, "guiyi", @"D:\work\guiyi\bin\guiyi.exe", 50),
            P(21, "keep", @"D:\apps\keep\keep.exe", 30),
        });

        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        InvokePrivate(_vm, "RebuildProgramRows");

        Assert.Equal(3, _vm.ProgramRows.Count);
        Assert.False(_vm.HasNoProgramRows);
        Assert.Contains(nameof(MainViewModel.HasNoProgramRows), changed);

        var guiyi = _vm.ProgramRows.First(r => r.DisplayName == "Guiyi");
        Assert.Equal(ProgramOwnership.OwnProject, guiyi.Ownership);
        Assert.Equal(ProgramOwnership.OwnProject, _vm.ProgramRows.First(r => r.ProcessName == "guiyi").Ownership);
        Assert.True(guiyi.IsRunning);
        Assert.Equal(2, guiyi.RunningCount);
        Assert.NotEqual("—", guiyi.RunningWorkingSetText);
        Assert.Equal("2024-01-02", guiyi.InstallDateText);
        Assert.Contains("10", guiyi.SizeText);
        Assert.Equal("uninst.exe", guiyi.UninstallCommand);
        Assert.True(guiyi.CanMarkOwn);

        var keep = _vm.ProgramRows.First(r => r.DisplayName == "KeepApp");
        Assert.Equal(ProgramOwnership.Keep, keep.Ownership);
        var idle = _vm.ProgramRows.First(r => r.DisplayName == "IdleApp");
        Assert.False(idle.IsRunning);
        Assert.Equal("—", idle.RunningCountText);
        Assert.Equal(ProgramOwnership.None, idle.Ownership);
        Assert.False(idle.CanMarkOwn);   // 无 exe 路径不可按路径登记
        Assert.NotEqual("", _vm.ProgramSummaryText);

        // 运行中筛选
        _vm.ProgramFilter = "running";
        Assert.Equal(2, _vm.ProgramRows.Count);
        Assert.DoesNotContain(_vm.ProgramRows, r => r.DisplayName == "IdleApp");

        // 保留筛选
        _vm.ProgramFilter = "keep";
        var onlyKeep = Assert.Single(_vm.ProgramRows);
        Assert.Equal("KeepApp", onlyKeep.DisplayName);

        // 搜索（名称/发布者/路径都进 SearchText）
        _vm.ProgramFilter = "all";
        _vm.ProgramSearchText = "D:\\apps\\keep";
        Assert.Single(_vm.ProgramRows);
        Assert.Equal("KeepApp", _vm.ProgramRows[0].DisplayName);

        // 选中 + 重建后按 Key 保持 + 无匹配时空状态布尔翻转
        _vm.ProgramSearchText = "";
        _vm.ProgramFilter = "own";
        var ownRow = Assert.Single(_vm.ProgramRows);
        _vm.SelectedProgram = ownRow;
        Assert.True(_vm.HasSelectedProgram);
        Assert.False(_vm.HasNoSelectedProgram);
        Assert.True(_vm.HasUninstallCommand);
        InvokePrivate(_vm, "RebuildProgramRows");
        Assert.NotNull(_vm.SelectedProgram);
        Assert.Equal(ownRow.Key, _vm.SelectedProgram!.Key);

        changed.Clear();
        _vm.ProgramFilter = "all";
        _vm.ProgramSearchText = "no-such-program-zzz";
        Assert.True(_vm.HasNoProgramRows);
        Assert.Contains(nameof(MainViewModel.HasNoProgramRows), changed);
        Assert.Equal(UiStrings.Get("Programs_EmptyFiltered"), _vm.ProgramsEmptyText);
    }

    [Fact]
    public void ProgramRows_DetailSelection_AndMarkClearOwnProject()
    {
        _vm.ProgramCatalog.Index(new InstalledProgram
        {
            DisplayName = "KeepApp", Publisher = "X", ExecutablePath = @"D:\apps\keep\keep.exe",
            Source = "registry", UninstallString = "uninst.exe /S",
        });
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "keep", ExecutablePath = @"D:\apps\keep\keep.exe", MarkKeep = true, Scope = "process",
        });
        InvokePrivate(_vm, "RebuildProgramRows");

        var row = Assert.Single(_vm.ProgramRows);
        Assert.Equal(ProgramOwnership.Keep, row.Ownership);
        _vm.SelectedProgram = row;
        Assert.True(_vm.HasSelectedProgram);
        Assert.True(_vm.HasUninstallCommand);
        Assert.True(_vm.SelectedProgramCanMarkOwn);
        Assert.False(_vm.SelectedProgramCanClearOwn);

        Assert.True(_vm.MarkOwnProjectForRow(row));
        Assert.NotNull(_feedback.FindOwnProject("keep", @"D:\apps\keep\keep.exe"));
        var afterMark = Assert.Single(_vm.ProgramRows);
        Assert.Equal(ProgramOwnership.OwnProject, afterMark.Ownership);
        Assert.True(_vm.SelectedProgramCanClearOwn);
        Assert.False(_vm.SelectedProgramCanMarkOwn);

        Assert.True(_vm.ClearOwnProjectForRow(_vm.SelectedProgram!));
        Assert.Null(_feedback.FindOwnProject("keep", @"D:\apps\keep\keep.exe"));
        var afterClear = Assert.Single(_vm.ProgramRows);
        Assert.Equal(ProgramOwnership.Keep, afterClear.Ownership);
    }

    // ================= VM：服务只读盘点 =================

    [Fact]
    public void ServiceRows_BuildFromSnapshot_SortingFiltersAndSelection()
    {
        SetField(_vm, "_lastProcs", new List<ProcessInfo>
        {
            P(500, "svchost", @"C:\Windows\System32\svchost.exe"),
        });
        SetField(_vm, "_lastServices", new List<ServiceInfo>
        {
            new()
            {
                Name = "Dhcp", DisplayName = "DHCP Client", State = ServiceInventory.StateRunning,
                StartType = ServiceInventory.StartAuto, Pid = 500,
                BinaryPath = @"C:\Windows\System32\svchost.exe -k LocalServiceNetworkRestricted",
            },
            new()
            {
                Name = "ManualSvc", DisplayName = "Manual Service", State = ServiceInventory.StateStopped,
                StartType = ServiceInventory.StartDemand, Pid = 0, BinaryPath = @"C:\Program Files\App\manual.exe",
            },
            new()
            {
                Name = "DriverX", DisplayName = "Driver X", State = ServiceInventory.StateRunning,
                StartType = ServiceInventory.StartBoot, Pid = 0, BinaryPath = @"C:\Windows\System32\drivers\x.sys",
                IsDriver = true,
            },
        });
        InvokePrivate(_vm, "RebuildServiceRows");

        Assert.Equal(3, _vm.ServiceRows.Count);
        Assert.Equal("Dhcp", _vm.ServiceRows[0].Name);   // 运行中 + 自动 排最前
        var dhcp = _vm.ServiceRows.First(r => r.Name == "Dhcp");
        Assert.True(dhcp.IsRunning);
        Assert.True(dhcp.IsAuto);
        Assert.Equal("500", dhcp.PidText);
        Assert.Equal("svchost", dhcp.ProcessName);
        Assert.Equal(UiStrings.Get("Service_State_Running"), dhcp.StateText);
        Assert.Equal(UiStrings.Get("Service_Start_Auto"), dhcp.StartTypeText);
        var manual = _vm.ServiceRows.First(r => r.Name == "ManualSvc");
        Assert.True(manual.IsManual);
        Assert.Equal("—", manual.PidText);
        var driver = _vm.ServiceRows.First(r => r.Name == "DriverX");
        Assert.True(driver.IsDriver);
        Assert.Equal(UiStrings.Get("Service_DriverYes"), driver.DriverText);

        _vm.SelectedService = dhcp;
        _vm.ServiceFilter = "driver";
        var onlyDriver = Assert.Single(_vm.ServiceRows);
        Assert.Equal("DriverX", onlyDriver.Name);
        Assert.Null(_vm.SelectedService);   // 筛选后被移除，选中清空

        _vm.ServiceFilter = "running";
        Assert.Equal(2, _vm.ServiceRows.Count);
        _vm.ServiceFilter = "auto";
        Assert.Equal("Dhcp", Assert.Single(_vm.ServiceRows).Name);
        _vm.ServiceFilter = "manual";
        Assert.Equal("ManualSvc", Assert.Single(_vm.ServiceRows).Name);
        _vm.ServiceFilter = "disabled";
        Assert.True(_vm.HasNoServiceRows);
        Assert.Equal(UiStrings.Get("Service_EmptyFiltered"), _vm.ServiceEmptyText);
    }

    // ================= VM：启动项增强（影响/来源/筛选/账本） =================

    [Fact]
    public void StartupRows_ImpactFiltersAndEmptyStates()
    {
        SetField(_vm, "_lastStartupEntries", new List<StartupEntry>
        {
            new()
            {
                Id = "run|hkcu|guiyi", Name = "GuiyiAuto", Source = StartupSource.RunKey, SourceLabel = "HKCU Run",
                CanDisable = true, Enabled = true, ExecutablePath = @"D:\work\guiyi\bin\guiyi.exe",
                Command = "\"D:\\work\\guiyi\\bin\\guiyi.exe\"", Hive = "HKCU",
                KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName = "GuiyiAuto", RunningPid = 11,
            },
            new()
            {
                Id = "run|hkcu|disabled", Name = "OffAuto", Source = StartupSource.RunKey, SourceLabel = "HKCU Run",
                CanDisable = true, Enabled = false, ExecutablePath = @"D:\apps\off\off.exe", Command = "off.exe",
                Hive = "HKCU", KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName = "OffAuto",
            },
            new()
            {
                Id = "task|update", Name = "UpdateTask", Source = StartupSource.ScheduledTask,
                SourceLabel = "Scheduled Task", Enabled = true, ExecutablePath = @"C:\Windows\System32\cmd.exe",
                Command = @"C:\Windows\System32\cmd.exe /c upd",
            },
            new()
            {
                Id = "svc|dhcp", Name = "Dhcp", Source = StartupSource.Service, SourceLabel = "Service (auto)",
                Enabled = true, CanDisable = false, ExecutablePath = @"C:\Windows\System32\svchost.exe",
                Command = @"C:\Windows\System32\svchost.exe",
            },
        });
        _feedback.SetOwnProject("guiyi", @"D:\work\guiyi\bin\guiyi.exe");
        InvokePrivate(_vm, "RebuildStartupRows");

        Assert.Equal(4, _vm.StartupRows.Count);
        var run = _vm.StartupRows.First(r => r.Id == "run|hkcu|guiyi");
        Assert.True(run.IsReversible);
        Assert.False(run.IsReadOnly);
        Assert.True(run.Enabled);
        Assert.Equal("11", run.PidText);
        Assert.Equal(ProgramOwnership.OwnProject, run.Ownership);
        Assert.Equal(UiStrings.Get("Startup_State_Enabled"), run.EnabledText);
        Assert.Contains("HKCU", run.DetailText);

        var off = _vm.StartupRows.First(r => r.Id == "run|hkcu|disabled");
        Assert.False(off.Enabled);
        Assert.Equal(UiStrings.Get("Startup_State_Disabled"), off.EnabledText);

        var task = _vm.StartupRows.First(r => r.Id == "task|update");
        Assert.True(task.IsReadOnly);
        Assert.False(task.IsReversible);
        Assert.Equal(UiStrings.Get("Startup_Impact_ReadOnlyTask"), task.ImpactText);

        var svc = _vm.StartupRows.First(r => r.Id == "svc|dhcp");
        Assert.True(svc.IsReadOnly);
        Assert.Equal(UiStrings.Get("Startup_Impact_ReadOnlyService"), svc.ImpactText);
        Assert.Equal(UiStrings.Get("Startup_SourceService"), svc.SourceLabel);
        Assert.Equal(UiStrings.Get("Startup_SourceTask"), task.SourceLabel);

        _vm.StartupFilter = "readonly";
        Assert.Equal(2, _vm.StartupRows.Count);
        Assert.All(_vm.StartupRows, r => Assert.True(r.IsReadOnly));

        _vm.StartupFilter = "reversible";
        Assert.Equal(2, _vm.StartupRows.Count);
        Assert.All(_vm.StartupRows, r => Assert.True(r.IsReversible));

        _vm.StartupFilter = "disabled";
        Assert.Equal("OffAuto", Assert.Single(_vm.StartupRows).Name);

        _vm.StartupFilter = "enabled";
        Assert.Equal(3, _vm.StartupRows.Count);

        _vm.StartupFilter = "all";
        _vm.SelectedStartup = _vm.StartupRows.First(r => r.Id == "run|hkcu|disabled");
        Assert.NotNull(_vm.SelectedStartup);
        InvokePrivate(_vm, "RebuildStartupRows");
        Assert.NotNull(_vm.SelectedStartup);
        Assert.Equal("run|hkcu|disabled", _vm.SelectedStartup!.Id);
    }

    [Fact]
    public void RefreshStartupEntries_PassesTasksAndServices_IntoRows()
    {
        SetField(_vm, "_lastTasks", new List<ScheduledTaskInfo>
        {
            new() { Name = "TaskA", Path = @"C:\x\a.exe", Status = "就绪" },
        });
        SetField(_vm, "_lastServices", new List<ServiceInfo>
        {
            new()
            {
                Name = "SvcAuto", DisplayName = "Auto Svc", StartType = ServiceInventory.StartAuto,
                State = ServiceInventory.StateRunning, Pid = 0, BinaryPath = @"C:\x\svc.exe",
            },
            new()
            {
                Name = "SvcManual", DisplayName = "Manual Svc", StartType = ServiceInventory.StartDemand,
                State = ServiceInventory.StateStopped, Pid = 0, BinaryPath = @"C:\x\manual.exe",
            },
        });

        _vm.RefreshStartupEntries();

        Assert.Contains(_vm.StartupRows, r => r.Id == "task|taska");
        Assert.Contains(_vm.StartupRows, r => r.Id == "svc|svcauto");
        Assert.DoesNotContain(_vm.StartupRows, r => r.Id == "svc|svcmanual");   // 只列自动服务
        var task = _vm.StartupRows.First(r => r.Id == "task|taska");
        Assert.True(task.IsReadOnly);
        var svc = _vm.StartupRows.First(r => r.Id == "svc|svcauto");
        Assert.Equal(UiStrings.Get("Startup_Impact_ReadOnlyService"), svc.ImpactText);
    }

    [Fact]
    public void StartupLedger_RowsLoadFromLedgerFile_AndEmptyState()
    {
        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(_vm.HasNoStartupLedgerRows);
        _vm.ReloadStartupLedger();
        Assert.True(_vm.HasNoStartupLedgerRows);
        Assert.Empty(_vm.StartupLedgerRows);
        Assert.Contains(nameof(MainViewModel.HasNoStartupLedgerRows), changed);

        JsonFileStore.Save(Path.Combine(_dir, "startup-actions.json"), new List<StartupActionRecord>
        {
            new()
            {
                Id = "run|hkcu|guiyi", EntryName = "GuiyiAuto", SourceLabel = "HKCU Run",
                Hive = "HKCU", KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName = "GuiyiAuto",
                OriginalHex = "020000000000000000000000", ActedAtUtc = new DateTime(2026, 12, 24, 10, 30, 0, DateTimeKind.Utc),
            },
        });
        changed.Clear();
        _vm.ReloadStartupLedger();

        Assert.False(_vm.HasNoStartupLedgerRows);
        Assert.True(_vm.HasStartupLedgerRows);
        Assert.Contains(nameof(MainViewModel.HasNoStartupLedgerRows), changed);
        Assert.Contains(nameof(MainViewModel.HasStartupLedgerRows), changed);
        var row = Assert.Single(_vm.StartupLedgerRows);
        Assert.Equal("run|hkcu|guiyi", row.Id);
        Assert.Equal("GuiyiAuto", row.EntryName);
        Assert.Equal("HKCU Run", row.SourceLabel);
        Assert.Contains("2026-12-24", row.ActedAtText);
        Assert.Equal(UiStrings.F("Startup_LedgerHeader", 1), _vm.StartupLedgerHeader);

        _vm.SelectedStartupLedger = row;
        Assert.Equal("run|hkcu|guiyi", _vm.SelectedStartupLedger!.Id);

        // 账本里没有的 Id：拒绝恢复并报「找不到」，不触碰注册表，账本保持原样
        Assert.Equal(UiStrings.Get("Startup_RestoreOneMissing"), _vm.RestoreStartupEntry("no-such-id"));
        Assert.False(_vm.HasNoStartupLedgerRows);
        Assert.Single(_vm.StartupLedgerRows);
    }
}
