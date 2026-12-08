using MemPilot.Helpers;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.44.0：网络记录器的环形缓冲与异常现场保留。
///
/// ## 这里最要紧的不是"文件写出来了"
/// 而是**异常文件里有没有断连前的那一分钟**。异常是事后判定的，
/// 如果没有环形缓冲，文件里只会剩下"断连之后"的数据——那恰恰是最没用的部分。
///
/// 另外要守住两套清理互不干扰：平时文件 <c>net-*.jsonl</c> 按日清理，
/// 异常文件 <c>netinc-*.jsonl</c> 单独清理。前缀若重叠，异常文件会因为
/// 文件名末尾不是日期而永远删不掉。
/// </summary>
[Collection("diag-global")]
public class NetworkHealthRecorderTests : IDisposable
{
    private readonly string _dir;

    public NetworkHealthRecorderTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-netrec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        Diag.Reset();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string HistoryDir => Path.Combine(_dir, "history");

    private static NetworkFrame F(int minute = 0, int second = 0, int tcpPorts = 100)
        => new()
        {
            T = new DateTime(2026, 12, 8, 12, minute, second),
            TcpPorts = tcpPorts,
            UdpPorts = 50,
            GwRttMs = 1,
            NetUp = true,
        };

    private static NetworkIncident Incident(params string[] codes) => new()
    {
        T = new DateTime(2026, 12, 8, 12, 0, 0),
        Codes = codes.ToList(),
        Summary = "测试异常",
    };

    private string[] DailyFiles() => Directory.GetFiles(HistoryDir, "net-*.jsonl");
    private string[] IncidentFiles() => Directory.GetFiles(HistoryDir, "netinc-*.jsonl");

    // ================= 平时数据 =================

    [Fact]
    public void NormalFrames_AppendToDailyFile()
    {
        var rec = new NetworkHealthRecorder(_dir);
        for (int i = 0; i < 3; i++) rec.Record(F(second: i), null);

        var files = DailyFiles();
        Assert.Single(files);
        Assert.Equal(3, File.ReadAllLines(files[0]).Length);
    }

    [Fact]
    public void NormalFrames_ProduceNoIncidentFile()
    {
        var rec = new NetworkHealthRecorder(_dir);
        for (int i = 0; i < 50; i++) rec.Record(F(second: i % 60), null);

        Assert.Empty(IncidentFiles());
    }

    // ================= 环形缓冲 + 异常窗口 =================

    [Fact]
    public void IncidentFile_ContainsPreIncidentRingBuffer()
    {
        var rec = new NetworkHealthRecorder(_dir);

        // 先攒满环形缓冲（60 帧），再触发异常
        for (int i = 0; i < NetworkHealthRecorder.RingCapacity; i++)
            rec.Record(F(second: i), null);

        rec.Record(F(second: 59), Incident("gw.loss"));

        var files = IncidentFiles();
        Assert.Single(files);
        var lines = File.ReadAllLines(files[0]);
        // 异常发生时文件里已有：60 帧缓冲（含当前帧）
        Assert.Equal(NetworkHealthRecorder.RingCapacity, lines.Length);
    }

    [Fact]
    public void RingBuffer_KeepsOnlyLastFrames()
    {
        var rec = new NetworkHealthRecorder(_dir);

        // 写 100 帧，但缓冲只留最后 60
        for (int i = 0; i < 100; i++) rec.Record(F(second: i % 60, tcpPorts: i), null);
        rec.Record(F(second: 0, tcpPorts: 999), Incident("nic.errors"));

        var lines = File.ReadAllLines(IncidentFiles()[0]);
        Assert.Equal(NetworkHealthRecorder.RingCapacity, lines.Length);
        // 最老的一帧（tcpPorts=0..39）早已被挤出，文件里最早的应该是 tcpPorts=40
        Assert.DoesNotContain(lines, l => l.Contains("\"TcpPorts\":0,"));
        Assert.Contains(lines, l => l.Contains("\"TcpPorts\":999"));
    }

    [Fact]
    public void IncidentFile_GrowsForPostIncidentFrames()
    {
        var rec = new NetworkHealthRecorder(_dir);
        rec.Record(F(second: 0), Incident("link.down"));

        for (int i = 1; i <= NetworkHealthRecorder.PostIncidentFrames; i++)
            rec.Record(F(second: i), null);

        var lines = File.ReadAllLines(IncidentFiles()[0]);
        // 1 帧现场 + 30 帧后窗
        Assert.Equal(1 + NetworkHealthRecorder.PostIncidentFrames, lines.Length);
    }

    [Fact]
    public void AfterWindow_StopsAppending()
    {
        var rec = new NetworkHealthRecorder(_dir);
        rec.Record(F(second: 0), Incident("link.down"));
        for (int i = 1; i <= NetworkHealthRecorder.PostIncidentFrames + 10; i++)
            rec.Record(F(second: i), null);

        Assert.Equal(1 + NetworkHealthRecorder.PostIncidentFrames,
            File.ReadAllLines(IncidentFiles()[0]).Length);
    }

    [Fact]
    public void SecondIncidentDuringCapture_ExtendsSameFile_NotANewOne()
    {
        var rec = new NetworkHealthRecorder(_dir);
        rec.Record(F(second: 0), Incident("link.down"));
        rec.Record(F(second: 5), Incident("gw.loss"));

        Assert.Single(IncidentFiles());
    }

    [Fact]
    public void IncidentDuringCapture_DoesNotRenewTheWindow()
    {
        // 真机实测（2026-12-08）发现的坑：旧实现每命中一次异常就把剩余帧数重置回 30。
        // 异常持续时窗口永远结束不了，而异常文件是整文件重写 → 文件越长重写越慢。
        // 现在窗口固定：异常持续期间也只写到上限。
        var rec = new NetworkHealthRecorder(_dir);

        // 先异常，然后一直异常
        for (int i = 0; i < 200; i++)
            rec.Record(F(second: i % 60), Incident("tcp.retrans"));

        var lines = File.ReadAllLines(IncidentFiles()[0]);
        Assert.True(lines.Length <= NetworkHealthRecorder.RingCapacity + NetworkHealthRecorder.PostIncidentFrames,
            $"异常文件不得超过固定上限，实际 {lines.Length} 行");
    }

    [Fact]
    public void LastIncidentSummary_IsExposed()
    {
        var rec = new NetworkHealthRecorder(_dir);
        rec.Record(F(second: 0), Incident("tcp.retrans"));

        Assert.Contains("测试异常", rec.LastIncidentSummary);
    }

    [Fact]
    public void LastFrame_IsExposed()
    {
        var rec = new NetworkHealthRecorder(_dir);
        rec.Record(F(tcpPorts: 777), null);

        Assert.NotNull(rec.LastFrame);
        Assert.Equal(777, rec.LastFrame!.TcpPorts);
    }

    // ================= 两套清理互不干扰 =================

    [Fact]
    public void IncidentFiles_UseSeparatePrefix_FromDailyPrune()
    {
        // 异常文件前缀必须不是 "net"，否则会被 DailyJsonl.Prune(dir,"net",...) 扫到，
        // 而它末尾不是日期 → 永远删不掉（垃圾文件无限累积）。
        var rec = new NetworkHealthRecorder(_dir);
        rec.Record(F(second: 0), Incident("link.down"));

        var incident = IncidentFiles();
        Assert.Single(incident);
        Assert.StartsWith("netinc-", Path.GetFileName(incident[0]));
        Assert.Empty(DailyFiles().Where(f => f == incident[0]));
    }

    [Fact]
    public void Retention_DeletesOldDailyFiles()
    {
        Directory.CreateDirectory(HistoryDir);
        var old = Path.Combine(HistoryDir, "net-20200101.jsonl");
        File.WriteAllText(old, "{}");

        _ = new NetworkHealthRecorder(_dir, retentionDays: 30);   // 构造时 Prune

        Assert.False(File.Exists(old), "超过保留期的平时文件必须被删除");
    }

    [Fact]
    public void Retention_DeletesOldIncidentFiles()
    {
        Directory.CreateDirectory(HistoryDir);
        var old = Path.Combine(HistoryDir, "netinc-20200101-120000.jsonl");
        File.WriteAllText(old, "{}");

        _ = new NetworkHealthRecorder(_dir, retentionDays: 30);

        Assert.False(File.Exists(old), "超过保留期的异常文件也必须被删除");
    }

    [Fact]
    public void Retention_KeepsRecentFiles()
    {
        var rec = new NetworkHealthRecorder(_dir, retentionDays: 30);
        rec.Record(F(), null);
        rec.Record(F(second: 1), Incident("link.down"));

        Assert.NotEmpty(DailyFiles());
        Assert.NotEmpty(IncidentFiles());
    }

    // ================= 健壮性 =================

    [Fact]
    public void NullFrame_DoesNotThrow()
    {
        var rec = new NetworkHealthRecorder(_dir);
        rec.Record(null!, null);
    }

    [Fact]
    public void RecentFrames_ReadsBackWhatWasWritten()
    {
        var rec = new NetworkHealthRecorder(_dir);
        var now = DateTime.Now;
        rec.Record(new NetworkFrame { T = now, TcpPorts = 321, GwRttMs = 7 }, null);

        var back = rec.RecentFrames(0).ToList();
        Assert.Contains(back, f => f.TcpPorts == 321 && f.GwRttMs == 7);
    }

    [Fact]
    public void RecentIncidentFiles_ListsNewestFirst()
    {
        var rec = new NetworkHealthRecorder(_dir);
        // 直接在 history 目录放两个不同时间的异常文件
        Directory.CreateDirectory(HistoryDir);
        File.WriteAllText(Path.Combine(HistoryDir, "netinc-20261201-100000.jsonl"), "{}");
        File.WriteAllText(Path.Combine(HistoryDir, "netinc-20261208-100000.jsonl"), "{}");

        var files = rec.RecentIncidentFiles();
        Assert.True(files.Count >= 2);
        Assert.StartsWith("netinc-20261208", Path.GetFileName(files[0]));
    }
}
