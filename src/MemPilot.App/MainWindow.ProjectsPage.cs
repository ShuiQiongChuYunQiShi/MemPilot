using System.Windows;

namespace MemPilot.App;

public partial class MainWindow : Window
{
    /// <summary>v0.71.0：项目观测页的刷新（只读，重算外部项目账本）。</summary>
    private void RefreshProjects_Click(object sender, RoutedEventArgs e) => _vm.RefreshExternalProjects();
}
