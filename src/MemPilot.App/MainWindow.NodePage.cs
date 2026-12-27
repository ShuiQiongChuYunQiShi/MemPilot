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

    /// <summary>v0.97.0：切换多节点看板里的选中节点（详情只拉选中节点的数据）。</summary>
    private async void SelectNode_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NodeSummaryRow row) return;
        await _vm.SelectNodeAsync(row.Id);
    }

    /// <summary>v0.97.0：手动远程取消选中节点上的某个后台作业（受节点能力/写开关/nodeId 绑定约束）。</summary>
    private async void CancelNodeJob_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NodeJobRow row) return;
        await _vm.CancelNodeJobAsync(row.Id);
    }
}
