using System.Collections.ObjectModel;
using MemPilot.Helpers;
using MemPilot.Localization;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>
/// 「程序总览」页（v0.90.0）：已安装软件清单（programs.json 成页）、Windows 服务只读盘点、
/// 启动项增强（来源/影响/恢复账本）、跨页分类/归属统一。
///
/// 纪律：服务严格只读（本页没有任何启停/禁用服务入口）；软件不执行卸载（仅展示卸载命令 +
/// 打开系统卸载入口）；启动项禁用/恢复沿用 <see cref="StartupActionLedger"/> 的可逆不变式。
/// 所有行集合是 UI 线程上的快照替换；选择状态按 Key 保持（避免整体替换后选中丢失）。
/// </summary>
public partial class MainViewModel
{
    private IReadOnlyList<ServiceInfo> _lastServices = Array.Empty<ServiceInfo>();
    private IReadOnlyList<ScheduledTaskInfo> _lastTasks = Array.Empty<ScheduledTaskInfo>();
    private List<StartupEntry> _lastStartupEntries = new();
    private List<StartupActionRecord> _startupLedger = new();
    private List<ProgramOverviewRow> _allProgramRows = new();
    private List<ServiceOverviewRow> _allServiceRows = new();
    private List<StartupOverviewRow> _allStartupRows = new();
    private bool _scheduledTasksRefreshing;
    private bool _servicesRefreshing;

    // ================= 已安装软件 =================

    private ObservableCollection<ProgramOverviewRow> _programRows = new();
    public ObservableCollection<ProgramOverviewRow> ProgramRows
    {
        get => _programRows;
        private set
        {
            if (ReferenceEquals(_programRows, value)) return;
            _programRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoProgramRows));
        }
    }

    public bool HasNoProgramRows => ProgramRows.Count == 0;

    private string _programsEmptyText = UiStrings.Get("Programs_EmptyCatalog");
    public string ProgramsEmptyText
    {
        get => _programsEmptyText;
        private set { if (_programsEmptyText == value) return; _programsEmptyText = value; OnPropertyChanged(); }
    }

    private string _programSummaryText = "";
    public string ProgramSummaryText
    {
        get => _programSummaryText;
        private set { if (_programSummaryText == value) return; _programSummaryText = value; OnPropertyChanged(); }
    }

    private string _programSearchText = "";
    public string ProgramSearchText
    {
        get => _programSearchText;
        set
        {
            var v = value ?? "";
            if (_programSearchText == v) return;
            _programSearchText = v;
            OnPropertyChanged();
            ApplyProgramFilter();
        }
    }

    private string _programFilter = "all";
    /// <summary>all / running / own / keep / cleanable（XAML 筛选芯片 Tag）。</summary>
    public string ProgramFilter
    {
        get => _programFilter;
        set
        {
            var v = string.IsNullOrEmpty(value) ? "all" : value;
            if (_programFilter == v) return;
            _programFilter = v;
            OnPropertyChanged();
            ApplyProgramFilter();
        }
    }

    private ProgramOverviewRow? _selectedProgram;
    private string? _selectedProgramKey;
    public ProgramOverviewRow? SelectedProgram
    {
        get => _selectedProgram;
        set
        {
            if (ReferenceEquals(_selectedProgram, value)) return;
            if (value == null && _selectedProgramKey is { } key)
            {
                var keep = ProgramRows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
                if (keep != null)
                {
                    _selectedProgram = keep;
                    NotifyProgramSelection();
                    return;
                }
            }
            _selectedProgram = value;
            _selectedProgramKey = value?.Key;
            NotifyProgramSelection();
        }
    }

    public bool HasSelectedProgram => _selectedProgram != null;
    public bool HasNoSelectedProgram => _selectedProgram == null;
    public bool HasUninstallCommand => !string.IsNullOrWhiteSpace(_selectedProgram?.UninstallCommand);
    public bool SelectedProgramCanMarkOwn => _selectedProgram != null && _selectedProgram.CanMarkOwn && !_selectedProgram.IsOwnProject;
    public bool SelectedProgramCanClearOwn => _selectedProgram != null && _selectedProgram.IsOwnProject;

    private void NotifyProgramSelection()
    {
        OnPropertyChanged(nameof(SelectedProgram));
        OnPropertyChanged(nameof(HasSelectedProgram));
        OnPropertyChanged(nameof(HasNoSelectedProgram));
        OnPropertyChanged(nameof(HasUninstallCommand));
        OnPropertyChanged(nameof(SelectedProgramCanMarkOwn));
        OnPropertyChanged(nameof(SelectedProgramCanClearOwn));
    }

    private void SyncProgramSelection()
    {
        ProgramOverviewRow? match = null;
        if (_selectedProgramKey is { } key)
            match = ProgramRows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
        _selectedProgram = match;
        if (match == null) _selectedProgramKey = null;
        NotifyProgramSelection();
    }

    // ================= Windows 服务（只读） =================

    private ObservableCollection<ServiceOverviewRow> _serviceRows = new();
    public ObservableCollection<ServiceOverviewRow> ServiceRows
    {
        get => _serviceRows;
        private set
        {
            if (ReferenceEquals(_serviceRows, value)) return;
            _serviceRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoServiceRows));
        }
    }

    public bool HasNoServiceRows => ServiceRows.Count == 0;

    private string _serviceEmptyText = UiStrings.Get("Service_EmptyNoData");
    public string ServiceEmptyText
    {
        get => _serviceEmptyText;
        private set { if (_serviceEmptyText == value) return; _serviceEmptyText = value; OnPropertyChanged(); }
    }

    private string _serviceSummaryText = "";
    public string ServiceSummaryText
    {
        get => _serviceSummaryText;
        private set { if (_serviceSummaryText == value) return; _serviceSummaryText = value; OnPropertyChanged(); }
    }

    private string _serviceFilter = "all";
    /// <summary>all / running / auto / manual / disabled / driver。</summary>
    public string ServiceFilter
    {
        get => _serviceFilter;
        set
        {
            var v = string.IsNullOrEmpty(value) ? "all" : value;
            if (_serviceFilter == v) return;
            _serviceFilter = v;
            OnPropertyChanged();
            ApplyServiceFilter();
        }
    }

    private ServiceOverviewRow? _selectedService;
    private string? _selectedServiceKey;
    public ServiceOverviewRow? SelectedService
    {
        get => _selectedService;
        set
        {
            if (ReferenceEquals(_selectedService, value)) return;
            if (value == null && _selectedServiceKey is { } key)
            {
                var keep = ServiceRows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
                if (keep != null) { _selectedService = keep; OnPropertyChanged(); return; }
            }
            _selectedService = value;
            _selectedServiceKey = value?.Key;
            OnPropertyChanged();
        }
    }

    private void SyncServiceSelection()
    {
        ServiceOverviewRow? match = null;
        if (_selectedServiceKey is { } key)
            match = ServiceRows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
        _selectedService = match;
        if (match == null) _selectedServiceKey = null;
        OnPropertyChanged(nameof(SelectedService));
    }

    // ================= 启动项（来源 / 影响 / 恢复账本） =================

    private ObservableCollection<StartupOverviewRow> _startupRows = new();
    public ObservableCollection<StartupOverviewRow> StartupRows
    {
        get => _startupRows;
        private set
        {
            if (ReferenceEquals(_startupRows, value)) return;
            _startupRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoStartupRows));
        }
    }

    public bool HasNoStartupRows => StartupRows.Count == 0;

    private string _startupEmptyText = UiStrings.Get("Startup_Empty");
    public string StartupEmptyText
    {
        get => _startupEmptyText;
        private set { if (_startupEmptyText == value) return; _startupEmptyText = value; OnPropertyChanged(); }
    }

    private string _startupSummaryText = "";
    public string StartupSummaryText
    {
        get => _startupSummaryText;
        private set { if (_startupSummaryText == value) return; _startupSummaryText = value; OnPropertyChanged(); }
    }

    private string _startupFilter = "all";
    /// <summary>all / enabled / disabled / reversible / readonly。</summary>
    public string StartupFilter
    {
        get => _startupFilter;
        set
        {
            var v = string.IsNullOrEmpty(value) ? "all" : value;
            if (_startupFilter == v) return;
            _startupFilter = v;
            OnPropertyChanged();
            ApplyStartupFilter();
        }
    }

    private StartupOverviewRow? _selectedStartup;
    private string? _selectedStartupKey;
    public StartupOverviewRow? SelectedStartup
    {
        get => _selectedStartup;
        set
        {
            if (ReferenceEquals(_selectedStartup, value)) return;
            if (value == null && _selectedStartupKey is { } key)
            {
                var keep = StartupRows.FirstOrDefault(r => string.Equals(r.Id, key, StringComparison.OrdinalIgnoreCase));
                if (keep != null) { _selectedStartup = keep; OnPropertyChanged(); return; }
            }
            _selectedStartup = value;
            _selectedStartupKey = value?.Id;
            OnPropertyChanged();
        }
    }

    private void SyncStartupSelection()
    {
        StartupOverviewRow? match = null;
        if (_selectedStartupKey is { } key)
            match = StartupRows.FirstOrDefault(r => string.Equals(r.Id, key, StringComparison.OrdinalIgnoreCase));
        _selectedStartup = match;
        if (match == null) _selectedStartupKey = null;
        OnPropertyChanged(nameof(SelectedStartup));
    }

    private ObservableCollection<StartupLedgerRow> _startupLedgerRows = new();
    public ObservableCollection<StartupLedgerRow> StartupLedgerRows
    {
        get => _startupLedgerRows;
        private set
        {
            if (ReferenceEquals(_startupLedgerRows, value)) return;
            _startupLedgerRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoStartupLedgerRows));
            OnPropertyChanged(nameof(HasStartupLedgerRows));
        }
    }

    public bool HasNoStartupLedgerRows => StartupLedgerRows.Count == 0;
    public bool HasStartupLedgerRows => StartupLedgerRows.Count > 0;

    private string _startupLedgerHeader = "";
    public string StartupLedgerHeader
    {
        get => _startupLedgerHeader;
        private set { if (_startupLedgerHeader == value) return; _startupLedgerHeader = value; OnPropertyChanged(); }
    }

    private StartupLedgerRow? _selectedStartupLedger;
    private string? _selectedStartupLedgerKey;
    public StartupLedgerRow? SelectedStartupLedger
    {
        get => _selectedStartupLedger;
        set
        {
            if (ReferenceEquals(_selectedStartupLedger, value)) return;
            if (value == null && _selectedStartupLedgerKey is { } key)
            {
                var keep = StartupLedgerRows.FirstOrDefault(r => string.Equals(r.Id, key, StringComparison.OrdinalIgnoreCase));
                if (keep != null) { _selectedStartupLedger = keep; OnPropertyChanged(); return; }
            }
            _selectedStartupLedger = value;
            _selectedStartupLedgerKey = value?.Id;
            OnPropertyChanged();
        }
    }

    private void SyncStartupLedgerSelection()
    {
        StartupLedgerRow? match = null;
        if (_selectedStartupLedgerKey is { } key)
            match = StartupLedgerRows.FirstOrDefault(r => string.Equals(r.Id, key, StringComparison.OrdinalIgnoreCase));
        _selectedStartupLedger = match;
        if (match == null) _selectedStartupLedgerKey = null;
        OnPropertyChanged(nameof(SelectedStartupLedger));
    }

    // ================= 刷新与构建 =================

    /// <summary>
    /// 进入程序总览 / 点刷新：重读启动项（注册表+文件夹+计划任务+自动服务）与恢复账本并重建全部行。
    /// 计划任务枚举（schtasks）异步执行；服务快照通常已由 <see cref="RefreshAsync"/> 更新，为空时补枚举。
    /// </summary>
    public void RefreshProgramsPage()
    {
        RefreshStartupEntries();
        ReloadStartupLedger();
        RebuildProgramsPage();
        _ = RefreshScheduledTasksAsync();
        if (_lastServices.Count == 0) _ = RefreshServicesAsync();
    }

    private async Task RefreshScheduledTasksAsync()
    {
        if (_scheduledTasksRefreshing) return;
        _scheduledTasksRefreshing = true;
        try
        {
            var tasks = await Task.Run(() => new ScheduledTaskService().Enumerate()).ConfigureAwait(true);
            _lastTasks = tasks;
            RefreshStartupEntries();
        }
        catch (Exception ex) { Diag.Record("programs:tasks", ex); }
        finally { _scheduledTasksRefreshing = false; }
    }

    private async Task RefreshServicesAsync()
    {
        if (_servicesRefreshing) return;
        _servicesRefreshing = true;
        try
        {
            var services = await Task.Run(() => new ServiceService().EnumerateServices()).ConfigureAwait(true);
            _lastServices = services;
            RebuildProgramsPage();
        }
        catch (Exception ex) { Diag.Record("programs:services", ex); }
        finally { _servicesRefreshing = false; }
    }

    /// <summary>
    /// 重新枚举启动项（v0.90.0：补传计划任务与自动服务——旧实现只传进程，计划任务/服务分支永远为空）。
    /// 只读注册表/文件/任务列表；不禁用、不删除任何东西。
    /// </summary>
    public void RefreshStartupEntries()
    {
        try
        {
            _lastStartupEntries = new StartupService().EnumerateDetailed(_lastProcs, _lastTasks, _lastServices);
        }
        catch (Exception ex)
        {
            Diag.Record("programs:startup-enum", ex);
            _lastStartupEntries = new List<StartupEntry>();
        }
        RebuildProgramsPage();
    }

    /// <summary>只重建行（不读盘/不枚举），供 tick 重建与筛选后调用（UI 线程）。</summary>
    private void RebuildProgramsPage()
    {
        RebuildProgramRows();
        RebuildServiceRows();
        RebuildStartupRows();
    }

    private void RebuildProgramRows()
    {
        var procs = _lastProcs;
        var rows = new List<ProgramOverviewRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in ProgramCatalog.All())
        {
            if (p == null) continue;
            var key = ProgramInventory.KeyOf(p);
            if (string.IsNullOrEmpty(key) || !seen.Add(key)) continue;
            var exe = p.ExecutablePath ?? "";
            var stem = ProgramInventory.StemOf(exe);
            var running = ProgramInventory.MatchRunning(procs, exe, p.InstallLocation);
            long ws = 0;
            foreach (var r in running) ws += r.Memory.WorkingSetBytes;
            var ownership = ProgramInventory.ResolveOwnership(stem, exe, Feedback, p.Publisher);
            var processesText = running.Count == 0
                ? ""
                : string.Join(", ", running.OrderByDescending(r => r.Memory.WorkingSetBytes).Take(8).Select(r => $"{r.Name} ({r.Pid})"))
                  + (running.Count > 8 ? " …" : "");
            var display = (p.DisplayName ?? "").Trim();
            if (display.Length == 0) display = !string.IsNullOrEmpty(stem) ? stem : (exe.Length > 0 ? exe : "(unnamed)");
            rows.Add(new ProgramOverviewRow
            {
                Key = key,
                DisplayName = display,
                ProcessName = stem,
                Publisher = p.Publisher ?? "",
                Version = p.Version ?? "",
                InstallDateText = FormatInstallDate(p.InstallDate),
                SizeText = p.EstimatedSizeBytes is { } size && size > 0 ? FormatBytes(size) : "—",
                SourceText = SourceTextOf(p.Source),
                InstallLocation = p.InstallLocation ?? "",
                ExecutablePath = exe,
                UninstallCommand = p.UninstallString ?? "",
                RegistryKey = p.RegistryKey ?? "",
                RunningCount = running.Count,
                RunningCountText = running.Count > 0 ? running.Count.ToString() : "—",
                RunningWorkingSetText = running.Count > 0 ? FormatBytes(ws) : "—",
                ProcessesText = processesText,
                Ownership = ownership,
                OwnershipText = UiStrings.Get(ProgramInventory.OwnershipTextKey(ownership)),
                SearchText = $"{p.DisplayName} {p.Publisher} {p.Version} {exe} {p.InstallLocation} {stem}".ToLowerInvariant(),
            });
        }
        rows.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        _allProgramRows = rows;
        ProgramSummaryText = UiStrings.F("Programs_SummaryApps", rows.Count, rows.Count(r => r.IsRunning));
        ApplyProgramFilter();
    }

    private void ApplyProgramFilter()
    {
        IEnumerable<ProgramOverviewRow> q = _allProgramRows;
        q = _programFilter switch
        {
            "running" => q.Where(r => r.IsRunning),
            "own" => q.Where(r => r.Ownership == ProgramOwnership.OwnProject),
            "keep" => q.Where(r => r.Ownership == ProgramOwnership.Keep),
            "cleanable" => q.Where(r => r.Ownership == ProgramOwnership.Cleanable),
            _ => q,
        };
        var s = (_programSearchText ?? "").Trim();
        if (s.Length > 0) q = q.Where(r => r.SearchText.Contains(s, StringComparison.OrdinalIgnoreCase));
        ProgramsEmptyText = _allProgramRows.Count == 0
            ? UiStrings.Get("Programs_EmptyCatalog")
            : UiStrings.Get("Programs_EmptyFiltered");
        ProgramRows = new ObservableCollection<ProgramOverviewRow>(q.ToList());
        SyncProgramSelection();
    }

    private void RebuildServiceRows()
    {
        var procsByPid = new Dictionary<int, ProcessInfo>();
        foreach (var p in _lastProcs) procsByPid.TryAdd(p.Pid, p);
        var rows = new List<ServiceOverviewRow>(_lastServices.Count);
        foreach (var s in _lastServices)
        {
            if (s == null || string.IsNullOrWhiteSpace(s.Name)) continue;
            var exe = ServiceInventory.ResolveBinaryPath(s.BinaryPath);
            var stem = ProgramInventory.StemOf(exe);
            ProcessInfo? proc = null;
            if (s.Pid > 0) procsByPid.TryGetValue(s.Pid, out proc);
            var prog = !string.IsNullOrEmpty(exe) ? ProgramCatalog.FindOwningProgram(exe) : null;
            var own = ProgramInventory.ResolveOwnership(stem, exe, Feedback);
            rows.Add(new ServiceOverviewRow
            {
                Key = s.Name,
                Name = s.Name,
                DisplayName = string.IsNullOrWhiteSpace(s.DisplayName) ? s.Name : s.DisplayName,
                StateText = UiStrings.Get(ServiceInventory.StateKey(s.State)),
                StartTypeText = UiStrings.Get(ServiceInventory.StartTypeKey(s.StartType)),
                PidText = s.Pid > 0 ? s.Pid.ToString() : "—",
                ProcessName = proc?.Name ?? "",
                IsDriver = s.IsDriver,
                DriverText = s.IsDriver ? UiStrings.Get("Service_DriverYes") : "",
                BinaryPath = s.BinaryPath ?? "",
                ProgramName = prog?.DisplayName ?? "—",
                Ownership = own,
                OwnershipText = UiStrings.Get(ProgramInventory.OwnershipTextKey(own)),
                IsRunning = ServiceInventory.IsRunning(s),
                IsAuto = ServiceInventory.IsAutoStart(s),
                IsManual = ServiceInventory.IsManual(s),
                IsDisabled = ServiceInventory.IsDisabled(s),
            });
        }
        rows.Sort((a, b) =>
        {
            int c = b.IsRunning.CompareTo(a.IsRunning);
            if (c != 0) return c;
            c = b.IsAuto.CompareTo(a.IsAuto);
            if (c != 0) return c;
            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
        });
        _allServiceRows = rows;
        ServiceSummaryText = UiStrings.F("Service_Summary", rows.Count, rows.Count(r => r.IsRunning), rows.Count(r => r.IsAuto));
        ApplyServiceFilter();
    }

    private void ApplyServiceFilter()
    {
        IEnumerable<ServiceOverviewRow> q = _allServiceRows;
        q = _serviceFilter switch
        {
            "running" => q.Where(r => r.IsRunning),
            "auto" => q.Where(r => r.IsAuto),
            "manual" => q.Where(r => r.IsManual),
            "disabled" => q.Where(r => r.IsDisabled),
            "driver" => q.Where(r => r.IsDriver),
            _ => q,
        };
        ServiceEmptyText = _allServiceRows.Count == 0
            ? UiStrings.Get("Service_EmptyNoData")
            : UiStrings.Get("Service_EmptyFiltered");
        ServiceRows = new ObservableCollection<ServiceOverviewRow>(q.ToList());
        SyncServiceSelection();
    }

    private void RebuildStartupRows()
    {
        var rows = new List<StartupOverviewRow>(_lastStartupEntries.Count);
        foreach (var e in _lastStartupEntries)
        {
            if (e == null) continue;
            var exe = e.ExecutablePath ?? "";
            var stem = ProgramInventory.StemOf(exe);
            var prog = !string.IsNullOrEmpty(exe) ? ProgramCatalog.FindOwningProgram(exe) : null;
            var own = ProgramInventory.ResolveOwnership(stem, exe, Feedback);
            var level = StartupImpact.LevelOf(e);
            var impact = UiStrings.Get(StartupImpact.LevelTextKey(level));
            if (level == StartupImpactLevel.Reversible && StartupImpact.IsSystemEntry(e))
                impact += " · " + UiStrings.Get("Startup_Impact_SystemSuffix");
            rows.Add(new StartupOverviewRow
            {
                Id = e.Id,
                Name = e.Name,
                SourceLabel = StartupSourceText(e),
                ImpactText = impact,
                ImpactLevel = level,
                Enabled = e.Enabled,
                EnabledText = e.Enabled ? UiStrings.Get("Startup_State_Enabled") : UiStrings.Get("Startup_State_Disabled"),
                PidText = e.RunningPid is int pid ? pid.ToString() : "—",
                Command = e.Command ?? "",
                ExecutablePath = exe,
                ProgramName = prog?.DisplayName ?? "—",
                Ownership = own,
                OwnershipText = UiStrings.Get(ProgramInventory.OwnershipTextKey(own)),
                CanDisable = e.CanDisable,
                IsReversible = level == StartupImpactLevel.Reversible,
                IsReadOnly = StartupImpact.IsReadOnly(e),
                DetailText = DetailOf(e),
                SearchText = $"{e.Name} {e.SourceLabel} {e.Command} {exe}".ToLowerInvariant(),
            });
        }
        // v0.90.0：可逆条目（Run/启动文件夹）排最前，其次 RunOnce → 计划任务 → 自动服务，
        // 否则上百条只读的服务/任务会把用户可操作的启动项淹没。
        rows.Sort((a, b) =>
        {
            int c = a.ImpactLevel.CompareTo(b.ImpactLevel);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        _allStartupRows = rows;
        StartupSummaryText = UiStrings.F("Startup_Summary", rows.Count, rows.Count(r => r.Enabled), rows.Count(r => !r.Enabled), _startupLedger.Count);
        ApplyStartupFilter();
    }

    private void ApplyStartupFilter()
    {
        IEnumerable<StartupOverviewRow> q = _allStartupRows;
        q = _startupFilter switch
        {
            "enabled" => q.Where(r => r.Enabled),
            "disabled" => q.Where(r => !r.Enabled),
            "reversible" => q.Where(r => r.IsReversible),
            "readonly" => q.Where(r => r.IsReadOnly),
            _ => q,
        };
        StartupEmptyText = _allStartupRows.Count == 0
            ? UiStrings.Get("Startup_Empty")
            : UiStrings.Get("Startup_EmptyFiltered");
        StartupRows = new ObservableCollection<StartupOverviewRow>(q.ToList());
        SyncStartupSelection();
    }

    /// <summary>来源标签本地化（v0.90.0）：HKCU Run 等技术标签保留原文，服务/任务/文件夹按界面语言显示。</summary>
    private static string StartupSourceText(StartupEntry e) => e.Source switch
    {
        StartupSource.Service => UiStrings.Get("Startup_SourceService"),
        StartupSource.ScheduledTask => UiStrings.Get("Startup_SourceTask"),
        StartupSource.StartupFolder => e.SourceLabel.Contains("Common", StringComparison.OrdinalIgnoreCase)
            ? UiStrings.Get("Startup_SourceCommonFolder")
            : UiStrings.Get("Startup_SourceFolder"),
        _ => e.SourceLabel,
    };

    private static string DetailOf(StartupEntry e)
    {
        if (!string.IsNullOrWhiteSpace(e.Hive) && !string.IsNullOrWhiteSpace(e.KeyPath))
        {
            var v = string.IsNullOrWhiteSpace(e.ValueName) ? "" : "\\" + e.ValueName;
            return $"{e.Hive}\\{e.KeyPath}{v}";
        }
        return e.Command ?? "";
    }

    private static string FormatInstallDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "—";
        var s = raw.Trim();
        if (s.Length == 8 && DateTime.TryParseExact(s, "yyyyMMdd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d))
            return d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return s;
    }

    private static string SourceTextOf(string? source) => (source ?? "").Trim().ToLowerInvariant() switch
    {
        "registry" => UiStrings.Get("Programs_Source_Registry"),
        "startmenu" => UiStrings.Get("Programs_Source_StartMenu"),
        "scan" => UiStrings.Get("Programs_Source_Scan"),
        _ => string.IsNullOrWhiteSpace(source) ? "—" : source!,
    };

    // ================= 启动项动作（禁用 / 逐条恢复 / 恢复全部） =================

    /// <summary>可逆禁用单个启动项（写 StartupApproved + 账本；账本写失败则不动系统）。</summary>
    public string DisableStartupEntry(StartupEntry entry)
    {
        var ledger = new StartupActionLedger(ConfigStore.DataDirectory);
        var outcome = ledger.Disable(entry, DateTime.UtcNow);
        switch (outcome)
        {
            case StartupActionOutcome.Disabled:
                RefreshStartupEntries();
                ReloadStartupLedger();
                return UiStrings.F("Startup_Disabled", entry.Name);
            case StartupActionOutcome.AlreadyDisabled:
                return UiStrings.F("Startup_AlreadyDisabled", entry.Name);
            case StartupActionOutcome.Rejected:
                return UiStrings.F("Startup_CannotDisable", entry.Name);
            default:
                return UiStrings.F("Startup_DisableFailed", entry.Name);
        }
    }

    /// <summary>按程序总览选中的启动项行禁用（先按 Id 找回最新枚举对象，不信任旧行引用）。</summary>
    public string DisableStartupRow(StartupOverviewRow? row)
    {
        if (row == null) return UiStrings.Get("Startup_SelectFirst");
        var entry = _lastStartupEntries.FirstOrDefault(e => string.Equals(e.Id, row.Id, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return UiStrings.Get("Startup_SelectFirst");
        return DisableStartupEntry(entry);
    }

    /// <summary>按账本逐条恢复一个启动项（v0.90.0）；冲突/待同步/失败分别报告。</summary>
    public string RestoreStartupEntry(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return UiStrings.Get("Startup_SelectFirst");
        var ledger = new StartupActionLedger(ConfigStore.DataDirectory);
        var outcome = ledger.Restore(id);
        RefreshStartupEntries();
        ReloadStartupLedger();
        return outcome switch
        {
            StartupActionOutcome.RestoreSucceeded => UiStrings.Get("Startup_RestoreOneOk"),
            StartupActionOutcome.RestorePendingSync => UiStrings.Get("Startup_RestoreOnePending"),
            StartupActionOutcome.Conflict => UiStrings.Get("Startup_RestoreOneConflict"),
            StartupActionOutcome.Rejected => UiStrings.Get("Startup_RestoreOneMissing"),
            _ => UiStrings.Get("Startup_RestoreOneFailed"),
        };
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
        ReloadStartupLedger();
        return UiStrings.F("Startup_RestoreSummary", ok, failed, conflict, pending);
    }

    /// <summary>读取 startup-actions.json 到只读视图（不修改账本）。</summary>
    public void ReloadStartupLedger()
    {
        try
        {
            _startupLedger = new StartupActionLedger(ConfigStore.DataDirectory).List();
        }
        catch (Exception ex)
        {
            Diag.Record("programs:startup-ledger", ex);
            _startupLedger = new List<StartupActionRecord>();
        }
        var rows = _startupLedger
            .OrderByDescending(r => r.ActedAtUtc)
            .Select(r => new StartupLedgerRow
            {
                Id = r.Id,
                EntryName = r.EntryName,
                SourceLabel = r.SourceLabel,
                ActedAtText = r.ActedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            })
            .ToList();
        StartupLedgerRows = new ObservableCollection<StartupLedgerRow>(rows);
        StartupLedgerHeader = UiStrings.F("Startup_LedgerHeader", rows.Count);
        SyncStartupLedgerSelection();
        if (_allStartupRows.Count > 0)
            StartupSummaryText = UiStrings.F("Startup_Summary", _allStartupRows.Count,
                _allStartupRows.Count(r => r.Enabled), _allStartupRows.Count(r => !r.Enabled), rows.Count);
    }

    // ================= 已安装软件动作（自有项目标记 / 取消） =================

    /// <summary>程序总览详情：把选中的已安装程序登记为自有项目（按 exe 路径，覆盖同路径全部进程）。</summary>
    public bool MarkOwnProjectForRow(ProgramOverviewRow? row)
    {
        if (row == null) return false;
        var path = (row.ExecutablePath ?? "").Trim();
        var name = string.IsNullOrEmpty(row.ProcessName) ? ProgramInventory.StemOf(path) : row.ProcessName;
        if (string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(name))
        {
            Status = UiStrings.Get("Process_OwnProjectPathMissing");
            return false;
        }
        if (!Feedback.SetOwnProject(name, path, directory: false))
        {
            Status = UiStrings.Get("Process_OwnProjectPathMissing");
            return false;
        }
        ReloadFeedbackEntries();
        ReloadOwnProjectEntries();
        Status = UiStrings.F("Process_OwnProjectMarked", string.IsNullOrWhiteSpace(name) ? row.DisplayName : name);
        RebuildProgramsPage();
        return true;
    }

    /// <summary>程序总览详情：取消选中已安装程序的自有项目登记。</summary>
    public bool ClearOwnProjectForRow(ProgramOverviewRow? row)
    {
        if (row == null) return false;
        var path = (row.ExecutablePath ?? "").Trim();
        var name = string.IsNullOrEmpty(row.ProcessName) ? ProgramInventory.StemOf(path) : row.ProcessName;
        int removed = Feedback.ClearOwnProject(name, path);
        if (removed <= 0)
        {
            Status = UiStrings.F("Process_OwnProjectNone", string.IsNullOrWhiteSpace(name) ? row.DisplayName : name);
            return false;
        }
        ReloadFeedbackEntries();
        ReloadOwnProjectEntries();
        Status = UiStrings.F("Process_OwnProjectCleared", string.IsNullOrWhiteSpace(name) ? row.DisplayName : name);
        RebuildProgramsPage();
        return true;
    }
}
