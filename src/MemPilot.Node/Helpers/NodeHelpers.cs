using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MemPilot.Node.Helpers;

internal static class NodeJson
{
    public static readonly JsonSerializerOptions Compact = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static readonly JsonSerializerOptions Pretty = new(Compact) { WriteIndented = true };

    public static string Serialize<T>(T value, bool pretty = false)
        => JsonSerializer.Serialize(value, pretty ? Pretty : Compact);

    public static T? TryDeserialize<T>(string? line) where T : class
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try { return JsonSerializer.Deserialize<T>(line, Compact); }
        catch { return null; }
    }
}

internal static class NodePaths
{
    public const string DataDirEnv = "MEMPILOT_DATA_DIR";

    /// <summary>
    /// 数据目录：MEMPILOT_DATA_DIR 覆盖 → $XDG_DATA_HOME/mempilot（绝对路径）→ ~/.local/share/mempilot。
    /// </summary>
    public static string ResolveDataDir(string? envOverride = null, string? xdgDataHome = null, string? homeDir = null)
    {
        var env = envOverride ?? Environment.GetEnvironmentVariable(DataDirEnv);
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env.Trim());
        var xdg = xdgDataHome ?? Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg.Trim()))
            return Path.Combine(xdg.Trim(), "mempilot");
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "share", "mempilot");
    }
}

internal static class ByteText
{
    public static string Human(long? bytes)
    {
        if (bytes is null) return "-";
        double b = bytes.Value;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
        if (i == 0) return bytes.Value.ToString(CultureInfo.InvariantCulture) + " B";
        return b.ToString("F1", CultureInfo.InvariantCulture) + " " + units[i];
    }
}
