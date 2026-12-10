namespace MemPilot.Helpers;

/// <summary>字节数的统一人类可读格式（内存/显存/回收量共用一套口径）。</summary>
public static class ByteFormat
{
    /// <summary>拆成数值与单位（v0.54.0：Converter 与 Human 共用同一套 1024 进位）。</summary>
    public static (double Value, string Unit) Split(double bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
        return (bytes, units[i]);
    }

    public static string Human(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        var (v, unit) = Split(bytes);
        return $"{v:F1} {unit}";
    }
}
