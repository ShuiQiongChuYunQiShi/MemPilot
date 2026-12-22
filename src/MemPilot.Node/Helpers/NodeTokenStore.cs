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
            var token = File.ReadAllText(path).Trim();
            return token.Length >= MinTokenLength ? token : null;
        }
        catch { return null; }
    }

    public static string LoadOrCreate(string dataDir)
    {
        var existing = ReadExisting(dataDir);
        if (existing != null) return existing;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(PathFor(dataDir), token, new UTF8Encoding(false));
        TryOwnerOnly(PathFor(dataDir));
        return token;
    }

    public static void TryOwnerOnly(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        catch { }
    }
}
