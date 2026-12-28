using System.Windows;
using MemPilot.Services;

namespace MemPilot.App;

public partial class MainWindow : Window
{
    /// <summary>v0.71.0：项目观测页的刷新（只读，重算外部项目账本）。</summary>
    private void RefreshProjects_Click(object sender, RoutedEventArgs e) => _vm.RefreshExternalProjects();

    // v0.99.0：项目页快捷调级（写项目策略规则优先级）
    private void ProjectPriorityLow_Click(object sender, RoutedEventArgs e) => SetSelectedProjectPriority(LeasePriorityPolicy.Low);
    private void ProjectPriorityNormal_Click(object sender, RoutedEventArgs e) => SetSelectedProjectPriority(LeasePriorityPolicy.Normal);
    private void ProjectPriorityHigh_Click(object sender, RoutedEventArgs e) => SetSelectedProjectPriority(LeasePriorityPolicy.High);

    private void SetSelectedProjectPriority(int value)
    {
        var project = _vm?.SelectedExternalProject;
        if (project == null) return;
        _vm!.SetProjectPriority(project.Id, value);
    }

    // v0.100.0：三域资源预检卡片（只读建议；用户点「应用建议」才写 policies.json）
    private void ResourcePrecheckRefresh_Click(object sender, RoutedEventArgs e)
        => _vm?.RefreshResourcePrecheck();

    private void ResourcePrecheckApply_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var msg = _vm.ApplyResourcePrecheck();
        if (!string.IsNullOrEmpty(msg)) _vm.SetActionStatus(msg);
    }

    /// <summary>v0.89.0：项目页双分区切换「本地项目 / 第三方应用」（互斥 ToggleButton，默认本地）。</summary>
    private void ProjectsSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.ToggleButton tb) return;
        if (ProjectsLocalToggle == null || ProjectsAppsToggle == null ||
            ProjectsLocalPanel == null || ProjectsAppsPanel == null) return;
        bool apps = ReferenceEquals(tb, ProjectsAppsToggle);
        ProjectsLocalToggle.IsChecked = !apps;
        ProjectsAppsToggle.IsChecked = apps;
        ProjectsLocalPanel.Visibility = apps ? Visibility.Collapsed : Visibility.Visible;
        ProjectsAppsPanel.Visibility = apps ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// v0.75.0：强制结束选中项目的归属进程（L4）。
    /// 先预览（可结束 / 跳过及原因）→ 第一次确认 → 第二次确认（沿用 L4 双确认不变式）→ 执行。
    /// 只作用于归属该项目的进程；受保护/系统/未知分类/AI 生成/租约保护等仍由 DisposalGuard 拦截。
    /// </summary>
    private async void ForceKillProject_Click(object sender, RoutedEventArgs e)
    {
        var project = _vm.SelectedExternalProject;
        if (project == null) return;

        var preview = _vm.BuildProjectKillPreview(project.Id);
        if (preview.Killable.Count == 0)
        {
            var skipLines = preview.Skipped.Take(5)
                .Select(s => $"  {s.Name} (PID {s.Pid}) — {s.Detail}");
            var none = UiStrings.F("Projects_ForceKillNone", project.Name, preview.Skipped.Count);
            if (preview.Skipped.Count > 0)
                none += "\n" + string.Join("\n", skipLines)
                      + (preview.Skipped.Count > 5 ? "\n" + UiStrings.F("Projects_ForceKillMore", preview.Skipped.Count - 5) : "");
            MessageBox.Show(none, UiStrings.Get("Common_Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // v0.84.0（R-04）：列出全部目标（含路径），不再只给前 10 个名字。
        var names = KillTargetLines(preview, 20);
        var skippedSummary = preview.Skipped.Count == 0
            ? ""
            : "\n\n" + UiStrings.F("Projects_ForceKillSkipSummary", preview.Skipped.Count) + "\n"
              + string.Join("\n", preview.Skipped.Take(5)
                  .Select(s => $"  {s.Name} (PID {s.Pid}) — {s.Detail}"))
              + (preview.Skipped.Count > 5 ? "\n" + UiStrings.F("Projects_ForceKillMore", preview.Skipped.Count - 5) : "");

        var confirm = UiStrings.F("Projects_ForceKillConfirm", project.Name, preview.Killable.Count, names, skippedSummary);
        if (MessageBox.Show(confirm, UiStrings.Get("Btn_ConfirmL4"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (MessageBox.Show(UiStrings.F("Projects_ForceKillSecond", project.Name, preview.Killable.Count),
                UiStrings.Get("Btn_FinalConfirm"), MessageBoxButton.YesNo, MessageBoxImage.Stop) != MessageBoxResult.Yes)
            return;

        _vm.SetActionStatus(UiStrings.Get("Projects_ForceKillBusy"));
        var outcome = await _vm.ExecuteProjectKillAsync(project.Id, preview);
        await _vm.RefreshAsync();
        _vm.SetActionStatus(UiStrings.F("Projects_ForceKillResult",
            outcome.Killed, outcome.Total, outcome.Skipped, outcome.Failed));
    }
}
