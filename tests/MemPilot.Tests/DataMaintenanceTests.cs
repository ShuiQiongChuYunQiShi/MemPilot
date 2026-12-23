using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.86.0（R-21）：数据目录统计与只清 history 的安全边界。</summary>
public class DataMaintenanceTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "data-maint-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);

    public DataMaintenanceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Touch(string relative, int bytes, DateTime writtenUtc)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, writtenUtc);
        return path;
    }

    [Fact]
    public void CleanHistory_DeletesOnlyOldHistoryFiles_KeepsLedgersAndRecent()
    {
        var old = Touch(@"history\samples-20261101.jsonl", 100, Now.AddDays(-40));
        var recent = Touch(@"history\samples-20261222.jsonl", 50, Now.AddDays(-1));
        var config = Touch("config.json", 10, Now.AddDays(-100));
        var suspended = Touch("suspended.json", 10, Now.AddDays(-100));
        var decisions = Touch("decisions.json", 10, Now.AddDays(-100));
        var archive = Touch(@"archive\decisions-20261101.jsonl", 10, Now.AddDays(-100));
        var nested = Touch(@"history\sub\old.jsonl", 10, Now.AddDays(-100));

        var r = DataMaintenance.CleanHistory(_dir, keepDays: 30, nowUtc: Now);

        Assert.Equal(1, r.DeletedFiles);
        Assert.Equal(100, r.FreedBytes);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(config));
        Assert.True(File.Exists(suspended));
        Assert.True(File.Exists(decisions));
        Assert.True(File.Exists(archive));
        Assert.True(File.Exists(nested));   // 不递归：子目录不碰
    }

    [Fact]
    public void Measure_CountsAllFiles_AndHistoryOnly()
    {
        Touch(@"history\a.jsonl", 100, Now);
        Touch(@"history\b.jsonl", 20, Now);
        Touch("config.json", 5, Now);
        Touch(@"archive\c.jsonl", 7, Now);

        Assert.Equal(132, DataMaintenance.Measure(_dir));
        Assert.Equal(120, DataMaintenance.MeasureHistory(_dir));
    }

    [Fact]
    public void MissingDirectory_IsZero_AndCleanIsNoop()
    {
        var missing = Path.Combine(_dir, "nope");
        Assert.Equal(0, DataMaintenance.Measure(missing));
        Assert.Equal(0, DataMaintenance.MeasureHistory(missing));
        var r = DataMaintenance.CleanHistory(missing, 30, Now);
        Assert.Equal(0, r.DeletedFiles);
    }

    [Fact]
    public void Human_FormatsUnits()
    {
        Assert.Equal("0 B", DataMaintenance.Human(0));
        Assert.Equal("512 B", DataMaintenance.Human(512));
        Assert.Equal("1.5 KB", DataMaintenance.Human(1536));
        Assert.Equal("2.0 MB", DataMaintenance.Human(2 * 1024 * 1024));
    }
}
