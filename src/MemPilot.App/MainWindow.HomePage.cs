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

        // v0.84.0（R-04）：列出全部目标（含路径），不再只给前 10 个名字。
        var names = KillTargetLines(preview, 20);
        var skippedSummary = preview.Skipped.Count == 0
            ? ""
            : "\n\n" + UiStrings.F("Projects_ForceKillSkipSummary", preview.Skipped.Count) + "\n"
              + string.Join("\n", preview.Skipped.Take(5)
                  .Select(s => $"  {s.Name} (PID {s.Pid}) — {s.Detail}"))
              + (preview.Skipped.Count > 5 ? "\n" + UiStrings.F("Projects_ForceKillMore", preview.Skipped.Count - 5) : "");

        // v0.84.0（R-04）：应用族行可能包含来自多个不相关项目的同名运行时进程。
        var crossProject = row.Key.StartsWith("app:", StringComparison.OrdinalIgnoreCase)
            ? "\n\n" + UiStrings.Get("Kill_CrossProjectWarning")
            : "";
        var confirm = UiStrings.F("Home_OccupancyKillConfirm", row.DisplayName, preview.Killable.Count, names, skippedSummary)
            + crossProject;
        if (MessageBox.Show(confirm, UiStrings.Get("Btn_ConfirmL4"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (MessageBox.Show(UiStrings.F("Home_OccupancyKillSecond", row.DisplayName, preview.Killable.Count),
                UiStrings.Get("Btn_FinalConfirm"), MessageBoxButton.YesNo, MessageBoxImage.Stop) != MessageBoxResult.Yes)
            return;

        _vm.SetActionStatus(UiStrings.Get("Home_OccupancyKillBusy"));
        var outcome = await _vm.ExecuteOccupancyKillAsync(row.Key, preview);
        await _vm.RefreshAsync();
        _vm.SetActionStatus(UiStrings.F("Home_OccupancyKillResult",
            outcome.Killed, outcome.Total, outcome.Skipped, outcome.Failed));
    }

    /// <summary>确认框的结束目标清单（v0.84.0）：尽量列出全部，含可执行文件路径与命令行摘要，超出上限如实说明。</summary>
    private static string KillTargetLines(ProjectKillPreview preview, int max)
    {
        var text = string.Join("\n", preview.Killable.Take(max)
            .Select(i =>
            {
                var cmd = ShortCommandLine(i.Process?.CommandLine);
                return $"  {i.Name} (PID {i.Pid}) {ShortExePath(i.Process?.ExecutablePath)}"
                    + (cmd.Length == 0 ? "" : $"  [{cmd}]");
            }));
        if (preview.Killable.Count > max)
            text += "\n" + UiStrings.F("Projects_ForceKillMore", preview.Killable.Count - max);
        return text;
    }

    /// <summary>命令行摘要：最多 80 字符，换行压成空格。</summary>
    private static string ShortCommandLine(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return "";
        var s = cmd.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return s.Length <= 80 ? s : s[..80] + "…";
    }

    /// <summary>路径太长时只留「父目录\文件」，足够区分不同安装，又不撑爆确认框。</summary>
    private static string ShortExePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var file = Path.GetFileName(path);
            var dir = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
            return dir.Length == 0 ? file : $@"…\{dir}\{file}";
        }
        catch { return path; }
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
