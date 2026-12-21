using System.Collections.ObjectModel;
using System.IO;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>「项目」页签的一行（v0.71.0，只读展示；所有文本已本地化）。</summary>
public sealed class ExternalProjectRow
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "";
    /// <summary>ok / high / over / idle / unknown（XAML DataTrigger 用，不本地化）。</summary>
    public string RatingLevel { get; init; } = "unknown";
    public string RatingText { get; init; } = "";
    public string MemoryText { get; init; } = "";
    /// <summary>预算占比（0–100，超预算截断到 100 供进度条显示；无预算为 0）。</summary>
    public double MemoryBarPercent { get; init; }
    public bool HasBudget { get; init; }
    public string GpuText { get; init; } = "";
    public string CpuText { get; init; } = "";
    public string ProcessText { get; init; } = "";
    public string BasisText { get; init; } = "";
    /// <summary>该项目当前有活跃租约（v0.72.0；按规范 project id 匹配）。</summary>
    public bool HasLease { get; init; }
    public string LeaseText { get; init; } = "";
}

/// <summary>
/// 「项目」页签的 ViewModel（v0.71.0）：外部项目清单（第一轮为码头管理的项目）只读观测与评级。
///
/// 只读：不改任何进程状态、不申请租约、不写盘。外部清单按 mtime 缓存，只有在文件变化或路径
/// 配置变更时才重新解析（避免每 tick 读文件）；进程聚合复用 tick 的 <c>_lastProcs</c> 与
/// <c>_lastGpuMem</c>（CPU 已经是双采样结果）。
/// </summary>
public partial class MainViewModel
{
    private string _projectsSourceStatus = "";
    public string ProjectsSourceStatus
    {
        get => _projectsSourceStatus;
        private set => SetUi(() => _projectsSourceStatus = value);
    }

    private string _projectsSummaryText = "";
    public string ProjectsSummaryText
    {
        get => _projectsSummaryText;
        private set => SetUi(() => _projectsSummaryText = value);
    }

    private string _projectsEmptyText = "";
    public string ProjectsEmptyText
    {
        get => _projectsEmptyText;
        private set => SetUi(() => _projectsEmptyText = value);
    }

    private ObservableCollection<ExternalProjectRow> _externalProjectRows = new();
    /// <summary>整体替换（不逐项 Add/Clear）：WPF 绑定直接重建 ItemsControl。</summary>
    public ObservableCollection<ExternalProjectRow> ExternalProjectRows
    {
        get => _externalProjectRows;
        private set => SetUi(() => _externalProjectRows = value);
    }

    // 外部清单缓存（v0.72.0 起统一由 Core 的 ExternalProjectStore 按 mtime 缓存；租约 API 共用同一身份源）
    private readonly ExternalProjectStore _externalProjectStore = new();
    private string _externalRowsFingerprint = "";

    /// <summary>
    /// 重建外部项目观测（v0.71.0）。每 tick 调用一次（纯内存聚合 + 一次便宜的端口表读取；
    /// 清单文件只在 mtime 变化/路径变更时重读）。
    /// </summary>
    public void RefreshExternalProjects()
    {
        try
        {
            RefreshExternalProjectsCore();
        }
        catch (Exception ex) { Diag.Record("projects:observe", ex); }
    }

    private void RefreshExternalProjectsCore()
    {
        var dataDir = ConfigStore.DataDirectory;
        var configured = ConfigStore.Config.ExternalProjectsPath;
        var path = ExternalProjectSource.ResolveDefaultPath(configured, dataDir);
        var source = _externalProjectStore.Refresh(path);

        var rows = new ObservableCollection<ExternalProjectRow>();
        string status, summary, empty;
        var now = DateTime.UtcNow;

        if (!source.Ok)
        {
            status = UiStrings.F("Projects_SourceError", source.Error ?? "unknown", path);
            summary = "";
            empty = UiStrings.Get("Projects_NoSource");
        }
        else
        {
            var listening = ExternalProjectLedger.SnapshotListeningTcpPortsByPid();
            var obs = ExternalProjectLedger.Observe(_lastProcs, source.Projects,
                _lastGpuMem, listening, cpuMeasured: true);
            var leases = LeaseManager.List(now);   // v0.72.0：项目页显示活跃租约态
            foreach (var o in obs) rows.Add(BuildExternalProjectRow(o, leases));

            status = string.IsNullOrWhiteSpace(source.GeneratedAt)
                ? UiStrings.F("Projects_SourceOk", obs.Count)
                : UiStrings.F("Projects_SourceOkAt", obs.Count, source.GeneratedAt!);
            if (_externalProjectStore.IsStale(now))
                status += " · " + UiStrings.Get("Projects_SourceStale");
            int running = obs.Count(x => x.Running);
            int high = obs.Count(x => x.Rating.Level == ProjectRatingLevel.High);
            int over = obs.Count(x => x.Rating.Level == ProjectRatingLevel.Over);
            summary = UiStrings.F("Projects_Summary", obs.Count, running, high, over);
            empty = UiStrings.Get("Projects_Empty");
        }

        if (status != _projectsSourceStatus) ProjectsSourceStatus = status;
        if (summary != _projectsSummaryText) ProjectsSummaryText = summary;
        if (empty != _projectsEmptyText) ProjectsEmptyText = empty;

        var fingerprint = string.Join("\n", rows.Select(r =>
            $"{r.Id}|{r.RatingLevel}|{r.MemoryText}|{r.GpuText}|{r.CpuText}|{r.ProcessText}|{r.BasisText}|{r.LeaseText}"));
        if (fingerprint != _externalRowsFingerprint)
        {
            _externalRowsFingerprint = fingerprint;
            ExternalProjectRows = rows;
        }
    }

    private ExternalProjectRow BuildExternalProjectRow(ExternalProjectObservation o, IReadOnlyList<LeaseInfo> leases)
    {
        var level = o.Rating.Level switch
        {
            ProjectRatingLevel.Ok => "ok",
            ProjectRatingLevel.High => "high",
            ProjectRatingLevel.Over => "over",
            ProjectRatingLevel.Idle => "idle",
            _ => "unknown"
        };
        var ratingText = UiStrings.Get("Projects_Rating" + o.Rating.Level);

        string memText;
        double bar = 0;
        bool hasBudget = o.MemoryBudgetMb is > 0;
        if (!o.Running)
        {
            memText = UiStrings.Get("Projects_NotRunning");
        }
        else if (o.WorkingSetBytes is { } ws)
        {
            if (o.MemoryBudgetMb is { } bmb && bmb > 0)
            {
                var ratio = ws / (bmb * 1048576.0);
                memText = UiStrings.F("Projects_UsedOfBudget", FormatBytes(ws), FormatBytes((long)(bmb * 1048576)),
                    (int)Math.Round(ratio * 100));
                bar = Math.Clamp(ratio * 100, 0, 100);
            }
            else
            {
                memText = FormatBytes(ws);
            }
        }
        else
        {
            memText = "—";
        }

        var gpuText = "—";
        if (o.GpuBytes is { } g)
        {
            if (o.VramBudgetMb is { } vb && vb > 0)
            {
                var ratio = g / (vb * 1048576.0);
                gpuText = UiStrings.F("Projects_UsedOfBudget", FormatBytes(g), FormatBytes((long)(vb * 1048576)),
                    (int)Math.Round(ratio * 100));
            }
            else
            {
                gpuText = FormatBytes(g);
            }
        }

        var cpuText = o.CpuPercent is { } c ? $"{c:F1}%" : "—";
        var basisText = o.BasisCounts.Count == 0
            ? UiStrings.Get("Projects_BasisEmpty")
            : string.Join(" · ", o.BasisCounts.OrderBy(kv => kv.Key)
                .Select(kv => $"{UiStrings.Get("Projects_Basis_" + kv.Key)} {kv.Value}"));

        // v0.72.0：活跃租约（按规范 project id 匹配；多租约取最近到期并显示条数）
        var mine = leases
            .Where(l => !string.IsNullOrEmpty(l.Project) && string.Equals(l.Project, o.Id, StringComparison.OrdinalIgnoreCase))
            .OrderBy(l => l.ExpiresUtc)
            .ToList();
        string leaseText = "";
        if (mine.Count > 0)
        {
            var first = mine[0];
            var achieved = first.AchievedAvailableGb.ToString("F1");
            var target = first.TargetAvailableGb.ToString("F1");
            var expires = first.ExpiresUtc.ToLocalTime().ToString("HH:mm");
            leaseText = mine.Count == 1
                ? UiStrings.F("Projects_LeaseActive", achieved, target, expires)
                : UiStrings.F("Projects_LeaseMulti", mine.Count, achieved, target, expires);
        }

        return new ExternalProjectRow
        {
            Id = o.Id,
            Name = o.Name,
            Kind = o.Kind ?? "",
            RatingLevel = level,
            RatingText = ratingText,
            MemoryText = memText,
            MemoryBarPercent = bar,
            HasBudget = hasBudget && o.Running,
            GpuText = gpuText,
            CpuText = cpuText,
            ProcessText = o.ProcessCount.ToString(),
            BasisText = basisText,
            HasLease = leaseText.Length > 0,
            LeaseText = leaseText
        };
    }
}
