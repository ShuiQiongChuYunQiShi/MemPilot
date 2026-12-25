using System.Windows;

namespace MemPilot.App;

/// <summary>
/// 「租约」页（v0.92.0）：活跃租约 / 服务端队列 / 最近排队记录只读观测，以及「取消选中排队」。
/// 不提供释放、续期或任何进程处置入口（释放/续期仍走 API/CLI）。
/// </summary>
public partial class MainWindow : Window
{
    private void LeaseRefresh_Click(object sender, RoutedEventArgs e) => _vm?.RefreshLeasesPage();

    private void LeaseCancelQueued_Click(object sender, RoutedEventArgs e) => _vm?.CancelSelectedQueuedLease();
}
