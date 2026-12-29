using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.73.0 项目占用历史：5 分钟采样节流、重启恢复节流、只记运行中项目、null 语义、
/// 窗口读取/排序、坏行跳过、保留期清理与隐私（不落进程名/路径）。
/// </summary>
public class ProjectHistoryTests
{
    private static string NewDir()
    {
        var dir = Path.Combine(TestTmp.Dir, "proj-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static DateTime RecentUtc()
    {
        // 固定落在本地当天 12:00（t0 与 t0+10min 不跨本地日）。
        // 旧实现用 UtcNow-10min：本地午夜前后 10 分钟内，t0 与 t0+10min 会落到两个本地日，
        // 单文件断言必红（2026-12-30 00:01 实测；与产品行为无关，纯测试夹具时间边界）。
        return DateTime.Now.Date.AddHours(12).ToUniversalTime();
    }

    private static ExternalProjectObservation O(string id, bool running = true, long? wsMb = 100,
        string level = "ok", long? gpuMb = null, double? cpu = 1.5, int procs = 2,
        List<ExternalProjectProcess>? processes = null) => new()
    {
        Id = id,
        Name = "name-" + id,
        Root = @"D:\secret-root\" + id,
        Running = running,
        ProcessCount = running ? procs : 0,
        WorkingSetBytes = running && wsMb is { } w ? w * 1024L * 1024 : null,
        GpuBytes = gpuMb is { } g ? g * 1024L * 1024 : null,
        CpuPercent = cpu,
        Rating = new ProjectRating(Enum.Parse<ProjectRatingLevel>(level, ignoreCase: true), null, null),
        Processes = processes ?? new List<ExternalProjectProcess>()
    };

    private static string SingleHistoryFile(string dir)
    {
        var files = Directory.GetFiles(Path.Combine(dir, "history"), "projects-*.jsonl");
        return Assert.Single(files);
    }

    [Fact]
    public void RecordIfDue_ThrottlesToFiveMinutes_AndWritesJsonl()
    {
        var dir = NewDir();
        try
        {
            var t0 = RecentUtc();
            var rec = new ProjectHistoryRecorder(dir, retentionDays: 30);

            var first = rec.RecordIfDue(new[] { O("zhishiku") }, t0);
            Assert.NotNull(first);
            Assert.Single(first!.Items);
            Assert.Equal("zhishiku", first.Items[0].P);
            Assert.Equal("ok", first.Items[0].R);
            Assert.Equal(100L * 1024 * 1024, first.Items[0].W);
            Assert.Equal(2, first.Items[0].N);
            Assert.Equal(t0, first.T);

            // 4 分钟：未到点，不写
            Assert.Null(rec.RecordIfDue(new[] { O("zhishiku") }, t0.AddMinutes(4)));
            // 5 分钟：到点写第二条
            var second = rec.RecordIfDue(new[] { O("zhishiku") }, t0.AddMinutes(5));
            Assert.NotNull(second);

            var lines = File.ReadAllLines(SingleHistoryFile(dir));
            Assert.Equal(2, lines.Length);
            Assert.Contains("\"P\":\"zhishiku\"", lines[0]);
            Assert.Contains("\"R\":\"ok\"", lines[0]);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void RecordIfDue_RestartRestoresThrottle()
    {
        var dir = NewDir();
        try
        {
            var t0 = RecentUtc();
            var rec1 = new ProjectHistoryRecorder(dir, retentionDays: 30);
            Assert.NotNull(rec1.RecordIfDue(new[] { O("a") }, t0));

            // 模拟重启：新实例从最新文件恢复上次采样时间 → 1 分钟后仍不写，6 分钟后写。
            var rec2 = new ProjectHistoryRecorder(dir, retentionDays: 30);
            Assert.Null(rec2.RecordIfDue(new[] { O("a") }, t0.AddMinutes(1)));
            Assert.NotNull(rec2.RecordIfDue(new[] { O("a") }, t0.AddMinutes(6)));
            Assert.Equal(2, File.ReadAllLines(SingleHistoryFile(dir)).Length);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void RecordIfDue_OnlyRunningItems_AndNullSemantics()
    {
        var dir = NewDir();
        try
        {
            var t0 = RecentUtc();
            var rec = new ProjectHistoryRecorder(dir, retentionDays: 30);
            var running = O("zhishiku", wsMb: 100, gpuMb: null, cpu: null, procs: 3);
            var idle = O("videoai", running: false, wsMb: null, cpu: null, procs: 0);

            var sample = rec.RecordIfDue(new[] { running, idle }, t0);
            Assert.NotNull(sample);
            var item = Assert.Single(sample!.Items);
            Assert.Equal("zhishiku", item.P);
            Assert.Equal(100L * 1024 * 1024, item.W);
            Assert.Null(item.G);
            Assert.Null(item.C);
            Assert.Equal(3, item.N);

            var line = Assert.Single(File.ReadAllLines(SingleHistoryFile(dir)));
            Assert.DoesNotContain("videoai", line);
            Assert.Contains("\"G\":null", line);
            Assert.Contains("\"C\":null", line);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void RecordIfDue_NoRunningProjects_WritesEmptySample()
    {
        var dir = NewDir();
        try
        {
            var t0 = RecentUtc();
            var rec = new ProjectHistoryRecorder(dir, retentionDays: 30);
            var sample = rec.RecordIfDue(new[] { O("videoai", running: false) }, t0);
            Assert.NotNull(sample);
            Assert.Empty(sample!.Items);
            Assert.Single(File.ReadAllLines(SingleHistoryFile(dir)));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void ReadWindow_FiltersByTime_SortsAscending_SkipsBadLines()
    {
        var dir = NewDir();
        try
        {
            var t0 = RecentUtc();
            var rec = new ProjectHistoryRecorder(dir, retentionDays: 30);
            rec.RecordIfDue(new[] { O("a") }, t0);
            rec.RecordIfDue(new[] { O("b") }, t0.AddMinutes(5));
            rec.RecordIfDue(new[] { O("c") }, t0.AddMinutes(10));

            // 追加坏行与空对象行：读取应跳过，不影响其余样本
            var file = SingleHistoryFile(dir);
            File.AppendAllText(file, "{not-json" + Environment.NewLine);
            File.AppendAllText(file, "{}" + Environment.NewLine);

            var samples = rec.ReadWindow(TimeSpan.FromMinutes(6), nowUtc: t0.AddMinutes(10));
            Assert.Equal(2, samples.Count);
            Assert.Equal("b", samples[0].Items[0].P);
            Assert.Equal("c", samples[1].Items[0].P);
            Assert.True(samples[0].T < samples[1].T);

            // 24h 窗口包含全部三条有效样本
            var all = rec.ReadWindow(TimeSpan.FromHours(24), nowUtc: t0.AddMinutes(10));
            Assert.Equal(new[] { "a", "b", "c" }, all.Select(s => s.Items[0].P).ToArray());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Prune_RemovesFilesOlderThanRetention()
    {
        var dir = NewDir();
        try
        {
            var history = Path.Combine(dir, "history");
            Directory.CreateDirectory(history);
            var oldFile = Path.Combine(history, "projects-20200101.jsonl");
            File.WriteAllText(oldFile, "{}" + Environment.NewLine);

            _ = new ProjectHistoryRecorder(dir, retentionDays: 30);

            Assert.False(File.Exists(oldFile));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Json_DoesNotContainProcessNamesOrPaths()
    {
        var dir = NewDir();
        try
        {
            var t0 = RecentUtc();
            var rec = new ProjectHistoryRecorder(dir, retentionDays: 30);
            var obs = O("zhishiku", processes: new List<ExternalProjectProcess>
            {
                new() { Pid = 4321, Name = "very-secret-process-name", Basis = "path",
                    WorkingSetBytes = 10, PrivateBytes = 5 }
            });
            rec.RecordIfDue(new[] { obs }, t0);

            var text = File.ReadAllText(SingleHistoryFile(dir));
            Assert.DoesNotContain("very-secret-process-name", text);
            Assert.DoesNotContain("secret-root", text);
            Assert.DoesNotContain("4321", text);
            Assert.DoesNotContain("name-zhishiku", text);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
