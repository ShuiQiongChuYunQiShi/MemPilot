using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.20.0：自身开销分段耗时（枚举/分类/显存/UI）。
/// 背景：11-15 单次 tick 12.2s、11-21 8.8s，但 self-*.jsonl 只有总耗时，
/// 无法判断卡在枚举、签名验证、PDH 还是 UI marshal。
/// </summary>
public class SelfCostRecorderTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "self-cost-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void AverageOf_ComputesPerStage_AndHandlesEmpty()
    {
        var list = new List<RefreshTimings>
        {
            new(100, 50, 10, 5),
            new(300, 150, 30, 15),
            new(200, 100, 20, 10),
        };
        Assert.Equal(200, SelfCostRecorder.AverageOf(list, t => t.EnumMs));
        Assert.Equal(100, SelfCostRecorder.AverageOf(list, t => t.ClassifyMs));
        Assert.Equal(20, SelfCostRecorder.AverageOf(list, t => t.GpuMs));
        Assert.Equal(10, SelfCostRecorder.AverageOf(list, t => t.UiMs));
        Assert.Equal(0, SelfCostRecorder.AverageOf(new List<RefreshTimings>(), t => t.EnumMs));
    }

    [Fact]
    public void Flush_WritesStageAverages_AndClearsWindow()
    {
        var rec = new SelfCostRecorder(_dir);
        rec.RecordTick(1200, new RefreshTimings(800, 300, 80, 20, 30), 0);
        rec.RecordTick(1400, new RefreshTimings(1000, 300, 60, 40, 10), 0);

        var sample = rec.FlushForTests();

        Assert.NotNull(sample);
        Assert.Equal(2, sample!.N);
        Assert.Equal(900, sample.EnumMs);
        Assert.Equal(300, sample.ClassifyMs);
        Assert.Equal(70, sample.GpuMs);
        Assert.Equal(30, sample.UiMs);
        Assert.Equal(20, sample.LookupMs);   // v0.22.0：在线查询分段

        var next = rec.FlushForTests();   // 清窗后不应重复累计
        Assert.Equal(0, next!.N);
        Assert.Equal(0, next.EnumMs);
        Assert.Equal(0, next.UiMs);
        Assert.Equal(0, next.LookupMs);
    }

    [Fact]
    public void Latest_ExposesLastSample()
    {
        var rec = new SelfCostRecorder(_dir);
        Assert.Null(rec.Latest());
        rec.RecordTick(500, new RefreshTimings(300, 100, 50, 50), 0);
        var s = rec.FlushForTests();
        Assert.Same(s, rec.Latest());
    }

    [Fact]
    public void RecordTick_NullTimings_FallsBackToZero()
    {
        var rec = new SelfCostRecorder(_dir);
        rec.RecordTick(700, null!, 0);
        var sample = rec.FlushForTests();
        Assert.Equal(1, sample!.N);
        Assert.Equal(0, sample.EnumMs);
    }

    [Fact]
    public void Recent_ReadsLegacySamplesWithoutStageFields()
    {
        // 升级兼容：v0.19 的 self-*.jsonl 没有 EnumMs/ClassifyMs/GpuMs/UiMs 字段
        var history = Path.Combine(_dir, "history");
        Directory.CreateDirectory(history);
        File.WriteAllText(Path.Combine(history, $"self-{DateTime.Now:yyyyMMdd}.jsonl"),
            "{\"T\":\"2026-11-20T10:00:00Z\",\"N\":3,\"P50\":100,\"P95\":200,\"Max\":300,\"Rss\":80,\"Cpu\":1.5,\"Fails\":0}\n");

        var rec = new SelfCostRecorder(_dir);
        var s = rec.Recent(2).FirstOrDefault();

        Assert.NotNull(s);
        Assert.Equal(300, s!.Max);
        Assert.Equal(0, s.EnumMs);   // 缺字段 → 0，不抛异常
        Assert.Equal(0, s.UiMs);
    }

    // ---------------- v0.78.0（#10）：落盘、预加载、百分位、失败增量、心跳与清理 ----------------

    [Fact]
    public void Flush_WritesDailyFile_AndNewRecorderPreloadsLatestAndRecent()
    {
        var rec = new SelfCostRecorder(_dir);
        rec.RecordTick(100, RefreshTimings.Zero, 0);
        var s1 = rec.FlushForTests()!;
        Thread.Sleep(15);
        rec.RecordTick(200, RefreshTimings.Zero, 0);
        var s2 = rec.FlushForTests()!;

        var path = Path.Combine(_dir, "history", $"self-{DateTime.Now:yyyyMMdd}.jsonl");
        Assert.True(File.Exists(path));
        Assert.Equal(2, File.ReadAllLines(path).Length);
        Assert.True(s2.T > s1.T);

        var rec2 = new SelfCostRecorder(_dir);
        Assert.NotNull(rec2.Latest());
        Assert.Equal(s2.P50, rec2.Latest()!.P50);
        var recent = rec2.Recent(2);
        Assert.Equal(2, recent.Count);
        Assert.True(recent[0].T >= recent[1].T);   // 新 → 旧
    }

    [Fact]
    public void Flush_ComputesPercentiles_AndZeroSampleDefaults()
    {
        var empty = new SelfCostRecorder(Path.Combine(_dir, "empty"));
        var z = empty.FlushForTests()!;
        Assert.Equal(0, z.N);
        Assert.Equal(0, z.P50);
        Assert.Equal(0, z.P95);
        Assert.Equal(0, z.Max);

        var rec = new SelfCostRecorder(_dir);
        for (int i = 1; i <= 100; i++) rec.RecordTick(i, RefreshTimings.Zero, 0);
        var s = rec.FlushForTests()!;
        Assert.Equal(100, s.N);
        Assert.Equal(50, s.P50);
        Assert.Equal(95, s.P95);
        Assert.Equal(100, s.Max);
    }

    [Fact]
    public void Failures_AccumulatePositiveDeltaOnly_AndClearAfterFlush()
    {
        var rec = new SelfCostRecorder(_dir);
        rec.RecordTick(10, RefreshTimings.Zero, 3);
        Assert.Equal(3, rec.FlushForTests()!.Fails);

        rec.RecordTick(10, RefreshTimings.Zero, 3);   // 未增长 → 不计
        rec.RecordTick(10, RefreshTimings.Zero, 5);   // +2
        rec.RecordTick(10, RefreshTimings.Zero, 4);   // 回退 → 不产生负增量
        Assert.Equal(2, rec.FlushForTests()!.Fails);
        Assert.Equal(0, rec.FlushForTests()!.Fails);
    }

    [Fact]
    public void Heartbeat_SameMinute_DoesNotWriteDuplicateSample()
    {
        var rec = new SelfCostRecorder(_dir);
        rec.RecordTick(50, RefreshTimings.Zero, 0);
        var path = Path.Combine(_dir, "history", $"self-{DateTime.Now:yyyyMMdd}.jsonl");
        int Count() => File.Exists(path) ? File.ReadAllLines(path).Length : 0;

        int before = Count();
        rec.Heartbeat(0);
        int afterFirst = Count();
        for (int i = 0; i < 5; i++) rec.Heartbeat(0);
        int afterLoop = Count();

        // 仅当首次调用恰好跨分钟时会落一条；同一分钟内重复 Heartbeat 不再追加。
        if (afterFirst == before) Assert.Equal(before, afterLoop);
        else Assert.InRange(afterLoop - afterFirst, 0, 1);
    }

    [Fact]
    public void Constructor_PrunesOldSelfFiles_ByRetentionDays()
    {
        var history = Path.Combine(_dir, "history");
        Directory.CreateDirectory(history);
        var old = Path.Combine(history, "self-20200101.jsonl");
        var keep = Path.Combine(history, $"self-{DateTime.Now:yyyyMMdd}.jsonl");
        File.WriteAllText(old, "{}\n");
        File.WriteAllText(keep, "{}\n");

        _ = new SelfCostRecorder(_dir, retentionDays: 30);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(keep));
    }
}
