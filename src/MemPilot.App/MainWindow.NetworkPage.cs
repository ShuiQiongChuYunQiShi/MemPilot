using System.Windows;

namespace MemPilot.App;

/// <summary>「网络」页签的代码后置（v0.44.0）。只读页，只有一个手动刷新。</summary>
public partial class MainWindow
{
    private void RefreshNetwork_Click(object sender, RoutedEventArgs e)
        => _vm.RefreshNetworkPage();
}
