using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Media;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>
/// 「算力节点」页的一行活动 scope（v0.81.0；v0.82.0 改为可就地更新）。
/// 行对象身份必须稳定：刷新若整体替换，WPF 按钮在按下与抬起之间跨对象会静默不触发 Click
/// （与占用账本同一教训，见 MainViewModel.Occupancy.cs 的 Update）。
/// </summary>
public sealed class NodeScopeRow : System.ComponentModel.INotifyPropertyChanged
{
    private string _group = "";
    private string _priorityText = "";
    private bool _frozen;
    private string _frozenText = "";
    private string _memoryText = "";
    private string _pidsText = "";
    private string _cpuText = "";
    private string _actionText = "";

    public NodeScopeRow(string unit) { Unit = unit; }

    public string Unit { get; }

    public string Group { get => _group; internal set => Set(ref _group, value); }
    public string PriorityText { get => _priorityText; internal set => Set(ref _priorityText, value); }
    public bool Frozen { get => _frozen; internal set => Set(ref _frozen, value); }
    public string FrozenText { get => _frozenText; internal set => Set(ref _frozenText, value); }
    public string MemoryText { get => _memoryText; internal set => Set(ref _memoryText, value); }
    public string PidsText { get => _pidsText; internal set => Set(ref _pidsText, value); }
    public string CpuText { get => _cpuText; internal set => Set(ref _cpuText, value); }
    /// <summary>按钮文本：已冻结显示「解冻」，否则「冻结」。</summary>
    public string ActionText { get => _actionText; internal set => Set(ref _actionText, value); }

    public void Update(NodeScopeRow src)
    {
        Group = src.Group;
        PriorityText = src.PriorityText;
        Frozen = src.Frozen;
        FrozenText = src.FrozenText;
        MemoryText = src.MemoryText;
        PidsText = src.PidsText;
        CpuText = src.CpuText;
        ActionText = src.ActionText;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }
}

/// <summary>「算力节点」页的一行会话（v0.81.0）。</summary>
public sealed class NodeSessionRow
{
    public string TimeText { get; init; } = "";
    public string GroupText { get; init; } = "";
    public string WhoText { get; init; } = "";
    public string ExitText { get; init; } = "";
    public string DurationText { get; init; } = "";
    public string PeakText { get; init; } = "";
    public string Unit { get; init; } = "";
}

/// <summary>「算力节点」页的一行策略事件（v0.81.0）。</summary>
public sealed class NodePolicyEventRow
{
    public string TimeText { get; init; } = "";
    public string ActionText { get; init; } = "";
    public string Unit { get; init; } = "";
    public string GroupText { get; init; } = "";
    public string ReasonText { get; init; } = "";
    public string ResultText { get; init; } = "";
}

/// <summary>「算力节点」页的一行后台作业（v0.96.0）。</summary>
public sealed class NodeJobRow
{
    public string TimeText { get; init; } = "";
    public string Id { get; init; } = "";
    public string StatusText { get; init; } = "";
    public string GroupText { get; init; } = "";
    public string WhoText { get; init; } = "";
    public string ExitText { get; init; } = "";
    public string DurationText { get; init; } = "";
    public string PeakText { get; init; } = "";
    public string Unit { get; init; } = "";
}

/// <summary>
/// 「算力节点」页（v0.81.0）：通过节点 HTTP API（Linux <c>mempilot web</c>）远程观测算力机，
/// 并对策略组执行可逆的冻结/解冻。不提供远程命令执行或强杀。
/// 未配置 endpoint 时绝不发起请求；刷新有 5 秒节流。
/// </summary>
public partial class MainViewModel
{
    private static readonly TimeSpan NodeRefreshThrottle = TimeSpan.FromSeconds(5);
    private INodeApi? _nodeApi;
    private string _nodeApiKey = "";
    private DateTime _lastNodeRefreshUtc = DateTime.MinValue;
    private bool _nodeBusy;

    /// <summary>单测注入 Fake（App 的 internals 对测试可见）。</summary>
    internal void SetNodeApiForTests(INodeApi api)
    {
        _nodeApi = api;
        _nodeApiKey = api.Endpoint + "|" + (api.HasToken ? "token" : "");
    }

    private INodeApi NodeApi
    {
        get
        {
            var endpoint = ConfigStore.Config.NodeApiEndpoint;
            var token = ConfigStore.Config.NodeApiToken;
            var key = endpoint + "|" + token;
            if (_nodeApi == null || key != _nodeApiKey)
            {
                _nodeApi = new NodeApiClient(endpoint, token);
                _nodeApiKey = key;
            }
            return _nodeApi;
        }
    }

    private bool _nodeConfigured;
    public bool NodeConfigured { get => _nodeConfigured; private set => SetUi(() => _nodeConfigured = value); }

    private string _nodeStatusText = "";
    public string NodeStatusText { get => _nodeStatusText; private set => SetUi(() => _nodeStatusText = value); }

    /// <summary>节点是否允许写操作（read-only 节点上冻结/解冻按钮必须禁用，v0.86.0）。</summary>
    private bool _nodeCanWrite;
    public bool NodeCanWrite { get => _nodeCanWrite; private set => SetUi(() => _nodeCanWrite = value); }

    private string _nodeSummaryText = "";
    public string NodeSummaryText { get => _nodeSummaryText; private set => SetUi(() => _nodeSummaryText = value); }

    private string _nodePolicyText = "";
    public string NodePolicyText { get => _nodePolicyText; private set => SetUi(() => _nodePolicyText = value); }

    /// <summary>v0.95.0：节点页健康状态（健康/降级/守护离线/不可用）。</summary>
    private string _nodeHealthText = "";
    public string NodeHealthText { get => _nodeHealthText; private set => SetUi(() => _nodeHealthText = value); }

    /// <summary>v0.95.0：节点页健康详情（PID/心跳/运行时长/间隔/连续错误/异常退出）。</summary>
    private string _nodeHealthDetailText = "";
    public string NodeHealthDetailText { get => _nodeHealthDetailText; private set => SetUi(() => _nodeHealthDetailText = value); }

    private ObservableCollection<NodeScopeRow> _nodeScopeRows = new();
    public ObservableCollection<NodeScopeRow> NodeScopeRows { get => _nodeScopeRows; private set => SetUi(() => _nodeScopeRows = value); }

    private ObservableCollection<NodeSessionRow> _nodeSessionRows = new();
    public ObservableCollection<NodeSessionRow> NodeSessionRows { get => _nodeSessionRows; private set => SetUi(() => _nodeSessionRows = value); }

    private ObservableCollection<NodePolicyEventRow> _nodeEventRows = new();
    public ObservableCollection<NodePolicyEventRow> NodeEventRows { get => _nodeEventRows; private set => SetUi(() => _nodeEventRows = value); }

    /// <summary>v0.96.0：节点页后台任务列表；旧节点没有 /api/node/jobs 时为空。</summary>
    private ObservableCollection<NodeJobRow> _nodeJobRows = new();
    public ObservableCollection<NodeJobRow> NodeJobRows { get => _nodeJobRows; private set => SetUi(() => _nodeJobRows = value); }

    private PointCollection _nodeTrendPoints = new();
    public PointCollection NodeTrendPoints { get => _nodeTrendPoints; private set => SetUi(() => _nodeTrendPoints = value); }

    private bool _hasNodeTrend;
    public bool HasNodeTrend { get => _hasNodeTrend; private set => SetUi(() => _hasNodeTrend = value); }

    private string _nodeTrendPeakText = "";
    public string NodeTrendPeakText { get => _nodeTrendPeakText; private set => SetUi(() => _nodeTrendPeakText = value); }

    /// <summary>进入页签或定时刷新；5 秒节流，<paramref name="force"/> 时立即。未配置节点时不发请求。</summary>
    public async Task RefreshNodePageAsync(bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && now - _lastNodeRefreshUtc < NodeRefreshThrottle) return;
        _lastNodeRefreshUtc = now;

        var endpoint = ConfigStore.Config.NodeApiEndpoint;
        if (string.IsNullOrWhiteSpace(endpoint) || !string.IsNullOrEmpty(NodeApiClient.ValidateEndpoint(endpoint)))
        {
            ApplyNodeUnconfigured(endpoint);
            return;
        }
        try
        {
            await RefreshNodePageCoreAsync(endpoint).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Diag.Record("node:refresh", ex);
            NodeStatusText = UiStrings.F("Node_Unreachable", ex.Message);
            MarkNodeStale();
        }
    }

    /// <summary>
    /// v0.88.0（R23-13）：节点刷新失败/返回坏响应时，旧行与趋势清空、按钮禁用，
    /// 状态文案追加「数据已过期」——不让旧数据看起来还活着。
    /// </summary>
    private void MarkNodeStale()
    {
        ApplyOnUi(() =>
        {
            _nodeCanWrite = false;
            OnPropertyChanged(nameof(NodeCanWrite));
            _nodeStatusText = UiStrings.Get("Node_Stale");
            OnPropertyChanged(nameof(NodeStatusText));
            _nodeSummaryText = "";
            OnPropertyChanged(nameof(NodeSummaryText));
            _nodePolicyText = "";
            OnPropertyChanged(nameof(NodePolicyText));
            _nodeHealthText = "";
            OnPropertyChanged(nameof(NodeHealthText));
            _nodeHealthDetailText = "";
            OnPropertyChanged(nameof(NodeHealthDetailText));
            _nodeScopeRows.Clear();
            _nodeSessionRows = new ObservableCollection<NodeSessionRow>();
            OnPropertyChanged(nameof(NodeSessionRows));
            _nodeEventRows = new ObservableCollection<NodePolicyEventRow>();
            OnPropertyChanged(nameof(NodeEventRows));
            _nodeJobRows = new ObservableCollection<NodeJobRow>();
            OnPropertyChanged(nameof(NodeJobRows));
            _nodeTrendPoints = new PointCollection();
            OnPropertyChanged(nameof(NodeTrendPoints));
            _hasNodeTrend = false;
            OnPropertyChanged(nameof(HasNodeTrend));
            _nodeTrendPeakText = "";
            OnPropertyChanged(nameof(NodeTrendPeakText));
        });
    }

    private void ApplyNodeUnconfigured(string? endpoint)
    {
        var text = string.IsNullOrWhiteSpace(endpoint)
            ? UiStrings.Get("Node_NotConfigured")
            : NodeApiClient.ValidateEndpoint(endpoint) ?? "";
        ApplyOnUi(() =>
        {
            _nodeConfigured = false;
            _nodeCanWrite = false;
            OnPropertyChanged(nameof(NodeCanWrite));
            OnPropertyChanged(nameof(NodeConfigured));
            _nodeStatusText = text;
            OnPropertyChanged(nameof(NodeStatusText));
            _nodeSummaryText = "";
            OnPropertyChanged(nameof(NodeSummaryText));
            _nodePolicyText = "";
            OnPropertyChanged(nameof(NodePolicyText));
            _nodeHealthText = "";
            OnPropertyChanged(nameof(NodeHealthText));
            _nodeHealthDetailText = "";
            OnPropertyChanged(nameof(NodeHealthDetailText));
            _nodeScopeRows.Clear();
            _nodeSessionRows = new ObservableCollection<NodeSessionRow>();
            OnPropertyChanged(nameof(NodeSessionRows));
            _nodeEventRows = new ObservableCollection<NodePolicyEventRow>();
            OnPropertyChanged(nameof(NodeEventRows));
            _nodeJobRows = new ObservableCollection<NodeJobRow>();
            OnPropertyChanged(nameof(NodeJobRows));
            _nodeTrendPoints = new PointCollection();
            OnPropertyChanged(nameof(NodeTrendPoints));
            _hasNodeTrend = false;
            OnPropertyChanged(nameof(HasNodeTrend));
            _nodeTrendPeakText = "";
            OnPropertyChanged(nameof(NodeTrendPeakText));
        });
    }

    private async Task RefreshNodePageCoreAsync(string endpoint)
    {
        var api = NodeApi;
        var statusResult = await api.GetAsync("/api/node/status").ConfigureAwait(false);
        if (!statusResult.Ok)
        {
            MarkNodeStale();
            NodeStatusText = NodeApiClient.ExplainStatic(new NodeApiClient.Result(statusResult.Status, statusResult.Body))
                + " · " + UiStrings.Get("Node_Stale");
            return;
        }
        var status = NodeApiClient.Deserialize<NodeStatusResponse>(statusResult.Body);
        if (status == null)
        {
            MarkNodeStale();
            NodeStatusText = UiStrings.Get("Node_BadResponse") + " · " + UiStrings.Get("Node_Stale");
            return;
        }

        var sessionsResult = await api.GetAsync("/api/node/sessions?days=7&limit=20").ConfigureAwait(false);
        var historyResult = await api.GetAsync("/api/node/history?hours=1&limit=240").ConfigureAwait(false);
        var eventsResult = await api.GetAsync("/api/node/policy/events?days=1&limit=30").ConfigureAwait(false);
        var healthResult = await api.GetAsync("/api/node/health").ConfigureAwait(false);
        var jobsResult = await api.GetAsync("/api/node/jobs?days=7&limit=20").ConfigureAwait(false);
        var sessions = sessionsResult.Ok ? NodeApiClient.Deserialize<NodeSessionsResponse>(sessionsResult.Body) : null;
        var history = historyResult.Ok ? NodeApiClient.Deserialize<NodeHistoryResponse>(historyResult.Body) : null;
        var events = eventsResult.Ok ? NodeApiClient.Deserialize<NodePolicyEventsResponse>(eventsResult.Body) : null;
        var health = healthResult.Ok ? NodeApiClient.Deserialize<NodeHealthResponse>(healthResult.Body) : null;
        // v0.96.0：旧节点没有 /api/node/jobs（404）→ jobs 为 null → 空任务列表，不阻断其它区域。
        var jobs = jobsResult.Ok ? NodeApiClient.Deserialize<NodeJobsResponse>(jobsResult.Body) : null;
        var (healthText, healthDetail) = BuildNodeHealthTexts(health);

        // 后台线程构建全部行与趋势点；PointCollection 建好后 Freeze（可跨线程绑定）。
        var scopeRows = new ObservableCollection<NodeScopeRow>();
        foreach (var s in status.Status?.Scopes ?? Array.Empty<NodeScopeInfo>())
        {
            var group = s.Group ?? "default";
            var frozen = s.Frozen == true;
            scopeRows.Add(new NodeScopeRow(s.Unit)
            {
                Group = group,
                PriorityText = s.Priority?.ToString(CultureInfo.InvariantCulture) ?? "-",
                Frozen = frozen,
                FrozenText = frozen ? UiStrings.Get("Node_FrozenYes")
                    : s.Frozen == false ? UiStrings.Get("Node_FrozenNo") : "-",
                MemoryText = FmtBytes(s.MemoryCurrentBytes),
                PidsText = s.PidsCurrent?.ToString(CultureInfo.InvariantCulture) ?? "-",
                CpuText = s.CpuUsageUsec is long usec
                    ? (usec / 1000).ToString(CultureInfo.InvariantCulture) + " ms" : "-",
                ActionText = frozen ? UiStrings.Get("Node_Unfreeze") : UiStrings.Get("Node_Freeze")
            });
        }

        var sessionRows = new ObservableCollection<NodeSessionRow>();
        foreach (var s in sessions?.Sessions ?? new List<NodeSessionInfo>())
        {
            var who = string.IsNullOrWhiteSpace(s.Project)
                ? (string.IsNullOrWhiteSpace(s.Label) ? "-" : s.Label!)
                : (string.IsNullOrWhiteSpace(s.Label) ? s.Project! : s.Project + "/" + s.Label);
            sessionRows.Add(new NodeSessionRow
            {
                TimeText = s.StartUtc.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
                GroupText = s.PolicyGroup ?? "-",
                WhoText = who,
                ExitText = s.ExitCode.ToString(CultureInfo.InvariantCulture),
                DurationText = s.DurationMs.ToString(CultureInfo.InvariantCulture) + " ms",
                PeakText = FmtBytes(s.PeakMemoryBytes),
                Unit = s.Unit
            });
        }

        var eventRows = new ObservableCollection<NodePolicyEventRow>();
        foreach (var e in (events?.Events ?? new List<NodePolicyEventInfo>()).AsEnumerable().Reverse())
        {
            eventRows.Add(new NodePolicyEventRow
            {
                TimeText = e.T.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                ActionText = e.Action ?? "-",
                Unit = e.Unit ?? "-",
                GroupText = e.Group ?? "-",
                ReasonText = e.Reason ?? "-",
                ResultText = e.Result ?? "-"
            });
        }

        var jobRows = new ObservableCollection<NodeJobRow>();
        foreach (var j in jobs?.Jobs ?? new List<NodeJobInfo>())
        {
            var who = string.IsNullOrWhiteSpace(j.Project)
                ? (string.IsNullOrWhiteSpace(j.Label) ? "-" : j.Label!)
                : (string.IsNullOrWhiteSpace(j.Label) ? j.Project! : j.Project + "/" + j.Label);
            jobRows.Add(new NodeJobRow
            {
                TimeText = j.CreatedUtc is DateTime created
                    ? created.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
                    : "-",
                Id = j.Id,
                StatusText = string.IsNullOrWhiteSpace(j.Status) ? "-" : j.Status!,
                GroupText = string.IsNullOrWhiteSpace(j.PolicyGroup) ? "-" : j.PolicyGroup!,
                WhoText = who,
                ExitText = j.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "-",
                DurationText = j.DurationMs is long d ? d.ToString(CultureInfo.InvariantCulture) + " ms" : "-",
                PeakText = FmtBytes(j.PeakMemoryBytes),
                Unit = j.Unit
            });
        }

        var trend = BuildNodeTrend(history?.Snapshots);
        var policy = status.Policy;
        var policyText = policy == null ? "" : UiStrings.F("Node_PolicySummary",
            policy.AutoFreeze ? UiStrings.Get("Node_On") : UiStrings.Get("Node_Off"),
            policy.MinAvailableMb.ToString(CultureInfo.InvariantCulture),
            policy.MaxFrozenMinutes.ToString(CultureInfo.InvariantCulture),
            policy.Groups.Count.ToString(CultureInfo.InvariantCulture));
        var summary = UiStrings.F("Node_Summary",
            status.Version ?? "?",
            FmtBytes(status.Status?.Host?.MemAvailableBytes),
            FmtBytes(status.Status?.Host?.MemTotalBytes),
            FmtBytes(status.Status?.SliceMemoryCurrentBytes),
            FmtBytes(status.Status?.SliceMemoryPeakBytes));

        ApplyOnUi(() =>
        {
            _nodeConfigured = true;
            _nodeCanWrite = !status.ReadOnly;
            OnPropertyChanged(nameof(NodeCanWrite));
            OnPropertyChanged(nameof(NodeConfigured));
            _nodeStatusText = UiStrings.F("Node_Connected", endpoint)
                + (status.ReadOnly ? " · " + UiStrings.Get("Node_ReadOnly") : "");
            OnPropertyChanged(nameof(NodeStatusText));
            _nodeSummaryText = summary;
            OnPropertyChanged(nameof(NodeSummaryText));
            _nodePolicyText = policyText;
            OnPropertyChanged(nameof(NodePolicyText));
            _nodeHealthText = healthText;
            OnPropertyChanged(nameof(NodeHealthText));
            _nodeHealthDetailText = healthDetail;
            OnPropertyChanged(nameof(NodeHealthDetailText));
            MergeNodeScopeRows(scopeRows);
            _nodeSessionRows = sessionRows;
            OnPropertyChanged(nameof(NodeSessionRows));
            _nodeEventRows = eventRows;
            OnPropertyChanged(nameof(NodeEventRows));
            _nodeJobRows = jobRows;
            OnPropertyChanged(nameof(NodeJobRows));
            _nodeTrendPoints = trend.Points;
            OnPropertyChanged(nameof(NodeTrendPoints));
            _hasNodeTrend = trend.HasTrend;
            OnPropertyChanged(nameof(HasNodeTrend));
            _nodeTrendPeakText = trend.PeakText;
            OnPropertyChanged(nameof(NodeTrendPeakText));
        });
    }

    public async Task FreezeNodeGroupAsync(string group)
        => await ApplyNodeActionAsync("/api/node/freeze",
            "{\"group\":" + JsonSerializer.Serialize(group) + ",\"reason\":\"ui\"}", group).ConfigureAwait(false);

    public async Task UnfreezeNodeGroupAsync(string group)
        => await ApplyNodeActionAsync("/api/node/unfreeze",
            "{\"group\":" + JsonSerializer.Serialize(group) + "}", group).ConfigureAwait(false);

    private async Task ApplyNodeActionAsync(string path, string json, string group)
    {
        if (_nodeBusy) return;
        _nodeBusy = true;
        try
        {
            var r = await NodeApi.PostAsync(path, json).ConfigureAwait(false);
            var msg = r.Ok
                ? UiStrings.F("Node_ActionOk", group)
                : NodeApiClient.ExplainStatic(new NodeApiClient.Result(r.Status, r.Body));
            SetActionStatus(msg);
            await RefreshNodePageAsync(force: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Diag.Record("node:action", ex);
            SetActionStatus(UiStrings.F("Node_ActionFailed", ex.Message));
        }
        finally { _nodeBusy = false; }
    }

    /// <summary>
    /// 按 Unit 复用行对象（v0.82.0）：刷新只更新属性与增删差异项，不整体替换集合，
    /// 否则用户正要点的「冻结/解冻」按钮会在按下与抬起之间跨对象而静默失效。
    /// 必须在 UI 线程调用。
    /// </summary>
    private void MergeNodeScopeRows(IReadOnlyList<NodeScopeRow> fresh)
    {
        var merged = new List<NodeScopeRow>(fresh.Count);
        foreach (var row in fresh)
        {
            var existing = _nodeScopeRows.FirstOrDefault(r => string.Equals(r.Unit, row.Unit, StringComparison.Ordinal));
            if (existing != null)
            {
                existing.Update(row);
                merged.Add(existing);
            }
            else merged.Add(row);
        }
        for (int i = _nodeScopeRows.Count - 1; i >= 0; i--)
            if (!merged.Any(m => ReferenceEquals(m, _nodeScopeRows[i]))) _nodeScopeRows.RemoveAt(i);
        for (int i = 0; i < merged.Count; i++)
        {
            var idx = _nodeScopeRows.IndexOf(merged[i]);
            if (idx < 0) _nodeScopeRows.Insert(i, merged[i]);
            else if (idx != i) _nodeScopeRows.Move(idx, i);
        }
    }

    private static (PointCollection Points, bool HasTrend, string PeakText) BuildNodeTrend(
        IEnumerable<NodeHistoryPoint>? snapshots)
    {
        var values = (snapshots ?? Enumerable.Empty<NodeHistoryPoint>())
            .Select(s => s.SliceMemoryCurrentBytes)
            .Where(v => v.HasValue)
            .Select(v => (double)v!.Value)
            .ToList();
        if (values.Count == 0) return (new PointCollection(), false, "");
        var max = values.Max();
        // v0.88.0（R23-13）：1 个点也画成一条水平线（不再整块消失）。
        var points = new PointCollection(values.Count == 1 ? 2 : values.Count);
        for (int i = 0; i < values.Count; i++)
        {
            double x = values.Count == 1 ? 100.0 : 100.0 * i / (values.Count - 1);
            points.Add(new Point(x, max <= 0 ? 100 : 100 - values[i] / max * 100));
        }
        if (values.Count == 1) points.Insert(0, new Point(0, points[0].Y));
        points.Freeze();
        return (points, true, FmtBytes((long)max));
    }

    /// <summary>
    /// v0.95.0：把 /api/node/health 摘要转为节点页文案；旧节点没有 daemon 字段时显示「不可用」，
    /// 不阻断现有观测/冻结显示。
    /// </summary>
    internal static (string Text, string Detail) BuildNodeHealthTexts(NodeHealthResponse? health)
    {
        if (health?.Daemon == null)
            return (UiStrings.Get("Node_HealthUnavailable"), "");
        var d = health.Daemon;
        var status = health.NodeStatus ?? (d.Running && !d.Stale ? (d.Degraded ? "degraded" : "ok") : "down");
        var text = status switch
        {
            "ok" => UiStrings.Get("Node_HealthOk"),
            "degraded" => UiStrings.Get("Node_HealthDegraded"),
            _ => UiStrings.Get("Node_HealthDown")
        };
        if (!d.Present)
            return (text, UiStrings.Get("Node_HealthNoDaemon"));
        var detail = UiStrings.F("Node_HealthDetail",
            d.Pid?.ToString(CultureInfo.InvariantCulture) ?? "-",
            d.AgeSeconds?.ToString(CultureInfo.InvariantCulture) ?? "-",
            FormatNodeUptime(health.UptimeSeconds),
            d.IntervalSeconds?.ToString(CultureInfo.InvariantCulture) ?? "-",
            d.ConsecutiveErrors?.ToString(CultureInfo.InvariantCulture) ?? "0",
            d.UncleanRestarts?.ToString(CultureInfo.InvariantCulture) ?? "0");
        if (!string.IsNullOrEmpty(d.LastError)) detail += " · " + UiStrings.F("Node_HealthLastError", d.LastError);
        if (!string.IsNullOrEmpty(d.ConfigError)) detail += " · " + UiStrings.F("Node_HealthConfigError", d.ConfigError);
        return (text, detail);
    }

    internal static string FormatNodeUptime(long? seconds)
    {
        if (seconds is null || seconds.Value < 0) return "-";
        var s = seconds.Value;
        if (s < 60) return s.ToString(CultureInfo.InvariantCulture) + "s";
        if (s < 3600) return (s / 60).ToString(CultureInfo.InvariantCulture) + "m " + (s % 60).ToString(CultureInfo.InvariantCulture) + "s";
        return (s / 3600).ToString(CultureInfo.InvariantCulture) + "h " + ((s % 3600) / 60).ToString(CultureInfo.InvariantCulture) + "m";
    }

    internal static string FmtBytes(long? bytes)
    {
        if (bytes is null) return "-";
        double b = bytes.Value;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
        return i == 0
            ? bytes.Value.ToString(CultureInfo.InvariantCulture) + " B"
            : b.ToString("F1", CultureInfo.InvariantCulture) + " " + units[i];
    }
}
