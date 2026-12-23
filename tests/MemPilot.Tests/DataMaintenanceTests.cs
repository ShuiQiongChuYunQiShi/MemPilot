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

    // ---------- v0.88.0（R23-09）：按文件名日期清理 + 当天保护 + 不可读 ----------

    [Fact]
    public void CleanHistory_UsesFileNameDate_NotMtime()
    {
        // 旧实现按 mtime：一个 45 天前的文件如果最近被写过（复制/时钟回拨）就删不掉；
        // 新实现只看文件名里的 yyyyMMdd。
        var oldButRecentlyWritten = Touch(@"history\samples-20261101.jsonl", 100, Now);   // mtime=今天，但文件名 11-01
        var recentButOldMtime = Touch(@"history\samples-20261222.jsonl", 50, Now.AddDays(-100));

        var r = DataMaintenance.CleanHistory(_dir, keepDays: 30, nowUtc: Now);

        Assert.Equal(1, r.DeletedFiles);
        Assert.Equal(100, r.FreedBytes);
        Assert.False(File.Exists(oldButRecentlyWritten));
        Assert.True(File.Exists(recentButOldMtime));
    }

    [Fact]
    public void CleanHistory_ProtectsTodayAndKeepsUnrecognizedNames()
    {
        var today = Touch(@"history\samples-20261223.jsonl", 10, Now.AddDays(-100));
        var exactCutoff = Touch(@"history\samples-20261123.jsonl", 10, Now.AddDays(-100));   // Now-30 天：保留（>= cutoff）
        var justOld = Touch(@"history\samples-20261122.jsonl", 10, Now.AddDays(-100));      // Now-31 天：删
        var weird = Touch(@"history\notes.jsonl", 10, Now.AddDays(-100));                    // 非日期命名：保留
        var config = Touch("config.json", 10, Now.AddDays(-100));

        var r = DataMaintenance.CleanHistory(_dir, keepDays: 30, nowUtc: Now);

        Assert.Equal(1, r.DeletedFiles);
        Assert.False(File.Exists(justOld));
        Assert.True(File.Exists(today));
        Assert.True(File.Exists(exactCutoff));
        Assert.True(File.Exists(weird));
        Assert.True(File.Exists(config));
    }

    [Fact]
    public void MeasureUsage_ReportsUnreadable()
    {
        var ok = DataMaintenance.MeasureUsage(_dir);
        Assert.False(ok.Unreadable);
        Assert.Equal(0, ok.TotalBytes);

        // 不存在的目录不算不可读；指向普通文件/空路径 = 不可读（无法枚举），旧实现会静默当 0。
        Assert.False(DataMaintenance.MeasureUsage(Path.Combine(_dir, "nope")).Unreadable);
        var fileAsDir = Path.Combine(_dir, "not-a-dir");
        File.WriteAllText(fileAsDir, "x");
        var bad = DataMaintenance.MeasureUsage(fileAsDir);
        Assert.True(bad.Unreadable);
        Assert.Equal(0, bad.TotalBytes);
        Assert.True(DataMaintenance.MeasureUsage("").Unreadable);

        var okDir = Path.Combine(_dir, "ok-dir");
        Directory.CreateDirectory(Path.Combine(okDir, "history"));
        File.WriteAllBytes(Path.Combine(okDir, "history", "samples-20261223.jsonl"), new byte[10]);
        File.WriteAllBytes(Path.Combine(okDir, "config.json"), new byte[5]);
        var u = DataMaintenance.MeasureUsage(okDir);
        Assert.False(u.Unreadable);
        Assert.Equal(15, u.TotalBytes);
        Assert.Equal(10, u.HistoryBytes);
    }

    [Fact]
    public void CleanHistory_DeleteFailure_CountedAsFailed()
    {
        // 只读文件在 Windows 上 File.Delete 仍可删。用一个被打开的只读句柄持有文件
        // （FileShare.None）让删除失败；放进 history/ 并命名成日期文件。
        Directory.CreateDirectory(Path.Combine(_dir, "history"));
        var blocked = Path.Combine(_dir, "history", "samples-20260101.jsonl");
        File.WriteAllBytes(blocked, new byte[10]);
        using (var hold = new FileStream(blocked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var r = DataMaintenance.CleanHistory(_dir, keepDays: 30, nowUtc: Now);
            Assert.Equal(0, r.DeletedFiles);
            Assert.Equal(1, r.FailedFiles);
            Assert.True(File.Exists(blocked));
        }
    }
}
