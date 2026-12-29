namespace MemPilot.App;

public partial class MainWindow : Window
{
    private async void Optimize_Click(object sender, RoutedEventArgs e)
    {
        var targets = _vm.UnusedCandidates.ToList();
        if (targets.Count == 0)
        {
            _vm.Status = UiStrings.Get("Cleanup_EmptyHint");
            return;
        }
        long before = _vm.SysMem.AvailablePhysicalBytes;
        foreach (var c in targets)
            await _vm.PerformCleanupAsync(c, CleanupActionLevel.L1Trim, manualOverride: false);
        await _vm.RefreshAsync();
        long delta = _vm.SysMem.AvailablePhysicalBytes - before;
        string msg = UiStrings.F("Cleanup_TrimResult", targets.Count, delta >= 0 ? "+" : "", delta / 1073741824.0);
        // v0.11.0：完成通知改走 SetActionStatus（60 秒保留），不再发托盘气球
        _vm.Status = msg;
    }

    // ---- cleanup actions ----

    /// <summary>
    /// 可清理页的选中候选（v0.22.0：**只看本页表格**）。
    /// 旧实现回退到进程页的 ProcessGrid.SelectedItem——在进程页右键「强制结束」时，
    /// 若清理页还留着上次的选择，动作会落到那个进程上（跨页串扰，实测可复现）。
    /// </summary>
    private UnusedCandidate? GetSelectedFromCleanupPage()
        => UnusedGrid?.SelectedItem as UnusedCandidate;

    /// <summary>进程页右键菜单的选中项（v0.22.0：只看 ProcessGrid，永不回退到别的页面）。</summary>
    private UnusedCandidate? GetSelectedFromProcessPage()
    {
        if (ProcessGrid?.SelectedItem is not ProcessInfo pi) return null;
        return new UnusedCandidate
        {
            Process = pi,
            Reasons = new List<string> { UiStrings.Get("Cleanup_ManualSelect") },
            EstimatedReclaimableBytes = pi.Memory.PrivateWorkingSetBytes,
            EstimatedCommitReclaimableBytes = pi.Memory.PrivateBytes,
            Risk = ProcessRiskLevel.Medium,
            SuggestedLevel = CleanupActionLevel.L1Trim
        };
    }

    private async Task RunCleanup(UnusedCandidate c, CleanupActionLevel level)
    {
        var childNote = c.Process.ChildCount > 0
            ? UiStrings.F("Cleanup_ChildNote", c.Process.ChildCount)
            : "";
        // v0.89.0：手动单 PID 处置仍可用（ManualOverride 越过偏好层），但确认框必须标注「自有项目」。
        var ownNote = c.Process.IsOwnProject ? UiStrings.Get("Cleanup_OwnProjectNote") : "";
        if (level == CleanupActionLevel.L4ForceKill)
        {
            var msg = UiStrings.F("Cleanup_ForceKillConfirm", c.Process.Name, c.Process.Pid,
                c.EstimatedReclaimableBytes / 1048576.0, childNote) + ownNote;
            if (MessageBox.Show(msg, UiStrings.Get("Btn_ConfirmL4"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            if (MessageBox.Show(UiStrings.Get("Cleanup_SecondConfirm"), UiStrings.Get("Common_Confirm"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        }
        else if (level == CleanupActionLevel.L2Suspend)
        {
            if (MessageBox.Show(UiStrings.F("Cleanup_SuspendConfirm", c.Process.Name) + ownNote,
                UiStrings.Get("Common_Confirm"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        }
        else if (level == CleanupActionLevel.L3GracefulClose)
        {
            if (MessageBox.Show(UiStrings.F("Cleanup_CloseConfirm", c.Process.Name, c.Process.Pid, childNote) + ownNote,
                UiStrings.Get("Btn_ConfirmL3"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        }
        // v0.42.0：这条路径是**用户明确点击 + 二次确认框**之后的动作，
        // 属于真正的人工意图，传 manualOverride: true。
        // 旧实现传 false，导致「手动可越过偏好性拒绝」在 UI 上不成立。
        await _vm.PerformCleanupAsync(c, level, manualOverride: true);
        await _vm.RefreshAsync();
    }

    private async void L1_Click(object sender, RoutedEventArgs e) => await SelectedCleanup(CleanupActionLevel.L1Trim);
    private async void L2_Click(object sender, RoutedEventArgs e) => await SelectedCleanup(CleanupActionLevel.L2Suspend);
    private async void L3_Click(object sender, RoutedEventArgs e) => await SelectedCleanup(CleanupActionLevel.L3GracefulClose);
    private async void L4_Click(object sender, RoutedEventArgs e) => await SelectedCleanup(CleanupActionLevel.L4ForceKill);

    private async Task SelectedCleanup(CleanupActionLevel level)
    {
        var c = GetSelectedFromCleanupPage();
        if (c == null)
        {
            SelectionHint.Text = UiStrings.Get("Cleanup_NoSelection");
            return;
        }
        await RunCleanup(c, level);
    }

    // ---- 告警触达（v0.1.8）：主页横幅 + 托盘气泡 ----

    private async void QuickRelief_Click(object sender, RoutedEventArgs e)
    {
        _vm.SetActionStatus(UiStrings.Get("Cleanup_LowRiskRunning"));
        try
        {
            var msg = await _vm.QuickReliefAsync();
            _vm.Status = msg;
        }
        catch (Exception ex) { _vm.SetActionStatus(UiStrings.Get("Cleanup_MakeRoomFailed") + ex.Message); }
    }

    private void DismissAlert_Click(object sender, RoutedEventArgs e) => _vm.DismissAlert();

    /// <summary>v0.27.0：AI 会话横幅上的一键开启自动预留。</summary>
    private void EnableAutoLease_Click(object sender, RoutedEventArgs e) => _vm.EnableAutoLeaseForAi();

    private void ApplyLowRiskPreset_Click(object sender, RoutedEventArgs e)
    {
        // v0.10.0：原来还勾了 AutoOptimize（系统内存自动优化），但那个方法从未被引擎调用——
        // 勾了等于什么都没做。现在只留真正有效的两项。
        SetAutoJunkSweep.IsChecked = true;
        SetAutoJunkSweepOrphansOnly.IsChecked = true;
        SaveSettings_Click(sender, e); // 复用保存路径：落盘并重启引擎
        _vm.Status = UiStrings.Get("Cleanup_LowRiskApplied");
    }

    // ---- 未识别复核队列（P3.3）：人工核实后写入反馈库，分类器下一轮生效 ----
    // v0.89.0：队列按 exe 路径聚合（ReviewQueueRow）；选一行操作覆盖该组全部进程。

    private ReviewQueueRow? GetSelectedReview() => ReviewGrid?.SelectedItem as ReviewQueueRow;

    private async void ReviewMarkClean_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedReview();
        if (row == null) { SelectionHint.Text = UiStrings.Get("Cleanup_SelectReviewRow"); return; }
        var p = row.Representative;
        _vm.AddFeedback(new FeedbackEntry
        {
            ProcessName = p.Name,
            ExecutablePath = row.ExecutablePath,
            Publisher = p.SignatureSubject,
            ReportedCategory = ProcessCategory.Bloatware,
            MarkCleanable = true
        });
        SelectionHint.Text = UiStrings.F("Cleanup_MarkedCleanable", row.Name);
        await _vm.RefreshAsync();
    }

    private async void ReviewMarkKeep_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedReview();
        if (row == null) { SelectionHint.Text = UiStrings.Get("Cleanup_SelectReviewRow"); return; }
        var p = row.Representative;
        _vm.AddFeedback(new FeedbackEntry
        {
            ProcessName = p.Name,
            ExecutablePath = row.ExecutablePath,
            Publisher = p.SignatureSubject,
            ReportedCategory = ProcessCategory.ThirdPartyApp,
            MarkKeep = true
        });
        SelectionHint.Text = UiStrings.F("Cleanup_MarkedKeep", row.Name);
        await _vm.RefreshAsync();
    }

    /// <summary>v0.89.0：标记为自有项目（独立归属状态）——按 exe 路径登记，覆盖同路径全部进程。</summary>
    private async void ReviewMarkOwn_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedReview();
        if (row == null) { SelectionHint.Text = UiStrings.Get("Cleanup_SelectReviewRow"); return; }
        if (!_vm.MarkOwnProject(row.Representative))
        {
            SelectionHint.Text = _vm.Status;
            return;
        }
        SelectionHint.Text = UiStrings.F("Cleanup_MarkedOwnProject", row.Name);
        await _vm.RefreshAsync();
    }

    private async void ReviewLookup_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedReview();
        if (row == null) { SelectionHint.Text = UiStrings.Get("Cleanup_SelectReviewRow"); return; }
        var p = row.Representative;
        SelectionHint.Text = UiStrings.F("Cleanup_LookupRunning", row.Name);
        try
        {
            var r = await _vm.OnlineLookup.LookupAsync(p);
            _vm.Classification.ApplyOnlineResult(p, r);
            SelectionHint.Text = UiStrings.F("Cleanup_LookupResult", row.Name, r.Status, r.Summary);
            await _vm.RefreshAsync();
        }
        catch (Exception ex) { SelectionHint.Text = UiStrings.Get("Cleanup_LookupFailed") + ex.Message; }
    }

    // ---- 批量处置（一键压缩 / 全部候选 L1 / 全部候选按建议级别） ----

    // v0.90.0：启动项面板（含禁用/恢复/账本）已迁至「程序总览」页，见 MainWindow.ProgramsPage.cs。

    private async void SweepJunk_Click(object sender, RoutedEventArgs e)
    {
        var plan = _vm.BuildJunkSweepPlan();
        // v0.22.0：SelectionHint 在可清理页——从主页点这个按钮时用户看不到，
        // 所以结果同时写到全局状态栏（与「回收闲置工作集」一致）。
        if (plan.Count == 0)
        {
            SelectionHint.Text = UiStrings.Get("Cleanup_NoJunk");
            _vm.SetActionStatus(UiStrings.Get("Cleanup_NoJunk"));
            return;
        }
        int kills = plan.Count(i => i.Action == CleanupActionLevel.L4ForceKill);
        int trims = plan.Count - kills;
        var names = string.Join(UiStrings.Get("Common_ListSeparator"), plan.Take(10).Select(i => $"{i.Process.Name}(PID {i.Process.Pid})"));
        var more = plan.Count > 10 ? UiStrings.F("Common_AndMore", plan.Count) : "";
        var msg = UiStrings.F("Cleanup_JunkPlanConfirm", kills, trims, names, more);
        if (MessageBox.Show(msg, UiStrings.Get("Btn_ConfirmSweep"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        // v0.104.0（D04）：含 L4 的计划必须第二次确认并逐项列出（L4 不可恢复）。
        if (kills > 0)
        {
            var killNames = string.Join(UiStrings.Get("Common_ListSeparator"),
                plan.Where(i => i.Action == CleanupActionLevel.L4ForceKill).Take(12)
                    .Select(i => $"{i.Process.Name}(PID {i.Process.Pid})"))
                + (kills > 12 ? UiStrings.F("Common_AndMore", kills) : "");
            if (MessageBox.Show(UiStrings.F("Cleanup_JunkL4Confirm", kills, killNames),
                    UiStrings.Get("Btn_ConfirmL4"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        }
        SelectionHint.Text = UiStrings.Get("Cleanup_Sweeping");
        _vm.SetActionStatus(UiStrings.Get("Cleanup_Sweeping"));
        var summary = await _vm.ExecuteJunkSweepAsync(plan);
        SelectionHint.Text = summary;
        _vm.SetActionStatus(summary);
        await _vm.RefreshAsync();
    }

    private async void TrimAllWs_Click(object sender, RoutedEventArgs e)
    {
        SelectionHint.Text = UiStrings.Get("Cleanup_TrimAllRunning");
        try
        {
            var msg = await _vm.TrimAllWorkingSetsAsync();
            // v0.11.0 P0-8：不再写系统内存清理页的 CleanResultText——用户在哪个页就在哪看到，
            // 动作反馈统一走 SetActionStatus（状态栏 60 秒保留）
            _vm.SetActionStatus(msg);
            SelectionHint.Text = msg;
            await _vm.RefreshAsync();
        }
        catch (Exception ex) { _vm.SetActionStatus(UiStrings.Get("Cleanup_TrimFailed") + ex.Message); }
    }

    private async void BatchL1_Click(object sender, RoutedEventArgs e)
    {
        var cands = _vm.UnusedCandidates.ToList();
        if (cands.Count == 0) { SelectionHint.Text = UiStrings.Get("Cleanup_NoCandidates"); return; }
        SelectionHint.Text = UiStrings.F("Cleanup_TrimmingCandidates", cands.Count);
        var (_, _, summary) = await _vm.BatchCleanupAsync(cands, CleanupActionLevel.L1Trim);
        SelectionHint.Text = summary;
        await _vm.RefreshAsync();
    }

    private async void BatchSuggested_Click(object sender, RoutedEventArgs e)
    {
        var cands = _vm.UnusedCandidates.ToList();
        if (cands.Count == 0) { SelectionHint.Text = UiStrings.Get("Cleanup_NoCandidates"); return; }
        int l4 = cands.Count(c => c.SuggestedLevel == CleanupActionLevel.L4ForceKill);
        int l3 = cands.Count(c => c.SuggestedLevel == CleanupActionLevel.L3GracefulClose);
        int l2 = cands.Count(c => c.SuggestedLevel == CleanupActionLevel.L2Suspend);
        if (l3 + l4 + l2 > 0)
        {
            var destructive = cands.Where(c => c.SuggestedLevel >= CleanupActionLevel.L3GracefulClose)
                                   .Select(c => $"{c.Process.Name}(PID {c.Process.Pid})").ToList();
            var names = string.Join(UiStrings.Get("Common_ListSeparator"), destructive.Take(8))
                        + (destructive.Count > 8 ? UiStrings.F("Common_AndMore", destructive.Count) : "");
            var msg = UiStrings.F("Cleanup_BatchConfirm", cands.Count, l3, l4, l2, names);
            if (MessageBox.Show(msg, UiStrings.Get("Btn_ConfirmBatch"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            // v0.104.0（D04）：批量计划含 L4 时，第二次确认单独列出将被强制结束的进程。
            if (l4 > 0)
            {
                var kills = cands.Where(c => c.SuggestedLevel == CleanupActionLevel.L4ForceKill)
                                 .Select(c => $"{c.Process.Name}(PID {c.Process.Pid})").ToList();
                var killNames = string.Join(UiStrings.Get("Common_ListSeparator"), kills.Take(12))
                                + (kills.Count > 12 ? UiStrings.F("Common_AndMore", kills.Count) : "");
                if (MessageBox.Show(UiStrings.F("Cleanup_BatchL4Confirm", l4, killNames),
                        UiStrings.Get("Btn_ConfirmL4"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            }
        }
        SelectionHint.Text = UiStrings.F("Cleanup_BatchRunning", cands.Count);
        var (_, _, summary) = await _vm.BatchCleanupAsync(cands);
        SelectionHint.Text = summary;
        await _vm.RefreshAsync();
    }

    // 进程页右键菜单（MainWindow.xaml:661-664）：只作用于 ProcessGrid 的选中行
    private async void CtxL1_Click(object sender, RoutedEventArgs e) { var c = GetSelectedFromProcessPage(); if (c != null) await RunCleanup(c, CleanupActionLevel.L1Trim); }
    private async void CtxL2_Click(object sender, RoutedEventArgs e) { var c = GetSelectedFromProcessPage(); if (c != null) await RunCleanup(c, CleanupActionLevel.L2Suspend); }
    private async void CtxL3_Click(object sender, RoutedEventArgs e) { var c = GetSelectedFromProcessPage(); if (c != null) await RunCleanup(c, CleanupActionLevel.L3GracefulClose); }
    private async void CtxL4_Click(object sender, RoutedEventArgs e) { var c = GetSelectedFromProcessPage(); if (c != null) await RunCleanup(c, CleanupActionLevel.L4ForceKill); }

    // 可清理页右键菜单（MainWindow.xaml:768-771）：只看 UnusedGrid
    private async void UnusedL1_Click(object sender, RoutedEventArgs e) => await SelectedCleanup(CleanupActionLevel.L1Trim);
    private async void UnusedL2_Click(object sender, RoutedEventArgs e) => await SelectedCleanup(CleanupActionLevel.L2Suspend);
    private async void UnusedL3_Click(object sender, RoutedEventArgs e) => await SelectedCleanup(CleanupActionLevel.L3GracefulClose);
    private async void UnusedL4_Click(object sender, RoutedEventArgs e) => await SelectedCleanup(CleanupActionLevel.L4ForceKill);
}
