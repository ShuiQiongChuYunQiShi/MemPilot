using System.Security.Cryptography;
using System.Text;

namespace MemPilot.Node.Helpers;

/// <summary>
/// v0.97.0：节点稳定身份（<c>&lt;data&gt;/node-id.txt</c>，格式 <c>n-</c> + 16 位小写十六进制，0600）。
/// 与 token 分开：nodeId 用于客户端防错连（地址漂移/换机检测），不是凭据，也不随 node.json 改写。
/// </summary>
internal static class NodeIdStore
{
    public const string FileName = "node-id.txt";
    public const int HexLength = 16;

    public static string PathFor(string dataDir) => Path.Combine(dataDir, FileName);

    public static bool IsValid(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length != 2 + HexLength) return false;
        if (id[0] != 'n' || id[1] != '-') return false;
        for (int i = 2; i < id.Length; i++)
            if (!char.IsAsciiHexDigitLower(id[i])) return false;
        return true;
    }

    public static string? ReadExisting(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            if (!File.Exists(path)) return null;
            NodeTokenStore.TryOwnerOnly(path);
            var id = File.ReadAllText(path).Trim();
            return IsValid(id) ? id : null;
        }
        catch { return null; }
    }

    public static string GetOrCreate(string dataDir)
    {
        var existing = ReadExisting(dataDir);
        if (existing != null) return existing;
        var id = "n-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(HexLength / 2)).ToLowerInvariant();
        try
        {
            Directory.CreateDirectory(dataDir);
            var path = PathFor(dataDir);
            var bytes = new UTF8Encoding(false).GetBytes(id);
            try
            {
                using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(fs.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                    catch { }
                }
                fs.Write(bytes, 0, bytes.Length);
                return id;
            }
            catch (IOException)
            {
                // 并发创建：另一个进程先写了就复用它；若内容损坏则覆盖重建。
                var concurrent = ReadExisting(dataDir);
                if (concurrent != null) return concurrent;
                using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(fs.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                    catch { }
                }
                fs.Write(bytes, 0, bytes.Length);
                return id;
            }
        }
        catch
        {
            return id;
        }
    }
}
