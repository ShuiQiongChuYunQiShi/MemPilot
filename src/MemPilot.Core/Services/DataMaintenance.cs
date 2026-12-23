using System.Globalization;
using System.Text.RegularExpressions;

namespace MemPilot.Services;

/// <summary>数据目录维护（v0.86.0，R-21）：只读统计 + 只清可再生的历史采样。v0.88.0（R23-09）加失败计数与不可读标记。</summary>
public sealed record DataCleanupResult(int DeletedFiles, long FreedBytes, int KeptFiles, int FailedFiles = 0);

/// <summary>数据目录占用的统计结果（v0.88.0，R23-09：不可读不再静默当 0）。</summary>
public sealed record DataUsage(long TotalBytes, long HistoryBytes, bool Unreadable = false);

/// <summary>
/// 数据目录的查看与安全清理。
///
/// 为什么只清 <c>history/</c>：那里是按日期滚动的采样（samples / gpu / net / netinc / self /
/// projects / scopes / policy），每天都在增长（本机 15 天约 63 MB），删掉只损失历史曲线。
/// <c>config.json</c>、<c>lease-token.txt</c>、<c>suspended.json</c>、审计/决策/已结束记录、
/// <c>archive/</c>（被淘汰的决策归档）都**不在这里删**：它们是恢复义务或用户数据，
/// 只能由用户显式重置（<c>/reset</c>）处理。
///
/// v0.88.0（R23-09）：清理判定从「mtime」改为「文件名里的日期」（<c>*-yyyyMMdd.jsonl</c>）——
/// 旧实现只比 LastWriteTimeUtc，真实数据里文件一直有写入/复制/时钟回拨，最老 12-06 的文件删 0 个；
/// 现在只删文件名日期早于 cutoff 的 history 顶层文件，当天永远保留，非匹配文件一律保留。
/// </summary>
public static class DataMaintenance
{
    public const string HistoryFolder = "history";
    private static readonly Regex DatedName = new(@"^[A-Za-z][A-Za-z0-9_\-]*-(\d{8})\.jsonl$", RegexOptions.CultureInvariant);

    /// <summary>数据目录总占用（字节）。读不到的项按 0 计，不抛异常。</summary>
    public static long Measure(string dataDir)
    {
        if (string.IsNullOrWhiteSpace(dataDir) || !Directory.Exists(dataDir)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dataDir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    /// <summary>只统计 history/ 占用（字节）。</summary>
    public static long MeasureHistory(string dataDir)
    {
        var dir = Path.Combine(dataDir ?? "", HistoryFolder);
        if (!Directory.Exists(dir)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    /// <summary>总占用 + history 占用 + 是否不可读（目录枚举异常 / 存在不可读项）。</summary>
    public static DataUsage MeasureUsage(string dataDir)
    {
        if (string.IsNullOrWhiteSpace(dataDir)) return new DataUsage(0, 0, true);   // 路径无效按不可读处理
        if (File.Exists(dataDir)) return new DataUsage(0, 0, true);                 // 指向普通文件：无法枚举
        if (!Directory.Exists(dataDir)) return new DataUsage(0, 0, false);
        long total = 0, history = 0;
        bool unreadable = false;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dataDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var len = new FileInfo(file).Length;
                    total += len;
                    var rel = Path.GetRelativePath(dataDir, file);
                    if (rel.StartsWith(HistoryFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || rel.StartsWith(HistoryFolder + "/", StringComparison.OrdinalIgnoreCase))
                        history += len;
                }
                catch { unreadable = true; }
            }
        }
        catch { unreadable = true; }
        return new DataUsage(total, history, unreadable);
    }

    /// <summary>
    /// 删除 history/ 下文件名日期早于 <paramref name="keepDays"/> 天的采样文件。
    /// v0.88.0（R23-09）：只认 <c>*-yyyyMMdd.jsonl</c> 的文件名日期；日期 ≥ cutoff（含当天）保留；
    /// 非匹配文件一律保留；不递归、不跟随子目录；删除失败计入 <see cref="DataCleanupResult.FailedFiles"/>。
    /// </summary>
    public static DataCleanupResult CleanHistory(string dataDir, int keepDays, DateTime? nowUtc = null)
    {
        var dir = Path.Combine(dataDir ?? "", HistoryFolder);
        if (!Directory.Exists(dir)) return new DataCleanupResult(0, 0, 0, 0);
        var todayUtc = (nowUtc ?? DateTime.UtcNow).ToUniversalTime().Date;
        var cutoff = todayUtc.AddDays(-Math.Max(1, keepDays));
        int deleted = 0, kept = 0, failed = 0;
        long freed = 0;
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            try
            {
                var name = Path.GetFileName(file);
                var m = DatedName.Match(name);
                if (!m.Success
                    || !DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var fileDate))
                {
                    kept++;
                    continue;
                }
                if (fileDate.Date >= cutoff) { kept++; continue; }
                var info = new FileInfo(file);
                var size = info.Length;
                info.Delete();
                deleted++;
                freed += size;
            }
            catch { failed++; }
        }
        return new DataCleanupResult(deleted, freed, kept, failed);
    }

    /// <summary>人类可读的大小（UI 用）。</summary>
    public static string Human(long bytes)
    {
        double b = Math.Max(0, bytes);
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
        return (i == 0 ? b.ToString("F0", CultureInfo.InvariantCulture)
                       : b.ToString("F1", CultureInfo.InvariantCulture)) + " " + units[i];
    }
}
