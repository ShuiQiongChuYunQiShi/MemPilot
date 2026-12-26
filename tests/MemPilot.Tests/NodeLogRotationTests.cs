using MemPilot.Node.Config;
using MemPilot.Node.Helpers;
using MemPilot.Node.Logging;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.95.0：运行日志与 JSONL 的大小轮转、读取合并与保留期清理。</summary>
public class NodeLogRotationTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-log-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Today = new(2026, 12, 22, 13, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static SessionRecord Rec(string id, DateTime start)
        => new()
        {
            Id = id, Project = "p", Argv = new[] { "/bin/true" }, Unit = "mempilot-" + id + ".scope",
            StartUtc = start, EndUtc = start.AddSeconds(1), DurationMs = 1000, ExitCode = 0, SampleCount = 1
        };

    [Fact]
    public void FileRotation_ShiftsAndDeletesOldest()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "x.jsonl");
        File.WriteAllText(path, "base");
        FileRotation.RotateNow(path, 2);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(path + ".1"));
        Assert.Equal("base", File.ReadAllText(path + ".1"));

        File.WriteAllText(path, "second");
        FileRotation.RotateNow(path, 2);
        Assert.Equal("second", File.ReadAllText(path + ".1"));
        Assert.Equal("base", File.ReadAllText(path + ".2"));

        File.WriteAllText(path, "third");
        FileRotation.RotateNow(path, 2);
        Assert.Equal("third", File.ReadAllText(path + ".1"));
        Assert.Equal("second", File.ReadAllText(path + ".2"));
        Assert.False(File.Exists(path + ".3"));   // 最旧一份被删除
    }

    [Fact]
    public void RotateIfNeeded_OnlyRotatesWhenOverLimit()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "y.jsonl");
        File.WriteAllText(path, "12345");
        Assert.False(FileRotation.RotateIfNeeded(path, 4, new JsonlRotation(10, 2)));
        Assert.False(File.Exists(path + ".1"));
        Assert.True(FileRotation.RotateIfNeeded(path, 6, new JsonlRotation(10, 2)));
        Assert.True(File.Exists(path + ".1"));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void SessionStore_Append_RotatesBySize_AndReadMergesRotatedFiles()
    {
        var rotation = new JsonlRotation(600, 2);
        var store = new SessionStore(_dir, rotation);
        for (int i = 0; i < 8; i++)
            store.AppendSession(Rec("s" + i, Today.AddMinutes(i)), Today);

        var path = SessionStore.SessionPathFor(_dir, Today);
        Assert.True(File.Exists(path + ".1"));
        Assert.True(File.Exists(path + ".2"));
        Assert.False(File.Exists(path + ".3"));

        var loaded = store.ReadSessions(days: 1, limit: 100, localToday: Today);
        // 至少最新几条可读，且全部来自轮转/当前文件的合并（按开始时间降序）
        Assert.NotEmpty(loaded);
        Assert.Equal("s7", loaded[0].Id);
        Assert.True(loaded.Count >= 2);
        Assert.Equal(loaded.Select(s => s.StartUtc).OrderByDescending(t => t).ToArray(),
            loaded.Select(s => s.StartUtc).ToArray());
    }

    [Fact]
    public void PolicyHistory_ReadMergesRotatedFiles_InOrder()
    {
        var store = new SessionStore(_dir);
        Directory.CreateDirectory(store.HistoryDir);
        var path = SessionStore.PolicyHistoryPathFor(_dir, Today);
        var first = new PolicyEvent { T = Today.AddMinutes(-10), Action = "freeze", Unit = "u1.scope", Result = "ok" };
        var second = new PolicyEvent { T = Today.AddMinutes(-5), Action = "unfreeze", Unit = "u1.scope", Result = "ok" };
        var third = new PolicyEvent { T = Today, Action = "freeze", Unit = "u2.scope", Result = "ok" };
        File.WriteAllText(path + ".1", NodeJson.Serialize(first) + "\n");
        File.WriteAllText(path, NodeJson.Serialize(second) + "\n" + NodeJson.Serialize(third) + "\n");

        var events = store.ReadPolicyEvents(1, Today);
        Assert.Equal(new[] { "freeze", "unfreeze", "freeze" }, events.Select(e => e.Action).ToArray());
        Assert.Equal(new[] { "u1.scope", "u1.scope", "u2.scope" }, events.Select(e => e.Unit).ToArray());

        var all = store.ReadAllPolicyEvents();
        Assert.Equal(3, all.Count);
    }

    [Fact]
    public void PruneDaily_DeletesRotatedFilesOfOldDays_AndKeepsCurrentOnes()
    {
        var store = new SessionStore(_dir);
        Directory.CreateDirectory(_dir);
        var oldPath = SessionStore.SessionPathFor(_dir, Today.AddDays(-40));
        File.WriteAllText(oldPath, "{}\n");
        File.WriteAllText(oldPath + ".1", "{}\n");
        File.WriteAllText(oldPath + ".2", "{}\n");
        var keep = SessionStore.SessionPathFor(_dir, Today);
        File.WriteAllText(keep, "{}\n");
        File.WriteAllText(keep + ".1", "{}\n");

        Assert.Equal(3, store.PruneSessions(30, Today));
        Assert.False(File.Exists(oldPath));
        Assert.False(File.Exists(oldPath + ".1"));
        Assert.False(File.Exists(oldPath + ".2"));
        Assert.True(File.Exists(keep));
        Assert.True(File.Exists(keep + ".1"));
    }

    [Fact]
    public void NodeLog_WritesTimestampedLines_AndRotatesBySize()
    {
        Directory.CreateDirectory(_dir);
        var path = NodeLog.LogPathFor(_dir, "mempilotd");
        Assert.Equal(Path.Combine(_dir, "logs", "mempilotd.log"), path);
        var log = new NodeLog(path, FileRotation.MinBytes, 2);
        log.Info("hello");
        var content = File.ReadAllText(path);
        Assert.Contains("[info] hello", content);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z ", content);

        log.Warn("w");
        log.Error("e");
        var big = new string('x', 1024);
        for (int i = 0; i < 40; i++) log.Info("line " + i + " " + big);

        Assert.True(File.Exists(path + ".1"));
        Assert.True(File.Exists(path + ".2"));
        Assert.False(File.Exists(path + ".3"));
        Assert.True(new FileInfo(path).Length <= FileRotation.MinBytes + 1100);
    }

    [Fact]
    public void NodeLog_ReadTail_MergesRotations_OldToNew_AndCapsLines()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "logs", "web.log");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".2", "l1\nl2\n");
        File.WriteAllText(path + ".1", "l3\nl4\n");
        File.WriteAllText(path, "l5\nl6\n");

        var tail = NodeLog.ReadTail(path, 3);
        Assert.Equal(new[] { "l4", "l5", "l6" }, tail.ToArray());
        Assert.Equal(6, NodeLog.ReadTail(path, 100).Count);
        Assert.Empty(NodeLog.ReadTail(Path.Combine(_dir, "missing.log"), 10));
    }

    [Fact]
    public void NodeLog_WriteFailure_IsFailSoft()
    {
        // 数据目录路径是普通文件 → 日志目录无法创建；TryAppend 返回 false 而不是抛异常。
        var blocker = Path.Combine(_dir, "blocker");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(blocker, "x");
        var path = Path.Combine(blocker, "logs", "x.log");
        Assert.False(NodeLog.TryAppend(path, "line", FileRotation.DefaultLogMaxBytes, 3));
        var log = new NodeLog(path);
        log.Info("no throw");
    }

    [Fact]
    public void NodeConfig_ToJsonlRotation_UsedByStore()
    {
        var cfg = NodeConfigFile.Defaults();
        cfg.Retention.MaxJsonlBytes = 400;
        cfg.Retention.MaxJsonlFiles = 1;
        var store = new SessionStore(_dir, NodeConfigFile.ToJsonlRotation(cfg));
        for (int i = 0; i < 6; i++) store.AppendSession(Rec("n" + i, Today.AddMinutes(i)), Today);
        var path = SessionStore.SessionPathFor(_dir, Today);
        Assert.True(File.Exists(path + ".1"));
        Assert.False(File.Exists(path + ".2"));
    }
}
