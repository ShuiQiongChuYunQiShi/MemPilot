using System.Text;
using System.Text.Json;
using MemPilot.App.Cli;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.93.0：`mempilot lease export`（只读账本 JSON/CSV 导出、stdout/文件、limit、错误码）
/// 与 `lease run` 的验证链辅助（verdict 结果行、恢复 outcome 分类、旧服务端回退）。
/// </summary>
public class LeaseExportCommandTests : IDisposable
{
    private readonly string _dir;

    public LeaseExportCommandTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-export-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static LeaseEvidenceEntry Entry(string id, DateTime recordedUtc, string outcome = "released",
        string verdict = "verified", string kind = "lease") => new()
        {
            Id = id, Kind = kind, Outcome = outcome, Verdict = verdict, Requester = "job-" + id,
            Project = "demo", Policy = "soft", Priority = 50, Preemptible = true,
            TargetAvailableGb = 8, AchievedAvailableGb = 8,
            RequestedUtc = recordedUtc.AddMinutes(-1), StartUtc = recordedUtc.AddMinutes(-1),
            EndUtc = recordedUtc, RecordedUtc = recordedUtc,
            Restore = new LeaseRestoreSummary()
        };

    [Fact]
    public void Run_NoOutFile_WritesJsonToStdout()
    {
        var t = DateTime.UtcNow.AddMinutes(-5);
        var store = new LeaseLedgerStore(_dir);
        store.Append(Entry("a", t));
        store.Append(Entry("b", t.AddMinutes(1), verdict: "shortfall"));

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = LeaseExport.RunWithIO(new[] { "--data-dir", _dir }, stdout, stderr);

        Assert.Equal(0, code);
        Assert.Equal("", stderr.ToString());
        using var doc = JsonDocument.Parse(stdout.ToString());
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal("a", doc.RootElement.GetProperty("entries")[0].GetProperty("id").GetString());
        Assert.Equal("b", doc.RootElement.GetProperty("entries")[1].GetProperty("id").GetString());
    }

    [Fact]
    public void Run_CsvToFile_WritesBomAndHonorsLimit()
    {
        var t = DateTime.UtcNow.AddMinutes(-10);
        var store = new LeaseLedgerStore(_dir);
        store.Append(Entry("old", t));
        store.Append(Entry("new", t.AddMinutes(1)));

        var outPath = Path.Combine(_dir, "exports", "ledger.csv");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = LeaseExport.RunWithIO(new[] { "--data-dir", _dir, "--out", outPath, "--format", "csv", "--limit", "1" },
            stdout, stderr);

        Assert.Equal(0, code);
        Assert.Contains("exported 2 lease ledger entries", stdout.ToString());
        Assert.True(File.Exists(outPath));
        var bytes = File.ReadAllBytes(outPath);
        Assert.Equal(0xEF, bytes[0]);               // UTF-8 BOM
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Contains("id,kind,outcome,verdict,requester", text);
        Assert.Contains("new", text);
        Assert.DoesNotContain(",old,", text);
    }

    [Fact]
    public void Run_MissingDataDir_ExportsEmpty_AndBadArgsReturn2()
    {
        var missing = Path.Combine(_dir, "missing");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Assert.Equal(0, LeaseExport.RunWithIO(new[] { "--data-dir", missing }, stdout, stderr));
        Assert.Equal(0, (int)JsonDocument.Parse(stdout.ToString()).RootElement.GetProperty("total").GetInt32());
        Assert.False(Directory.Exists(missing));   // 只读：不创建数据目录

        Assert.Equal(2, LeaseExport.RunWithIO(new[] { "--format", "xml" }, new StringWriter(), new StringWriter()));
        Assert.Equal(2, LeaseExport.RunWithIO(new[] { "--limit", "0" }, new StringWriter(), new StringWriter()));
        Assert.Equal(2, LeaseExport.RunWithIO(new[] { "--bogus" }, new StringWriter(), new StringWriter()));
        Assert.Equal(0, LeaseExport.RunWithIO(new[] { "--help" }, new StringWriter(), new StringWriter()));
    }

    // ---- lease run 验证链辅助（v0.93.0） ----

    [Fact]
    public void FormatResultLine_IncludesVerdict_AndKeepsLegacyFields()
    {
        var line = LeaseRun.FormatResultLine(0, "ok", "ok", "shortfall");
        Assert.StartsWith("[mempilot] result: ", line);
        using var doc = JsonDocument.Parse(line["[mempilot] result: ".Length..]);
        Assert.Equal(0, doc.RootElement.GetProperty("childExit").GetInt32());
        Assert.Equal("ok", doc.RootElement.GetProperty("leaseRelease").GetString());
        Assert.Equal("ok", doc.RootElement.GetProperty("restore").GetString());
        Assert.Equal("shortfall", doc.RootElement.GetProperty("verdict").GetString());

        // 旧 3 参数调用仍可用（verdict 为空串）
        var legacy = LeaseRun.FormatResultLine(0, "ok", "ok");
        using var doc2 = JsonDocument.Parse(legacy["[mempilot] result: ".Length..]);
        Assert.Equal("", doc2.RootElement.GetProperty("verdict").GetString());
    }

    [Fact]
    public void ReadRestoreOutcomes_TreatsExitedAsNeutral_AndFailedAsIncomplete()
    {
        var exitedOnly = """
            {"suspended":[{"pid":1,"outcome":"restored","restored":true},{"pid":2,"outcome":"exited","restored":false}]}
            """;
        var (r, e, f, t) = LeaseRun.ReadRestoreOutcomes(exitedOnly);
        Assert.Equal(1, r);
        Assert.Equal(1, e);
        Assert.Equal(0, f);
        Assert.Equal(2, t);

        var withFailed = """
            {"suspended":[{"pid":1,"outcome":"failed","restored":false},{"pid":2,"outcome":"pending"}]}
            """;
        var (r2, e2, f2, t2) = LeaseRun.ReadRestoreOutcomes(withFailed);
        Assert.Equal(0, r2);
        Assert.Equal(0, e2);
        Assert.Equal(2, f2);
        Assert.Equal(2, t2);

        // 旧服务端只有 restored 布尔
        var legacy = """{"suspended":[{"pid":1,"restored":true},{"pid":2,"restored":false}]}""";
        var (r3, e3, f3, t3) = LeaseRun.ReadRestoreOutcomes(legacy);
        Assert.Equal(1, r3);
        Assert.Equal(0, e3);
        Assert.Equal(1, f3);
        Assert.Equal(2, t3);

        Assert.Equal((0, 0, 0, 0), LeaseRun.ReadRestoreOutcomes("not json"));
        Assert.Equal((0, 0, 0, 0), LeaseRun.ReadRestoreOutcomes("""{"suspended":[]}"""));
    }

    [Fact]
    public void ReadVerdict_AndComputeVerdictFrom_OldServerFallback()
    {
        Assert.Equal("verified", LeaseRun.ReadVerdict("""{"id":"x","verdict":"verified"}"""));
        Assert.Null(LeaseRun.ReadVerdict("""{"id":"x"}"""));
        Assert.Null(LeaseRun.ReadVerdict("nope"));

        Assert.Equal("observed_only", LeaseRun.ComputeVerdictFrom(
            """{"shortfallGb":3,"relief":{"action":"observe-only"}}""", "ok"));
        Assert.Equal("restore_incomplete", LeaseRun.ComputeVerdictFrom(
            """{"shortfallGb":3,"relief":{"action":"full"}}""", "incomplete"));
        Assert.Equal("shortfall", LeaseRun.ComputeVerdictFrom(
            """{"shortfallGb":3,"relief":{"action":"full"}}""", "ok"));
        Assert.Equal("verified", LeaseRun.ComputeVerdictFrom(
            """{"shortfallGb":0,"relief":{"action":"full"}}""", "ok"));
        Assert.Null(LeaseRun.ComputeVerdictFrom("bad json", "ok"));
        Assert.Null(LeaseRun.ComputeVerdictFrom(null, "ok"));
    }

    [Fact]
    public void Explain_RecognizesBudgetAndPlanErrors()
    {
        var budget = LeaseHttp.Explain(new LeaseHttp.Result(409,
            """{"error":"lease_budget_exceeded","scopes":[]}"""), 52717, _dir);
        Assert.Contains("budget", budget.ToLowerInvariant());

        var notFound = LeaseHttp.Explain(new LeaseHttp.Result(400,
            """{"error":"plan_not_found"}"""), 52717, _dir);
        Assert.Contains("plan", notFound.ToLowerInvariant());
        var mismatch = LeaseHttp.Explain(new LeaseHttp.Result(400,
            """{"error":"plan_mismatch"}"""), 52717, _dir);
        Assert.Contains("mismatch", mismatch.ToLowerInvariant());
    }
}
