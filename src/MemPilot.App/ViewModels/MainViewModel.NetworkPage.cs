using System.Collections.ObjectModel;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>
/// 「网络」页签的 ViewModel（v0.44.0）。
///
/// 只读展示：这一页不提供任何清理动作，因为网络健康的意义是「看见」而不是「动手」。
/// 数据来自 <see cref="NetworkMonitor"/> 的记录器（最近一帧 + 异常文件列表）。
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

    /// <summary>刷新网络页。必须在 UI 线程调用（由页签激活或定时刷新触发）。</summary>
    public void RefreshNetworkPage()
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

            NetworkIncidentLines.Clear();
            foreach (var path in rec.RecentIncidentFiles(20))
                NetworkIncidentLines.Add(System.IO.Path.GetFileNameWithoutExtension(path));

            if (NetworkIncidentLines.Count == 0)
                NetworkIncidentLines.Add(UiStrings.Get("Network_NoIncidents"));
        }
        catch (Exception ex)
        {
            MemPilot.Helpers.Diag.Record("net:ui-refresh", ex);
        }
    }
}
