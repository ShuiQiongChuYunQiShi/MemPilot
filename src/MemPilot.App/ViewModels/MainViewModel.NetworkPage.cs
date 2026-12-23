using System.Collections.ObjectModel;
using System.Windows.Media;
using MemPilot.Helpers;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>「网络」页签的 ViewModel（v0.44.0；v0.77.0 增 24h 趋势、结构化异常与按对象连接归属）。
///
/// 只读展示：这一页不提供任何清理动作，因为网络健康的意义是「看见」而不是「动手」。
/// 数据来自 <see cref="NetworkMonitor"/> 的记录器 + 既有 <c>history/net-*.jsonl</c> +
/// 实时连接表（<see cref="NetworkConnections"/>，仅内存、不落盘）。
/// </summary>
public partial class MainViewModel
{
    private string _networkStatusText = "";
    public string NetworkStatusText
    {
        get => _networkStatusText;
        private set { _networkStatusText = value; OnPropertyChanged(); }
    }

    private string _networkPortText = "";
    public string NetworkPortText
    {
        get => _networkPortText;
        private set { _networkPortText = value; OnPropertyChanged(); }
    }

    private string _networkConnText = "";
    public string NetworkConnText
    {
        get => _networkConnText;
        private set { _networkConnText = value; OnPropertyChanged(); }
    }

    private string _networkGatewayText = "";
    public string NetworkGatewayText
    {
        get => _networkGatewayText;
        private set { _networkGatewayText = value; OnPropertyChanged(); }
    }

    private string _networkRetransText = "";
    public string NetworkRetransText
    {
        get => _networkRetransText;
        private set { _networkRetransText = value; OnPropertyChanged(); }
    }

    private string _networkNicText = "";
    public string NetworkNicText
    {
        get => _networkNicText;
        private set { _networkNicText = value; OnPropertyChanged(); }
    }

    /// <summary>异常记录（新→旧，显示文件名即时间）。</summary>
    public ObservableCollection<string> NetworkIncidentLines { get; } = new();

    // ================= v0.77.0：24h 网络趋势 =================

    private PointCollection _networkPortTcpPoints = new();
    /// <summary>24h 动态端口池 TCP 占用折线（Canvas 700×120 坐标；整体替换，不 Clear/Add）。</summary>
    public PointCollection NetworkPortTcpPoints
    {
        get => _networkPortTcpPoints;
        private set { _networkPortTcpPoints = value; OnPropertyChanged(); }
    }

    private PointCollection _networkPortUdpPoints = new();
    public PointCollection NetworkPortUdpPoints
    {
        get => _networkPortUdpPoints;
        private set { _networkPortUdpPoints = value; OnPropertyChanged(); }
    }

    private PointCollection _networkRetransPoints = new();
    public PointCollection NetworkRetransPoints
    {
        get => _networkRetransPoints;
        private set { _networkRetransPoints = value; OnPropertyChanged(); }
    }

    private string _networkTrendSummaryText = "";
    public string NetworkTrendSummaryText
    {
        get => _networkTrendSummaryText;
        private set { _networkTrendSummaryText = value; OnPropertyChanged(); }
    }

    private string _networkTrendEmptyText = "";
    public string NetworkTrendEmptyText
    {
        get => _networkTrendEmptyText;
        private set { _networkTrendEmptyText = value; OnPropertyChanged(); }
    }

    private bool _hasNetworkTrend;
    public bool HasNetworkTrend
    {
        get => _hasNetworkTrend;
        private set
        {
            if (_hasNetworkTrend == value) return;
            _hasNetworkTrend = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoNetworkTrend));
        }
    }

    public bool HasNoNetworkTrend => !_hasNetworkTrend;

    // ================= v0.77.0：异常事件（决策日志） =================

    /// <summary>结构化异常事件（来自决策日志 Kind=NetIncident，最近 20 条，新→旧）。</summary>
    public ObservableCollection<NetworkIncidentRow> NetworkIncidentRows { get; } = new();

    private bool _hasNetworkIncidentRows;
    public bool HasNetworkIncidentRows
    {
        get => _hasNetworkIncidentRows;
        private set
        {
            if (_hasNetworkIncidentRows == value) return;
            _hasNetworkIncidentRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoNetworkIncidentRows));
        }
    }

    public bool HasNoNetworkIncidentRows => !_hasNetworkIncidentRows;

    private string _networkIncidentEmptyText = "";
    public string NetworkIncidentEmptyText
    {
        get => _networkIncidentEmptyText;
        private set { _networkIncidentEmptyText = value; OnPropertyChanged(); }
    }

    // ================= v0.77.0：按对象连接归属（实时） =================

    /// <summary>实时连接归属行（项目 / 应用族 / 未归属；按连接数降序）。</summary>
    public ObservableCollection<NetworkObjectRow> NetworkObjectRows { get; } = new();

    private string _networkObjectsSummaryText = "";
    public string NetworkObjectsSummaryText
    {
        get => _networkObjectsSummaryText;
        private set { _networkObjectsSummaryText = value; OnPropertyChanged(); }
    }

    private string _networkObjectsEmptyText = "";
    public string NetworkObjectsEmptyText
    {
        get => _networkObjectsEmptyText;
        private set { _networkObjectsEmptyText = value; OnPropertyChanged(); }
    }

    private bool _hasNetworkObjectRows;
    public bool HasNetworkObjectRows
    {
        get => _hasNetworkObjectRows;
        private set
        {
            if (_hasNetworkObjectRows == value) return;
            _hasNetworkObjectRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoNetworkObjectRows));
        }
    }

    public bool HasNoNetworkObjectRows => !_hasNetworkObjectRows;

    private DateTime _lastNetIncidentLoggedUtc = DateTime.MinValue;
    private string _lastNetIncidentKey = "";

    /// <summary>
    /// 网络异常回调（由 <see cref="NetworkMonitor"/> 在采样线程调用）。
    ///
    /// 只写决策日志，不弹窗、不处置：采样是在后台测出来的，随手弹窗会在用户打游戏时
    /// 抢焦点，那正是最不该打扰的时刻。用户想查时去「网络」页签或决策日志。
    ///
    /// ## 去重
    /// 异常持续期间采样会保持在 1 秒粒度，同一组原因码会连续出现几十次。
    /// 每一帧都记一条会把决策日志淹没（它只有 5000 条配额）。
    /// 同一组原因 10 分钟内只记一条；异常文件那边仍然完整保留每一帧。
    /// </summary>
    private void OnNetworkIncident(NetworkIncident incident)
    {
        try
        {
            var key = string.Join(" / ", incident.Codes);
            var now = DateTime.UtcNow;
            if (key == _lastNetIncidentKey && (now - _lastNetIncidentLoggedUtc).TotalMinutes < 10)
                return;
            _lastNetIncidentKey = key;
            _lastNetIncidentLoggedUtc = now;

            Decisions.Log(new DecisionEntry
            {
                Kind = "NetIncident",
                Target = "-",
                Decision = "异常",
                Code = "net.incident",
                Reason = incident.Summary,
                // Args 只放已格式化的字符串（DecisionText 的约定）：模板按语言渲染，
                // 原因码本身是稳定英文标识，任何语言下都可读。
                Args = new[] { key },
            });
        }
        catch (Exception ex) { MemPilot.Helpers.Diag.Record("net:decision", ex); }
    }

    /// <summary>
    /// 刷新网络页。必须在 UI 线程调用（由页签激活或刷新按钮触发）。
    /// 实时部分（最新指标 + 连接归属）立即更新；24h 趋势与异常事件在后台读盘后回填。
    /// </summary>
    public void RefreshNetworkPage()
    {
        try
        {
            UpdateNetworkLive();
            RefreshNetworkIncidents();
            _ = LoadNetworkTrendAsync();
        }
        catch (Exception ex)
        {
            MemPilot.Helpers.Diag.Record("net:ui-refresh", ex);
        }
    }

    /// <summary>
    /// 只刷新实时部分（最新指标 + 连接归属）——每 tick 在 UI 线程调用（仅当前页签是网络页时）。
    /// 不读盘；外部项目清单由 RefreshAsync 在 UI 块之前刷新好（v0.77.0 顺序修正）。
    /// </summary>
    private void UpdateNetworkLive()
    {
        try
        {
            var rec = NetworkMonitor.Recorder;
            var f = rec.LastFrame;

            if (!ConfigStore.Config.NetworkSamplingEnabled)
            {
                NetworkStatusText = UiStrings.Get("Network_SamplingOff");
            }
            else if (f == null)
            {
                NetworkStatusText = UiStrings.Get("Network_SamplingWaiting");
            }
            else
            {
                NetworkStatusText = UiStrings.F("Network_SamplingOn", f.T.ToString("HH:mm:ss"));
            }

            if (f == null)
            {
                NetworkPortText = NetworkConnText = NetworkGatewayText = "";
                NetworkRetransText = NetworkNicText = "";
            }
            else
            {
                const int total = NetworkHealthSampler.DynamicPortCount;
                NetworkPortText = UiStrings.F("Network_PortValue",
                    f.TcpPorts, total, f.UdpPorts,
                    f.TcpPorts * 100.0 / total, f.UdpPorts * 100.0 / total);
                NetworkConnText = UiStrings.F("Network_ConnValue", f.TcpTotal, f.Established, f.TimeWait);
                NetworkGatewayText = f.GwRttMs >= 0
                    ? UiStrings.F("Network_GwValue", f.GwRttMs)
                    : UiStrings.Get("Network_GwUnknown");
                NetworkRetransText = UiStrings.F("Network_RetransValue",
                    f.RetransRate * 100, f.Retrans, f.SegSent);
                NetworkNicText = UiStrings.F("Network_NicValue", f.NicErrors, f.NicDiscards);
            }

            UpdateNetworkObjects();
        }
        catch (Exception ex)
        {
            MemPilot.Helpers.Diag.Record("net:ui-refresh", ex);
        }
    }

    /// <summary>按对象连接归属的实时快照（复用统一占用账本的项目/应用族归属）。</summary>
    private void UpdateNetworkObjects()
    {
        try
        {
            var connections = NetworkConnections.Snapshot();

            // 监听端口映射直接来自同一份连接表（TCP LISTEN），不额外枚举第二次。
            var listening = new Dictionary<int, HashSet<int>>();
            foreach (var c in connections)
            {
                if (c.Protocol != "tcp" || c.State != 2 || c.LocalPort <= 0) continue;
                if (!listening.TryGetValue(c.LocalPort, out var pids))
                    listening[c.LocalPort] = pids = new HashSet<int>();
                pids.Add(c.Pid);
            }

            var ledger = OccupancyLedger.Build(_lastProcs, _externalProjectStore.Result.Projects,
                _lastGpuMem, listening, DateTime.UtcNow, cpuMeasured: false);
            var attr = ConnectionAttribution.Build(connections, ledger.Rows);

            var rows = new List<NetworkObjectRow>(attr.Rows.Count);
            foreach (var r in attr.Rows)
            {
                var isUnattributed = r.Kind == NetworkObjectConnections.KindUnattributed;
                var kindKey = r.Kind == OccupancyLedger.KindProject ? "Network_ObjKindProject"
                    : r.Kind == OccupancyLedger.KindApp ? "Network_ObjKindApp"
                    : "Network_ObjKindUnattributed";
                rows.Add(new NetworkObjectRow
                {
                    Name = isUnattributed ? UiStrings.Get("Network_ObjKindUnattributed") : r.DisplayName,
                    KindText = UiStrings.Get(kindKey),
                    TcpText = r.TcpConnections > 0
                        ? UiStrings.F("Network_ObjTcpText", r.TcpConnections, r.TcpEstablished)
                        : "—",
                    UdpText = r.UdpEndpoints > 0 ? r.UdpEndpoints.ToString() : "—",
                    ProcessText = UiStrings.F("Home_OccupancyCount", r.ProcessCount),
                });
            }

            NetworkObjectRows.Clear();
            foreach (var r in rows) NetworkObjectRows.Add(r);

            var objectCount = attr.Rows.Count(r => r.Kind != NetworkObjectConnections.KindUnattributed);
            NetworkObjectsSummaryText = rows.Count == 0
                ? ""
                : UiStrings.F("Network_ObjectsSummary",
                    attr.TotalConnections, attr.AttributedConnections, objectCount, attr.UnattributedConnections);
            NetworkObjectsEmptyText = rows.Count == 0 ? UiStrings.Get("Network_ObjectsEmpty") : "";
            HasNetworkObjectRows = rows.Count > 0;
        }
        catch (Exception ex)
        {
            MemPilot.Helpers.Diag.Record("net:ui-objects", ex);
        }
    }

    /// <summary>异常事件（来自决策日志）+ 现场文件名列表。</summary>
    private void RefreshNetworkIncidents()
    {
        try
        {
            var events = Decisions.Recent(500)
                .Where(d => d.Kind == "NetIncident")
                .OrderByDescending(d => d.TimestampUtc)
                .Take(20)
                .ToList();

            NetworkIncidentRows.Clear();
            foreach (var e in events)
            {
                NetworkIncidentRows.Add(new NetworkIncidentRow
                {
                    TimeText = e.TimestampUtc.ToLocalTime().ToString("MM-dd HH:mm:ss"),
                    CodesText = e.Args is { Length: > 0 } ? e.Args[0] : "",
                    SummaryText = e.Reason ?? "",
                });
            }
            NetworkIncidentEmptyText = events.Count == 0 ? UiStrings.Get("Network_IncidentEventsEmpty") : "";
            HasNetworkIncidentRows = events.Count > 0;

            var rec = NetworkMonitor.Recorder;
            NetworkIncidentLines.Clear();
            foreach (var path in rec.RecentIncidentFiles(20))
                NetworkIncidentLines.Add(System.IO.Path.GetFileNameWithoutExtension(path));
            if (NetworkIncidentLines.Count == 0)
                NetworkIncidentLines.Add(UiStrings.Get("Network_NoIncidents"));
        }
        catch (Exception ex)
        {
            MemPilot.Helpers.Diag.Record("net:ui-incidents", ex);
        }
    }

    private int _networkTrendLoadSeq;

    /// <summary>后台读取 24h 历史（history/net-*.jsonl）并在 UI 线程构建折线点集。</summary>
    private async Task LoadNetworkTrendAsync()
    {
        var seq = Interlocked.Increment(ref _networkTrendLoadSeq);
        try
        {
            var dataDir = ConfigStore.DataDirectory;
            var data = await Task.Run(() =>
            {
                var (frames, readFailed) = NetworkHistory.ReadWindowWithStatus(dataDir, TimeSpan.FromHours(24));
                var summary = NetworkHistory.Summarize(frames);
                return (frames, summary, readFailed);
            }).ConfigureAwait(true);

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            await dispatcher.InvokeAsync(() =>
            {
                if (seq != _networkTrendLoadSeq) return;   // 更新的一次刷新已发起，丢弃旧结果
                ApplyNetworkTrend(data.frames, data.summary, data.readFailed);
            });
        }
        catch (Exception ex)
        {
            Diag.Record("net:ui-trend", ex);
        }
    }

    private const double NetworkTrendWidth = 700;
    private const double NetworkTrendHeight = 120;
    private const double NetworkTrendPadTop = 8;
    private const double NetworkTrendPadBottom = 10;

    private void ApplyNetworkTrend(List<NetworkFrame> frames, NetworkTrendSummary summary, bool readFailed = false)
    {
        var tcp = new PointCollection();
        var udp = new PointCollection();
        var retrans = new PointCollection();

        if (frames is { Count: >= 2 })
        {
            double maxPort = 1;
            double peakRetrans = 0;
            foreach (var f in frames)
            {
                maxPort = Math.Max(maxPort, Math.Max(f.TcpPorts, f.UdpPorts));
                peakRetrans = Math.Max(peakRetrans, f.RetransRate * 100.0);
            }
            maxPort *= 1.15;
            var maxRetrans = Math.Max(0.1, peakRetrans * 1.15);
            const double usable = NetworkTrendHeight - NetworkTrendPadTop - NetworkTrendPadBottom;
            for (int i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                double x = i * (NetworkTrendWidth / (frames.Count - 1));
                double Y(double value, double max) => Math.Clamp(
                    NetworkTrendHeight - NetworkTrendPadBottom - value / max * usable,
                    NetworkTrendPadTop, NetworkTrendHeight - NetworkTrendPadBottom);
                tcp.Add(new System.Windows.Point(x, Y(f.TcpPorts, maxPort)));
                udp.Add(new System.Windows.Point(x, Y(f.UdpPorts, maxPort)));
                retrans.Add(new System.Windows.Point(x, Y(f.RetransRate * 100.0, maxRetrans)));
            }
        }

        NetworkPortTcpPoints = tcp;
        NetworkPortUdpPoints = udp;
        NetworkRetransPoints = retrans;

        HasNetworkTrend = summary.SampleCount > 0;
        NetworkTrendEmptyText = summary.SampleCount == 0
            ? UiStrings.Get(readFailed ? "Network_TrendReadFailed" : "Network_TrendEmpty")
            : "";
        if (summary.SampleCount > 0)
        {
            var gwAvg = summary.GatewaySamples > 0
                ? UiStrings.F("Network_GwValue", Math.Round(summary.GatewayAvgMs))
                : UiStrings.Get("Network_GwUnknown");
            var range = NetworkHistory.FormatRangeLabels(summary.First, summary.Last);
            NetworkTrendSummaryText = UiStrings.F("Network_TrendSummary",
                summary.SampleCount,
                range.From,
                range.To,
                summary.PeakTcpPorts, summary.PeakUdpPorts, summary.PeakRetransPercent,
                gwAvg, summary.GatewayTimeouts);
        }
        else
        {
            NetworkTrendSummaryText = "";
        }
    }
}

/// <summary>网络异常事件行（v0.77.0，决策日志 Kind=NetIncident）。</summary>
public sealed class NetworkIncidentRow
{
    public string TimeText { get; init; } = "";
    public string CodesText { get; init; } = "";
    public string SummaryText { get; init; } = "";
}

/// <summary>按对象连接归属行（v0.77.0，实时快照）。</summary>
public sealed class NetworkObjectRow
{
    public string Name { get; init; } = "";
    public string KindText { get; init; } = "";
    public string TcpText { get; init; } = "—";
    public string UdpText { get; init; } = "—";
    public string ProcessText { get; init; } = "";
}
