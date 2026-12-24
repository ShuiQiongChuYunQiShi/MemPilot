using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace MemPilot.App;

/// <summary>
/// 「程序总览」页（v0.90.0）：三分区（已安装软件 / 服务只读盘点 / 启动项增强）切换、
/// 筛选芯片、启动项可逆禁用/逐条恢复/恢复全部、卸载入口（仅打开系统设置/复制命令，不执行卸载）。
/// </summary>
public partial class MainWindow : Window
{
    private void ProgramsSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb) return;
        if (ProgramsAppsToggle == null || ProgramsServicesToggle == null || ProgramsStartupToggle == null ||
            ProgramsAppsPanel == null || ProgramsServicesPanel == null || ProgramsStartupPanel == null) return;
        bool apps = ReferenceEquals(tb, ProgramsAppsToggle);
        bool services = ReferenceEquals(tb, ProgramsServicesToggle);
        ProgramsAppsToggle.IsChecked = apps;
        ProgramsServicesToggle.IsChecked = services;
        ProgramsStartupToggle.IsChecked = !apps && !services;
        ProgramsAppsPanel.Visibility = apps ? Visibility.Visible : Visibility.Collapsed;
        ProgramsServicesPanel.Visibility = services ? Visibility.Visible : Visibility.Collapsed;
        ProgramsStartupPanel.Visibility = apps || services ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ProgramsRefresh_Click(object sender, RoutedEventArgs e) => _vm.RefreshProgramsPage();

    private void ProgramFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb || ProgramFilterPanel == null) return;
        foreach (var b in ProgramFilterPanel.Children.OfType<ToggleButton>()) b.IsChecked = ReferenceEquals(b, tb);
        _vm.ProgramFilter = tb.Tag?.ToString() ?? "all";
    }

    private void ServiceFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb || ServiceFilterPanel == null) return;
        foreach (var b in ServiceFilterPanel.Children.OfType<ToggleButton>()) b.IsChecked = ReferenceEquals(b, tb);
        _vm.ServiceFilter = tb.Tag?.ToString() ?? "all";
    }

    private void StartupFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb || StartupFilterPanel == null) return;
        foreach (var b in StartupFilterPanel.Children.OfType<ToggleButton>()) b.IsChecked = ReferenceEquals(b, tb);
        _vm.StartupFilter = tb.Tag?.ToString() ?? "all";
    }

    // ---- 已安装软件详情动作 ----

    private async void ProgramsMarkOwn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedProgram is not { } row) return;
        _vm.MarkOwnProjectForRow(row);
        _vm.SetActionStatus(_vm.Status);
        await _vm.RefreshAsync();
    }

    private async void ProgramsClearOwn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedProgram is not { } row) return;
        _vm.ClearOwnProjectForRow(row);
        _vm.SetActionStatus(_vm.Status);
        await _vm.RefreshAsync();
    }

    private void ProgramsUninstallCopy_Click(object sender, RoutedEventArgs e)
    {
        var cmd = _vm.SelectedProgram?.UninstallCommand;
        if (string.IsNullOrWhiteSpace(cmd)) return;
        try
        {
            Clipboard.SetText(cmd);
            _vm.SetActionStatus(UiStrings.Get("Programs_UninstallCopied"));
        }
        catch (Exception ex)
        {
            _vm.SetActionStatus(UiStrings.Get("Programs_UninstallCopyFailed") + ex.Message);
        }
    }

    /// <summary>只打开系统「已安装的应用」设置入口；本工具不执行任何卸载命令。</summary>
    private void ProgramsOpenUninstallSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
            _vm.SetActionStatus(UiStrings.Get("Programs_OpenUninstallStarted"));
        }
        catch (Exception ex)
        {
            _vm.SetActionStatus(UiStrings.Get("Programs_OpenUninstallFailed") + ex.Message);
        }
    }

    // ---- 启动项动作（可逆禁用 / 逐条恢复 / 恢复全部） ----

    private void StartupRefresh_Click(object sender, RoutedEventArgs e) => _vm.RefreshProgramsPage();

    private void StartupDisable_Click(object sender, RoutedEventArgs e)
    {
        _vm.SetActionStatus(_vm.DisableStartupRow(_vm.SelectedStartup));
    }

    private void StartupRestore_Click(object sender, RoutedEventArgs e)
    {
        _vm.SetActionStatus(_vm.RestoreStartupEntries());
    }

    /// <summary>恢复账本逐条恢复：只恢复选中的那一条（冲突/待同步/失败分别报告）。</summary>
    private void StartupLedgerRestore_Click(object sender, RoutedEventArgs e)
    {
        var row = _vm.SelectedStartupLedger;
        if (row == null)
        {
            _vm.SetActionStatus(UiStrings.Get("Startup_LedgerSelectFirst"));
            return;
        }
        _vm.SetActionStatus(_vm.RestoreStartupEntry(row.Id));
    }
}
