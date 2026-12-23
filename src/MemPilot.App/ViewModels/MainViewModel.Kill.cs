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
            await Task.Run(() => exec = KillExecution.Run(confirmed.Killable, null, p =>
            {
                var r = Cleanup.Execute(p, CleanupActionLevel.L4ForceKill, 0, guard);
                return (r.Success, r.Message);
            }, () => procs.EnumerateProcesses())).ConfigureAwait(true);
        }
        SetLastKillLines(exec.Lines);
        return exec;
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
