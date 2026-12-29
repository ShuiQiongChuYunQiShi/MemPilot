using System.Text.Json;
using MemPilot.App.Cli;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.102.0：`mempilot lease report`（只读账本+事件摘要、--days 过滤、--json、参数错误、不建目录）。
/// </summary>
public class LeaseReportCommandTests : IDisposable
{
    private readonly string _dir;

    public LeaseReportCommandTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "lease-report-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static LeaseEvidenceEntry LedgerEntry(string id, DateTime recordedUtc, string outcome = "released",
        string verdict = "verified", string policy = "soft", string project = "demo", string requester = "cli",
        bool service = false, double shortfall = 0, int suspended = 0, int restored = 0, int failed = 0)
        => new()
        {
            Id = id, Kind = "lease", Outcome = outcome, Verdict = verdict, Requester = requester,
            Project = project, Policy = policy, Priority = 50, Preemptible = true, Service = service,
            TargetAvailableGb = 8, AchievedAvailableGb = 8,
            ShortfallGb = shortfall, WaitedSeconds = 1.5, RenewCount = 0,
            RequestedUtc = recordedUtc.AddMinutes(-1), StartUtc = recordedUtc.AddMinutes(-1),
            EndUtc = recordedUtc, RecordedUtc = recordedUtc,
            Suspended = Enumerable.Range(1, suspended).Select(i => new LeaseSuspendedProcess { Pid = i, Name = "p" + i }).ToList(),
            Restore = new LeaseRestoreSummary { Total = suspended, Restored = restored, Failed = failed },
        };

    private static LeaseEventEntry Event(string type, DateTime timeUtc, string project = "demo",
        string entityId = "lease-1", bool? service = null)
        => new()
        {
            Type = type, TimeUtc = timeUtc, Project = project, Requester = "wharf",
            Entity = new LeaseEventEntity { Kind = type.StartsWith("shadow.") ? "shadow" : "lease", Id = entityId },
            Service = service,
        };

    [Fact]
    public void Run_MissingDir_ReportsZero_AndDoesNotCreateDir()
    {
        var missing = Path.Combine(_dir, "missing");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = LeaseReport.RunWithIO(new[] { "--data-dir", missing }, stdout, stderr);
        Assert.Equal(0, code);
        Assert.Equal("", stderr.ToString());
        Assert.False(Directory.Exists(missing));
        Assert.Contains("账本（终态）：0 条", stdout.ToString());
        Assert.Contains("事件：0 条", stdout.ToString());

        var jsonOut = new StringWriter();
        Assert.Equal(0, LeaseReport.RunWithIO(new[] { "--data-dir", missing, "--json" }, jsonOut, new StringWriter()));
        using var doc = JsonDocument.Parse(jsonOut.ToString());
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("ledger").GetProperty("total").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("events").GetProperty("total").GetInt32());
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void Run_SummarizesLedgerAndEvents_AndFiltersByDays()
    {
        var now = DateTime.UtcNow;
        var ledger = new LeaseLedgerStore(_dir);
        ledger.Append(LedgerEntry("a", now.AddHours(-2), requester: "wharf-run", project: "videoai",
            suspended: 2, restored: 2));
        ledger.Append(LedgerEntry("b", now.AddHours(-1), outcome: "expired", verdict: "shortfall", policy: "hard",
            project: "model-hub", requester: "service:im-bot", service: true, shortfall: 1.5, failed: 1));
        ledger.Append(LedgerEntry("old", now.AddDays(-10)));   // 超出默认 7 天，--days 30 才计入

        var events = new LeaseEventStore(_dir);
        events.Append(Event(LeaseEventTypes.Started, now.AddHours(-2), "videoai", "lease-a"));
        events.Append(Event(LeaseEventTypes.Renewed, now.AddHours(-1.5), "im-bot", "lease-b", service: true));
        events.Append(Event(LeaseEventTypes.ShadowRegistered, now.AddMinutes(-50), "videoai", "shadow-project-videoai"));
        events.Append(Event(LeaseEventTypes.ShadowRegistered, now.AddMinutes(-40), "lookout", "shadow-project-lookout"));
        events.Append(Event(LeaseEventTypes.ShadowCleared, now.AddMinutes(-30), "videoai", "shadow-project-videoai"));
        events.Append(Event(LeaseEventTypes.GuardAlert, now.AddMinutes(-20), "videoai", "lease-a"));

        var jsonOut = new StringWriter();
        var err = new StringWriter();
        Assert.Equal(0, LeaseReport.RunWithIO(new[] { "--data-dir", _dir, "--json" }, jsonOut, err));
        Assert.Equal("", err.ToString());
        using var doc = JsonDocument.Parse(jsonOut.ToString());
        var l = doc.RootElement.GetProperty("ledger");
        Assert.Equal(2, l.GetProperty("total").GetInt32());
        Assert.Equal(1, l.GetProperty("byOutcome").GetProperty("released").GetInt32());
        Assert.Equal(1, l.GetProperty("byOutcome").GetProperty("expired").GetInt32());
        Assert.Equal(1, l.GetProperty("byVerdict").GetProperty("shortfall").GetInt32());
        Assert.Equal(1, l.GetProperty("byPolicy").GetProperty("hard").GetInt32());
        Assert.Equal(1, l.GetProperty("serviceCount").GetInt32());
        Assert.Equal(1, l.GetProperty("shortfallCount").GetInt32());
        Assert.Equal(1.5, l.GetProperty("maxShortfallGb").GetDouble(), 3);
        Assert.Equal(2, l.GetProperty("suspended").GetInt32());
        Assert.Equal(2, l.GetProperty("restored").GetInt32());
        Assert.Equal(1, l.GetProperty("restoreFailed").GetInt32());
        Assert.Equal(2, l.GetProperty("byProject").EnumerateObject().Count());
        var e = doc.RootElement.GetProperty("events");
        Assert.Equal(6, e.GetProperty("total").GetInt32());
        Assert.Equal(1, e.GetProperty("leaseStarted").GetInt32());
        Assert.Equal(1, e.GetProperty("serviceRenews").GetInt32());
        Assert.Equal(2, e.GetProperty("shadowRegistered").GetInt32());
        Assert.Equal(1, e.GetProperty("shadowCleared").GetInt32());
        Assert.Equal(1, e.GetProperty("shadowOpen").GetInt32());   // lookout 仍登记
        Assert.Equal(1, e.GetProperty("guardAlerts").GetInt32());

        // --days 30 把 10 天前的旧账本也算进来
        var json30 = new StringWriter();
        Assert.Equal(0, LeaseReport.RunWithIO(new[] { "--data-dir", _dir, "--json", "--days", "30" }, json30, new StringWriter()));
        using var doc30 = JsonDocument.Parse(json30.ToString());
        Assert.Equal(3, doc30.RootElement.GetProperty("ledger").GetProperty("total").GetInt32());

        // 人类输出可读且包含关键行
        var text = new StringWriter();
        Assert.Equal(0, LeaseReport.RunWithIO(new[] { "--data-dir", _dir }, text, new StringWriter()));
        var s = text.ToString();
        Assert.Contains("lease report · 近 7 天", s);
        Assert.Contains("账本（终态）：2 条", s);
        Assert.Contains("expired 1", s);
        Assert.Contains("released 1", s);
        Assert.Contains("短缺: 1 条", s);
        Assert.Contains("影子: registered 2 · cleared 1 · 当前未清除 1", s);
        Assert.Contains("服务续期: 1", s);
    }

    [Fact]
    public void Run_BadArguments_Return2_AndHelpReturns0()
    {
        Assert.Equal(2, LeaseReport.RunWithIO(new[] { "--days", "0" }, new StringWriter(), new StringWriter()));
        Assert.Equal(2, LeaseReport.RunWithIO(new[] { "--days", "x" }, new StringWriter(), new StringWriter()));
        Assert.Equal(2, LeaseReport.RunWithIO(new[] { "--days" }, new StringWriter(), new StringWriter()));
        Assert.Equal(2, LeaseReport.RunWithIO(new[] { "--bogus" }, new StringWriter(), new StringWriter()));
        Assert.Equal(2, LeaseReport.RunWithIO(new[] { "--data-dir" }, new StringWriter(), new StringWriter()));
        var help = new StringWriter();
        Assert.Equal(0, LeaseReport.RunWithIO(new[] { "--help" }, help, new StringWriter()));
        Assert.Contains("usage: mempilot lease report", help.ToString());
    }
}
