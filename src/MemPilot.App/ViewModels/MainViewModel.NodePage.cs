using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Media;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>「算力节点」页的一行活动 scope（v0.81.0）。</summary>
public sealed class NodeScopeRow
{
    public string Unit { get; init; } = "";
    public string Group { get; init; } = "";
    public string PriorityText { get; init; } = "";
    public bool Frozen { get; init; }
    public string FrozenText { get; init; } = "";
    public string MemoryText { get; init; } = "";
    public string PidsText { get; init; } = "";
    public string CpuText { get; init; } = "";
    /// <summary>按钮文本：已冻结显示「解冻」，否则「冻结」。</summary>
    public string ActionText { get; init; } = "";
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

    private string _nodeSummaryText = "";
    public string NodeSummaryText { get => _nodeSummaryText; private set => SetUi(() => _nodeSummaryText = value); }

    private string _nodePolicyText = "";
    public string NodePolicyText { get => _nodePolicyText; private set => SetUi(() => _nodePolicyText = value); }

    private ObservableCollection<NodeScopeRow> _nodeScopeRows = new();
    public ObservableCollection<NodeScopeRow> NodeScopeRows { get => _nodeScopeRows; private set => SetUi(() => _nodeScopeRows = value); }

    private ObservableCollection<NodeSessionRow> _nodeSessionRows = new();
    public ObservableCollection<NodeSessionRow> NodeSessionRows { get => _nodeSessionRows; private set => SetUi(() => _nodeSessionRows = value); }

    private ObservableCollection<NodePolicyEventRow> _nodeEventRows = new();
    public ObservableCollection<NodePolicyEventRow> NodeEventRows { get => _nodeEventRows; private set => SetUi(() => _nodeEventRows = value); }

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
        }
    }

    private void ApplyNodeUnconfigured(string? endpoint)
    {
        var text = string.IsNullOrWhiteSpace(endpoint)
            ? UiStrings.Get("Node_NotConfigured")
            : NodeApiClient.ValidateEndpoint(endpoint) ?? "";
        ApplyOnUi(() =>
        {
            _nodeConfigured = false;
            OnPropertyChanged(nameof(NodeConfigured));
            _nodeStatusText = text;
            OnPropertyChanged(nameof(NodeStatusText));
            _nodeSummaryText = "";
            OnPropertyChanged(nameof(NodeSummaryText));
            _nodePolicyText = "";
            OnPropertyChanged(nameof(NodePolicyText));
            _nodeScopeRows = new ObservableCollection<NodeScopeRow>();
            OnPropertyChanged(nameof(NodeScopeRows));
            _nodeSessionRows = new ObservableCollection<NodeSessionRow>();
            OnPropertyChanged(nameof(NodeSessionRows));
            _nodeEventRows = new ObservableCollection<NodePolicyEventRow>();
            OnPropertyChanged(nameof(NodeEventRows));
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
            NodeStatusText = NodeApiClient.ExplainStatic(new NodeApiClient.Result(statusResult.Status, statusResult.Body));
            return;
        }
        var status = NodeApiClient.Deserialize<NodeStatusResponse>(statusResult.Body);
        if (status == null)
        {
            NodeStatusText = UiStrings.Get("Node_BadResponse");
            return;
        }

        var sessionsResult = await api.GetAsync("/api/node/sessions?days=7&limit=20").ConfigureAwait(false);
        var historyResult = await api.GetAsync("/api/node/history?hours=1&limit=240").ConfigureAwait(false);
        var eventsResult = await api.GetAsync("/api/node/policy/events?days=1&limit=30").ConfigureAwait(false);
        var sessions = sessionsResult.Ok ? NodeApiClient.Deserialize<NodeSessionsResponse>(sessionsResult.Body) : null;
        var history = historyResult.Ok ? NodeApiClient.Deserialize<NodeHistoryResponse>(historyResult.Body) : null;
        var events = eventsResult.Ok ? NodeApiClient.Deserialize<NodePolicyEventsResponse>(eventsResult.Body) : null;

        // 后台线程构建全部行与趋势点；PointCollection 建好后 Freeze（可跨线程绑定）。
        var scopeRows = new ObservableCollection<NodeScopeRow>();
        foreach (var s in status.Status?.Scopes ?? Array.Empty<NodeScopeInfo>())
        {
            var group = NodeGroupOf(s.Unit);
            var frozen = s.Frozen == true;
            scopeRows.Add(new NodeScopeRow
            {
                Unit = s.Unit,
                Group = group,
                PriorityText = status.Policy?.Groups.TryGetValue(group, out var g) == true
                    ? g.Priority.ToString(CultureInfo.InvariantCulture) : "-",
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
            OnPropertyChanged(nameof(NodeConfigured));
            _nodeStatusText = UiStrings.F("Node_Connected", endpoint)
                + (status.ReadOnly ? " · " + UiStrings.Get("Node_ReadOnly") : "");
            OnPropertyChanged(nameof(NodeStatusText));
            _nodeSummaryText = summary;
            OnPropertyChanged(nameof(NodeSummaryText));
            _nodePolicyText = policyText;
            OnPropertyChanged(nameof(NodePolicyText));
            _nodeScopeRows = scopeRows;
            OnPropertyChanged(nameof(NodeScopeRows));
            _nodeSessionRows = sessionRows;
            OnPropertyChanged(nameof(NodeSessionRows));
            _nodeEventRows = eventRows;
            OnPropertyChanged(nameof(NodeEventRows));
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

    private static (PointCollection Points, bool HasTrend, string PeakText) BuildNodeTrend(
        IEnumerable<NodeHistoryPoint>? snapshots)
    {
        var values = (snapshots ?? Enumerable.Empty<NodeHistoryPoint>())
            .Select(s => s.SliceMemoryCurrentBytes)
            .Where(v => v.HasValue)
            .Select(v => (double)v!.Value)
            .ToList();
        if (values.Count < 2) return (new PointCollection(), false, "");
        var max = values.Max();
        var points = new PointCollection(values.Count);
        for (int i = 0; i < values.Count; i++)
            points.Add(new Point(100.0 * i / (values.Count - 1), max <= 0 ? 100 : 100 - values[i] / max * 100));
        points.Freeze();
        return (points, true, FmtBytes((long)max));
    }

    /// <summary>与 Node 的 SystemdRunArgs.ParseGroupFromUnit 同口径：unit 名携带策略组。</summary>
    public static string NodeGroupOf(string? unit)
    {
        const string prefix = "mempilot-";
        const string suffix = ".scope";
        if (string.IsNullOrWhiteSpace(unit)) return "default";
        var name = unit.Trim();
        if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
            !name.EndsWith(suffix, StringComparison.Ordinal)) return "default";
        var parts = name[prefix.Length..^suffix.Length].Split('-');
        if (parts.Length < 3) return "default";
        if (parts[^3].Length != 14 || !parts[^3].All(char.IsAsciiDigit)) return "default";
        if (parts[^2].Length == 0 || !parts[^2].All(char.IsAsciiDigit)) return "default";
        var group = string.Join("-", parts[..^3]);
        return group.Length == 0 ? "default" : group;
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
