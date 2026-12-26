using System.Globalization;
using System.Text;
using MemPilot.Node.Config;
using MemPilot.Node.Helpers;

namespace MemPilot.Node.Logging;

/// <summary>
/// v0.95.0：节点运行日志（<c>&lt;data&gt;/logs/&lt;name&gt;.log</c>）——按大小轮转，写入失败 fail-soft。
/// 只记录 daemon/web 的启动、停止、配置重载与错误；不做每请求访问日志。
/// </summary>
internal sealed class NodeLog
{
    private readonly string _path;
    public int MaxBytes { get; private set; }
    public int MaxFiles { get; private set; }

    public string Path => _path;

    public NodeLog(string path, int maxBytes = FileRotation.DefaultLogMaxBytes, int maxFiles = FileRotation.DefaultLogMaxFiles)
    {
        _path = path;
        MaxBytes = Math.Clamp(maxBytes, FileRotation.MinBytes, FileRotation.MaxBytes);
        MaxFiles = Math.Clamp(maxFiles, FileRotation.MinFiles, FileRotation.MaxFiles);
    }

    public static string LogPathFor(string dataDir, string name)
        => System.IO.Path.Combine(dataDir, "logs", name + ".log");

    public static NodeLog ForDataDir(string dataDir, NodeConfig config, string name)
        => new(LogPathFor(dataDir, name), config.Logging.MaxBytes, config.Logging.MaxFiles);

    public void UpdateRotation(int maxBytes, int maxFiles)
    {
        MaxBytes = Math.Clamp(maxBytes, FileRotation.MinBytes, FileRotation.MaxBytes);
        MaxFiles = Math.Clamp(maxFiles, FileRotation.MinFiles, FileRotation.MaxFiles);
    }

    public void Info(string message) => Write("info", message);
    public void Warn(string message) => Write("warn", message);
    public void Error(string message) => Write("error", message);

    public void Write(string level, string message)
    {
        var line = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
            + " [" + level + "] " + message;
        TryAppend(_path, line, MaxBytes, MaxFiles);
    }

    /// <summary>追加一行并按大小轮转；任何失败都吞掉并返回 false。</summary>
    public static bool TryAppend(string path, string line, int maxBytes, int maxFiles)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var bytes = new UTF8Encoding(false).GetBytes(line + "\n");
            FileRotation.RotateIfNeeded(path, bytes.Length, new JsonlRotation(maxBytes, maxFiles));
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(fs.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                catch { }
            }
            fs.Write(bytes, 0, bytes.Length);
            return true;
        }
        catch { return false; }
    }

    /// <summary>读取日志尾部（合并轮转文件，旧→新），最多 <paramref name="maxLines"/> 行。</summary>
    public static List<string> ReadTail(string path, int maxLines)
    {
        var lines = new List<string>();
        foreach (var file in FileRotation.EnumerateWithRotations(path))
        {
            try { lines.AddRange(File.ReadLines(file)); }
            catch { }
        }
        if (maxLines > 0 && lines.Count > maxLines)
            return lines.GetRange(lines.Count - maxLines, maxLines);
        return lines;
    }
}
