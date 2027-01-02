namespace MemPilot.App;

public partial class MainWindow : Window
{
    // ---- selection preservation ----

    /// <summary>
    /// v0.22.0：右键先把光标下的行设为选中。
    /// 旧实现右键不改变 SelectedItem，菜单动作会落到上一次选中的行；更糟的是
    /// L1–L4 处理器曾回退到「可清理页」的残留选择，导致对错误进程执行挂起/强杀。
    /// </summary>
    private void ProcessGrid_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        try
        {
            var d = e.OriginalSource as System.Windows.DependencyObject;
            while (d != null && d is not DataGridRow)
                d = System.Windows.Media.VisualTreeHelper.GetParent(d);
            if (d is DataGridRow row)
            {
                row.IsSelected = true;
                row.Focus();
            }
        }
        catch { /* 非可视元素（如 Run）：保持原选中，右键菜单仍可用 */ }
    }

    private void RestoreSelection()
    {
        if (ProcessGrid == null || UnusedGrid == null) return;
        try
        {
            foreach (var p in _vm.FilteredProcesses.Where(p => _selectedProcessPids.Contains(p.Pid)).ToList())
                ProcessGrid.SelectedItems.Add(p);
            foreach (var c in _vm.UnusedCandidates.Where(c => _selectedUnusedPids.Contains(c.Process.Pid)).ToList())
                UnusedGrid.SelectedItems.Add(c);
        }
        catch { }
    }

    private void ProcessGrid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // v0.22.0：用鼠标下的行，而不是上次的 SelectedItem——
        // 旧实现双击表头/空白/滚动条会对「上一次选中的进程」打开 Explorer。
        ProcessInfo? p = null;
        try
        {
            var d = e.OriginalSource as System.Windows.DependencyObject;
            while (d != null && d is not DataGridRow)
                d = System.Windows.Media.VisualTreeHelper.GetParent(d);
            p = (d as DataGridRow)?.Item as ProcessInfo;
        }
        catch { }
        if (p == null) return;

        if (string.IsNullOrEmpty(p.ExecutablePath) || !System.IO.File.Exists(p.ExecutablePath))
        {
            _vm.Status = UiStrings.Get("Process_PathMissing");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{p.ExecutablePath}\"",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void TreeMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_vm == null || TreeModeToggle == null) return;
        _vm.TreeMode = TreeModeToggle.IsChecked == true;
    }

    private void TreeToggle_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ProcessInfo p) _vm.ToggleCollapse(p.Pid);
        // v0.22.0：glyph 上的点击到此为止——否则双击会同时折叠两次 + 触发 Explorer 定位
        e.Handled = true;
    }

    // ---- sorting (v0.22.0：集合每次刷新都被整体替换，View 的排序会丢，这里记住并重放) ----

    private DataGridColumn? _sortColumn;
    private System.ComponentModel.ListSortDirection _sortDirection = System.ComponentModel.ListSortDirection.Descending;

    private void ProcessGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        // 列排序会打乱树顺序；树模式下给出提示，不再静默失效
        if (_vm.TreeMode)
        {
            e.Handled = true;
            _vm.Status = UiStrings.Get("Process_SortDisabledInTree");
            return;
        }

        _sortColumn = e.Column;
        _sortDirection = e.Column.SortDirection == System.ComponentModel.ListSortDirection.Ascending
            ? System.ComponentModel.ListSortDirection.Descending
            : System.ComponentModel.ListSortDirection.Ascending;
        // 不 Handled：先让 DataGrid 正常排一次（它会把 SortDirection 画到表头上）
    }

    /// <summary>集合替换后重放上次排序（新 ItemsSource 的 View 没有任何 SortDescription）。</summary>
    private void ReapplySort()
    {
        if (ProcessGrid?.ItemsSource == null || _sortColumn == null) return;
        var path = _sortColumn.SortMemberPath;
        if (string.IsNullOrEmpty(path)) return;
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(ProcessGrid.ItemsSource);
        if (view == null) return;
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new System.ComponentModel.SortDescription(path, _sortDirection));
        }
        _sortColumn.SortDirection = _sortDirection;
    }

    private void ProcessGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var p in e.RemovedItems.OfType<ProcessInfo>()) _selectedProcessPids.Remove(p.Pid);
        foreach (var p in e.AddedItems.OfType<ProcessInfo>()) _selectedProcessPids.Add(p.Pid);
    }

    private void UnusedGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var c in e.RemovedItems.OfType<UnusedCandidate>()) _selectedUnusedPids.Remove(c.Process.Pid);
        foreach (var c in e.AddedItems.OfType<UnusedCandidate>()) _selectedUnusedPids.Add(c.Process.Pid);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => _vm.SearchText = SearchBox.Text;

    // ---- 进程页：用途筛选 + 列设置（棱镜 ui/table-density、product/classification-quality）----

    private void WorkloadFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_vm == null || WorkloadFilterBox == null) return;
        var tag = (WorkloadFilterBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        _vm.WorkloadFilter = tag;
    }

    private void ColumnMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.ContextMenu == null) return;
        fe.ContextMenu.PlacementTarget = fe;
        fe.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        fe.ContextMenu.IsOpen = true;
    }

    private void ColumnMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu cm) return;
        foreach (var item in cm.Items.OfType<MenuItem>())
        {
            var id = item.Tag as string ?? "";
            var col = FindColumnById(id);
            item.IsChecked = col != null && col.Visibility == Visibility.Visible;
        }
    }

    private void ColumnToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi) return;
        var id = mi.Tag as string ?? "";
        var col = FindColumnById(id);
        if (col == null) return;

        col.Visibility = mi.IsChecked ? Visibility.Visible : Visibility.Collapsed;
        var hidden = _config.Config.ProcessHiddenColumns ?? new List<string>();
        hidden.RemoveAll(h => string.Equals(h, id, StringComparison.Ordinal));
        if (!mi.IsChecked) hidden.Add(id);
        _config.Config.ProcessHiddenColumns = hidden;
        _vm.ConfigStore.Save();
    }

    /// <summary>
    /// DataGrid 列 Header 资源键 → 稳定 id。v0.10.0：config 只存 id；
    /// v0.19.0：键从「中文显示文本」改为「资源键」——英文界面下显示文本是 "VRAM"，
    /// 旧映射会全部失配，列显隐静默失效。现在用 UiStrings.Get(key) 与当前表头比对。
    /// PID/名称固定可见，不在表里；CPU% 等未本地化的列走 LiteralHeaderToId。
    /// </summary>
    private static readonly Dictionary<string, string> HeaderKeyToId = new(StringComparer.Ordinal)
    {
        ["Col_Program"] = PersistedIds.Column.Program,
        ["Col_Vram"] = PersistedIds.Column.GpuMemory,
        ["Col_MemoryGrowth"] = PersistedIds.Column.MemoryGrowth,
        ["Col_Threads"] = PersistedIds.Column.Threads,
        ["Col_Children"] = PersistedIds.Column.ChildCount,
        ["Col_WindowTitle"] = PersistedIds.Column.WindowTitle,
        ["Col_Vendor"] = PersistedIds.Column.Vendor,
        ["Col_Audio"] = PersistedIds.Column.Audio,
        ["Concept_Protected"] = PersistedIds.Column.IsProtected,
        ["Col_ModeKeep"] = PersistedIds.Column.ModeKeep,
        ["Col_Signature"] = PersistedIds.Column.Signature,
        ["Col_CategoryReason"] = PersistedIds.Column.CategoryReason,
        ["Col_JunkEvidence"] = PersistedIds.Column.JunkEvidence,
        ["Col_WorkingSet"] = PersistedIds.Column.WorkingSet,
        ["Col_PrivateWs"] = PersistedIds.Column.PrivateWorkingSet,
        ["Home_Commit"] = PersistedIds.Column.Commit,
        ["Col_Category"] = PersistedIds.Column.Category,
        ["Col_Workload"] = PersistedIds.Column.Workload,
    };

    /// <summary>未本地化的表头（英文缩写），直接字面量匹配。</summary>
    private static readonly Dictionary<string, string> LiteralHeaderToId = new(StringComparer.Ordinal)
    {
        ["CPU%"] = PersistedIds.Column.Cpu,
    };

    /// <summary>
    /// 从列反查持久化 id。
    ///
    /// v0.36.0：**优先读 <see cref="ColumnId"/> 附加属性**。此前只靠
    /// `UiStrings.Get(key)` 与表头文本比对——切语言后表头是切换前渲染的旧译文，
    /// 与当前语言下的 Get 结果对不上，列宽/显隐设置会静默失效。
    /// 附加属性是编译期常量，与语言无关。
    /// Header 文本比对保留为**兜底**（老配置或未加标记的列）。
    /// </summary>
    private static string? IdForColumn(DataGridColumn? column)
    {
        if (column == null) return null;

        // 1) 附加属性（最可靠，与语言无关）
        var tag = Helpers.ColumnId.GetValue(column);
        if (!string.IsNullOrEmpty(tag)) return tag;

        // 2) 兜底：表头文本比对
        return HeaderTextToId(column.Header?.ToString());
    }

    /// <summary>
    /// 兜底：按表头**文本**反查 id。
    ///
    /// 只在列没有 <see cref="ColumnId"/> 标记时才走到这里——用于兼容老版本配置文件里
    /// 按文本记录的列设置，以及未来可能新增但忘了加标记的列。
    ///
    /// ⚠ 这条路径**切语言后会失效**（表头是旧译文，Get 返回新译文），
    /// 所以它是兜底而非常规路径。守卫测试允许它存在，但要求显式标注
    /// `no-ui-logic-key` 说明理由，防止有人把新逻辑又写回文本比对。
    /// </summary>
    private static string? HeaderTextToId(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (LiteralHeaderToId.TryGetValue(text, out var direct)) return direct;
        foreach (var (key, id) in HeaderKeyToId)
            // no-ui-logic-key: 老配置兜底，仅文本匹配；主路径走 ColumnId 附加属性
            if (string.Equals(UiStrings.Get(key), text, StringComparison.Ordinal)) return id;
        return null;
    }

    private DataGridColumn? FindColumnById(string id)
    {
        if (ProcessGrid == null || string.IsNullOrEmpty(id)) return null;
        foreach (var col in ProcessGrid.Columns)
        {
            if (string.Equals(IdForColumn(col), id, StringComparison.Ordinal)) return col;
        }
        return null;
    }

    // ---- column widths / defaults (v0.22.0) ----

    /// <summary>XAML 默认列宽（「恢复默认列」用；首次 Loaded 时记录）。</summary>
    private readonly Dictionary<string, DataGridLength> _defaultColumnWidths = new();

    private void CaptureDefaultColumnWidths()
    {
        if (ProcessGrid == null) return;
        foreach (var col in ProcessGrid.Columns)
        {
            var id = IdForColumn(col);
            if (id != null && !_defaultColumnWidths.ContainsKey(id))
                _defaultColumnWidths[id] = col.Width;
        }
    }

    /// <summary>恢复用户上次的列宽（名称列是 * 自适应，不参与）。</summary>
    private void ApplyColumnWidths()
    {
        if (ProcessGrid == null) return;
        var widths = _config.Config.ProcessColumnWidths;
        if (widths == null || widths.Count == 0) return;
        foreach (var col in ProcessGrid.Columns)
        {
            if (col.DisplayIndex < 2) continue;   // PID / 名称
            var id = IdForColumn(col);
            if (id == null) continue;
            if (widths.TryGetValue(id, out var px) && px is >= 40 and <= 800)
                col.Width = new DataGridLength(px);
        }
    }

    /// <summary>把当前列宽写入配置（真正退出时调用；隐藏到托盘不算）。</summary>
    private void SaveColumnWidths()
    {
        if (ProcessGrid == null) return;
        var widths = new Dictionary<string, double>();
        foreach (var col in ProcessGrid.Columns)
        {
            if (col.DisplayIndex < 2) continue;
            var id = IdForColumn(col);
            if (id == null) continue;
            double w = col.ActualWidth;
            if (w is >= 40 and <= 800) widths[id] = Math.Round(w);
        }
        if (widths.Count == 0) return;
        _config.Config.ProcessColumnWidths = widths;
        _vm.ConfigStore.Save();
    }

    /// <summary>列设置菜单的「恢复默认列」：显隐与列宽都回到出厂值。</summary>
    private void RestoreDefaultColumns_Click(object sender, RoutedEventArgs e)
    {
        _config.Config.ProcessHiddenColumns = AppConfig.DefaultHiddenColumns();
        _config.Config.ProcessColumnWidths = new Dictionary<string, double>();
        _vm.ConfigStore.Save();

        ApplyColumnVisibility();
        foreach (var col in ProcessGrid.Columns)
        {
            var id = IdForColumn(col);
            if (id != null && _defaultColumnWidths.TryGetValue(id, out var w)) col.Width = w;
        }
        _vm.SetActionStatus(UiStrings.Get("Process_ColumnsReset"));
    }

    /// <summary>按配置应用列显隐。PID/名称固定可见（FrozenColumnCount=2），不被配置隐藏。</summary>
    private void ApplyColumnVisibility()
    {
        if (ProcessGrid == null) return;
        var hidden = _config.Config.ProcessHiddenColumns ?? new List<string>();
        foreach (var col in ProcessGrid.Columns)
        {
            // 前两列由 FrozenColumnCount 固定（PID/名称），任何语言下都不参与显隐
            if (col.DisplayIndex < 2) { col.Visibility = Visibility.Visible; continue; }
            var id = IdForColumn(col);
            // 表头没登记到 id 的列（例如后续新加）一律可见——宁可露出也不要凭空藏掉。
            if (id == null) { col.Visibility = Visibility.Visible; continue; }
            col.Visibility = hidden.Any(x => string.Equals(x, id, StringComparison.Ordinal))
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    /// <summary>把配置里的用途筛选同步到下拉框（初始化时调用）。</summary>
    private void ApplyWorkloadFilterToUi()
    {
        if (WorkloadFilterBox == null) return;
        var want = _config.Config.WorkloadFilter ?? "";
        // v0.22.0：不再先 SelectedIndex=0——那会触发一次 SelectionChanged → VM 写配置并 Save，
        // 把未知/损坏的 id 静默重置，且注释说的"避免多余 Save"实际上没做到。
        var match = WorkloadFilterBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, want, StringComparison.Ordinal));
        if (match != null)
            WorkloadFilterBox.SelectedItem = match;
        else if (WorkloadFilterBox.SelectedIndex < 0)
            WorkloadFilterBox.SelectedIndex = 0;   // 只在无选择时落到"全部"
    }

    // ---- new primitives: resume / memory priority / eco ----

    private ProcessInfo? GetSelectedProcess() => ProcessGrid.SelectedItem as ProcessInfo;

    private void CtxResumeProcess_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) { _vm.Status = UiStrings.Get("Process_SelectRow"); return; }
        if (!_vm.Cleanup.Suspended.IsSuspended(p.Pid)) { _vm.Status = UiStrings.F("Process_NotSuspendedByUs", p.Name); return; }
        _vm.ResumeSuspended(new SuspendRecord { Pid = p.Pid, Name = p.Name });
    }

    private void CtxMemPriorityLow_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) return;
        // v0.107.0：手动路径也要过安全网关——输入法组件硬拒绝（降优先级会让打字卡）。
        var verdict = DisposalGuard.Check(p, DisposalKind.LowerMemoryPriority, _vm.BuildGuardContext(manualOverride: true));
        if (!verdict.Allowed) { _vm.Status = verdict.Detail; return; }
        bool ok = _vm.ProcessService.SetMemoryPriority(p.Pid, 1); // VERY_LOW
        _vm.Status = ok ? UiStrings.F("Process_PriorityLowered", p.Name) : UiStrings.Get("Process_PriorityFail");
    }

    private void CtxMemPriorityNormal_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) return;
        bool ok = _vm.ProcessService.SetMemoryPriority(p.Pid, 5); // NORMAL
        _vm.Status = ok ? UiStrings.F("Process_PriorityRestored", p.Name) : UiStrings.Get("Process_PriorityFailShort");
    }

    private void CtxEcoOn_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) return;
        // v0.107.0：手动路径也要过安全网关——输入法组件硬拒绝（EcoQoS 是持久调度降级）。
        var verdict = DisposalGuard.Check(p, DisposalKind.EcoOn, _vm.BuildGuardContext(manualOverride: true));
        if (!verdict.Allowed) { _vm.Status = verdict.Detail; return; }
        bool ok = _vm.ProcessService.SetEcoMode(p.Pid, true);
        _vm.Status = ok ? UiStrings.F("Process_EcoOn", p.Name) : UiStrings.Get("Process_EcoFail");
    }

    private void CtxEcoOff_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) return;
        _vm.ProcessService.SetEcoMode(p.Pid, false);
    }

    // ---- feedback shortcuts from the process grid ----

    /// <summary>v0.22.0：空状态里的「清除筛选」——把 UI 与 VM 三个筛选一起复位。</summary>
    private void ClearProcessFilters_Click(object sender, RoutedEventArgs e)
    {
        if (SearchBox != null) SearchBox.Text = "";
        if (WorkloadFilterBox != null && WorkloadFilterBox.SelectedIndex != 0) WorkloadFilterBox.SelectedIndex = 0;
        if (ChipAll != null && ChipAll.IsChecked != true)
        {
            foreach (var name in new[] { "ChipSystem", "ChipGame", "ChipAi", "ChipUnknown", "ChipOwn" })
                if (FindName(name) is System.Windows.Controls.Primitives.ToggleButton other) other.IsChecked = false;
            ChipAll.IsChecked = true;
        }
        _vm.ClearProcessFilters();
    }

    /// <summary>v0.6.0：分类筛选芯片（互斥；全部=清空）；v0.89.0 加「自有项目」。</summary>
    private void CategoryChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.ToggleButton tb) return;
        // 互斥：选中自己、清掉兄弟；点已选中的"全部"无副作用
        foreach (var name in new[] { "ChipAll", "ChipSystem", "ChipGame", "ChipAi", "ChipUnknown", "ChipOwn" })
        {
            if (FindName(name) is System.Windows.Controls.Primitives.ToggleButton other && !ReferenceEquals(other, tb) && other.IsChecked == true)
                other.IsChecked = false;
        }
        if (!tb.IsChecked.HasValue || tb.IsChecked == false) tb.IsChecked = true; // 点已选中的芯片保持选中

        _vm.CategoryChip = tb.Name switch
        {
            "ChipSystem" => "system",
            "ChipGame" => "game",
            "ChipAi" => "ai",
            "ChipUnknown" => "unknown",
            "ChipOwn" => "own",
            _ => null
        };
    }

    /// <summary>v0.6.0：线程管理从独立页降级为右键入口（TID 级挂起/恢复）。</summary>
    private void ManageThreads_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) { _vm.Status = UiStrings.Get("Process_SelectRow"); return; }
        var win = new ThreadWindow(p, _vm.ProcessService) { Owner = this };
        win.Show();
    }

    /// <summary>右键「标记用途」（v0.4.0）：人工纠正优先于规则，下一轮刷新即生效。</summary>
    private void CtxWorkload_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) { _vm.Status = UiStrings.Get("Process_SelectRow"); return; }
        var tag = (sender as MenuItem)?.Tag as string ?? "";
        WorkloadKind? kind = Enum.TryParse<WorkloadKind>(tag, out var k) ? k : null;
        _vm.MarkWorkload(p, kind);
    }

    private void CtxFeedbackKeep_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) return;
        SubmitFeedback(p, keep: true, clean: false, system: false);
    }

    private void CtxFeedbackClean_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) return;
        SubmitFeedback(p, keep: false, clean: true, system: false);
    }

    /// <summary>v0.89.0：标记为自有项目（按 exe 路径登记；同路径全部进程生效）。</summary>
    private async void CtxFeedbackOwn_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) return;
        if (!_vm.MarkOwnProject(p)) { _vm.SetActionStatus(_vm.Status); return; }
        _vm.SetActionStatus(_vm.Status);
        await _vm.RefreshAsync();
    }

    /// <summary>v0.89.0：按目录登记自有项目（目录前缀覆盖其下 exe）。</summary>
    private async void CtxFeedbackOwnDir_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) return;
        if (!_vm.MarkOwnProject(p, directory: true)) { _vm.SetActionStatus(_vm.Status); return; }
        _vm.SetActionStatus(_vm.Status);
        await _vm.RefreshAsync();
    }

    /// <summary>v0.89.0：取消覆盖该进程的自有项目登记。</summary>
    private async void CtxFeedbackOwnClear_Click(object sender, RoutedEventArgs e)
    {
        var p = GetSelectedProcess();
        if (p == null) return;
        _vm.ClearOwnProject(p);
        _vm.SetActionStatus(_vm.Status);
        await _vm.RefreshAsync();
    }

    private void SubmitFeedback(ProcessInfo p, bool keep, bool clean, bool system)
    {
        // v0.40.2：**不写 ReportedCategory**。
        //
        // 旧实现是 `ReportedCategory = keep ? p.Category : clean ? BackgroundService : p.Category`——
        // 相当于把"此刻的分类快照"写成一条永久分类修正。后果：
        //   · 右键「需保留」→ 该进程的分类被冻结成当时的判定，规则改进后也不会再更新；
        //   · 右键「可清理」→ 强制写成 BackgroundService，与"清理"这个意图毫无关系。
        // 这正是「标记用途 ≠ 修正分类」的第三个实例（前两个是 SetWorkload 和旧迁移数据）。
        // 标签本身（MarkKeep/MarkCleanable/MarkSystem）已经足够表达意图。
        var entry = new FeedbackEntry
        {
            ProcessName = p.Name,
            ExecutablePath = p.ExecutablePath,
            Publisher = p.SignatureSubject,
            ReportedCategory = null,
            UserNote = keep ? UiStrings.Get("Process_MarkKeep") : clean ? UiStrings.Get("Process_MarkCleanable") : UiStrings.Get("Process_MarkSystem"),
            MarkKeep = keep,
            MarkCleanable = clean,
            MarkSystem = system,
            Scope = "process"
        };
        _vm.AddFeedback(entry);

        // v0.38.0：用户说"保留/不是垃圾"是最可靠的**误报标注**，落进语料供将来标定阈值。
        // 注意只在 keep（明确否定垃圾判定）时记：clean 是"确认可清理"，属于正向样本，
        // 但用户点"可清理"的门槛远低于真的看懂了证据，可信度不如 keep。
        if (keep || clean)
        {
            try
            {
                // v0.53.0：用**判定当时**写回 ProcessInfo 的结果，而不是用空规则重算。
                // 重算得到的分数/信号与用户实际否定的那次判红无关，不能用于阈值标定。
                // 信号明细已不保存（v0.39.0 删除死数据的物化），但分数/等级/依据是当时的。
                var result = new JunkEvidenceResult(
                    p.JunkEvidenceScore, p.JunkGrade,
                    Array.Empty<JunkSignal>(), Array.Empty<JunkAxis>(), p.JunkBasis);
                // v0.58.0：clean 也入库（正样本）。此前只写 keep，语料里没有一条正样本，
                // Wilson 上界的分子分母恒等，永远无法标定。
                _vm.Engine.EvidenceCorpus?.Record(p, result,
                    keep ? CorpusLabel.UserRejected : CorpusLabel.ConfirmedTp,
                    note: keep ? UiStrings.Get("Feedback_NoteKeep") : UiStrings.Get("Feedback_NoteClean"));
            }
            catch { /* 语料是辅助数据 */ }
        }

        var markLabel = keep ? UiStrings.Get("Concept_KeepMark")
            : clean ? UiStrings.Get("Concept_CleanableMark") : UiStrings.Get("Term_SystemProcess");
        _vm.Status = UiStrings.F("Process_MarkRecorded", p.Name, markLabel);
    }
}
