using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>
/// 已确认 L4 结束计划的共享执行核（v0.88.0，R23-03 / R23-12）：项目页与主页占用账本共用。
/// 执行时刻重新枚举 live 快照（<see cref="ProcessService.EnumerateProcesses"/>），
/// 只处理确认时冻结的计划集合；逐项结果写进 <see cref="LastKillLinesText"/> 供 UI 折叠面板显示。
/// </summary>
public partial class MainViewModel
{
    private string _lastKillLinesText = "";

    /// <summary>上次结束的逐项明细（每项一行，最多 20 行；空 = 没有明细）。</summary>
    public string LastKillLinesText
    {
        get => _lastKillLinesText;
        private set
        {
            if (_lastKillLinesText == value) return;
            _lastKillLinesText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasLastKillLines));
        }
    }

    public bool HasLastKillLines => !string.IsNullOrEmpty(_lastKillLinesText);

    private async Task<KillExecutionResult> RunConfirmedKillAsync(ProjectKillPreview confirmed, DisposalContext guard)
    {
        KillExecutionResult exec = new(0, 0, 0, 0, Array.Empty<string>());
        if (confirmed.Killable.Count > 0)
        {
            var procs = ProcessService;
            var classified = _lastProcs;
            await Task.Run(() => exec = KillExecution.Run(confirmed.Killable, null, p =>
            {
                // v0.88.1（真机 L4 重放现场）：EnumerateProcesses 返回的 ProcessInfo 未经分类
                // （Category 默认 Unknown），直接进 CleanupEngine/DisposalGuard 会被「分类 Unknown」
                // 拒绝。用上一 tick 已分类快照里同身份（PID + 启动时间 ±2s）的记录补齐分类/保护字段；
                // 找不到匹配（新进程 / PID 复用）保持原样，仍由 Guard 拒绝。
                var target = WithClassification(p, classified);
                var r = Cleanup.Execute(target, CleanupActionLevel.L4ForceKill, 0, guard);
                return (r.Success, r.Message);
            }, () => procs.EnumerateProcesses())).ConfigureAwait(true);
        }
        SetLastKillLines(exec.Lines);
        return exec;
    }

    /// <summary>
    /// 把上一 tick 已分类快照中的分类/保护字段补到执行时刻重新枚举的进程上（同 PID + 启动时间 ±2s）。
    /// 身份/路径/启动时间等字段保留 <paramref name="fresh"/> 的（身份已由 KillExecution 与 OpenVerified 核对）。
    /// </summary>
    internal static ProcessInfo WithClassification(ProcessInfo fresh, IReadOnlyList<ProcessInfo>? classified)
    {
        if (fresh == null || classified == null) return fresh!;
        ProcessInfo? old = null;
        foreach (var o in classified)
        {
            if (o == null || o.Pid != fresh.Pid) continue;
            if (o.StartTime == DateTime.MinValue || fresh.StartTime == DateTime.MinValue) continue;
            if (Math.Abs((o.StartTime.ToUniversalTime() - fresh.StartTime.ToUniversalTime()).TotalSeconds) <= 2.0)
            {
                old = o;
                break;
            }
        }
        if (old == null) return fresh;
        fresh.Category = old.Category;
        fresh.CategoryReason = old.CategoryReason;
        fresh.Workload = old.Workload;
        fresh.WorkloadReason = old.WorkloadReason;
        fresh.IsProtected = old.IsProtected;
        fresh.ProtectionBasis = old.ProtectionBasis;
        fresh.UserProtected = old.UserProtected;
        fresh.IsSystemProcess = old.IsSystemProcess;
        fresh.IsService = old.IsService;
        fresh.IsWhitelisted = old.IsWhitelisted;
        fresh.IsSuspended = old.IsSuspended;
        fresh.ModeKeep = old.ModeKeep;
        fresh.IsOwnProject = old.IsOwnProject;   // v0.89.0：自有项目展示/偏好标记（手动确认 L4 时提示用）
        fresh.PolicyMode = old.PolicyMode;       // v0.91.0：策略模式/来源（手动确认与说明用）
        fresh.PolicySource = old.PolicySource;
        fresh.PolicyPressureAction = old.PolicyPressureAction;   // v0.100.0：压力动作
        fresh.AudioActive = old.AudioActive;
        fresh.HasVisibleWindow = old.HasVisibleWindow;
        return fresh;
    }

    private void SetLastKillLines(IReadOnlyList<string> lines)
    {
        const int max = 20;
        var text = lines.Count == 0 ? "" : string.Join("\n", lines.Take(max));
        if (lines.Count > max) text += "\n" + UiStrings.F("Kill_LastDetailMore", lines.Count - max);
        LastKillLinesText = text;
    }

    // ---------------- v0.88.0（R23-19）：主页「今天内存为什么紧」一句归因 ----------------

    private string _attributionText = UiStrings.Get("Home_Attribution_unknown");

    public string AttributionText
    {
        get => _attributionText;
        private set
        {
            if (_attributionText == value) return;
            _attributionText = value;
            OnPropertyChanged();
        }
    }

    private void RebuildAttribution(string? topRowName, long? topRowBytes)
    {
        try
        {
            var mem = SysMem;
            var now = DateTime.UtcNow;
            int total = 0, cleanup = 0;
            foreach (var d in Decisions.Recent(400))
            {
                if ((now - d.TimestampUtc.ToUniversalTime()).TotalHours > 24) continue;
                total++;
                if (d.Kind is "CommitRelief" or "AutoOptimize" or "AutoCleanup" or "JunkSweep" or "ProjectKill" or "OccupancyKill") cleanup++;
            }
            var a = MemoryAttribution.Build(mem.AvailablePhysicalBytes, mem.TotalPhysicalBytes,
                topRowName, topRowBytes, total, cleanup);
            if (!a.HasData || a.TopPercentOfUsed < 10)
            {
                // 最高占用不足已用物理内存 10% 时视为分散，不点名单一应用。
                a = a with { TopName = null };
            }
            var topText = a.TopName == null
                ? UiStrings.Get("Home_Attribution_None")
                : UiStrings.F("Home_Attribution_TopItem", a.TopName, a.TopPercentOfUsed.ToString() + "%");
            if (!a.HasData)
            {
                AttributionText = UiStrings.Get("Home_Attribution_unknown");
                return;
            }
            AttributionText = UiStrings.F(a.BucketKey, a.AvailableText, a.TotalText, topText,
                a.PercentText, a.DecisionsLast24h, a.CleanupDecisionsLast24h);
        }
        catch (Exception ex)
        {
            Diag.Record("home:attribution", ex);
            AttributionText = UiStrings.Get("Home_Attribution_unknown");
        }
    }
}
