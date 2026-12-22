using System.Windows;
using MemPilot.ViewModels;

namespace MemPilot.App;

public partial class MainWindow : Window
{
    /// <summary>v0.81.0：算力节点页的刷新（远程只读观测 + 策略组冻结状态）。</summary>
    private void RefreshNode_Click(object sender, RoutedEventArgs e) => _ = _vm.RefreshNodePageAsync(force: true);

    /// <summary>v0.81.0：对 scope 所在策略组执行可逆的冻结/解冻（不提供远程强杀）。</summary>
    private async void ToggleNodeFreeze_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NodeScopeRow row) return;
        if (row.Frozen) await _vm.UnfreezeNodeGroupAsync(row.Group);
        else await _vm.FreezeNodeGroupAsync(row.Group);
    }
}
