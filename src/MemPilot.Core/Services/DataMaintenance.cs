using System.Globalization;

namespace MemPilot.Services;

/// <summary>数据目录维护（v0.86.0，R-21）：只读统计 + 只清可再生的历史采样。</summary>
public sealed record DataCleanupResult(int DeletedFiles, long FreedBytes, int KeptFiles);

/// <summary>
/// 数据目录的查看与安全清理。
///
/// 为什么只清 <c>history/</c>：那里是按日期滚动的采样（samples / gpu / net / netinc / self /
/// projects / scopes / policy），每天都在增长（本机 15 天约 63 MB），删掉只损失历史曲线。
/// <c>config.json</c>、<c>lease-token.txt</c>、<c>suspended.json</c>、审计/决策/已结束记录、
/// <c>archive/</c>（被淘汰的决策归档）都**不在这里删**：它们是恢复义务或用户数据，
/// 只能由用户显式重置（<c>/reset</c>）处理。
/// </summary>
public static class DataMaintenance
{
    public const string HistoryFolder = "history";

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

    /// <summary>
    /// 删除 history/ 下最后写入时间早于 <paramref name="keepDays"/> 天的文件。
    /// 只处理该目录的文件（不递归、不跟随子目录），不碰其它任何位置。
    /// </summary>
    public static DataCleanupResult CleanHistory(string dataDir, int keepDays, DateTime? nowUtc = null)
    {
        var dir = Path.Combine(dataDir ?? "", HistoryFolder);
        if (!Directory.Exists(dir)) return new DataCleanupResult(0, 0, 0);
        var cutoff = (nowUtc ?? DateTime.UtcNow).AddDays(-Math.Max(1, keepDays));
        int deleted = 0, kept = 0;
        long freed = 0;
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            try
            {
                var info = new FileInfo(file);
                if (info.LastWriteTimeUtc >= cutoff) { kept++; continue; }
                var size = info.Length;
                info.Delete();
                deleted++;
                freed += size;
            }
            catch { kept++; }
        }
        return new DataCleanupResult(deleted, freed, kept);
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
