using System.Windows;
using MemPilot.Localization;

namespace MemPilot.App;

/// <summary>
/// 「租约」页（v0.92.0 队列；v0.93.0 master-detail 详情与证据）：
/// 活跃租约 / 服务端队列 / 租约账本只读观测，取消选中排队与导出租约账本。
/// 不提供释放、续期或任何进程处置入口（释放/续期仍走 API/CLI）。
/// </summary>
public partial class MainWindow : Window
{
    private void LeaseRefresh_Click(object sender, RoutedEventArgs e) => _vm?.RefreshLeasesPage();

    private void LeaseCancelQueued_Click(object sender, RoutedEventArgs e) => _vm?.CancelSelectedQueuedLease();

    private void LeaseExport_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = UiStrings.Get("Leases_Export"),
            Filter = "JSON (*.json)|*.json|CSV (*.csv)|*.csv",
            FileName = $"mempilot-leases-{DateTime.Now:yyyyMMdd-HHmm}.json"
        };
        if (dlg.ShowDialog() != true) return;
        _vm.ExportLeaseLedger(dlg.FileName);
    }
}
