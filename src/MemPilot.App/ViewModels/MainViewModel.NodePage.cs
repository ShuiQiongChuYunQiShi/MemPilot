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

/// <summary>
/// 「算力节点」页的一行后台作业（v0.96.0；v0.97.0 改为可就地更新，供「取消」按钮稳定点击）。
/// </summary>
public sealed class NodeJobRow : System.ComponentModel.INotifyPropertyChanged
{
    private string _timeText = "";
    private string _statusText = "";
    private string _groupText = "";
    private string _whoText = "";
    private string _exitText = "";
    private string _durationText = "";
    private string _peakText = "";
    private string _unit = "";
    private bool _canCancel;

    public NodeJobRow(string id) { Id = id; }

    public string Id { get; }
    public string TimeText { get => _timeText; internal set => Set(ref _timeText, value); }
    public string StatusText { get => _statusText; internal set => Set(ref _statusText, value); }
    public string GroupText { get => _groupText; internal set => Set(ref _groupText, value); }
    public string WhoText { get => _whoText; internal set => Set(ref _whoText, value); }
    public string ExitText { get => _exitText; internal set => Set(ref _exitText, value); }
    public string DurationText { get => _durationText; internal set => Set(ref _durationText, value); }
    public string PeakText { get => _peakText; internal set => Set(ref _peakText, value); }
    public string Unit { get => _unit; internal set => Set(ref _unit, value); }
    /// <summary>v0.97.0：该作业当前可由远端取消（节点允许写、支持 job-cancel、作业非终态）。</summary>
    public bool CanCancel { get => _canCancel; internal set => Set(ref _canCancel, value); }

    public void Update(NodeJobRow src)
    {
        TimeText = src.TimeText;
        StatusText = src.StatusText;
        GroupText = src.GroupText;
        WhoText = src.WhoText;
        ExitText = src.ExitText;
        DurationText = src.DurationText;
        PeakText = src.PeakText;
        Unit = src.Unit;
        CanCancel = src.CanCancel;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }
}

/// <summary>v0.98.0：GPU 卡片的一行设备（只读、无按钮；每次刷新可重建）。</summary>
public sealed class NodeGpuRow
{
    public string LineText { get; init; } = "";
}

/// <summary>v0.104.0（D24）：节点 GPU 租约卡片的一行（只读、无按钮）。</summary>
public sealed class NodeGpuLeaseRow
{
    public string LineText { get; init; } = "";
}

/// <summary>
/// 「算力节点」页总览的一行节点（v0.97.0）。
/// 与 scope 行同一约束：按 Id 就地更新，刷新不替换行对象（「查看」按钮的 Click 不会跨对象失效）。
/// </summary>
public sealed class NodeSummaryRow : System.ComponentModel.INotifyPropertyChanged
{
    private string _name = "";
    private string _endpoint = "";
    private string _stateText = "";
    private string _versionText = "";
    private string _hostText = "";
    private string _sliceText = "";
    private string _scopeCountText = "";
    private string _healthText = "";
    private string _writeText = "";
    private string _actionText = "";
    private string _warningText = "";
    private bool _isSelected;
    private bool _selectEnabled;

    public NodeSummaryRow(string id) { Id = id; }

    public string Id { get; }
    public string Name { get => _name; internal set => Set(ref _name, value); }
    public string Endpoint { get => _endpoint; internal set => Set(ref _endpoint, value); }
    public string StateText { get => _stateText; internal set => Set(ref _stateText, value); }
    public string VersionText { get => _versionText; internal set => Set(ref _versionText, value); }
    public string HostText { get => _hostText; internal set => Set(ref _hostText, value); }
    public string SliceText { get => _sliceText; internal set => Set(ref _sliceText, value); }
    public string ScopeCountText { get => _scopeCountText; internal set => Set(ref _scopeCountText, value); }
    public string HealthText { get => _healthText; internal set => Set(ref _healthText, value); }
    public string WriteText { get => _writeText; internal set => Set(ref _writeText, value); }
    public string ActionText { get => _actionText; internal set => Set(ref _actionText, value); }
    public string WarningText { get => _warningText; internal set => Set(ref _warningText, value); }
    public bool IsSelected { get => _isSelected; internal set => Set(ref _isSelected, value); }
    public bool SelectEnabled { get => _selectEnabled; internal set => Set(ref _selectEnabled, value); }

    public void Update(NodeSummaryRow src)
    {
        Name = src.Name;
        Endpoint = src.Endpoint;
        StateText = src.StateText;
        VersionText = src.VersionText;
        HostText = src.HostText;
        SliceText = src.SliceText;
        ScopeCountText = src.ScopeCountText;
        HealthText = src.HealthText;
        WriteText = src.WriteText;
        ActionText = src.ActionText;
        WarningText = src.WarningText;
        IsSelected = src.IsSelected;
        SelectEnabled = src.SelectEnabled;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }
}

/// <summary>
/// 「算力节点」页（v0.81.0 单节点 → v0.97.0 多节点看板）：通过各节点 HTTP API（Linux <c>mempilot web</c>）
/// 远程观测算力机，并对策略组执行可逆的冻结/解冻、对后台作业执行受控取消。不提供远程命令执行或强杀。
/// 未配置/全部禁用节点时绝不发起请求；刷新有 5 秒节流；单节点失败只影响该行，不清空其它节点。
/// </summary>
public partial class MainViewModel
{
    private static readonly TimeSpan NodeRefreshThrottle = TimeSpan.FromSeconds(5);
    private readonly object _nodeApiGate = new();
    private readonly Dictionary<string, INodeApi> _nodeApiOverrides = new(StringComparer.OrdinalIgnoreCase);
    private Func<NodeApiNode, INodeApi>? _nodeApiFactory;
    private readonly Dictionary<string, INodeApi> _nodeApiCache = new(StringComparer.Ordinal);
    private string _selectedNodeId = "";
    private DateTime _lastNodeRefreshUtc = DateTime.MinValue;
    private bool _nodeBusy;
    private Dictionary<string, NodeSummarySnapshot> _nodeLastSnapshots = new();

    /// <summary>单测注入单个 Fake（兼容 v0.81-v0.96 的单节点测试：按 endpoint 匹配）。</summary>
    internal void SetNodeApiForTests(INodeApi api)
    {
        lock (_nodeApiGate)
        {
            _nodeApiOverrides[NodeApiClient.NormalizeEndpoint(api.Endpoint)] = api;
            _nodeApiFactory = null;
        }
    }

    /// <summary>v0.97.0 多节点单测注入：按节点配置返回对应 Fake。</summary>
    internal void SetNodeApiFactoryForTests(Func<NodeApiNode, INodeApi> factory)
    {
        lock (_nodeApiGate)
        {
            _nodeApiFactory = factory;
            _nodeApiOverrides.Clear();
        }
    }

    private INodeApi ResolveNodeApi(NodeApiNode node)
    {
        var endpoint = NodeApiClient.NormalizeEndpoint(node.Endpoint);
        lock (_nodeApiGate)
        {
            if (_nodeApiOverrides.TryGetValue(endpoint, out var overridden)) return overridden;
            if (_nodeApiFactory != null) return _nodeApiFactory(node);
            var key = node.Id + "|" + endpoint + "|" + (node.Token ?? "");
            if (!_nodeApiCache.TryGetValue(key, out var api))
            {
                api = new NodeApiClient(endpoint, node.Token);
                _nodeApiCache[key] = api;
            }
            return api;
        }
    }

    private NodeApiNode? SelectedNodeConfig()
    {
        var nodes = NodeRegistry.Active(ConfigStore.Config);
        if (nodes.Count == 0) return null;
        return nodes.FirstOrDefault(n => string.Equals(n.Id, _selectedNodeId, StringComparison.Ordinal)) ?? nodes[0];
    }

    private bool _nodeConfigured;
    public bool NodeConfigured { get => _nodeConfigured; private set => SetUi(() => _nodeConfigured = value); }

    private string _nodeStatusText = "";
    public string NodeStatusText { get => _nodeStatusText; private set => SetUi(() => _nodeStatusText = value); }

    /// <summary>节点是否允许写操作（选中节点：写开关 + 非只读 + nodeId 绑定一致 + 能力支持；v0.86.0 → v0.97.0）。</summary>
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

    // ---------- v0.98.0：GPU 卡片（只读当前快照 + 进程归属） ----------

    private ObservableCollection<NodeGpuRow> _nodeGpuRows = new();
    public ObservableCollection<NodeGpuRow> NodeGpuRows { get => _nodeGpuRows; private set => SetUi(() => _nodeGpuRows = value); }

    private string _nodeGpuSummaryText = "";
    public string NodeGpuSummaryText { get => _nodeGpuSummaryText; private set => SetUi(() => _nodeGpuSummaryText = value); }

    private string _nodeGpuProcessText = "";
    public string NodeGpuProcessText { get => _nodeGpuProcessText; private set => SetUi(() => _nodeGpuProcessText = value); }

    // ---------- v0.104.0（D24）：只读节点 GPU 租约卡片 ----------

    private ObservableCollection<NodeGpuLeaseRow> _nodeGpuLeaseRows = new();
    public ObservableCollection<NodeGpuLeaseRow> NodeGpuLeaseRows { get => _nodeGpuLeaseRows; private set => SetUi(() => _nodeGpuLeaseRows = value); }

    private string _nodeGpuLeasesSummaryText = "";
    public string NodeGpuLeasesSummaryText { get => _nodeGpuLeasesSummaryText; private set => SetUi(() => _nodeGpuLeasesSummaryText = value); }

    // ---------- v0.97.0：多节点总览 ----------

    private ObservableCollection<NodeSummaryRow> _nodeOverviewRows = new();
    public ObservableCollection<NodeSummaryRow> NodeOverviewRows { get => _nodeOverviewRows; private set => SetUi(() => _nodeOverviewRows = value); }

    private string _selectedNodeIdPublic = "";
    /// <summary>当前选中的节点 Id（只读视图；切换用 <see cref="SelectNodeAsync"/>）。</summary>
    public string SelectedNodeId => _selectedNodeIdPublic;

    private string _nodeDetailTitle = "";
    public string NodeDetailTitle { get => _nodeDetailTitle; private set => SetUi(() => _nodeDetailTitle = value); }

    private string _nodeDetailWarning = "";
    public string NodeDetailWarning { get => _nodeDetailWarning; private set => SetUi(() => _nodeDetailWarning = value); }

    private bool _hasNodeDetailWarning;
    public bool HasNodeDetailWarning { get => _hasNodeDetailWarning; private set => SetUi(() => _hasNodeDetailWarning = value); }

    /// <summary>切换选中节点并立即刷新（详情只拉选中节点的数据）。</summary>
    public async Task SelectNodeAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _selectedNodeId = id.Trim();
        _selectedNodeIdPublic = _selectedNodeId;
        _lastNodeRefreshUtc = DateTime.MinValue;
        await RefreshNodePageAsync(force: true).ConfigureAwait(false);
    }

    /// <summary>进入页签或定时刷新；5 秒节流，<paramref name="force"/> 时立即。未配置/全禁用节点时不发请求。</summary>
    public async Task RefreshNodePageAsync(bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && now - _lastNodeRefreshUtc < NodeRefreshThrottle) return;
        _lastNodeRefreshUtc = now;

        var nodes = NodeRegistry.Active(ConfigStore.Config);
        if (nodes.Count == 0)
        {
            var allDisabled = NodeRegistry.Normalize(ConfigStore.Config).Count > 0;
            ApplyNodeUnconfigured(ConfigStore.Config.NodeApiEndpoint, allDisabled);
            return;
        }
        if (!nodes.Any(n => string.Equals(n.Id, _selectedNodeId, StringComparison.Ordinal)))
            _selectedNodeId = nodes[0].Id;
        _selectedNodeIdPublic = _selectedNodeId;
        try
        {
            await RefreshNodePageCoreAsync(nodes, _selectedNodeId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Diag.Record("node:refresh", ex);
            ApplyOnUi(() =>
            {
                ApplyNodeDetailClearedUi();
                _nodeStatusText = UiStrings.F("Node_Unreachable", ex.Message) + " · " + UiStrings.Get("Node_Stale");
                OnPropertyChanged(nameof(NodeStatusText));
            });
        }
    }

    private sealed class NodeSummarySnapshot
    {
        public NodeApiNode Node = new();
        public NodeMetaResponse? Meta;
        public NodeStatusResponse? Status;
        public NodeHealthResponse? Health;
        public string? Error;
        public bool NodeIdMismatch;
        public bool AllowWrites;
        public bool CanWrite;
        public bool CanCancelJobs;
    }

    private sealed class NodeDetailData
    {
        public NodeSessionsResponse? Sessions;
        public NodeHistoryResponse? History;
        public NodePolicyEventsResponse? Events;
        public NodeJobsResponse? Jobs;
        public NodeGpuResponse? Gpu;
        public bool GpuSupported;
        public bool GpuRequestFailed;
        public NodeGpuLeasesResponse? GpuLeases;
        public bool GpuLeasesSupported;
        public bool GpuLeasesRequestFailed;
    }

    private async Task<NodeSummarySnapshot> FetchNodeSummaryAsync(NodeApiNode node)
    {
        var snap = new NodeSummarySnapshot { Node = node, AllowWrites = node.AllowWrites };
        var invalid = NodeApiClient.ValidateEndpoint(node.Endpoint);
        if (invalid != null)
        {
            snap.Error = invalid;
            return snap;
        }
        var api = ResolveNodeApi(node);
        var metaTask = api.GetAsync("/api/node/meta");
        var statusTask = api.GetAsync("/api/node/status");
        var healthTask = api.GetAsync("/api/node/health");
        await Task.WhenAll(metaTask, statusTask, healthTask).ConfigureAwait(false);
        var metaResult = metaTask.Result;
        var statusResult = statusTask.Result;
        var healthResult = healthTask.Result;
        // 旧节点没有 /api/node/meta（404）→ Meta 为 null，按旧节点能力降级（冻结/解冻按 readOnly）。
        snap.Meta = metaResult.Ok ? NodeApiClient.Deserialize<NodeMetaResponse>(metaResult.Body) : null;
        snap.Status = statusResult.Ok ? NodeApiClient.Deserialize<NodeStatusResponse>(statusResult.Body) : null;
        snap.Health = healthResult.Ok ? NodeApiClient.Deserialize<NodeHealthResponse>(healthResult.Body) : null;
        if (!statusResult.Ok)
        {
            snap.Error = NodeApiClient.ExplainStatic(new NodeApiClient.Result(statusResult.Status, statusResult.Body));
            return snap;
        }
        if (snap.Status == null)
        {
            snap.Error = UiStrings.Get("Node_BadResponse");
            return snap;
        }

        // v0.97.0：nodeId 首次连接自动绑定；之后不一致 → 禁写（需在设置页重新保存确认）。
        var metaNodeId = snap.Meta?.NodeId?.Trim();
        if (!string.IsNullOrEmpty(metaNodeId))
        {
            if (string.IsNullOrEmpty(node.ExpectedNodeId))
            {
                if (NodeRegistry.BindNodeId(ConfigStore.Config, node.Id, metaNodeId!))
                {
                    node.ExpectedNodeId = metaNodeId!;
                    try { ConfigStore.Save(); } catch { }
                }
            }
            else if (!string.Equals(node.ExpectedNodeId, metaNodeId, StringComparison.Ordinal))
            {
                snap.NodeIdMismatch = true;
            }
        }

        snap.CanWrite = NodeWritesAllowed(node, snap.NodeIdMismatch, snap.Status.ReadOnly)
            && (snap.Meta == null || (HasNodeWriteCapability(snap.Meta, "freeze") && HasNodeWriteCapability(snap.Meta, "unfreeze")));
        snap.CanCancelJobs = NodeWritesAllowed(node, snap.NodeIdMismatch, snap.Status.ReadOnly)
            && snap.Meta != null && HasNodeWriteCapability(snap.Meta, "job-cancel");
        return snap;
    }

    /// <summary>客户端写操作总闸：节点写开关 + nodeId 绑定一致 + 节点非只读（v0.97.0 单一实现两个出口）。</summary>
    private static bool NodeWritesAllowed(NodeApiNode node, bool nodeIdMismatch, bool readOnly)
        => node.AllowWrites && !nodeIdMismatch && !readOnly;

    /// <summary>动作执行前的守卫：配置层写开关 + 上次刷新的能力/绑定状态（未刷新过按旧行为放行，由节点侧校验）。</summary>
    private bool CanWriteSelectedNode(NodeApiNode node, bool needJobCancel = false)
    {
        if (!node.AllowWrites) return false;
        if (_nodeLastSnapshots.TryGetValue(node.Id, out var snap))
        {
            if (snap.NodeIdMismatch || snap.Error != null || snap.Status == null) return false;
            return needJobCancel ? snap.CanCancelJobs : snap.CanWrite;
        }
        return true;
    }

    private static bool HasNodeWriteCapability(NodeMetaResponse? meta, string capability)
        => meta?.WriteCapabilities?.Any(c => string.Equals(c, capability, StringComparison.OrdinalIgnoreCase)) == true;

    private async Task<NodeDetailData> FetchNodeDetailAsync(NodeSummarySnapshot snap)
    {
        var api = ResolveNodeApi(snap.Node);
        var sessionsTask = api.GetAsync("/api/node/sessions?days=7&limit=20");
        var historyTask = api.GetAsync("/api/node/history?hours=1&limit=240");
        var eventsTask = api.GetAsync("/api/node/policy/events?days=1&limit=30");
        var jobsTask = api.GetAsync("/api/node/jobs?days=7&limit=20");
        // v0.98.0：只有 meta 声明 gpu 能力的新节点才请求 /api/node/gpu；旧节点不请求、显示 legacy。
        var gpuSupported = HasNodeCapability(snap.Meta, "gpu");
        Task<NodeApiClient.Result>? gpuTask = gpuSupported ? api.GetAsync("/api/node/gpu") : null;
        // v0.104.0（D24）：只读 GPU 租约（能力 gpu-leases）。
        var gpuLeasesSupported = HasNodeCapability(snap.Meta, "gpu-leases");
        Task<NodeApiClient.Result>? gpuLeasesTask = gpuLeasesSupported ? api.GetAsync("/api/node/gpu/leases") : null;
        var tasks = new List<Task> { sessionsTask, historyTask, eventsTask, jobsTask };
        if (gpuTask != null) tasks.Add(gpuTask);
        if (gpuLeasesTask != null) tasks.Add(gpuLeasesTask);
        await Task.WhenAll(tasks).ConfigureAwait(false);
        NodeGpuResponse? gpu = null;
        if (gpuTask != null && gpuTask.Result.Ok)
            gpu = NodeApiClient.Deserialize<NodeGpuResponse>(gpuTask.Result.Body);
        NodeGpuLeasesResponse? gpuLeases = null;
        if (gpuLeasesTask != null && gpuLeasesTask.Result.Ok)
            gpuLeases = NodeApiClient.Deserialize<NodeGpuLeasesResponse>(gpuLeasesTask.Result.Body);
        return new NodeDetailData
        {
            Sessions = sessionsTask.Result.Ok ? NodeApiClient.Deserialize<NodeSessionsResponse>(sessionsTask.Result.Body) : null,
            History = historyTask.Result.Ok ? NodeApiClient.Deserialize<NodeHistoryResponse>(historyTask.Result.Body) : null,
            Events = eventsTask.Result.Ok ? NodeApiClient.Deserialize<NodePolicyEventsResponse>(eventsTask.Result.Body) : null,
            // v0.96.0：旧节点没有 /api/node/jobs（404）→ Jobs 为 null → 空任务列表，不阻断其它区域。
            Jobs = jobsTask.Result.Ok ? NodeApiClient.Deserialize<NodeJobsResponse>(jobsTask.Result.Body) : null,
            GpuSupported = gpuSupported,
            Gpu = gpu,
            GpuRequestFailed = gpuTask != null && (!gpuTask.Result.Ok || gpu == null),
            GpuLeasesSupported = gpuLeasesSupported,
            GpuLeases = gpuLeases,
            GpuLeasesRequestFailed = gpuLeasesTask != null && (!gpuLeasesTask.Result.Ok || gpuLeases == null)
        };
    }

    private static bool HasNodeCapability(NodeMetaResponse? meta, string capability)
        => meta?.Capabilities?.Any(c => string.Equals(c, capability, StringComparison.OrdinalIgnoreCase)) == true;

    private async Task RefreshNodePageCoreAsync(List<NodeApiNode> nodes, string selectedId)
    {
        // 所有启用节点并行拉概要（meta/status/health）；单节点失败只影响该行。
        var summaries = await Task.WhenAll(nodes.Select(FetchNodeSummaryAsync)).ConfigureAwait(false);
        var selected = summaries.FirstOrDefault(s => string.Equals(s.Node.Id, selectedId, StringComparison.Ordinal)) ?? summaries[0];
        NodeDetailData? detail = null;
        if (selected.Error == null && selected.Status != null)
            detail = await FetchNodeDetailAsync(selected).ConfigureAwait(false);

        // 后台线程构建全部行与趋势点；PointCollection 建好后 Freeze（可跨线程绑定）。
        var overviewRows = new List<NodeSummaryRow>();
        foreach (var s in summaries)
            overviewRows.Add(BuildNodeSummaryRow(s, isSelected: string.Equals(s.Node.Id, selected.Node.Id, StringComparison.Ordinal)));

        var scopeRows = new ObservableCollection<NodeScopeRow>();
        var sessionRows = new ObservableCollection<NodeSessionRow>();
        var eventRows = new ObservableCollection<NodePolicyEventRow>();
        var jobRows = new ObservableCollection<NodeJobRow>();
        var trend = (Points: new PointCollection(), HasTrend: false, PeakText: "");
        var policyText = "";
        var summaryText = "";
        var healthText = "";
        var healthDetail = "";
        var gpuRows = new List<NodeGpuRow>();
        var gpuSummary = "";
        var gpuProcesses = "";
        var gpuLeaseRows = new List<NodeGpuLeaseRow>();
        var gpuLeasesSummary = "";
        string? detailFailure = null;

        if (selected.Error != null || selected.Status == null)
        {
            detailFailure = selected.Error ?? UiStrings.Get("Node_BadResponse");
        }
        else
        {
            var status = selected.Status;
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

            foreach (var s in detail?.Sessions?.Sessions ?? new List<NodeSessionInfo>())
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

            foreach (var e in (detail?.Events?.Events ?? new List<NodePolicyEventInfo>()).AsEnumerable().Reverse())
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

            foreach (var j in detail?.Jobs?.Jobs ?? new List<NodeJobInfo>())
            {
                var who = string.IsNullOrWhiteSpace(j.Project)
                    ? (string.IsNullOrWhiteSpace(j.Label) ? "-" : j.Label!)
                    : (string.IsNullOrWhiteSpace(j.Label) ? j.Project! : j.Project + "/" + j.Label);
                jobRows.Add(new NodeJobRow(j.Id)
                {
                    TimeText = j.CreatedUtc is DateTime created
                        ? created.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
                        : "-",
                    StatusText = string.IsNullOrWhiteSpace(j.Status) ? "-" : j.Status!,
                    GroupText = string.IsNullOrWhiteSpace(j.PolicyGroup) ? "-" : j.PolicyGroup!,
                    WhoText = who,
                    ExitText = j.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "-",
                    DurationText = j.DurationMs is long d ? d.ToString(CultureInfo.InvariantCulture) + " ms" : "-",
                    PeakText = FmtBytes(j.PeakMemoryBytes),
                    Unit = j.Unit,
                    CanCancel = selected.CanCancelJobs && !IsTerminalJobStatus(j.Status)
                });
            }

            trend = BuildNodeTrend(detail?.History?.Snapshots);
            var policy = status.Policy;
            policyText = policy == null ? "" : UiStrings.F("Node_PolicySummary",
                policy.AutoFreeze ? UiStrings.Get("Node_On") : UiStrings.Get("Node_Off"),
                policy.MinAvailableMb.ToString(CultureInfo.InvariantCulture),
                policy.MaxFrozenMinutes.ToString(CultureInfo.InvariantCulture),
                policy.Groups.Count.ToString(CultureInfo.InvariantCulture));
            summaryText = UiStrings.F("Node_Summary",
                status.Version ?? "?",
                FmtBytes(status.Status?.Host?.MemAvailableBytes),
                FmtBytes(status.Status?.Host?.MemTotalBytes),
                FmtBytes(status.Status?.SliceMemoryCurrentBytes),
                FmtBytes(status.Status?.SliceMemoryPeakBytes));
            (healthText, healthDetail) = BuildNodeHealthTexts(selected.Health);
            (gpuSummary, gpuRows, gpuProcesses) = BuildNodeGpuUi(detail);
            (gpuLeasesSummary, gpuLeaseRows) = BuildNodeGpuLeasesUi(detail);
        }

        var detailWarning = selected.NodeIdMismatch
            ? UiStrings.Get("Node_NodeIdMismatch")
            : (!selected.AllowWrites ? UiStrings.Get("Node_WriteDisabled") : "");

        ApplyOnUi(() =>
        {
            _nodeLastSnapshots = summaries.ToDictionary(s => s.Node.Id, s => s, StringComparer.Ordinal);
            _nodeConfigured = true;
            OnPropertyChanged(nameof(NodeConfigured));
            MergeNodeSummaryRows(overviewRows);

            _selectedNodeId = selected.Node.Id;
            _selectedNodeIdPublic = _selectedNodeId;
            _nodeDetailTitle = UiStrings.F("Node_DetailTitle", selected.Node.Name);
            OnPropertyChanged(nameof(NodeDetailTitle));
            _nodeDetailWarning = detailWarning;
            OnPropertyChanged(nameof(NodeDetailWarning));
            _hasNodeDetailWarning = detailWarning.Length > 0;
            OnPropertyChanged(nameof(HasNodeDetailWarning));

            if (detailFailure != null)
            {
                ApplyNodeDetailClearedUi();
                _nodeDetailTitle = UiStrings.F("Node_DetailTitle", selected.Node.Name);
                OnPropertyChanged(nameof(NodeDetailTitle));
                _nodeDetailWarning = detailWarning;
                OnPropertyChanged(nameof(NodeDetailWarning));
                _hasNodeDetailWarning = detailWarning.Length > 0;
                OnPropertyChanged(nameof(HasNodeDetailWarning));
                _nodeStatusText = detailFailure + " · " + UiStrings.Get("Node_Stale");
                OnPropertyChanged(nameof(NodeStatusText));
                return;
            }

            var status = selected.Status!;
            _nodeCanWrite = selected.CanWrite;
            OnPropertyChanged(nameof(NodeCanWrite));
            _nodeStatusText = UiStrings.F("Node_Connected", selected.Node.Endpoint)
                + (status.ReadOnly ? " · " + UiStrings.Get("Node_ReadOnly") : "");
            OnPropertyChanged(nameof(NodeStatusText));
            _nodeSummaryText = summaryText;
            OnPropertyChanged(nameof(NodeSummaryText));
            _nodePolicyText = policyText;
            OnPropertyChanged(nameof(NodePolicyText));
            _nodeHealthText = healthText;
            OnPropertyChanged(nameof(NodeHealthText));
            _nodeHealthDetailText = healthDetail;
            OnPropertyChanged(nameof(NodeHealthDetailText));
            _nodeGpuSummaryText = gpuSummary;
            OnPropertyChanged(nameof(NodeGpuSummaryText));
            _nodeGpuRows = new ObservableCollection<NodeGpuRow>(gpuRows);
            OnPropertyChanged(nameof(NodeGpuRows));
            _nodeGpuProcessText = gpuProcesses;
            OnPropertyChanged(nameof(NodeGpuProcessText));
            _nodeGpuLeasesSummaryText = gpuLeasesSummary;
            OnPropertyChanged(nameof(NodeGpuLeasesSummaryText));
            _nodeGpuLeaseRows = new ObservableCollection<NodeGpuLeaseRow>(gpuLeaseRows);
            OnPropertyChanged(nameof(NodeGpuLeaseRows));
            MergeNodeScopeRows(scopeRows);
            _nodeSessionRows = sessionRows;
            OnPropertyChanged(nameof(NodeSessionRows));
            _nodeEventRows = eventRows;
            OnPropertyChanged(nameof(NodeEventRows));
            MergeNodeJobRows(jobRows);
            _nodeTrendPoints = trend.Points;
            OnPropertyChanged(nameof(NodeTrendPoints));
            _hasNodeTrend = trend.HasTrend;
            OnPropertyChanged(nameof(HasNodeTrend));
            _nodeTrendPeakText = trend.PeakText;
            OnPropertyChanged(nameof(NodeTrendPeakText));
        });
    }

    private static NodeSummaryRow BuildNodeSummaryRow(NodeSummarySnapshot s, bool isSelected)
    {
        var row = new NodeSummaryRow(s.Node.Id)
        {
            Name = s.Node.Name,
            Endpoint = NodeRegistry.EndpointHostPort(s.Node.Endpoint),
            IsSelected = isSelected,
            SelectEnabled = !isSelected,
            ActionText = isSelected ? UiStrings.Get("Node_SelectedCurrent") : UiStrings.Get("Node_Select"),
            VersionText = s.Status?.Version ?? "-"
        };
        if (s.Error != null)
        {
            row.StateText = UiStrings.Get("Node_RowUnreachable");
            row.HostText = "-";
            row.SliceText = "-";
            row.ScopeCountText = "-";
            row.HealthText = "-";
            row.WriteText = UiStrings.Get("Node_WriteBlocked");
            row.WarningText = s.Error;
            return row;
        }
        var status = s.Status!;
        row.StateText = status.ReadOnly ? UiStrings.Get("Node_RowReadOnly") : UiStrings.Get("Node_RowOk");
        var host = status.Status?.Host;
        row.HostText = host == null
            ? "-"
            : FmtBytes(host.MemAvailableBytes) + " / " + FmtBytes(host.MemTotalBytes);
        row.SliceText = FmtBytes(status.Status?.SliceMemoryCurrentBytes);
        row.ScopeCountText = (status.Status?.Scopes?.Length ?? 0).ToString(CultureInfo.InvariantCulture);
        row.HealthText = ShortNodeHealthText(s.Health);
        if (!s.AllowWrites || s.NodeIdMismatch)
            row.WriteText = UiStrings.Get("Node_WriteBlocked");
        else if (status.ReadOnly)
            row.WriteText = UiStrings.Get("Node_WriteReadOnly");
        else
            row.WriteText = UiStrings.Get("Node_WriteAllowed");
        if (s.NodeIdMismatch)
        {
            row.StateText = UiStrings.Get("Node_RowIdentityMismatch");
            row.WarningText = UiStrings.Get("Node_NodeIdMismatch");
        }
        else if (!s.AllowWrites)
        {
            row.WarningText = UiStrings.Get("Node_WriteDisabled");
        }
        return row;
    }

    /// <summary>总览表用短健康标签（详情卡仍用 <see cref="BuildNodeHealthTexts"/> 的完整文案）。</summary>
    private static string ShortNodeHealthText(NodeHealthResponse? health)
    {
        if (health?.Daemon == null) return UiStrings.Get("Node_HealthUnavailableShort");
        var d = health.Daemon;
        var status = health.NodeStatus ?? (d.Running && !d.Stale ? (d.Degraded ? "degraded" : "ok") : "down");
        return status switch
        {
            "ok" => UiStrings.Get("Node_HealthOk"),
            "degraded" => UiStrings.Get("Node_HealthDegradedShort"),
            _ => UiStrings.Get("Node_HealthDownShort")
        };
    }

    /// <summary>v0.98.0：把 /api/node/gpu 响应转为只读 GPU 卡片文案与设备行（旧节点/不可用明确说明）。</summary>
    private static (string Summary, List<NodeGpuRow> Rows, string Processes) BuildNodeGpuUi(NodeDetailData? detail)
    {
        if (detail == null || !detail.GpuSupported)
            return (UiStrings.Get("Node_GpuLegacy"), new List<NodeGpuRow>(), "");
        if (detail.Gpu == null)
        {
            var why = detail.GpuRequestFailed ? UiStrings.Get("Node_GpuRequestFailed") : UiStrings.Get("Node_GpuNoDevices");
            return (UiStrings.F("Node_GpuUnavailable", why), new List<NodeGpuRow>(), "");
        }
        var gpu = detail.Gpu;
        if (!gpu.Available)
        {
            var why = string.IsNullOrWhiteSpace(gpu.Error) ? UiStrings.Get("Node_GpuNoDevices") : gpu.Error!;
            return (UiStrings.F("Node_GpuUnavailable", why), new List<NodeGpuRow>(), "");
        }
        var devices = gpu.Devices ?? new List<NodeGpuDeviceInfo>();
        var rows = new List<NodeGpuRow>();
        long usedSum = 0, totalSum = 0;
        bool anyUsed = false, anyTotal = false;
        int? maxUtil = null, maxTemp = null;
        double? maxPower = null;
        foreach (var d in devices)
        {
            if (d.MemoryUsedBytes is long u) { usedSum += u; anyUsed = true; }
            if (d.MemoryTotalBytes is long t) { totalSum += t; anyTotal = true; }
            if (d.UtilizationGpuPercent is int util) maxUtil = maxUtil is int mu ? Math.Max(mu, util) : util;
            if (d.TemperatureC is int temp) maxTemp = maxTemp is int mt ? Math.Max(mt, temp) : temp;
            if (d.PowerDrawW is double pw) maxPower = maxPower is double mp ? Math.Max(mp, pw) : pw;
            rows.Add(new NodeGpuRow
            {
                LineText = UiStrings.F("Node_GpuDeviceLine",
                    d.Index.ToString(CultureInfo.InvariantCulture),
                    string.IsNullOrWhiteSpace(d.Name) ? "-" : d.Name!,
                    FmtBytes(d.MemoryUsedBytes), FmtBytes(d.MemoryTotalBytes),
                    d.UtilizationGpuPercent?.ToString(CultureInfo.InvariantCulture) ?? "-",
                    d.TemperatureC?.ToString(CultureInfo.InvariantCulture) ?? "-",
                    FormatGpuPower(d.PowerDrawW, d.PowerLimitW))
            });
        }
        var summary = UiStrings.F("Node_GpuSummary",
            devices.Count.ToString(CultureInfo.InvariantCulture),
            anyUsed ? FmtBytes(usedSum) : "-",
            anyTotal ? FmtBytes(totalSum) : "-",
            maxUtil?.ToString(CultureInfo.InvariantCulture) ?? "-",
            maxTemp?.ToString(CultureInfo.InvariantCulture) ?? "-",
            maxPower is double peakPower ? peakPower.ToString("0.#", CultureInfo.InvariantCulture) + " W" : "-");
        var parts = new List<string>();
        foreach (var proc in gpu.Processes ?? new List<NodeGpuProcessInfo>())
        {
            parts.Add(UiStrings.F("Node_GpuProcessItem",
                proc.Pid.ToString(CultureInfo.InvariantCulture),
                proc.GpuIndex?.ToString(CultureInfo.InvariantCulture) ?? "-",
                FmtBytes(proc.UsedMemoryBytes),
                string.IsNullOrWhiteSpace(proc.Unit) ? "-" : proc.Unit!));
        }
        var processes = parts.Count == 0
            ? UiStrings.Get("Node_GpuNoProcesses")
            : UiStrings.F("Node_GpuProcesses", string.Join("; ", parts));
        return (summary, rows, processes);
    }

    private static string FormatGpuPower(double? draw, double? limit)
    {
        if (draw is null && limit is null) return "-";
        if (limit is null) return draw!.Value.ToString("0.#", CultureInfo.InvariantCulture) + " W";
        if (draw is null) return "- / " + limit.Value.ToString("0.#", CultureInfo.InvariantCulture) + " W";
        return UiStrings.F("Node_GpuPower",
            draw.Value.ToString("0.#", CultureInfo.InvariantCulture),
            limit.Value.ToString("0.#", CultureInfo.InvariantCulture));
    }

    /// <summary>v0.104.0（D24）：把 /api/node/gpu/leases 响应转为只读 GPU 租约卡片（旧节点/不可用明确说明）。</summary>
    private static (string Summary, List<NodeGpuLeaseRow> Rows) BuildNodeGpuLeasesUi(NodeDetailData? detail)
    {
        if (detail == null || !detail.GpuLeasesSupported)
            return (UiStrings.Get("Node_GpuLeasesLegacy"), new List<NodeGpuLeaseRow>());
        if (detail.GpuLeasesRequestFailed || detail.GpuLeases == null)
            return (UiStrings.F("Node_GpuLeasesUnavailable", UiStrings.Get("Node_BadResponse")), new List<NodeGpuLeaseRow>());
        var leases = detail.GpuLeases.Leases ?? new List<NodeGpuLeaseInfo>();
        var rows = new List<NodeGpuLeaseRow>();
        foreach (var l in leases)
        {
            var project = string.IsNullOrWhiteSpace(l.Project) ? "—" : l.Project!;
            var who = l.OwnerPid > 0 ? l.OwnerKind + " pid " + l.OwnerPid.ToString(CultureInfo.InvariantCulture) : l.OwnerKind;
            var expires = l.ExpiresUtc == default
                ? "—"
                : l.ExpiresUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            rows.Add(new NodeGpuLeaseRow
            {
                LineText = UiStrings.F("Node_GpuLeaseLine",
                    project, l.GpuIndex.ToString(CultureInfo.InvariantCulture),
                    l.MemoryMb.ToString(CultureInfo.InvariantCulture), who, expires)
            });
        }
        var summary = rows.Count == 0
            ? UiStrings.Get("Node_GpuLeasesEmpty")
            : UiStrings.F("Node_GpuLeasesSummary", rows.Count.ToString(CultureInfo.InvariantCulture));
        return (summary, rows);
    }

    private static bool IsTerminalJobStatus(string? status)
        => status is not null && (status.Equals("succeeded", StringComparison.OrdinalIgnoreCase)
            || status.Equals("failed", StringComparison.OrdinalIgnoreCase)
            || status.Equals("canceled", StringComparison.OrdinalIgnoreCase)
            || status.Equals("timed_out", StringComparison.OrdinalIgnoreCase)
            || status.Equals("lost", StringComparison.OrdinalIgnoreCase));

    /// <summary>清除选中节点详情（保留多节点总览行）。必须在 UI 线程调用。</summary>
    private void ApplyNodeDetailClearedUi()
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
        _nodeGpuSummaryText = "";
        OnPropertyChanged(nameof(NodeGpuSummaryText));
        _nodeGpuRows = new ObservableCollection<NodeGpuRow>();
        OnPropertyChanged(nameof(NodeGpuRows));
        _nodeGpuProcessText = "";
        OnPropertyChanged(nameof(NodeGpuProcessText));
        _nodeGpuLeasesSummaryText = "";
        OnPropertyChanged(nameof(NodeGpuLeasesSummaryText));
        _nodeGpuLeaseRows = new ObservableCollection<NodeGpuLeaseRow>();
        OnPropertyChanged(nameof(NodeGpuLeaseRows));
        _nodeScopeRows.Clear();
        OnPropertyChanged(nameof(NodeScopeRows));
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
        _nodeDetailWarning = "";
        OnPropertyChanged(nameof(NodeDetailWarning));
        _hasNodeDetailWarning = false;
        OnPropertyChanged(nameof(HasNodeDetailWarning));
        _nodeDetailTitle = UiStrings.Get("Node_DetailNone");
        OnPropertyChanged(nameof(NodeDetailTitle));
    }

    /// <summary>
    /// v0.88.0（R23-13）：选中节点刷新失败/返回坏响应时，旧详情行与趋势清空、按钮禁用，
    /// 状态文案追加「数据已过期」——不让旧数据看起来还活着（多节点总览仍保留各节点状态）。
    /// </summary>
    private void MarkNodeStale()
    {
        ApplyOnUi(ApplyNodeDetailClearedUi);
    }

    private void ApplyNodeUnconfigured(string? endpoint, bool allDisabled = false)
    {
        var text = allDisabled
            ? UiStrings.Get("Node_AllDisabled")
            : string.IsNullOrWhiteSpace(endpoint)
                ? UiStrings.Get("Node_NotConfigured")
                : NodeApiClient.ValidateEndpoint(endpoint) ?? "";
        ApplyOnUi(() =>
        {
            _nodeConfigured = false;
            OnPropertyChanged(nameof(NodeConfigured));
            _nodeLastSnapshots = new Dictionary<string, NodeSummarySnapshot>();
            _nodeOverviewRows = new ObservableCollection<NodeSummaryRow>();
            OnPropertyChanged(nameof(NodeOverviewRows));
            ApplyNodeDetailClearedUi();
            _nodeStatusText = text;
            OnPropertyChanged(nameof(NodeStatusText));
        });
    }

    public async Task FreezeNodeGroupAsync(string group)
        => await ApplyNodeActionAsync("/api/node/freeze",
            "{\"group\":" + JsonSerializer.Serialize(group) + ",\"reason\":\"ui\"}", group).ConfigureAwait(false);

    public async Task UnfreezeNodeGroupAsync(string group)
        => await ApplyNodeActionAsync("/api/node/unfreeze",
            "{\"group\":" + JsonSerializer.Serialize(group) + "}", group).ConfigureAwait(false);

    /// <summary>v0.97.0：手动远程取消选中节点上的某个后台作业（节点需支持 job-cancel 且非只读）。</summary>
    public async Task CancelNodeJobAsync(string jobId)
    {
        if (_nodeBusy || string.IsNullOrWhiteSpace(jobId)) return;
        var node = SelectedNodeConfig();
        if (node == null) return;
        if (!CanWriteSelectedNode(node, needJobCancel: true))
        {
            SetActionStatus(UiStrings.Get("Node_WriteDisabled"));
            return;
        }
        _nodeBusy = true;
        try
        {
            var invalid = NodeApiClient.ValidateEndpoint(node.Endpoint);
            if (invalid != null)
            {
                SetActionStatus(UiStrings.F("Node_CancelJobFailed", invalid));
                return;
            }
            var json = "{\"id\":" + JsonSerializer.Serialize(jobId.Trim()) + "}";
            var r = await ResolveNodeApi(node).PostAsync("/api/node/jobs/cancel", json).ConfigureAwait(false);
            var msg = r.Ok
                ? UiStrings.F("Node_CancelJobOk", jobId.Trim())
                : UiStrings.F("Node_CancelJobFailed", NodeApiClient.ExplainStatic(new NodeApiClient.Result(r.Status, r.Body)));
            SetActionStatus(msg);
            await RefreshNodePageAsync(force: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Diag.Record("node:cancel", ex);
            SetActionStatus(UiStrings.F("Node_CancelJobFailed", ex.Message));
        }
        finally { _nodeBusy = false; }
    }

    private async Task ApplyNodeActionAsync(string path, string json, string group)
    {
        if (_nodeBusy) return;
        var node = SelectedNodeConfig();
        if (node == null) return;
        if (!CanWriteSelectedNode(node))
        {
            SetActionStatus(UiStrings.Get("Node_WriteDisabled"));
            return;
        }
        _nodeBusy = true;
        try
        {
            var invalid = NodeApiClient.ValidateEndpoint(node.Endpoint);
            if (invalid != null)
            {
                SetActionStatus(UiStrings.F("Node_ActionFailed", invalid));
                return;
            }
            var r = await ResolveNodeApi(node).PostAsync(path, json).ConfigureAwait(false);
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
    /// 按 Unit 复用 scope 行对象（v0.82.0）：刷新只更新属性与增删差异项，不整体替换集合，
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

    /// <summary>v0.97.0：按 Id 复用总览行对象（「查看」按钮稳定点击）。必须在 UI 线程调用。</summary>
    private void MergeNodeSummaryRows(IReadOnlyList<NodeSummaryRow> fresh)
    {
        var merged = new List<NodeSummaryRow>(fresh.Count);
        foreach (var row in fresh)
        {
            var existing = _nodeOverviewRows.FirstOrDefault(r => string.Equals(r.Id, row.Id, StringComparison.Ordinal));
            if (existing != null)
            {
                existing.Update(row);
                merged.Add(existing);
            }
            else merged.Add(row);
        }
        for (int i = _nodeOverviewRows.Count - 1; i >= 0; i--)
            if (!merged.Any(m => ReferenceEquals(m, _nodeOverviewRows[i]))) _nodeOverviewRows.RemoveAt(i);
        for (int i = 0; i < merged.Count; i++)
        {
            var idx = _nodeOverviewRows.IndexOf(merged[i]);
            if (idx < 0) _nodeOverviewRows.Insert(i, merged[i]);
            else if (idx != i) _nodeOverviewRows.Move(idx, i);
        }
    }

    /// <summary>v0.97.0：按 Id 复用后台任务行对象（「取消」按钮稳定点击）。必须在 UI 线程调用。</summary>
    private void MergeNodeJobRows(IReadOnlyList<NodeJobRow> fresh)
    {
        var merged = new List<NodeJobRow>(fresh.Count);
        foreach (var row in fresh)
        {
            var existing = _nodeJobRows.FirstOrDefault(r => string.Equals(r.Id, row.Id, StringComparison.Ordinal));
            if (existing != null)
            {
                existing.Update(row);
                merged.Add(existing);
            }
            else merged.Add(row);
        }
        for (int i = _nodeJobRows.Count - 1; i >= 0; i--)
            if (!merged.Any(m => ReferenceEquals(m, _nodeJobRows[i]))) _nodeJobRows.RemoveAt(i);
        for (int i = 0; i < merged.Count; i++)
        {
            var idx = _nodeJobRows.IndexOf(merged[i]);
            if (idx < 0) _nodeJobRows.Insert(i, merged[i]);
            else if (idx != i) _nodeJobRows.Move(idx, i);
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
