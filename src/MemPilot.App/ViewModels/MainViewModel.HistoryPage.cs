using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>历史页：采样聚合、趋势点集与三个统计行类型（读取放后台，10s 内复用）。</summary>
public partial class MainViewModel
{
    // ---- usage history (历史统计) ----
    public ObservableCollection<ModeUsageRow> ModeUsageItems { get; } = new();
    public ObservableCollection<TopUsageRow> TopUsageItems { get; } = new();
    public ObservableCollection<ActionUsageRow> ActionUsageItems { get; } = new();
    public ObservableCollection<GpuHistoryRow> GpuUsageItems { get; } = new();
    public ObservableCollection<AiSessionRow> AiSessionItems { get; } = new();
    private string _historySummary = "";
    public string HistorySummary { get => _historySummary; private set { _historySummary = value; OnPropertyChanged(); } }

    private string _gpuHistorySummary = UiStrings.Get("History_NoVramYet");
    public string GpuHistorySummary { get => _gpuHistorySummary; private set { _gpuHistorySummary = value; OnPropertyChanged(); } }

    public sealed class ModeUsageRow
    {
        public string Mode { get; set; } = "";
        public double Hours { get; set; }
        public string Display => UiStrings.F("History_ModeDurationRow", Mode, Hours);
    }
    public sealed class TopUsageRow
    {
        public string Name { get; set; } = "";
        public double AvgWsMb { get; set; }
        public double MaxWsMb { get; set; }
        public double AvgCpu { get; set; }
        public double Threads { get; set; }
        public int Seen { get; set; }
    }
    public sealed class ActionUsageRow
    {
        public string Action { get; set; } = "";
        public int Count { get; set; }
    }
    /// <summary>AI 会话段（v0.5.0，历史页显存卡片下方）。</summary>
    public sealed class AiSessionRow
    {
        public string StartText { get; set; } = "";
        public string DurationText { get; set; } = "";
        public string PeakText { get; set; } = "";
        public string CommitText { get; set; } = "";
        public string DominantText { get; set; } = "";
        public int PidCount { get; set; }
    }

    /// <summary>历史页「项目占用（24h）」一行（v0.74.0；值为预格式化文本，避免空值显示为 0）。</summary>
    public sealed class ProjectUsageRow
    {
        public string Name { get; set; } = "";
        public string AvgText { get; set; } = "";
        public string PeakText { get; set; } = "";
        public string LatestText { get; set; } = "";
        public string OverText { get; set; } = "";
    }

    // ---- v0.74.0：项目占用（24h）跨项目总览（历史页） ----
    public ObservableCollection<ProjectUsageRow> ProjectUsageItems { get; } = new();

    private string _projectUsageSummary = "";
    public string ProjectUsageSummary
    {
        get => _projectUsageSummary;
        private set { _projectUsageSummary = value; OnPropertyChanged(); }
    }

    private string _projectUsagePeakLabel = "—";
    public string ProjectUsagePeakLabel
    {
        get => _projectUsagePeakLabel;
        private set { _projectUsagePeakLabel = value; OnPropertyChanged(); }
    }

    private bool _hasNoProjectUsage = true;
    /// <summary>项目占用表为空时显示「尚无样本」提示（集合整体不变，靠布尔更新避免 converter 不重算）。</summary>
    public bool HasNoProjectUsage
    {
        get => _hasNoProjectUsage;
        private set
        {
            if (_hasNoProjectUsage == value) return;
            _hasNoProjectUsage = value;
            OnPropertyChanged();
        }
    }

    private DateTime _lastHistoryLoadUtc = DateTime.MinValue;

    public void LoadHistory()
    {
        // 页签切换不能读盘算图：数据读取放后台，UI 只做点集/行的落位。
        // 只保留 0.8 秒防连击（TabControl 可能连发两次 SelectionChanged）；
        // 原来是 10 秒节流——实测会静默跳过，用户看到的是"点了没反应"，已去掉。
        if ((DateTime.UtcNow - _lastHistoryLoadUtc).TotalMilliseconds < 800) return;
        _lastHistoryLoadUtc = DateTime.UtcNow;
        if (string.IsNullOrEmpty(_historySummary)) HistorySummary = UiStrings.Get("History_Loading");
        Task.Run(() =>
        {
            var day = Usage.ReadWindow(TimeSpan.FromHours(24));
            var week = Usage.ReadWindow(TimeSpan.FromDays(7));
            var habit = HabitProfile.Build(week);
            var gpu = GpuMonitor.ReadWindow(TimeSpan.FromHours(24)); // 显存采样（30 秒一条，单独文件）
            var since = DateTime.UtcNow - TimeSpan.FromDays(7);
            var actions = Audit.Recent(2000).Where(a => a.TimestampUtc >= since)
                               .GroupBy(a => a.Action).OrderByDescending(g => g.Count())
                               .Select(g => new ActionUsageRow { Action = g.Key, Count = g.Count() }).ToList();
            List<ProjectHistorySample> projectSamples;
            try { projectSamples = _projectHistory?.ReadWindow(TimeSpan.FromHours(24)) ?? new List<ProjectHistorySample>(); }
            catch { projectSamples = new List<ProjectHistorySample>(); }
            return (day, week, habit, actions, gpu, projectSamples);
        }).ContinueWith(t =>
        {
            // 失败必须说出来：之前是静默 return，用户只能看到一张空图
            if (t.IsFaulted)
            {
                var ex = t.Exception?.GetBaseException();
                System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                    HistorySummary = UiStrings.Get("History_Failed") + (ex?.Message ?? UiStrings.Get("Common_UnknownError")));
                return;
            }
            if (t.Result.day == null) return;
            var (day, week, habit, actions, gpu, projectSamples) = t.Result;
            System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var memPts = new System.Windows.Media.PointCollection();
            var memArea = new System.Windows.Media.PointCollection();
            if (day.Count > 1 && day[0].Total > 0)
            {
                for (int i = 0; i < day.Count; i++)
                {
                    double frac = (double)(day[i].Total - day[i].Avail) / day[i].Total; // v0.3.5：占用率（越高越紧张）
                    double x = i * (640.0 / Math.Max(1, day.Count - 1));
                    double y = 150 - frac * 140;
                    memPts.Add(new System.Windows.Point(x, y));
                    memArea.Add(new System.Windows.Point(x, y));
                }
                if (memPts.Count > 1)
                {
                    memArea.Add(new System.Windows.Point(640, 160));
                    memArea.Add(new System.Windows.Point(0, 160));
                }
            }
            HistoryPoints = memPts;          // 整体替换（见属性注释：Clear+Add 不会让 Shape 重建几何）
            HistoryAreaPoints = memArea;
            // mode usage over 7 days（week 已在后台线程读好：之前这里又同步读一次盘，与"页签切换不读盘"矛盾）
            ModeUsageItems.Clear();
            foreach (var g in week.GroupBy(s => s.Mode).OrderByDescending(g => g.Sum(s => (double)s.Interval)))
            {
                ModeUsageItems.Add(new ModeUsageRow { Mode = g.Key, Hours = g.Sum(s => (double)s.Interval) / 3600.0 });
            }
            // top processes over 24h
            TopUsageItems.Clear();
            var byName = new Dictionary<string, (long sumWs, long maxWs, double sumCpu, long sumThreads, int n)>();
            foreach (var s in day)
                foreach (var tp in s.Top)
                {
                    var cur = byName.TryGetValue(tp.N, out var v) ? v : (0, 0, 0.0, 0L, 0);
                    byName[tp.N] = (cur.sumWs + tp.W, Math.Max(cur.maxWs, tp.W), cur.sumCpu + tp.C, cur.sumThreads + tp.T, cur.n + 1);
                }
            foreach (var kv in byName.OrderByDescending(kv => kv.Value.sumWs).Take(12))
            {
                var v = kv.Value;
                TopUsageItems.Add(new TopUsageRow
                {
                    Name = kv.Key,
                    AvgWsMb = v.sumWs / v.n / 1048576.0,
                    MaxWsMb = v.maxWs / 1048576.0,
                    AvgCpu = Math.Round(v.sumCpu / v.n, 1),
                    Threads = Math.Round((double)v.sumThreads / v.n, 0),
                    Seen = v.n
                });
            }
            // action counts over 7 days from the audit trail (read off-thread in LoadHistory)
            ActionUsageItems.Clear();
            foreach (var a in actions) ActionUsageItems.Add(a);

            // ---- 显存（v0.3.4）：曲线 + 大户表 + 摘要 ----
            var gpuHist = GpuHistory.Build(gpu);
            var gpuPts = new System.Windows.Media.PointCollection();
            var gpuArea = new System.Windows.Media.PointCollection();
            if (gpuHist.Points.Count > 1)
            {
                for (int i = 0; i < gpuHist.Points.Count; i++)
                {
                    double frac = Math.Clamp(gpuHist.Points[i].Percent / 100.0, 0, 1);
                    double x = i * (640.0 / Math.Max(1, gpuHist.Points.Count - 1));
                    double y = 150 - frac * 140;
                    gpuPts.Add(new System.Windows.Point(x, y));
                    gpuArea.Add(new System.Windows.Point(x, y));
                }
                gpuArea.Add(new System.Windows.Point(640, 160));
                gpuArea.Add(new System.Windows.Point(0, 160));
            }
            GpuHistoryPoints = gpuPts;
            GpuHistoryAreaPoints = gpuArea;
            GpuUsageItems.Clear();
            foreach (var row in gpuHist.Top) GpuUsageItems.Add(row);

            // 会话段：最近 10 段，新→旧；最后一段若无 EndUtc 标「进行中」
            AiSessionItems.Clear();
            foreach (var session in gpuHist.Sessions.AsEnumerable().Reverse().Take(10))
            {
                var minutes = (session.EndUtc ?? DateTime.UtcNow) - session.StartUtc;
                AiSessionItems.Add(new AiSessionRow
                {
                    StartText = session.StartUtc.ToLocalTime().ToString("MM-dd HH:mm"),
                    DurationText = UiStrings.F("History_Minutes", minutes.TotalMinutes) + (session.EndUtc.HasValue ? "" : UiStrings.Get("Common_InProgress")),
                    PeakText = $"{session.PeakUsedBytes / 1073741824.0:F1} GB",
                    CommitText = session.PeakCommitFreePct is { } cf ? $"{cf:F1}%" : "—",
                    DominantText = session.DominantName,
                    PidCount = session.PidCount
                });
            }
            GpuHistorySummary = gpuHist.SampleCount == 0
                ? UiStrings.Get("History_NoVramDetail")
                : UiStrings.F("History_VramSummarySamples", gpuHist.SampleCount)
                  + (gpuHist.PeakUsed.HasValue ? UiStrings.F("History_VramSummaryPeak", ByteFormat.Human(gpuHist.PeakUsed.Value)) : "")
                  + (gpuHist.LastUsed.HasValue && gpuHist.Total > 0
                        ? UiStrings.F("History_VramSummaryLatest", ByteFormat.Human(gpuHist.LastUsed.Value),
                            ByteFormat.Human(gpuHist.Total), gpuHist.LastUsed.Value * 100.0 / gpuHist.Total)
                        : "")
                  + (gpuHist.SpikeCount > 0 ? UiStrings.F("History_VramSummarySpikes", gpuHist.SpikeCount) : "")
                  + (string.IsNullOrEmpty(gpuHist.Source) ? "" : UiStrings.F("History_VramSummarySource", gpuHist.Source));
            int maxGapMin = 0;
            for (int i = 1; i < day.Count; i++)
                maxGapMin = Math.Max(maxGapMin, (int)(day[i].T - day[i - 1].T).TotalMinutes);
            HistorySummary = (day.Count == 0
                ? UiStrings.Get("History_NoSamples")
                : UiStrings.F("History_UsageSummary", day.Count, day[0].T.ToLocalTime().ToString("HH:mm"),
                    day[0].Procs, day[^1].Procs, ByteFormat.Human(day[^1].Avail)))
                + (maxGapMin >= 30 ? UiStrings.F("History_UsageGap", maxGapMin) : "")
                + (habit.Hours.Count > 0 ? " ｜ " + habit.Describe() : "");

            // ---- v0.74.0：项目占用（24h）跨项目总览 ----
            var overview = ProjectOverview.Build(projectSamples);
            var projPts = new System.Windows.Media.PointCollection();
            var projArea = new System.Windows.Media.PointCollection();
            if (overview.Points.Count > 1)
            {
                var tMin = overview.Points[0].T;
                var tMax = overview.Points[^1].T;
                double span = Math.Max(1.0, (tMax - tMin).TotalSeconds);
                double axisMax = Math.Max(1.0, overview.PeakBytes ?? 0);
                for (int i = 0; i < overview.Points.Count; i++)
                {
                    var p = overview.Points[i];
                    double x = Math.Clamp((p.T - tMin).TotalSeconds / span, 0.0, 1.0) * 640.0;
                    double frac = Math.Clamp(p.TotalWorkingSetBytes / axisMax, 0.0, 1.0);
                    double y = 150 - frac * 140;
                    projPts.Add(new System.Windows.Point(x, y));
                    projArea.Add(new System.Windows.Point(x, y));
                }
                projArea.Add(new System.Windows.Point(640, 160));
                projArea.Add(new System.Windows.Point(0, 160));
            }
            ProjectUsagePoints = projPts;
            ProjectUsageAreaPoints = projArea;
            ProjectUsagePeakLabel = overview.PeakBytes is { } pbk ? ByteFormat.Human(pbk) : "—";
            ProjectUsageSummary = overview.Samples == 0
                ? UiStrings.Get("History_ProjectsNoSamples")
                : UiStrings.F("History_ProjectsSummary", overview.Samples,
                    ByteFormat.Human(overview.LatestBytes ?? 0), ByteFormat.Human(overview.PeakBytes ?? 0),
                    overview.OverEntries);
            ProjectUsageItems.Clear();
            var projectSpecs = _externalProjectStore.Result.Projects;
            foreach (var p in overview.Projects)
            {
                var spec = ExternalProjectSource.FindById(projectSpecs, p.Id);
                var name = spec != null && !string.IsNullOrWhiteSpace(spec.Name) ? spec.Name : p.Id;
                ProjectUsageItems.Add(new ProjectUsageRow
                {
                    Name = name,
                    AvgText = p.AvgBytes is { } a ? ByteFormat.Human(a) : "—",
                    PeakText = p.PeakBytes is { } pk ? ByteFormat.Human(pk) : "—",
                    LatestText = p.LastBytes is { } l ? ByteFormat.Human(l) : "—",
                    OverText = $"{p.OverSamples} / {p.Samples}"
                });
            }
            HasNoProjectUsage = ProjectUsageItems.Count == 0;
            });
        });
    }

    // v0.3.6：图表点集必须**整体替换**（new PointCollection）而不是 Clear+Add。
    // 实测踩坑：共享 PointCollection 变异后 Polyline 的 RenderedGeometry 仍是空的（ActualWidth=0），
    // 曲线点集有 231 个点却画不出来；换成新实例 + PropertyChanged 后立即正常。
    // 这与项目既有规则「集合必须整体替换，不许 Clear+Add」同源。
    private System.Windows.Media.PointCollection _memoryTrendPoints = new();
    public System.Windows.Media.PointCollection MemoryTrendPoints
    {
        get => _memoryTrendPoints;
        private set { _memoryTrendPoints = value; OnPropertyChanged(); }
    }
    private System.Windows.Media.PointCollection _memoryTrendAreaPoints = new();
    public System.Windows.Media.PointCollection MemoryTrendAreaPoints
    {
        get => _memoryTrendAreaPoints;
        private set { _memoryTrendAreaPoints = value; OnPropertyChanged(); }
    }
    private System.Windows.Media.PointCollection _historyPoints = new();
    public System.Windows.Media.PointCollection HistoryPoints
    {
        get => _historyPoints;
        private set { _historyPoints = value; OnPropertyChanged(); }
    }
    private System.Windows.Media.PointCollection _historyAreaPoints = new();
    public System.Windows.Media.PointCollection HistoryAreaPoints
    {
        get => _historyAreaPoints;
        private set { _historyAreaPoints = value; OnPropertyChanged(); }
    }
    private System.Windows.Media.PointCollection _gpuHistoryPoints = new();
    public System.Windows.Media.PointCollection GpuHistoryPoints
    {
        get => _gpuHistoryPoints;
        private set { _gpuHistoryPoints = value; OnPropertyChanged(); }
    }
    private System.Windows.Media.PointCollection _gpuHistoryAreaPoints = new();
    public System.Windows.Media.PointCollection GpuHistoryAreaPoints
    {
        get => _gpuHistoryAreaPoints;
        private set { _gpuHistoryAreaPoints = value; OnPropertyChanged(); }
    }
    private System.Windows.Media.PointCollection _projectUsagePoints = new();
    public System.Windows.Media.PointCollection ProjectUsagePoints
    {
        get => _projectUsagePoints;
        private set { _projectUsagePoints = value; OnPropertyChanged(); }
    }
    private System.Windows.Media.PointCollection _projectUsageAreaPoints = new();
    public System.Windows.Media.PointCollection ProjectUsageAreaPoints
    {
        get => _projectUsageAreaPoints;
        private set { _projectUsageAreaPoints = value; OnPropertyChanged(); }
    }
    private readonly List<(DateTime t, double usedFrac)> _memSamples = new();

    private string _searchText = "";
    public string SearchText { get => _searchText; set { _searchText = value; OnPropertyChanged(); ApplyFilter(); } }

    private void UpdateTrend(SystemMemoryInfo mem)
    {
        // v0.3.5：曲线口径统一为"占用率"（越高越紧张）——与进度条、显存曲线、任务管理器一致。
        // 可用内存仍是摘要里的可执行数字，只是不再当曲线纵轴。
        double usedFrac = mem.TotalPhysicalBytes <= 0
            ? 0
            : (double)(mem.TotalPhysicalBytes - mem.AvailablePhysicalBytes) / mem.TotalPhysicalBytes;
        _memSamples.Add((DateTime.UtcNow, usedFrac));
        if (_memSamples.Count > 60) _memSamples.RemoveAt(0);
        var trendPts = new System.Windows.Media.PointCollection();
        var trendArea = new System.Windows.Media.PointCollection();
        if (_memSamples.Count > 1)
        {
            double maxV = _memSamples.Max(s => s.usedFrac);
            double minV = _memSamples.Min(s => s.usedFrac);
            double range = Math.Max(0.0001, maxV - minV);
            for (int i = 0; i < _memSamples.Count; i++)
            {
                // canvas on the home page is 260x64 — scale to it, or the line gets clipped
                double x = i * (260.0 / Math.Max(1, _memSamples.Count - 1));
                double y = 60 - (_memSamples[i].usedFrac - minV) / range * 54;
                trendPts.Add(new System.Windows.Point(x, y));
                trendArea.Add(new System.Windows.Point(x, y));
            }
            if (trendPts.Count > 1)
            {
                trendArea.Add(new System.Windows.Point(260, 64));
                trendArea.Add(new System.Windows.Point(0, 64));
            }
        }
        MemoryTrendPoints = trendPts;       // 整体替换（同图表点集规则）
        MemoryTrendAreaPoints = trendArea;
    }
}
