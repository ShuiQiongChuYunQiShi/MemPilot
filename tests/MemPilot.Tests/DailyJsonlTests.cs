using MemPilot.Helpers;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.78.0（#10）：按天滚动 JSONL 存储（DailyJsonl）的独立测试。
/// 覆盖 PathFor / Append / ReadRecent / Prune 的边界与容错。
/// </summary>
public class DailyJsonlTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "dailyjsonl-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static DateTime Today => DateTime.Now.Date;

    private sealed class Row
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    [Fact]
    public void PathFor_UsesPrefixAndLocalDate()
    {
        var p = DailyJsonl.PathFor(_dir, "net", new DateTime(2026, 12, 22));
        Assert.Equal(Path.Combine(_dir, "net-20261222.jsonl"), p);
    }

    [Fact]
    public void Append_CreatesDirectory_AppendsLines_AndSerializesGenerically()
    {
        var path = DailyJsonl.PathFor(Path.Combine(_dir, "nested", "history"), "x", Today);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));

        DailyJsonl.Append(path, "raw-line");
        DailyJsonl.Append(path, new Row { Id = 7, Name = "abc" });

        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.Equal("raw-line", lines[0]);
        Assert.Contains("\"Id\":7", lines[1]);
        Assert.Contains("\"Name\":\"abc\"", lines[1]);
    }

    [Fact]
    public void ReadRecent_ReadsAcrossDays_SkipsBadLines_AndMissingDirIsEmpty()
    {
        Directory.CreateDirectory(_dir);
        var todayPath = DailyJsonl.PathFor(_dir, "net", Today);
        var yesterdayPath = DailyJsonl.PathFor(_dir, "net", Today.AddDays(-1));
        var oldPath = DailyJsonl.PathFor(_dir, "net", Today.AddDays(-5));

        File.WriteAllLines(todayPath, new[]
        {
            "{\"Id\":1,\"Name\":\"today\"}",
            "",
            "{not json",
            "null",
            "{\"Id\":2,\"Name\":\"today2\"}",
            "   ",
        });
        File.WriteAllLines(yesterdayPath, new[] { "{\"Id\":3,\"Name\":\"yesterday\"}" });
        File.WriteAllLines(oldPath, new[] { "{\"Id\":4,\"Name\":\"too-old\"}" });

        var rows = DailyJsonl.ReadRecent<Row>(_dir, "net", 1).ToList();

        Assert.Equal(new[] { 1, 2, 3 }, rows.Select(r => r.Id).ToArray());
        Assert.Empty(DailyJsonl.ReadRecent<Row>(Path.Combine(_dir, "missing"), "net", 2));
    }

    [Fact]
    public void Prune_DeletesOnlyStrictlyOlderThanCutoff()
    {
        Directory.CreateDirectory(_dir);
        // retentionDays=2 → cutoff = today-2；严格早于 cutoff 的删除，cutoff 与今天保留。
        var dayOld3 = DailyJsonl.PathFor(_dir, "self", Today.AddDays(-3));
        var dayOld2 = DailyJsonl.PathFor(_dir, "self", Today.AddDays(-2));
        var dayToday = DailyJsonl.PathFor(_dir, "self", Today);
        var otherPrefix = DailyJsonl.PathFor(_dir, "net", Today.AddDays(-9));
        var invalidName = Path.Combine(_dir, "self-notadate.jsonl");
        foreach (var f in new[] { dayOld3, dayOld2, dayToday, otherPrefix, invalidName })
            File.WriteAllText(f, "{}\n");

        int removed = DailyJsonl.Prune(_dir, "self", 2);

        Assert.Equal(1, removed);
        Assert.False(File.Exists(dayOld3));
        Assert.True(File.Exists(dayOld2));
        Assert.True(File.Exists(dayToday));
        Assert.True(File.Exists(otherPrefix));
        Assert.True(File.Exists(invalidName));
    }

    [Fact]
    public void Prune_MissingDir_ReturnsZero()
    {
        Assert.Equal(0, DailyJsonl.Prune(Path.Combine(_dir, "missing"), "self", 30));
    }
}
