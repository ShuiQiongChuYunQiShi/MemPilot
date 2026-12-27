using System.Globalization;

namespace MemPilot.Node.Cgroup;

/// <summary>
/// v0.98.0：深度隔离/GPU 参数的校验与规范化（纯函数，便于单测）。
/// 语法错误一律返回 false（不静默修正），调用方决定报错或忽略组配置默认值。
/// </summary>
internal static class ResourceLimits
{
    public const int MinIoWeight = 1;
    public const int MaxIoWeight = 10000;
    public const int MaxGpuDevices = 16;
    public const int MaxGpuIndex = 63;
    public const int MaxCpusetChars = 256;
    private const int MaxCpuIndex = 65535;

    /// <summary>规范化 CPU 列表（如 "2,0-1" → "0-2"）；null/空白 → normalized=null 且成功。</summary>
    public static bool TryNormalizeCpus(string? raw, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var text = raw.Trim();
        if (text.Length > MaxCpusetChars) return false;
        var set = new SortedSet<int>();
        foreach (var part in text.Split(',', StringSplitOptions.None))
        {
            var p = part.Trim();
            if (p.Length == 0) return false;
            var dash = p.IndexOf('-');
            if (dash < 0)
            {
                if (!int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ||
                    n < 0 || n > MaxCpuIndex) return false;
                set.Add(n);
            }
            else
            {
                if (p.IndexOf('-', dash + 1) >= 0) return false;
                var a = p[..dash].Trim();
                var b = p[(dash + 1)..].Trim();
                if (!int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var start) ||
                    !int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var end) ||
                    start < 0 || end < 0 || start > end || end > MaxCpuIndex) return false;
                if (end - start > 4096) return false;
                for (int i = start; i <= end; i++) set.Add(i);
            }
        }
        if (set.Count == 0) return false;
        var parts = new List<string>();
        var list = set.ToList();
        int rangeStart = list[0], prev = list[0];
        for (int i = 1; i < list.Count; i++)
        {
            if (list[i] == prev + 1) { prev = list[i]; continue; }
            parts.Add(FormatRange(rangeStart, prev));
            rangeStart = prev = list[i];
        }
        parts.Add(FormatRange(rangeStart, prev));
        normalized = string.Join(",", parts);
        if (normalized.Length > MaxCpusetChars)
        {
            normalized = null;
            return false;
        }
        return true;
    }

    private static string FormatRange(int start, int end)
        => start == end
            ? start.ToString(CultureInfo.InvariantCulture)
            : start.ToString(CultureInfo.InvariantCulture) + "-" + end.ToString(CultureInfo.InvariantCulture);

    /// <summary>解析命令行 GPU 设备列表（"0" / "0,1"）；空白 → devices=null 且成功。</summary>
    public static bool TryParseGpuDevices(string? raw, out int[]? devices)
    {
        devices = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var parts = raw.Split(',', StringSplitOptions.None);
        if (parts.Length == 0 || parts.Length > MaxGpuDevices) return false;
        var set = new SortedSet<int>();
        foreach (var part in parts)
        {
            var p = part.Trim();
            if (p.Length == 0 || !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var idx) ||
                idx < 0 || idx > MaxGpuIndex) return false;
            set.Add(idx);
        }
        devices = set.ToArray();
        return true;
    }

    /// <summary>规范化 policy.json 的组默认 GPU 列表（null → null；空/越界/超量 → 失败）。</summary>
    public static bool TryNormalizeGpuDevices(int[]? raw, out int[]? normalized)
    {
        normalized = null;
        if (raw == null) return true;
        if (raw.Length == 0 || raw.Length > MaxGpuDevices) return false;
        var set = new SortedSet<int>();
        foreach (var i in raw)
        {
            if (i < 0 || i > MaxGpuIndex) return false;
            set.Add(i);
        }
        normalized = set.ToArray();
        return true;
    }

    public static string FormatGpuDevices(int[]? devices)
        => devices == null || devices.Length == 0 ? "" : string.Join(",", devices);

    public static bool IsValidIoWeight(int? weight)
        => weight is null || (weight >= MinIoWeight && weight <= MaxIoWeight);
}
