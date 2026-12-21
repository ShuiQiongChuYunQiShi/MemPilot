using System.Diagnostics;
using System.IO;

namespace MemPilot.App;

/// <summary>
/// 首次运行说明（v0.10.0）：主页顶部一条可关闭的横幅，说明"默认什么都不会做"。
/// 为什么不做模态引导：用户明确反感模态弹窗（只用于破坏性确认），而这条信息本身
/// 只需要"能随时回头看"——所以做成横幅 + 两个链接，关掉后写 config 永久不再出现。
/// </summary>
public partial class MainWindow : Window
{
    private void ApplyFirstRunNotice()
    {
        if (FirstRunNotice == null) return;
        FirstRunNotice.Visibility = _config.Config.FirstRunNoticeDismissed
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void DismissFirstRunNotice_Click(object sender, RoutedEventArgs e)
    {
        _config.Config.FirstRunNoticeDismissed = true;
        try { _config.Save(); } catch (Exception ex) { Diag.Record("firstrun:save", ex); }
        if (FirstRunNotice != null) FirstRunNotice.Visibility = Visibility.Collapsed;
    }

    // ================= v0.76.0：主页「谁在占内存」统一占用账本 =================

    /// <summary>展开/折叠占用账本的一行。</summary>
    private void OccupancyRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is OccupancyRowViewModel row)
            _vm.ToggleOccupancyExpanded(row);
    }

    /// <summary>
    /// 一键结束某占用行（L4）：预览 → 两次确认 → 逐项 Cleanup.Execute → 状态摘要 → 刷新。
    /// 只作用于该行的归属进程；受保护/系统/未知分类/AI 生成/租约保护等仍由 DisposalGuard 拦截。
    /// </summary>
    private async void OccupancyKill_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not OccupancyRowViewModel row) return;

        var preview = _vm.BuildOccupancyKillPreview(row.Key);
        if (preview.Killable.Count == 0)
        {
            var skipLines = preview.Skipped.Take(5)
                .Select(s => $"  {s.Name} (PID {s.Pid}) — {s.Detail}");
            var none = UiStrings.F("Home_OccupancyKillNone", row.DisplayName, preview.Skipped.Count);
            if (preview.Skipped.Count > 0)
                none += "\n" + string.Join("\n", skipLines)
                      + (preview.Skipped.Count > 5 ? "\n" + UiStrings.F("Projects_ForceKillMore", preview.Skipped.Count - 5) : "");
            MessageBox.Show(none, UiStrings.Get("Common_Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var names = string.Join("\n", preview.Killable.Take(10)
            .Select(i => $"  {i.Name} (PID {i.Pid}, {i.Basis})"));
        if (preview.Killable.Count > 10)
            names += "\n" + UiStrings.F("Projects_ForceKillMore", preview.Killable.Count - 10);
        var skippedSummary = preview.Skipped.Count == 0
            ? ""
            : "\n\n" + UiStrings.F("Projects_ForceKillSkipSummary", preview.Skipped.Count) + "\n"
              + string.Join("\n", preview.Skipped.Take(5)
                  .Select(s => $"  {s.Name} (PID {s.Pid}) — {s.Detail}"))
              + (preview.Skipped.Count > 5 ? "\n" + UiStrings.F("Projects_ForceKillMore", preview.Skipped.Count - 5) : "");

        var confirm = UiStrings.F("Home_OccupancyKillConfirm", row.DisplayName, preview.Killable.Count, names, skippedSummary);
        if (MessageBox.Show(confirm, UiStrings.Get("Btn_ConfirmL4"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (MessageBox.Show(UiStrings.F("Home_OccupancyKillSecond", row.DisplayName, preview.Killable.Count),
                UiStrings.Get("Btn_FinalConfirm"), MessageBoxButton.YesNo, MessageBoxImage.Stop) != MessageBoxResult.Yes)
            return;

        _vm.SetActionStatus(UiStrings.Get("Home_OccupancyKillBusy"));
        var outcome = await _vm.ForceKillOccupancyAsync(row.Key);
        await _vm.RefreshAsync();
        _vm.SetActionStatus(UiStrings.F("Home_OccupancyKillResult",
            outcome.Killed, outcome.Total, outcome.Skipped, outcome.Failed));
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_config.DataDirectory) { UseShellExecute = true }); }
        catch (Exception ex) { _vm.Status = UiStrings.Get("Home_OpenDataFailed") + ex.Message; }
    }

    private void OpenReadme_Click(object sender, RoutedEventArgs e)
    {
        // 发布包里 README 就在 exe 旁边；开发态则向上找仓库根。
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "README.md");
                if (File.Exists(candidate))
                {
                    Process.Start(new ProcessStartInfo(candidate) { UseShellExecute = true });
                    return;
                }
            }
            _vm.Status = UiStrings.Get("Home_ReadmeMissing");
        }
        catch (Exception ex) { _vm.Status = UiStrings.Get("Home_OpenReadmeFailed") + ex.Message; }
    }
}
