using System.Globalization;

namespace MemPilot.Services;

/// <summary>主页「今天内存为什么紧」的归因结构（v0.88.0，R23-19）。</summary>
public sealed record MemoryAttribution(
    bool HasData,
    string Bucket,            // ok / tight / pressure / critical / unknown
    long AvailableBytes,
    long TotalBytes,
    double AvailablePercent,
    string? TopName,
    long? TopBytes,
    int TopPercentOfUsed,
    int DecisionsLast24h,
    int CleanupDecisionsLast24h)
{
    /// <summary>
    /// 归因判定（纯函数，不读配置、不写盘）。
    /// 等级按可用内存百分比：≥25% ok、≥15% tight、≥8% pressure、&lt;8% critical。
    /// 最高行占比 = 该行工作集 / 已用物理内存（>0 时）；不足 10% 视为「分散」不点名。
    /// </summary>
    public static MemoryAttribution Build(long availableBytes, long totalBytes,
        string? topName, long? topBytes, int decisionsLast24h, int cleanupDecisionsLast24h)
    {
        if (totalBytes <= 0)
            return new MemoryAttribution(false, "unknown", Math.Max(0, availableBytes), 0, 0, null, null, 0, decisionsLast24h, cleanupDecisionsLast24h);

        var avail = Math.Max(0, Math.Min(availableBytes, totalBytes));
        var pct = avail * 100.0 / totalBytes;
        var bucket = pct >= 25 ? "ok" : pct >= 15 ? "tight" : pct >= 8 ? "pressure" : "critical";
        var used = totalBytes - avail;
        int topShare = 0;
        if (topBytes is > 0 && used > 0)
            topShare = (int)Math.Round(Math.Min(100.0, topBytes.Value * 100.0 / used));
        return new MemoryAttribution(true, bucket, avail, totalBytes, pct,
            topName, topBytes, topShare, decisionsLast24h, cleanupDecisionsLast24h);
    }

    /// <summary>等级的中文/英文键后缀（UiStrings 键为 Home_Attribution_&lt;bucket&gt;）。</summary>
    public string BucketKey => "Home_Attribution_" + Bucket;

    public string AvailableText => FormatBytes(AvailableBytes);
    public string TotalText => FormatBytes(TotalBytes);
    public string PercentText => PercentOfTotal.ToString("F0", CultureInfo.InvariantCulture) + "%";
    public double PercentOfTotal => AvailablePercent;

    public static string FormatBytes(long bytes)
    {
        double b = Math.Max(0, bytes);
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
        return (i == 0 ? b.ToString("F0", CultureInfo.InvariantCulture)
                       : b.ToString("F1", CultureInfo.InvariantCulture)) + " " + units[i];
    }
}
