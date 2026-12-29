using System.Globalization;
using System.IO;
using System.Text.Json;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot lease report [--days N] [--json] [--data-dir &lt;dir&gt;]`（v0.102.0）：
/// 只读本机租约账本（`lease-ledger.jsonl`）与事件流（`lease-events.jsonl`），输出自用周报摘要
/// （终态证据 / 事件 / 影子 / 短缺 / 恢复 / 项目分布）。不创建数据目录或任何文件。
/// 退出码：0 成功，1 读取失败，2 参数错误。
/// </summary>
internal static class LeaseReport
{
    public const int DefaultDays = 7;
    public const int MaxDays = 3650;

    private static readonly JsonSerializerOptions JsonOut = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static int Run(string[] args) => RunWithIO(args, Console.Out, Console.Error);

    internal static int RunWithIO(string[] args, TextWriter stdout, TextWriter stderr, DateTime? nowUtc = null)
    {
        int days = DefaultDays;
        bool json = false;
        string? dataDirArg = null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "lease":
                case "report":
                    break;
                case "--days":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out var d) || d < 1 || d > MaxDays)
                        return Usage(stderr, $"--days needs an integer in 1..{MaxDays}");
                    days = d;
                    break;
                case "--json":
                    json = true;
                    break;
                case "--data-dir":
                    if (i + 1 >= args.Length) return Usage(stderr, "--data-dir needs a path");
                    dataDirArg = args[++i];
                    break;
                case "--help" or "-h" or "/?":
                    PrintUsage(stdout);
                    return 0;
                default:
                    return Usage(stderr, $"unknown option: {a}");
            }
        }

        try
        {
            var dir = dataDirArg ?? MemPilotPaths.ResolveDataDirReadOnly();
            var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
            var since = now.AddDays(-days);

            var ledger = new LeaseLedgerStore(dir).Query(LeaseLedgerStore.MaxEntries, newestFirst: false);
            var rows = ledger.Where(e => e != null && InRange(e, since, now)).ToList();

            var events = new LeaseEventStore(dir).QueryRecent(LeaseEventStore.MaxEntries)
                .Where(e => e != null && e.TimeUtc >= since && e.TimeUtc <= now).ToList();

            var summary = Build(dir, days, since, now, rows, events);
            if (json)
                stdout.WriteLine(JsonSerializer.Serialize(summary, JsonOut));
            else
                Render(summary, stdout);
            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine("lease report failed: " + ex.Message);
            return 1;
        }
    }

    private static bool InRange(LeaseEvidenceEntry e, DateTime since, DateTime now)
    {
        var t = e.RecordedUtc != default ? e.RecordedUtc : (e.EndUtc ?? e.RequestedUtc);
        if (t == default) return false;
        t = t.ToUniversalTime();
        return t >= since && t <= now;
    }

    private static LeaseReportSummary Build(string dataDir, int days, DateTime since, DateTime now,
        List<LeaseEvidenceEntry> rows, List<LeaseEventEntry> events)
    {
        var ledger = new LeaseLedgerSummary
        {
            Total = rows.Count,
            ByOutcome = Tally(rows.Select(e => e.Outcome)),
            ByVerdict = Tally(rows.Select(e => e.Verdict)),
            ByPolicy = Tally(rows.Select(e => e.Policy)),
            ByProject = Tally(rows.Select(e => e.Project)),
            ByRequester = Tally(rows.Select(e => e.Requester)),
            ServiceCount = rows.Count(e => e.Service),
            CpuCount = rows.Count(e => e.CpuPercent.HasValue),
            GpuCount = rows.Count(e => e.GpuVramMb.HasValue),
            BudgetExceeded = rows.Count(e => e.Budget?.Exceeded == true),
            ShortfallCount = rows.Count(e => e.ShortfallGb > LeaseVerification.ShortfallToleranceGb),
            MaxShortfallGb = rows.Count == 0 ? 0 : rows.Max(e => e.ShortfallGb),
            TotalShortfallGb = rows.Sum(e => e.ShortfallGb),
            AvgWaitedSeconds = rows.Count == 0 ? 0 : rows.Average(e => e.WaitedSeconds),
            MaxWaitedSeconds = rows.Count == 0 ? 0 : rows.Max(e => e.WaitedSeconds),
            RenewCount = rows.Sum(e => e.RenewCount),
            Suspended = rows.Sum(e => e.Suspended?.Count ?? 0),
            Restored = rows.Sum(e => e.Restore?.Restored ?? 0),
            Exited = rows.Sum(e => e.Restore?.Exited ?? 0),
            RestoreFailed = rows.Sum(e => e.Restore?.Failed ?? 0),
            RestorePending = rows.Sum(e => e.Restore?.Pending ?? 0),
        };

        var ev = new LeaseEventSummary
        {
            Total = events.Count,
            ByType = Tally(events.Select(e => e.Type)),
            ByProject = Tally(events.Select(e => e.Project)),
            LeaseStarted = events.Count(e => e.Type == LeaseEventTypes.Started),
            LeaseReleased = events.Count(e => e.Type == LeaseEventTypes.Released),
            LeaseRenewed = events.Count(e => e.Type == LeaseEventTypes.Renewed),
            ServiceRenews = events.Count(e => e.Type == LeaseEventTypes.Renewed && e.Service == true),
            GuardAlerts = events.Count(e => e.Type == LeaseEventTypes.GuardAlert),
            ShadowRegistered = events.Count(e => e.Type == LeaseEventTypes.ShadowRegistered),
            ShadowCleared = events.Count(e => e.Type == LeaseEventTypes.ShadowCleared),
            ShadowOpen = CountShadowOpen(events),
        };

        return new LeaseReportSummary
        {
            SchemaVersion = 1,
            GeneratedUtc = now,
            Days = days,
            SinceUtc = since,
            DataDir = dataDir,
            Ledger = ledger,
            Events = ev,
        };
    }

    private static int CountShadowOpen(List<LeaseEventEntry> events)
    {
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in events.OrderBy(x => x.TimeUtc).ThenBy(x => x.Seq))
        {
            var id = e.Entity?.Id ?? "";
            if (id.Length == 0) continue;
            if (e.Type == LeaseEventTypes.ShadowRegistered) active.Add(id);
            else if (e.Type == LeaseEventTypes.ShadowCleared) active.Remove(id);
        }
        return active.Count;
    }

    private static Dictionary<string, int> Tally(IEnumerable<string?> values)
    {
        var d = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var raw in values)
        {
            var k = string.IsNullOrWhiteSpace(raw) ? "(none)" : raw.Trim();
            d[k] = d.TryGetValue(k, out var n) ? n + 1 : 1;
        }
        return d.OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    private static void Render(LeaseReportSummary s, TextWriter w)
    {
        var inv = CultureInfo.InvariantCulture;
        w.WriteLine($"lease report · 近 {s.Days} 天（{Utc(s.SinceUtc)} ~ {Utc(s.GeneratedUtc)} UTC）");
        w.WriteLine($"data: {s.DataDir}");
        w.WriteLine();

        var l = s.Ledger;
        w.WriteLine($"账本（终态）：{l.Total} 条");
        if (l.Total == 0)
        {
            w.WriteLine("  （近 N 天没有终态租约；让真实任务走 default 租约后再看）");
        }
        else
        {
            w.WriteLine($"  outcome: {Fmt(l.ByOutcome)}");
            w.WriteLine($"  verdict: {Fmt(l.ByVerdict)}");
            w.WriteLine($"  policy: {Fmt(l.ByPolicy)} · service {l.ServiceCount} · cpu {l.CpuCount} · gpu {l.GpuCount} · budgetExceeded {l.BudgetExceeded}");
            w.WriteLine($"  短缺: {l.ShortfallCount} 条（最大 {l.MaxShortfallGb.ToString("0.00", inv)} GB，合计 {l.TotalShortfallGb.ToString("0.00", inv)} GB）" +
                        $" · 等待 avg {l.AvgWaitedSeconds.ToString("0.0", inv)}s / max {l.MaxWaitedSeconds.ToString("0.0", inv)}s · renew {l.RenewCount}");
            w.WriteLine($"  挂起/恢复: suspended {l.Suspended} · restored {l.Restored} · exited {l.Exited} · failed {l.RestoreFailed} · pending {l.RestorePending}");
            w.WriteLine($"  项目: {Fmt(l.ByProject)}");
            w.WriteLine($"  发起: {Fmt(l.ByRequester)}");
        }

        w.WriteLine();
        var e = s.Events;
        w.WriteLine($"事件：{e.Total} 条");
        if (e.Total == 0)
        {
            w.WriteLine("  （近 N 天没有租约/影子事件）");
        }
        else
        {
            w.WriteLine($"  类型: {Fmt(e.ByType)}");
            w.WriteLine($"  活动: lease.started {e.LeaseStarted} · lease.released {e.LeaseReleased} · lease.renewed {e.LeaseRenewed} · guard_alert {e.GuardAlerts}");
            w.WriteLine($"  影子: registered {e.ShadowRegistered} · cleared {e.ShadowCleared} · 当前未清除 {e.ShadowOpen}");
            w.WriteLine($"  服务续期: {e.ServiceRenews}");
            w.WriteLine($"  项目: {Fmt(e.ByProject)}");
        }
    }

    private static string Utc(DateTime t) =>
        DateTime.SpecifyKind(t, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Fmt(Dictionary<string, int> d) =>
        d.Count == 0 ? "(none)" : string.Join(" · ", d.Select(kv => $"{kv.Key} {kv.Value}"));

    private static int Usage(TextWriter stderr, string message)
    {
        stderr.WriteLine(message);
        PrintUsage(stderr);
        return 2;
    }

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("""
            usage: mempilot lease report [options]

              --days <N>           report window in days (default 7, 1..3650)
              --json               machine-readable JSON (default: human summary)
              --data-dir <path>    data directory (default %APPDATA%\MemPilot; read-only)
              --help, -h           show this help

            Read-only summary of lease-ledger.jsonl and lease-events.jsonl: terminal verdicts, shortfall,
            wait/renew, suspend/restore, shadow leases and per-project/requester counts. Writes nothing.
            Exit codes: 0 ok, 1 read failed, 2 bad arguments.
            """);
    }
}

internal sealed class LeaseReportSummary
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime GeneratedUtc { get; set; }
    public int Days { get; set; }
    public DateTime SinceUtc { get; set; }
    public string DataDir { get; set; } = "";
    public LeaseLedgerSummary Ledger { get; set; } = new();
    public LeaseEventSummary Events { get; set; } = new();
}

internal sealed class LeaseLedgerSummary
{
    public int Total { get; set; }
    public Dictionary<string, int> ByOutcome { get; set; } = new();
    public Dictionary<string, int> ByVerdict { get; set; } = new();
    public Dictionary<string, int> ByPolicy { get; set; } = new();
    public Dictionary<string, int> ByProject { get; set; } = new();
    public Dictionary<string, int> ByRequester { get; set; } = new();
    public int ServiceCount { get; set; }
    public int CpuCount { get; set; }
    public int GpuCount { get; set; }
    public int BudgetExceeded { get; set; }
    public int ShortfallCount { get; set; }
    public double MaxShortfallGb { get; set; }
    public double TotalShortfallGb { get; set; }
    public double AvgWaitedSeconds { get; set; }
    public double MaxWaitedSeconds { get; set; }
    public int RenewCount { get; set; }
    public int Suspended { get; set; }
    public int Restored { get; set; }
    public int Exited { get; set; }
    public int RestoreFailed { get; set; }
    public int RestorePending { get; set; }
}

internal sealed class LeaseEventSummary
{
    public int Total { get; set; }
    public Dictionary<string, int> ByType { get; set; } = new();
    public Dictionary<string, int> ByProject { get; set; } = new();
    public int LeaseStarted { get; set; }
    public int LeaseReleased { get; set; }
    public int LeaseRenewed { get; set; }
    public int ServiceRenews { get; set; }
    public int GuardAlerts { get; set; }
    public int ShadowRegistered { get; set; }
    public int ShadowCleared { get; set; }
    public int ShadowOpen { get; set; }
}
