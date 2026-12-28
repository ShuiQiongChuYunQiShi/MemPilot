using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace MemPilot.Services;

/// <summary>
/// 租约账本持久化（v0.93.0）：`%APPDATA%\MemPilot\lease-ledger.jsonl`，每行一条终态证据。
///
/// 约束：
/// - 构造只读、不创建目录/文件（默认关闭租约 API 时不产生副作用）；
/// - Append 时才创建目录并追加；保留 30 天 / 最多 1000 条，超出或存在坏行时在下一次 Append 重写；
/// - 坏行/读写失败 fail-soft（写 Diag，不阻断租约生命周期）；
/// - 本地证据含 requester / 项目 / 挂起进程名，不含令牌、可执行路径、命令行；`/reset` 与 history 清理不删除。
/// </summary>
public sealed class LeaseLedgerStore
{
    public const int SchemaVersion = 1;
    public const int MaxEntries = 1000;
    public const int RetentionDays = 30;

    private static readonly JsonSerializerOptions LineJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _path;
    private readonly object _lock = new();
    private readonly List<LeaseEvidenceEntry> _entries = new();
    private bool _needsRewrite;

    public LeaseLedgerStore(string dataDir)
    {
        _path = Path.Combine(dataDir ?? "", "lease-ledger.jsonl");
        Load();
    }

    public string FilePath => _path;

    public int Count
    {
        get { lock (_lock) return _entries.Count; }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var valid = 0;
            var nonEmpty = 0;
            foreach (var raw in File.ReadAllLines(_path, Encoding.UTF8))
            {
                var line = raw?.Trim() ?? "";
                if (line.Length == 0) continue;
                nonEmpty++;
                try
                {
                    var entry = JsonSerializer.Deserialize<LeaseEvidenceEntry>(line, LineJson);
                    if (entry == null) continue;
                    _entries.Add(entry);
                    valid++;
                }
                catch { /* 坏行容忍：跳过 */ }
            }
            int before = _entries.Count;
            _entries.Sort((a, b) => DateTime.Compare(a.RecordedUtc, b.RecordedUtc));
            TrimLocked(DateTime.UtcNow);
            // 有空行/坏行/过期/超限：不在构造时写盘，等下一次 Append 重写。
            _needsRewrite = nonEmpty != valid || valid != before || _entries.Count != before;
        }
        catch (Exception ex)
        {
            try { Helpers.Diag.Record("lease:ledger-load", ex); } catch { }
        }
    }

    private void TrimLocked(DateTime nowUtc)
    {
        var cutoff = nowUtc.ToUniversalTime().AddDays(-RetentionDays);
        _entries.RemoveAll(e => e != null && e.RecordedUtc != default
            && e.RecordedUtc.ToUniversalTime() < cutoff);
        if (_entries.Count > MaxEntries)
        {
            _entries.Sort((a, b) => DateTime.Compare(a.RecordedUtc, b.RecordedUtc));
            _entries.RemoveRange(0, _entries.Count - MaxEntries);
            _needsRewrite = true;
        }
    }

    /// <summary>追加一条终态证据。过期条目直接忽略；写失败 fail-soft。</summary>
    public void Append(LeaseEvidenceEntry entry, DateTime? nowUtc = null)
    {
        if (entry == null) return;
        var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
        lock (_lock)
        {
            if (entry.RecordedUtc == default) entry.RecordedUtc = now;
            if (entry.RecordedUtc.ToUniversalTime() < now.AddDays(-RetentionDays)) return;   // 已过期
            _entries.Add(entry);
            int before = _entries.Count;
            TrimLocked(now);
            bool trimmed = _entries.Count < before || _needsRewrite;
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (trimmed)
                {
                    RewriteLocked();
                    _needsRewrite = false;
                }
                else
                {
                    File.AppendAllText(_path, JsonSerializer.Serialize(entry, LineJson) + "\n", new UTF8Encoding(false));
                }
            }
            catch (Exception ex)
            {
                _needsRewrite = true;
                try { Helpers.Diag.Record("lease:ledger-write", ex); } catch { }
            }
        }
    }

    private void RewriteLocked()
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        foreach (var e in _entries)
            sb.Append(JsonSerializer.Serialize(e, LineJson)).Append('\n');
        var tmp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, _path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>查询账本快照（默认新→旧，最多 limit 条）。</summary>
    public IReadOnlyList<LeaseEvidenceEntry> Query(int limit = 100, bool newestFirst = true)
    {
        if (limit <= 0) limit = 100;
        if (limit > MaxEntries) limit = MaxEntries;
        lock (_lock)
        {
            IEnumerable<LeaseEvidenceEntry> seq = _entries;
            if (newestFirst) seq = seq.AsEnumerable().Reverse();
            return seq.Take(limit).ToList();
        }
    }

    /// <summary>按 id 找最新一条（先查新→旧）；没有返回 null。</summary>
    public LeaseEvidenceEntry? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_lock)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
                if (string.Equals(_entries[i].Id, id, StringComparison.Ordinal)) return _entries[i];
            return null;
        }
    }

    private List<LeaseEvidenceEntry> AllChronological(int? limit)
    {
        lock (_lock)
        {
            var all = _entries.OrderBy(e => e.RecordedUtc).ToList();
            if (limit is { } n && n > 0 && all.Count > n) all = all.Skip(all.Count - n).ToList();
            return all;
        }
    }

    /// <summary>导出 JSON 文档（时间升序；schemaVersion/generatedUtc/total/entries）。</summary>
    public string ExportJson(int? limit = null, DateTime? nowUtc = null)
    {
        var entries = AllChronological(limit);
        var payload = new
        {
            schemaVersion = SchemaVersion,
            generatedUtc = (nowUtc ?? DateTime.UtcNow).ToUniversalTime(),
            total = entries.Count,
            entries
        };
        return JsonSerializer.Serialize(payload, PrettyJson) + "\n";
    }

    private static readonly string[] CsvHeader =
    {
        "id", "kind", "outcome", "verdict", "requester", "project", "policy", "priority", "preemptible",
        "targetAvailableGb", "achievedAvailableGb", "shortfallGb", "beforeAvailableGb", "afterAvailableGb",
        "enqueuedUtc", "startUtc", "endUtc", "waitedSeconds", "renewCount",
        "planId", "planStatus", "budgetScopes", "budgetExceeded",
        "reliefAction", "reliefObserveReason", "trimmed", "trimFreedMb",
        "suspended", "restored", "exited", "restoreFailed", "restoreVerdict",
        "endReason", "recordedUtc",
        "domain", "cpuPercent", "gpuVramMb", "gpuMode", "gpuIndex", "maxMemoryMb", "autoRenew", "service"
    };

    /// <summary>导出 CSV（时间升序，含表头，正确转义引号/逗号/换行）。</summary>
    public string ExportCsv(int? limit = null)
    {
        var entries = AllChronological(limit);
        var sb = new StringBuilder();
        sb.Append(string.Join(",", CsvHeader)).Append("\r\n");
        foreach (var e in entries)
        {
            var inv = CultureInfo.InvariantCulture;
            var budgetScopes = e.Budget?.Scopes == null
                ? ""
                : string.Join("; ", e.Budget.Scopes.Select(s => $"{s.Kind}:{s.Target}={s.BudgetMb}MB"));
            var fields = new[]
            {
                e.Id, e.Kind, e.Outcome, e.Verdict, e.Requester, e.Project ?? "", e.Policy,
                e.Priority.ToString(inv), e.Preemptible ? "true" : "false",
                e.TargetAvailableGb.ToString("0.###", inv), e.AchievedAvailableGb.ToString("0.###", inv),
                e.ShortfallGb.ToString("0.###", inv), e.BeforeAvailableGb.ToString("0.###", inv),
                e.AfterAvailableGb.ToString("0.###", inv),
                Iso(e.EnqueuedUtc), Iso(e.StartUtc), Iso(e.EndUtc),
                e.WaitedSeconds.ToString("0.###", inv), e.RenewCount.ToString(inv),
                e.Plan?.PlanId ?? "", e.Plan?.Status ?? "",
                budgetScopes, e.Budget?.Exceeded == true ? "true" : "false",
                e.Relief?.Action ?? "", e.Relief?.ObserveReason ?? "",
                (e.Relief?.Trimmed ?? 0).ToString(inv),
                ((e.Relief?.TrimFreedBytes ?? 0) / 1048576.0).ToString("0.###", inv),
                (e.Restore?.Total ?? 0).ToString(inv), (e.Restore?.Restored ?? 0).ToString(inv),
                (e.Restore?.Exited ?? 0).ToString(inv), (e.Restore?.Failed ?? 0).ToString(inv),
                e.Restore?.Verdict ?? "", e.EndReason, Iso(e.RecordedUtc),
                e.Domain ?? ResourceDomain.Project,
                e.CpuPercent?.ToString(inv) ?? "", e.GpuVramMb?.ToString(inv) ?? "", e.GpuMode ?? "",
                e.GpuIndex?.ToString(inv) ?? "", e.MaxMemoryMb?.ToString(inv) ?? "",
                e.AutoRenew ? "true" : "false", e.Service ? "true" : "false"
            };
            sb.Append(string.Join(",", fields.Select(CsvEscape))).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Iso(DateTime? dt)
        => dt is { } v && v != default ? v.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : "";

    private static string CsvEscape(string? value)
    {
        var v = value ?? "";
        if (v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }
}
