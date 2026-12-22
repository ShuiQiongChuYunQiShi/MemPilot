using System.Text.Json;
using MemPilot.Helpers;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.77.0：24h 网络历史读取与摘要（只读既有 history/net-*.jsonl）。
/// 重点：跨日窗口、坏行跳过、时间过滤、-1 网关哨兵不计入均值。
/// </summary>
[Collection("diag-global")]
public class NetworkHistoryTests : IDisposable
{
    private readonly string _dir;

    public NetworkHistoryTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-nethist-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        Diag.Reset();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string HistoryDir => Path.Combine(_dir, "history");

    private static NetworkFrame F(DateTime t, int tcpPorts = 100, int udpPorts = 50,
        long retrans = 0, long segSent = 0, int gwRtt = 10)
        => new()
        {
            T = t,
            TcpPorts = tcpPorts,
            UdpPorts = udpPorts,
            Retrans = retrans,
            SegSent = segSent,
            GwRttMs = gwRtt,
            NetUp = true,
        };

    private void WriteDay(DateTime localDay, params string[] lines)
    {
        Directory.CreateDirectory(HistoryDir);
        var path = DailyJsonl.PathFor(HistoryDir, "net", localDay);
        File.WriteAllLines(path, lines);
    }

    private static string Json(NetworkFrame f) => JsonSerializer.Serialize(f);

    [Fact]
    public void ReadWindow_ReadsAcrossDayBoundary_AndFiltersToWindow()
    {
        // now = 12-22 09:00 本地；24h 窗口从 12-21 09:00 起。
        var now = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Local);
        var yesterday = new[]
        {
            F(now.AddHours(-25), tcpPorts: 1),        // 12-21 08:00 → 窗口外
            F(now.AddHours(-12), tcpPorts: 20),       // 12-21 21:00 → 窗口内
        };
        var today = new[]
        {
            F(now.AddHours(-2), tcpPorts: 30),        // 12-22 07:00 → 窗口内
            F(now.AddMinutes(5), tcpPorts: 40),       // 未来 5 分钟 → 窗口外（只容忍 +1 分钟）
        };
        WriteDay(now.Date.AddDays(-1), yesterday.Select(Json).ToArray());
        WriteDay(now.Date, today.Select(Json).ToArray());

        var frames = NetworkHistory.ReadWindow(_dir, TimeSpan.FromHours(24), now);

        Assert.Equal(new[] { 20, 30 }, frames.Select(f => f.TcpPorts).ToArray());
        Assert.True(frames[0].T <= frames[1].T);
    }

    [Fact]
    public void ReadWindow_SkipsBadLines_AndMissingDirIsEmpty()
    {
        var now = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Local);
        WriteDay(now.Date, "{not json", "", Json(F(now.AddHours(-1), tcpPorts: 7)));

        var frames = NetworkHistory.ReadWindow(_dir, TimeSpan.FromHours(24), now);

        var f = Assert.Single(frames);
        Assert.Equal(7, f.TcpPorts);

        Assert.Empty(NetworkHistory.ReadWindow(Path.Combine(_dir, "missing"), TimeSpan.FromHours(24), now));
    }

    [Fact]
    public void Summarize_PeaksAndGatewaySentinel()
    {
        var t0 = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Local);
        var frames = new[]
        {
            F(t0, tcpPorts: 10, udpPorts: 5, retrans: 10, segSent: 1000, gwRtt: 10),   // 重传 1%
            F(t0.AddMinutes(1), tcpPorts: 50, udpPorts: 1, retrans: 30, segSent: 1000, gwRtt: -1),
            F(t0.AddMinutes(2), tcpPorts: 20, udpPorts: 9, retrans: 0, segSent: 0, gwRtt: 30),
        };

        var s = NetworkHistory.Summarize(frames);

        Assert.Equal(3, s.SampleCount);
        Assert.Equal(t0, s.First);
        Assert.Equal(t0.AddMinutes(2), s.Last);
        Assert.Equal(50, s.PeakTcpPorts);
        Assert.Equal(9, s.PeakUdpPorts);
        Assert.Equal(3.0, s.PeakRetransPercent, 6);      // 30/1000 = 3%
        Assert.Equal(2, s.GatewaySamples);
        Assert.Equal(20.0, s.GatewayAvgMs, 6);           // (10 + 30) / 2；-1 不参与
        Assert.Equal(1, s.GatewayTimeouts);
    }

    [Fact]
    public void Summarize_EmptyOrNull_IsZero()
    {
        var a = NetworkHistory.Summarize(null);
        Assert.Equal(0, a.SampleCount);
        Assert.Null(a.First);
        Assert.Equal(0, a.GatewaySamples);

        var b = NetworkHistory.Summarize(Array.Empty<NetworkFrame>());
        Assert.Equal(0, b.SampleCount);
        Assert.Equal(0.0, b.GatewayAvgMs);
    }

    [Fact]
    public void FormatRangeLabels_SameDay_IsHourMinute()
    {
        var a = new DateTime(2026, 12, 22, 1, 19, 0);
        var b = new DateTime(2026, 12, 22, 13, 5, 0);

        var r = NetworkHistory.FormatRangeLabels(a, b);

        Assert.Equal("01:19", r.From);
        Assert.Equal("13:05", r.To);
    }

    [Fact]
    public void FormatRangeLabels_CrossMidnight_IncludesMonthDay()
    {
        var a = new DateTime(2026, 12, 21, 23, 40, 0);
        var b = new DateTime(2026, 12, 22, 0, 5, 0);

        var r = NetworkHistory.FormatRangeLabels(a, b);

        Assert.Equal("12-21 23:40", r.From);
        Assert.Equal("12-22 00:05", r.To);
    }

    [Fact]
    public void FormatRangeLabels_CrossYear_IncludesMonthDay()
    {
        var a = new DateTime(2026, 12, 31, 23, 0, 0);
        var b = new DateTime(2027, 1, 1, 1, 30, 0);

        var r = NetworkHistory.FormatRangeLabels(a, b);

        Assert.Equal("12-31 23:00", r.From);
        Assert.Equal("01-01 01:30", r.To);
    }

    [Fact]
    public void FormatRangeLabels_Null_FallsBackToDashDash()
    {
        Assert.Equal(("--", "--"), NetworkHistory.FormatRangeLabels(null, null));

        var t = new DateTime(2026, 12, 22, 8, 0, 0);
        var r = NetworkHistory.FormatRangeLabels(t, null);
        Assert.Equal("08:00", r.From);
        Assert.Equal("--", r.To);

        var r2 = NetworkHistory.FormatRangeLabels(null, t);
        Assert.Equal("--", r2.From);
        Assert.Equal("08:00", r2.To);
    }
}
