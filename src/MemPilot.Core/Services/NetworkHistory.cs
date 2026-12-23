using System.Globalization;
using System.IO;
using System.Text.Json;
using MemPilot.Helpers;

namespace MemPilot.Services;

/// <summary>24h 网络趋势摘要（v0.77.0，纯数据）。</summary>
public sealed class NetworkTrendSummary
{
    public int SampleCount { get; set; }
    public DateTime? First { get; set; }
    public DateTime? Last { get; set; }
    public int PeakTcpPorts { get; set; }
    public int PeakUdpPorts { get; set; }
    public double PeakRetransPercent { get; set; }
    /// <summary>有有效网关 RTT 的样本数（不含 -1 哨兵）。</summary>
    public int GatewaySamples { get; set; }
    public double GatewayAvgMs { get; set; }
    /// <summary>网关 RTT 为 -1（超时或无法测量）的样本数。</summary>
    public int GatewayTimeouts { get; set; }
}

/// <summary>
/// 网络历史读取与摘要（v0.77.0，只读）。
///
/// 数据来自既有 <c>history/net-yyyyMMdd.jsonl</c>（<see cref="NetworkHealthRecorder"/> 写入的
/// <see cref="NetworkFrame"/>），**不新增数据文件**。坏行跳过、读盘失败返回空列表并记 Diag。
/// </summary>
public static class NetworkHistory
{
    /// <summary>读取窗口内（默认最近 24h，可注入 now 供测试）的网络帧，按时间升序。</summary>
    public static List<NetworkFrame> ReadWindow(string dataDir, TimeSpan window, DateTime? now = null)
        => ReadWindowWithStatus(dataDir, window, now).Frames;

    /// <summary>
    /// 同 <see cref="ReadWindow"/>，但额外返回是否发生过读盘失败（v0.86.0，R-14）。
    /// 界面据此区分「真的没有采样」与「读不出来」——两者都显示「暂无采样」会误导。
    /// </summary>
    public static (List<NetworkFrame> Frames, bool ReadFailed) ReadWindowWithStatus(
        string dataDir, TimeSpan window, DateTime? now = null)
    {
        var result = new List<NetworkFrame>();
        var readFailed = false;
        try
        {
            var historyDir = Path.Combine(dataDir, "history");
            if (!Directory.Exists(historyDir)) return (result, false);

            var nowValue = now ?? DateTime.Now;
            var nowLocal = nowValue.Kind == DateTimeKind.Utc ? nowValue.ToLocalTime() : nowValue;
            var since = nowLocal - window;
            int days = Math.Max(1, (int)Math.Ceiling(window.TotalDays));
            var day = nowLocal.Date;

            for (int i = 0; i <= days; i++)
            {
                var path = DailyJsonl.PathFor(historyDir, "net", day.AddDays(-i));
                if (!File.Exists(path)) continue;
                try
                {
                    foreach (var line in File.ReadLines(path))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            var f = JsonSerializer.Deserialize<NetworkFrame>(line);
                            if (f == null || f.T == default) continue;
                            if (f.T >= since && f.T <= nowLocal.AddMinutes(1)) result.Add(f);
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { Diag.Record("net:history-read", ex); readFailed = true; }
            }
        }
        catch (Exception ex) { Diag.Record("net:history-read", ex); readFailed = true; }
        return (result.OrderBy(f => f.T).ToList(), readFailed);
    }

    /// <summary>
    /// 纯函数摘要：样本数、时间范围、端口峰值（TCP/UDP）、重传率峰值、网关 RTT 均值与超时次数。
    /// <c>GwRttMs == -1</c> 是「超时/无法测量」哨兵：计入超时次数，**不**参与均值（不能当 0 或丢包）。
    /// </summary>
    public static NetworkTrendSummary Summarize(IReadOnlyList<NetworkFrame>? frames)
    {
        var s = new NetworkTrendSummary();
        if (frames == null || frames.Count == 0) return s;
        long rttSum = 0;
        foreach (var f in frames)
        {
            if (f == null) continue;
            s.SampleCount++;
            if (s.First is null || f.T < s.First) s.First = f.T;
            if (s.Last is null || f.T > s.Last) s.Last = f.T;
            if (f.TcpPorts > s.PeakTcpPorts) s.PeakTcpPorts = f.TcpPorts;
            if (f.UdpPorts > s.PeakUdpPorts) s.PeakUdpPorts = f.UdpPorts;
            var rate = f.RetransRate * 100.0;
            if (rate > s.PeakRetransPercent) s.PeakRetransPercent = rate;
            if (f.GwRttMs >= 0)
            {
                s.GatewaySamples++;
                rttSum += f.GwRttMs;
            }
            else
            {
                s.GatewayTimeouts++;
            }
        }
        s.GatewayAvgMs = s.GatewaySamples > 0 ? (double)rttSum / s.GatewaySamples : 0;
        return s;
    }

    /// <summary>
    /// 24h 摘要的时间范围标签（v0.78.0）：同日 <c>HH:mm</c>；跨日（日期不同）<c>MM-dd HH:mm</c>；
    /// null 回退 <c>--</c>。用 InvariantCulture，避免跟随系统区域格式漂移。
    /// </summary>
    public static (string From, string To) FormatRangeLabels(DateTime? first, DateTime? last)
    {
        bool crossDay = first.HasValue && last.HasValue && first.Value.Date != last.Value.Date;
        var format = crossDay ? "MM-dd HH:mm" : "HH:mm";
        string Label(DateTime? t) => t.HasValue
            ? t.Value.ToString(format, CultureInfo.InvariantCulture)
            : "--";
        return (Label(first), Label(last));
    }
}
