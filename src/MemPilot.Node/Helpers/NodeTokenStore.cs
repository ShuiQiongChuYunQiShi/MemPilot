using System.Security.Cryptography;
using System.Text;

namespace MemPilot.Node.Helpers;

/// <summary>
/// 节点 Web 服务的 Bearer token 文件（<c>&lt;data&gt;/node-token.txt</c>，类 Unix 上 0600）。
/// token 只在需要认证时才生成（非回环监听或显式 --token）。
/// </summary>
internal static class NodeTokenStore
{
    public const string FileName = "node-token.txt";
    public const int MinTokenLength = 16;

    public static string PathFor(string dataDir) => Path.Combine(dataDir, FileName);

    public static string? ReadExisting(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            if (!File.Exists(path)) return null;
            TryOwnerOnly(path);   // v0.86.0：已有文件也收紧权限，不只新建时
            var token = File.ReadAllText(path).Trim();
            return token.Length >= MinTokenLength ? token : null;
        }
        catch { return null; }
    }

    public static string LoadOrCreate(string dataDir)
    {
        var existing = ReadExisting(dataDir);
        if (existing != null) return existing;
        return WriteNew(dataDir);
    }

    /// <summary>v0.97.0：强制轮换 token（无论旧文件是否存在都生成新值并覆盖，保持 0600）。</summary>
    public static string Rotate(string dataDir) => WriteNew(dataDir);

    private static string WriteNew(string dataDir)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Directory.CreateDirectory(dataDir);
        // v0.86.0：创建时就设 0600（先写后 chmod 会有一段宽权限窗口，且 chmod 失败被吞）。
        var path = PathFor(dataDir);
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(fs.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                catch { }
            }
            var bytes = new UTF8Encoding(false).GetBytes(token);
            fs.Write(bytes, 0, bytes.Length);
        }
        return token;
    }

    public static void TryOwnerOnly(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        catch { }
    }
}
