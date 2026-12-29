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

    /// <summary>v0.104.0（D24）：复制 CLI 申请示例（只读文本，不触发任何处置）。</summary>
    private void LeaseCopyCliExample_Click(object sender, RoutedEventArgs e)
    {
        const string example = "mempilot lease run --gb 16 -- python gen.py";
        try { Clipboard.SetText(example); } catch { }
        _vm?.SetActionStatus(UiStrings.F("Leases_CliCopied", example));
    }

    /// <summary>v0.104.0（D24）：租约 API 设置直达（跳设置页并滚动到租约 API 卡片）。</summary>
    private void LeaseOpenApiSettings_Click(object sender, RoutedEventArgs e)
    {
        SwitchToTab("settings");
        Dispatcher.BeginInvoke(new Action(() =>
        {
            LeaseApiCard?.BringIntoView();
            SetLeaseApi?.Focus();
        }));
    }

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
