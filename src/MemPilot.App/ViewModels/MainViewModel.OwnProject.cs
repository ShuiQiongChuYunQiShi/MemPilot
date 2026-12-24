using System.Collections.ObjectModel;
using System.IO;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>
/// 自有项目（v0.89.0，T02）：独立归属状态（不是垃圾、不是普通保留）。
/// 按可执行文件路径登记（一次覆盖同路径全部进程），支持目录前缀；登记后不进复核队列/
/// 可清理候选，不参与自动处置与租约候选；可随时取消（进程页右键或设置页登记列表）。
/// </summary>
public partial class MainViewModel
{
    private readonly ObservableCollection<FeedbackEntry> _ownProjectEntries = new();
    /// <summary>已登记的自有项目（设置页管理列表用）。</summary>
    public ObservableCollection<FeedbackEntry> OwnProjectEntries => _ownProjectEntries;

    public bool HasNoOwnProjects => _ownProjectEntries.Count == 0;

    private void ReloadOwnProjectEntries()
    {
        _ownProjectEntries.Clear();
        foreach (var e in Feedback.OwnProjects()) _ownProjectEntries.Add(e);
        OnPropertyChanged(nameof(HasNoOwnProjects));
    }

    private void ReloadFeedbackEntries()
    {
        FeedbackEntries.Clear();
        foreach (var f in Feedback.All()) FeedbackEntries.Add(f);
    }

    /// <summary>
    /// 登记自有项目（进程级：按 exe 路径精确，覆盖同路径全部进程；directory=true：按所在目录前缀）。
    /// 返回 false 表示路径无效被拒绝（状态栏说明原因）。
    /// </summary>
    public bool MarkOwnProject(ProcessInfo p, bool directory = false)
    {
        if (p == null) return false;
        string target;
        if (directory)
        {
            target = string.IsNullOrWhiteSpace(p.ExecutablePath)
                ? ""
                : (Path.GetDirectoryName(p.ExecutablePath) ?? "");
            if (target.Length == 0)
            {
                Status = UiStrings.Get("Process_OwnProjectDirMissing");
                return false;
            }
        }
        else
        {
            target = p.ExecutablePath ?? "";
            if (string.IsNullOrWhiteSpace(target) && string.IsNullOrWhiteSpace(p.Name))
            {
                Status = UiStrings.Get("Process_OwnProjectPathMissing");
                return false;
            }
        }

        if (!Feedback.SetOwnProject(p.Name, target, directory))
        {
            Status = UiStrings.Get(directory ? "Process_OwnProjectDirMissing" : "Process_OwnProjectPathMissing");
            return false;
        }

        ReloadFeedbackEntries();
        ReloadOwnProjectEntries();
        // 立即在当前快照上标记；下一轮分类会按持久化数据重新写入（hard-safety 路径也在 Classify 开头写入）。
        p.IsOwnProject = true;
        Status = UiStrings.F("Process_OwnProjectMarked", directory ? target : p.Name);
        return true;
    }

    /// <summary>取消覆盖该进程的自有项目登记（精确路径、目录前缀或空路径时的名称）。</summary>
    public bool ClearOwnProject(ProcessInfo p)
    {
        if (p == null) return false;
        int removed = Feedback.ClearOwnProject(p.Name, p.ExecutablePath);
        if (removed <= 0)
        {
            Status = UiStrings.F("Process_OwnProjectNone", p.Name);
            return false;
        }
        ReloadFeedbackEntries();
        ReloadOwnProjectEntries();
        p.IsOwnProject = false;
        Status = UiStrings.F("Process_OwnProjectCleared", p.Name);
        return true;
    }

    /// <summary>设置页管理列表：按条目撤销自有项目登记（程序未运行时也可撤销，避免“一标永藏”）。</summary>
    public bool RemoveOwnProjectEntry(FeedbackEntry e)
    {
        if (e == null || !e.MarkOwnProject) return false;
        if (!Feedback.Remove(e.Id)) return false;
        ReloadFeedbackEntries();
        ReloadOwnProjectEntries();
        Status = UiStrings.F("Process_OwnProjectCleared",
            string.IsNullOrEmpty(e.ProcessName) ? e.ExecutablePath : e.ProcessName);
        return true;
    }
}
