using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.38.0：证据语料收集。
///
/// 目的很具体：要让"阈值 60/25 是先验值"这句话在未来某天变成"经标定"，
/// 就必须从现在开始积累**带标签**的样本。本文件验证收集机制本身正确：
/// 落盘格式、标签语义、统计口径、以及"样本不够时说不够"。
/// </summary>
public class EvidenceCorpusStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly EvidenceCorpusStore _store;

    public EvidenceCorpusStoreTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "corpus-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = new EvidenceCorpusStore(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo P(string name = "target")
        => new()
        {
            Pid = 9000,
            Name = name,
            ExecutablePath = @"C:\Program Files\Foo\bar.exe",
        };

    private static JunkEvidenceResult RedResult(int score = 75)
        => new(
            score,
            AxisVerdict.Fail,
            new[]
            {
                new JunkSignal("V-TEST", "identity", EvidenceTier.B, 40, "测试规则"),
                new JunkSignal("BH-TEST", "behavior", EvidenceTier.A, 35, "测试行为"),
            },
            new[]
            {
                new JunkAxis("identity", AxisVerdict.Fail, true, "2 条身份信号"),
                new JunkAxis("behavior", AxisVerdict.Fail, true, "2 条行为信号"),
            },
            "测试判红");

    [Fact]
    public void Record_WritesJsonlWithSignalSnapshot()
    {
        _store.Record(P("foo_update"), RedResult(), CorpusLabel.AutoRedUnconfirmed);

        var all = _store.ReadAll();
        Assert.Single(all);
        var e = all[0];
        Assert.Equal("foo_update", e.ProcessName);
        Assert.Equal("Fail", e.Grade);
        Assert.Equal(75, e.Score);
        Assert.Contains("V-TEST", e.SignalIds);
        Assert.Contains("BH-TEST", e.SignalIds);
        Assert.Equal(2, e.Signals.Count);
        Assert.Equal("identity", e.Signals[0].Axis);
        Assert.Equal("B", e.Signals[0].Tier);
    }

    [Fact]
    public void Record_AppendsRatherThanOverwrites()
    {
        _store.Record(P("a"), RedResult(), CorpusLabel.AutoRedUnconfirmed);
        _store.Record(P("b"), RedResult(), CorpusLabel.AutoRedUnconfirmed);
        _store.Record(P("c"), RedResult(), CorpusLabel.AutoRedUnconfirmed);

        Assert.Equal(3, _store.ReadAll().Count);
    }

    [Fact]
    public void Record_IsAppendOnly_HistoryNotRewritten()
    {
        // 语料是历史事实：规则改了也不能回去改写旧记录，
        // 否则"旧语料配旧规则"这个标定前提就没了。
        _store.Record(P("old"), RedResult(75), CorpusLabel.AutoRedUnconfirmed);
        var first = _store.ReadAll()[0];

        _store.Record(P("new"), RedResult(90), CorpusLabel.AutoRedUnconfirmed);
        var again = _store.ReadAll()[0];

        Assert.Equal(first.TimestampUtc, again.TimestampUtc);
        Assert.Equal(first.Score, again.Score);
    }

    // ---------------- 统计口径 ----------------

    [Fact]
    public void Stats_CountsByLabel()
    {
        _store.Record(P("a"), RedResult(), CorpusLabel.UserRejected);
        _store.Record(P("b"), RedResult(), CorpusLabel.UserRejected);
        _store.Record(P("c"), RedResult(), CorpusLabel.UserDisposed);
        _store.Record(P("d"), RedResult(), CorpusLabel.AutoRedUnconfirmed);

        var s = _store.Stats();
        Assert.Equal(4, s.Total);
        Assert.Equal(2, s.UserRejected);
        Assert.Equal(1, s.UserDisposed);
        Assert.Equal(1, s.AutoRedUnconfirmed);
        Assert.Equal(3, s.Labeled);   // 已复核 = 纠正 + 处置
    }

    [Fact]
    public void Stats_EmptyCorpus_SaysSo()
    {
        var s = _store.Stats();
        Assert.Equal(0, s.Total);
        Assert.Contains("为空", s.Describe());
    }

    [Fact]
    public void Stats_SmallSample_DoesNotClaimOnePercent()
    {
        // 核心纪律：样本不够时 Describe 必须明说"不足以宣称"，
        // 不能含蓄地省略——这正是旧 README 写"零误报"的翻版风险。
        for (int i = 0; i < 5; i++)
            _store.Record(P("p" + i), RedResult(), CorpusLabel.AutoRedUnconfirmed);

        var s = _store.Stats();
        Assert.False(s.SupportsOnePercentClaim);
        Assert.Contains("不足以支撑", s.Describe());
    }

    [Fact]
    public void Stats_WithoutLabeledSamples_CannotSupportClaim()
    {
        // 全是"未复核"候补 → 一条可用样本都没有
        for (int i = 0; i < 500; i++)
            _store.Record(P("p" + i), RedResult(), CorpusLabel.AutoRedUnconfirmed);

        var s = _store.Stats();
        Assert.Equal(0, s.Labeled);
        Assert.False(s.SupportsOnePercentClaim);
    }

    // ---------------- 健壮性 ----------------

    [Fact]
    public void ReadAll_SkipsCorruptLines()
    {
        _store.Record(P("good"), RedResult(), CorpusLabel.AutoRedUnconfirmed);
        File.AppendAllText(_store.Path, "{ this is not json\n");
        _store.Record(P("good2"), RedResult(), CorpusLabel.AutoRedUnconfirmed);

        var all = _store.ReadAll();
        Assert.Equal(2, all.Count);   // 坏行被跳过，好行不受影响
    }

    [Fact]
    public void Record_DoesNotThrow_OnUnwritableDirectory()
    {
        // 语料是辅助数据：写不进去也不能影响识别主流程。
        var bad = new EvidenceCorpusStore(Path.Combine(_dir, "nonexistent", "deep", "path"));
        var ex = Record.Exception(() => bad.Record(P(), RedResult(), CorpusLabel.AutoRedUnconfirmed));
        Assert.Null(ex);
    }

    [Fact]
    public void Record_DistinctSignalIds_AreDeduplicated()
    {
        var result = new JunkEvidenceResult(
            70, AxisVerdict.Fail,
            new[]
            {
                new JunkSignal("V-DUP", "identity", EvidenceTier.B, 40, "规则一"),
                new JunkSignal("V-DUP", "identity", EvidenceTier.B, 40, "规则二"),   // 同 ID
            },
            new[] { new JunkAxis("identity", AxisVerdict.Fail, true, "重复信号") },
            "重复信号测试");

        _store.Record(P(), result, CorpusLabel.AutoRedUnconfirmed);
        var e = _store.ReadAll()[0];

        Assert.Single(e.SignalIds);           // 去重后只剩一条
        Assert.Equal(2, e.Signals.Count);     // 但原始快照保留两条（便于复盘为何重复计数）
    }
}
