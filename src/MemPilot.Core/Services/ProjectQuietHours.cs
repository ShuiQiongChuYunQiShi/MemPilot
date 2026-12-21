using System.Globalization;

namespace MemPilot.Services;

/// <summary>
/// 项目超预算提示的静默时段（v0.74.0，纯函数）。
///
/// 规则：24 小时制 `HH:mm`（也接受 `H:mm`）；支持跨午夜（如 22:00–08:00）；
/// 区间左闭右开；start == end 或任一非法 → 不静默（fail-open，不因配置错误把告警永久静音）。
/// </summary>
public static class ProjectQuietHours
{
    public const string DefaultStart = "22:00";
    public const string DefaultEnd = "08:00";

    private static readonly string[] Formats = { @"h\:mm", @"hh\:mm" };

    public static bool TryParse(string? text, out TimeSpan time)
    {
        time = default;
        var s = (text ?? "").Trim();
        if (s.Length == 0) return false;
        if (!TimeSpan.TryParseExact(s, Formats, CultureInfo.InvariantCulture, out var ts)) return false;
        if (ts < TimeSpan.Zero || ts >= TimeSpan.FromHours(24)) return false;
        time = ts;
        return true;
    }

    /// <summary>localNow 的本地时刻是否落在静默区间内（左闭右开）。非法配置/相等端点返回 false。</summary>
    public static bool IsQuiet(DateTime localNow, string? start, string? end)
    {
        if (!TryParse(start, out var s) || !TryParse(end, out var e)) return false;
        if (s == e) return false;
        var t = localNow.TimeOfDay;
        return s < e ? (t >= s && t < e) : (t >= s || t < e);
    }

    /// <summary>把可解析的输入规范化为 HH:mm；非法返回 null。</summary>
    public static string? Normalize(string? text)
        => TryParse(text, out var t) ? t.ToString(@"hh\:mm", CultureInfo.InvariantCulture) : null;
}
