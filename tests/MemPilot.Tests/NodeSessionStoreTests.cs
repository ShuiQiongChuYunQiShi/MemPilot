using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;
using MemPilot.Node.Recording;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.79.0：Linux node 的会话存储、清理与 daemon 采样纯逻辑。</summary>
public class NodeSessionStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-store-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Today = new(2026, 12, 22, 13, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static SessionRecord Rec(string id, string project, DateTime start, int exit = 0, long? peak = 1000)
        => new()
        {
            Id = id, Project = project, Label = "smoke", Argv = new[] { "/bin/true" },
            Unit = "mempilot-" + id + ".scope", StartUtc = start, EndUtc = start.AddSeconds(1),
            DurationMs = 1000, ExitCode = exit, MemoryMaxBytes = 134217728,
            PeakMemoryBytes = peak, AvgMemoryBytes = peak, PeakPids = 2, CpuUsageUsec = 5000, SampleCount = 3
        };

    [Fact]
    public void ResolveDataDir_EnvOverride_Xdg_AndHomeFallback()
    {
        var envPath = Path.Combine(_dir, "env-data");
        Assert.Equal(Path.GetFullPath(envPath), NodePaths.ResolveDataDir(envOverride: envPath, xdgDataHome: "/xdg", homeDir: "/home/u"));

        var xdg = Path.Combine(_dir, "xdg");
        Assert.Equal(Path.Combine(xdg, "mempilot"), NodePaths.ResolveDataDir(envOverride: "", xdgDataHome: xdg, homeDir: "/home/u"));

        Assert.Equal(Path.Combine("/home/u", ".local", "share", "mempilot"),
            NodePaths.ResolveDataDir(envOverride: "", xdgDataHome: "relative/xdg", homeDir: "/home/u"));
    }

    [Fact]
    public void ReadRecentSnapshots_CrossesLocalMidnight()
    {
        // v0.86.0：00:30 查最近 1 小时必须包括昨天 23:30 之后写入的样本（旧实现只读当天文件）。
        var store = new SessionStore(_dir);
        var localNow = new DateTime(2026, 12, 23, 0, 30, 0, DateTimeKind.Local);
        var path = SessionStore.ScopeHistoryPathFor(_dir, localNow.Date.AddDays(-1));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var t = localNow.ToUniversalTime().AddMinutes(-20);
        File.WriteAllText(path,
            NodeJson.Serialize(new SliceSnapshot { T = t, SliceMemoryCurrentBytes = 42 }) + "\n");

        var got = store.ReadRecentSnapshots(hours: 1, limit: 10, localNow: localNow);

        Assert.Contains(got, s => s.SliceMemoryCurrentBytes == 42);
    }

    [Fact]
    public void AppendSession_WritesDailyJsonl_WithCamelCaseAndRoundTrips()
    {
        var store = new SessionStore(_dir);
        var rec = Rec("abc", "demo", Today);
        store.AppendSession(rec, Today);
        store.AppendSession(Rec("def", "demo2", Today.AddMinutes(1)), Today);

        var path = Path.Combine(_dir, "sessions-20261222.jsonl");
        Assert.True(File.Exists(path));
        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"schemaVersion\":1", lines[0]);
        Assert.Contains("\"project\":\"demo\"", lines[0]);
        Assert.Contains("\"peakMemoryBytes\":1000", lines[0]);

        var loaded = store.ReadSessions(days: 1, limit: 50, localToday: Today);
        Assert.Equal(new[] { "def", "abc" }, loaded.Select(s => s.Id).ToArray());
        Assert.Equal("demo", loaded[1].Project);
        Assert.Equal(1000, loaded[1].PeakMemoryBytes);
    }

    [Fact]
    public void ReadSessions_ReadsRecentDays_SkipsBadLines_AndRespectsLimit()
    {
        var store = new SessionStore(_dir);
        Directory.CreateDirectory(_dir);
        store.AppendSession(Rec("d0", "p", Today), Today);
        store.AppendSession(Rec("d1", "p", Today.AddDays(-1)), Today.AddDays(-1));
        store.AppendSession(Rec("d5", "p", Today.AddDays(-5)), Today.AddDays(-5));
        store.AppendSession(Rec("d9", "p", Today.AddDays(-9)), Today.AddDays(-9));
        File.AppendAllText(Path.Combine(_dir, "sessions-20261222.jsonl"), "\n{bad json\nnull\n");

        var twoDays = store.ReadSessions(days: 2, limit: 50, localToday: Today);
        Assert.Equal(new[] { "d0", "d1" }, twoDays.Select(s => s.Id).ToArray());

        var limited = store.ReadSessions(days: 10, limit: 1, localToday: Today);
        Assert.Single(limited);
        Assert.Equal("d0", limited[0].Id);

        Assert.Empty(new SessionStore(Path.Combine(_dir, "missing")).ReadSessions(7, 50, Today));
    }

    [Fact]
    public void PruneSessions_AndScopeHistory_DeleteStrictlyOlderThanCutoff()
    {
        var store = new SessionStore(_dir);
        Directory.CreateDirectory(store.HistoryDir);
        foreach (var day in new[] { 0, 29, 30, 31 })
        {
            File.WriteAllText(SessionStore.SessionPathFor(_dir, Today.AddDays(-day)), "{}\n");
            File.WriteAllText(SessionStore.ScopeHistoryPathFor(_dir, Today.AddDays(-day)), "{}\n");
        }
        File.WriteAllText(Path.Combine(_dir, "other-20200101.jsonl"), "{}\n");
        File.WriteAllText(Path.Combine(store.HistoryDir, "other-20200101.jsonl"), "{}\n");

        Assert.Equal(1, store.PruneSessions(30, Today));
        Assert.False(File.Exists(SessionStore.SessionPathFor(_dir, Today.AddDays(-31))));
        Assert.True(File.Exists(SessionStore.SessionPathFor(_dir, Today.AddDays(-30))));
        Assert.True(File.Exists(SessionStore.SessionPathFor(_dir, Today)));
        Assert.True(File.Exists(Path.Combine(_dir, "other-20200101.jsonl")));

        Assert.Equal(1, store.PruneScopeHistory(30, Today));
        Assert.False(File.Exists(SessionStore.ScopeHistoryPathFor(_dir, Today.AddDays(-31))));
        Assert.True(File.Exists(SessionStore.ScopeHistoryPathFor(_dir, Today)));
        Assert.True(File.Exists(Path.Combine(store.HistoryDir, "other-20200101.jsonl")));

        Assert.Equal(0, new SessionStore(Path.Combine(_dir, "missing")).PruneSessions(30, Today));
    }

    [Fact]
    public void DaemonRunner_SampleOnce_WritesScopeHistory_AndMissingSliceReturnsNull()
    {
        var root = Path.Combine(_dir, "cgroup");
        const string manager = "/user.slice/user-1000.slice/user@1000.service";
        var slice = Path.Combine(root, "user.slice", "user-1000.slice", "user@1000.service", "mempilot.slice");
        var scope = Path.Combine(slice, "mempilot-x.scope");
        Directory.CreateDirectory(scope);
        File.WriteAllText(Path.Combine(slice, "memory.current"), "5000");
        File.WriteAllText(Path.Combine(slice, "memory.peak"), "9000");
        File.WriteAllText(Path.Combine(scope, "memory.current"), "4000");
        File.WriteAllText(Path.Combine(scope, "memory.peak"), "8000");
        File.WriteAllText(Path.Combine(scope, "pids.current"), "2");
        File.WriteAllText(Path.Combine(scope, "cpu.stat"), "usage_usec 777\n");

        var store = new SessionStore(Path.Combine(_dir, "data"));
        var cg = new CgroupV2(root, manager);
        var snap = DaemonRunner.SampleOnce(cg, store, Today, Today);

        Assert.NotNull(snap);
        Assert.Equal(5000, snap!.SliceMemoryCurrentBytes);
        Assert.Equal(9000, snap.SliceMemoryPeakBytes);
        var s = Assert.Single(snap.Scopes);
        Assert.Equal("mempilot-x.scope", s.Unit);
        Assert.Equal(4000, s.MemoryCurrentBytes);
        Assert.Equal(777, s.CpuUsageUsec);

        var path = Path.Combine(store.HistoryDir, "scopes-20261222.jsonl");
        Assert.True(File.Exists(path));
        var line = File.ReadAllLines(path).Single();
        var parsed = NodeJson.TryDeserialize<SliceSnapshot>(line);
        Assert.NotNull(parsed);
        Assert.Equal(1, parsed!.SchemaVersion);
        Assert.Single(parsed.Scopes);

        var emptyStore = new SessionStore(Path.Combine(_dir, "data2"));
        var cgMissing = new CgroupV2(root, "/user.slice/missing.service");
        Assert.Null(DaemonRunner.SampleOnce(cgMissing, emptyStore, Today, Today));
        Assert.False(Directory.Exists(emptyStore.DataDir));
    }

    [Fact]
    public void SessionAggregator_ObservesPeaksAverageAndNulls()
    {
        var agg = new SessionAggregator();
        agg.Observe(null);
        Assert.Equal(0, agg.SampleCount);
        Assert.Null(agg.PeakMemoryBytes);
        Assert.Null(agg.AvgMemoryBytes);
        Assert.Null(agg.PeakPids);
        Assert.Null(agg.CpuUsageUsec);

        agg.Observe(new ScopeStats { MemoryCurrentBytes = 100, PidsCurrent = 2, CpuUsageUsec = 100 });
        agg.Observe(new ScopeStats { MemoryCurrentBytes = 300, MemoryPeakBytes = 500, PidsCurrent = 5, PidsPeak = 6, CpuUsageUsec = 250 });
        agg.Observe(new ScopeStats { MemoryCurrentBytes = null, MemoryPeakBytes = null });

        Assert.Equal(3, agg.SampleCount);
        Assert.Equal(500, agg.PeakMemoryBytes);
        Assert.Equal(200, agg.AvgMemoryBytes);   // (100+300)/2；无 current 的样本不计入均值
        Assert.Equal(6, agg.PeakPids);
        Assert.Equal(250, agg.CpuUsageUsec);
    }
}
