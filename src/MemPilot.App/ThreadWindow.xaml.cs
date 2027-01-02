using System.IO;
using System.Windows;
using System.Windows.Controls;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.App;

/// <summary>
/// 线程管理小窗口（v0.6.0）：原「🧵 线程」独立页降级而来——TID 级挂起/恢复是冷门的
/// 电源用户功能，不值得占一个导航页。只展示选中进程的线程，关窗即释放。
/// </summary>
public partial class ThreadWindow : Window
{
    private readonly ProcessInfo _process;
    private readonly ProcessService _svc;

    public ThreadWindow(ProcessInfo process, ProcessService svc)
    {
        InitializeComponent();
        _process = process;
        _svc = svc;
        HeaderText.Text = UiStrings.F("Thread_HeaderFormat", process.Name, process.Pid);
        Title = UiStrings.F("Thread_WindowTitleFormat", process.Name);
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var list = await Task.Run(() =>
            _svc.EnumerateAllThreads(new[] { _process })
                .Where(t => t.OwnerPid == _process.Pid)
                .ToList());
        ThreadGrid.ItemsSource = list;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async void Suspend_Click(object sender, RoutedEventArgs e) => await Act(suspend: true);
    private async void Resume_Click(object sender, RoutedEventArgs e) => await Act(suspend: false);

    private async Task Act(bool suspend)
    {
        if (ThreadGrid.SelectedItem is not ThreadInfo ti) return;
        try
        {
            if (suspend)
            {
                // v0.107.0：挂起线程也过安全网关——输入法组件硬拒绝（挂起输入法线程 = 打字卡死）。
                var verdict = DisposalGuard.Check(_process, DisposalKind.ThreadSuspend,
                    new DisposalContext { ManualOverride = true });
                if (!verdict.Allowed)
                {
                    MessageBox.Show(verdict.Detail, UiStrings.Get("Thread_Title"),
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _svc.SuspendThread(ti.Tid);
            }
            else _svc.ResumeThread(ti.Tid);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                UiStrings.F(suspend ? "Thread_SuspendFailedFormat" : "Thread_ResumeFailedFormat", ti.Tid, ex.Message),
                UiStrings.Get("Thread_Title"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
