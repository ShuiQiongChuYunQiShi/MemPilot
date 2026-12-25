using System.Text.Json;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.93.0：租约账本持久化（lease-ledger.jsonl）——按需创建、追加/查询/上限/保留期/坏行容忍/JSON/CSV 导出。
/// </summary>
public class LeaseLedgerTests : IDisposable
{
    private readonly string _dir;

    public LeaseLedgerTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-ledger-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static LeaseEvidenceEntry Entry(string id, DateTime? recordedUtc = null, string verdict = "verified",
        string outcome = "released", string kind = "lease", string requester = "job")
    {
        var rec = recordedUtc ?? DateTime.UtcNow;
        return new LeaseEvidenceEntry
        {
            Id = id, Kind = kind, Outcome = outcome, Verdict = verdict, Requester = requester,
            Project = "demo", Policy = "soft", Priority = 50, Preemptible = true,
            TargetAvailableGb = 8, AchievedAvailableGb = 8, ShortfallGb = 0,
            RequestedUtc = rec.AddMinutes(-1),
            StartUtc = rec.AddMinutes(-1),
            EndUtc = rec,
            RecordedUtc = rec,
            Restore = new LeaseRestoreSummary()
        };
    }

    [Fact]
    public void Constructor_IsReadOnly_DoesNotCreateDirectoryOrFile()
    {
        var store = new LeaseLedgerStore(_dir);
        Assert.False(Directory.Exists(_dir));
        Assert.False(File.Exists(store.FilePath));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Append_CreatesFile_AndQueryReturnsNewestFirstByDefault()
    {
        var store = new LeaseLedgerStore(_dir);
        var t0 = DateTime.UtcNow.AddMinutes(-3);
        store.Append(Entry("a", t0));
        store.Append(Entry("b", t0.AddMinutes(1)));
        store.Append(Entry("c", t0.AddMinutes(2)));

        Assert.True(File.Exists(store.FilePath));
        Assert.Equal(3, store.Count);
        var newest = store.Query();
        Assert.Equal(new[] { "c", "b", "a" }, newest.Select(e => e.Id).ToArray());
        var oldest = store.Query(2, newestFirst: false);
        Assert.Equal(new[] { "a", "b" }, oldest.Select(e => e.Id).ToArray());
        Assert.Equal("b", store.Find("b")!.Id);
        Assert.Null(store.Find("ghost"));
    }

    [Fact]
    public void Append_EnforcesMaxEntries_AndKeepsNewest()
    {
        var store = new LeaseLedgerStore(_dir);
        var t0 = DateTime.UtcNow.AddMinutes(-2000);
        for (int i = 0; i < LeaseLedgerStore.MaxEntries + 5; i++)
            store.Append(Entry("e" + i.ToString("D4"), t0.AddSeconds(i)));

        Assert.Equal(LeaseLedgerStore.MaxEntries, store.Count);
        Assert.Null(store.Find("e0000"));
        Assert.Null(store.Find("e0004"));
        Assert.NotNull(store.Find("e0005"));
        Assert.NotNull(store.Find("e1004"));
        var lines = File.ReadAllLines(store.FilePath).Where(l => l.Trim().Length > 0).Count();
        Assert.Equal(LeaseLedgerStore.MaxEntries, lines);
    }

    [Fact]
    public void Retention_DropsEntriesOlderThan30Days_OnAppendAndLoad()
    {
        var now = DateTime.UtcNow;
        var store = new LeaseLedgerStore(_dir);
        store.Append(Entry("old", now.AddDays(-31)));
        Assert.Equal(0, store.Count);                      // 过期条目直接忽略

        // 手工构造含过期行 + 新行的文件：构造时只在内存修剪，不写盘；下次 Append 重写文件
        Directory.CreateDirectory(_dir);
        var oldLine = JsonSerializer.Serialize(Entry("old-file", now.AddDays(-40)));
        var newLine = JsonSerializer.Serialize(Entry("new-file", now.AddMinutes(-1)));
        File.WriteAllLines(store.FilePath, new[] { oldLine, newLine });

        var loaded = new LeaseLedgerStore(_dir);
        Assert.Equal(1, loaded.Count);
        Assert.NotNull(loaded.Find("new-file"));
        Assert.Null(loaded.Find("old-file"));
        // 构造只读：文件里旧行暂时还在
        Assert.Equal(2, File.ReadAllLines(loaded.FilePath).Length);

        loaded.Append(Entry("fresh", now));
        Assert.Equal(2, loaded.Count);
        Assert.Equal(2, File.ReadAllLines(loaded.FilePath).Where(l => l.Trim().Length > 0).Count());
        Assert.DoesNotContain("old-file", File.ReadAllText(loaded.FilePath));
    }

    [Fact]
    public void CorruptLines_AreTolerated_AndCleanedOnNextAppend()
    {
        Directory.CreateDirectory(_dir);
        var store = new LeaseLedgerStore(_dir);
        var t = DateTime.UtcNow;
        var good1 = JsonSerializer.Serialize(Entry("one", t.AddMinutes(-2)));
        var good2 = JsonSerializer.Serialize(Entry("two", t.AddMinutes(-1)));
        File.WriteAllLines(store.FilePath, new[] { good1, "{not-json", "", good2 });

        var loaded = new LeaseLedgerStore(_dir);
        Assert.Equal(2, loaded.Count);
        loaded.Append(Entry("three", t));

        Assert.Equal(3, loaded.Count);
        var lines = File.ReadAllLines(loaded.FilePath).Where(l => l.Trim().Length > 0).ToList();
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => Assert.NotNull(JsonSerializer.Deserialize<LeaseEvidenceEntry>(l,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })));
    }

    [Fact]
    public void ExportJson_HasEnvelope_AndChronologicalEntries()
    {
        var store = new LeaseLedgerStore(_dir);
        var t = DateTime.UtcNow.AddMinutes(-10);
        store.Append(Entry("first", t));
        store.Append(Entry("second", t.AddMinutes(1), verdict: "shortfall"));
        var json = store.ExportJson();

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(2, root.GetProperty("total").GetInt32());
        var entries = root.GetProperty("entries");
        Assert.Equal("first", entries[0].GetProperty("id").GetString());
        Assert.Equal("second", entries[1].GetProperty("id").GetString());
        Assert.Equal("shortfall", entries[1].GetProperty("verdict").GetString());
        // limit 取最新 N 条（仍按时间升序）
        using var limited = JsonDocument.Parse(store.ExportJson(limit: 1));
        Assert.Equal(1, limited.RootElement.GetProperty("total").GetInt32());
        Assert.Equal("second", limited.RootElement.GetProperty("entries")[0].GetProperty("id").GetString());
    }

    [Fact]
    public void ExportCsv_HasStableHeader_AndEscapesQuotesCommasNewlines()
    {
        var store = new LeaseLedgerStore(_dir);
        var e = Entry("csv-1", DateTime.UtcNow, requester: "a,b\"c", outcome: "released");
        e.Project = "line\nbreak";
        e.Plan = new LeasePlanLink { PlanId = "p1", Status = "matched", Feasible = true };
        e.Budget = new LeaseBudgetEvaluation
        {
            Scopes = new List<LeaseBudgetScopeUsage> { new() { Kind = "project", Target = "demo", BudgetMb = 8192 } }
        };
        e.Relief = new LeaseReliefResult(2, 8, "d", Trimmed: 3, Action: "full", TrimFreedBytes: 2 * 1048576,
            Suspended: 1, SuspendCandidates: 2);
        e.Restore = new LeaseRestoreSummary { Total = 1, Restored = 1, Verdict = "ok" };
        e.EndReason = "released";
        store.Append(e);

        var csv = store.ExportCsv();
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("id,kind,outcome,verdict,requester,project,policy,priority,preemptible", lines[0]);
        Assert.Contains("\"a,b\"\"c\"", lines[1]);
        Assert.Contains("\"line\nbreak\"", lines[1]);
        Assert.Contains(",p1,matched,project:demo=8192MB,false,full,,3,2,1,1,0,0,ok,released,", lines[1]);
    }

    [Fact]
    public void Append_WriteFailure_IsFailSoft()
    {
        Directory.CreateDirectory(_dir);
        var store = new LeaseLedgerStore(_dir);
        // 让目标路径是一个目录：写入必然失败，但 Append 不得抛出，内存计数保留。
        Directory.CreateDirectory(store.FilePath);
        var ex = Record.Exception(() => store.Append(Entry("mem-only", DateTime.UtcNow)));
        Assert.Null(ex);
        Assert.Equal(1, store.Count);
        Assert.Equal("mem-only", store.Query(1)[0].Id);
    }
}
