namespace MemPilot.App;

/// <summary>提交告急 L3 非模态确认卡（v0.11.0 P1-3）的按钮处理。</summary>
public partial class MainWindow
{
    private void ConfirmCommitRelief_Click(object sender, RoutedEventArgs e) => _vm.ConfirmCommitRelief();
    private void DismissCommitRelief_Click(object sender, RoutedEventArgs e) => _vm.DismissCommitRelief();

    // ---- 低可用兜底的"继续压缩"确认卡（v0.24.0）----
    private void ConfirmFloorTrim_Click(object sender, RoutedEventArgs e) => _vm.ConfirmFloorTrimContinue();
    private void DismissFloorTrim_Click(object sender, RoutedEventArgs e) => _vm.DismissFloorTrimContinue();

    // ---- 项目优先级让出确认卡（v0.62.0，挂起可恢复、2 小时后自动恢复）----
    private void ConfirmPriorityRelief_Click(object sender, RoutedEventArgs e) => _vm.ConfirmPriorityRelief();
    private void DismissPriorityRelief_Click(object sender, RoutedEventArgs e) => _vm.DismissPriorityRelief();

    // ---- WSL 常驻提示卡（v0.22.0，只提示/复制，不执行）----
    private void CopyWslCommand_Click(object sender, RoutedEventArgs e) => _vm.CopyWslShutdownCommand();
    private void DismissWslHint_Click(object sender, RoutedEventArgs e) => _vm.DismissWslHint();

    // ---- 60 秒 commit 演示（v0.22.0）----
    private async void RunCommitDemo_Click(object sender, RoutedEventArgs e) => await _vm.RunCommitDemoAsync();
    private void CloseCommitDemo_Click(object sender, RoutedEventArgs e) => _vm.CloseCommitDemo();

    // ---- 垃圾进程建议卡（v0.15.0）----

    private void SuspendJunk2h_Click(object sender, RoutedEventArgs e) => _vm.SuspendJunk(TimeSpan.FromHours(2));
    private void SuspendJunk8h_Click(object sender, RoutedEventArgs e) => _vm.SuspendJunk(TimeSpan.FromHours(8));

    /// <summary>结束进程：无窗口候选走既有 L4 双确认（不绕过安全流程），有窗口的走 L3。</summary>
    private async void CleanupJunk_Click(object sender, RoutedEventArgs e)
    {
        // v0.17.0：先取快照再动状态——L4 双确认是模态框（泵消息），期间可能到达新的建议事件
        var candidates = _vm.JunkAdviceCandidatesSnapshot();
        var windowless = _vm.PrepareJunkCleanup();
        if (candidates.Count == 0) return;

        // 有窗口 → L3 优雅关闭。v0.17.0：移到后台线程——每个 L3 最多等 8 秒，
        // 之前同步跑在 UI 线程上，点一次「结束」可能卡住整个界面数十秒。
        var windowed = candidates.Where(p => p.HasVisibleWindow).ToList();
        var done = new List<int>();
        // v0.31.0：用户已显式点"结束"，属手动操作 → ManualOverride=true 越过偏好性拒绝，
        // 但**不越过安全不变式**（受保护/系统/服务/游戏/前台/发声仍会拒绝）。
        // 此前这两处 Execute 完全没传 guard，等于绕过了 v0.30 的单一网关。
        var guard = _vm.BuildGuardContext(manualOverride: true);
        if (windowed.Count > 0)
        {
            var l3Done = await Task.Run(() =>
            {
                var ok = new List<int>();
                foreach (var p in windowed)
                {
                    var r = _vm.Cleanup.Execute(p, CleanupActionLevel.L3GracefulClose,
                        _config.Config.GracefulCloseTimeoutSeconds, guard);
                    if (r.Success) ok.Add(p.Pid);
                }
                return ok;
            });
            done.AddRange(l3Done);
        }
        if (windowless.Count > 0)
        {
            var names = string.Join(UiStrings.Get("Common_ListSeparator"), windowless.Select(p => $"{p.Name}(PID {p.Pid})"));
            if (System.Windows.MessageBox.Show(
                    UiStrings.F("Relief_WindowlessConfirm", names),
                    UiStrings.Get("Btn_ConfirmForceKill"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                // 第二次确认（沿用 L4 双确认不变式）
                if (System.Windows.MessageBox.Show(
                        UiStrings.F("Relief_SecondConfirm", windowless.Count),
                        UiStrings.Get("Btn_FinalConfirm"), MessageBoxButton.YesNo, MessageBoxImage.Stop) == MessageBoxResult.Yes)
                {
                    foreach (var p in windowless)
                    {
                        var r = _vm.Cleanup.Execute(p, CleanupActionLevel.L4ForceKill, 0, guard);
                        if (r.Success) done.Add(p.Pid);
                    }
                }
            }
        }
        await _vm.FinishJunkCleanupAsync(done, candidates);
        _vm.SetActionStatus(UiStrings.F("Relief_JunkDone", done.Count, candidates.Count));
    }

    private void DismissJunkAdvice_Click(object sender, RoutedEventArgs e) => _vm.DismissJunkAdvice();
}
