using System.Globalization;

namespace MemPilot.Contracts;

/// <summary>v0.95.0：按大小轮转的 JSONL/日志上限配置（旧文件保留 <c>.1</c>..<c>.N</c>）。</summary>
public sealed record JsonlRotation(int MaxBytes, int MaxFiles)
{
    public static readonly JsonlRotation Default = new(FileRotation.DefaultMaxJsonlBytes, FileRotation.DefaultMaxJsonlFiles);
}

/// <summary>
/// v0.95.0：单文件大小轮转（v0.106.0 迁入共享 Contracts 库）。
/// 超出上限时把当前文件改名为 <c>.1</c>，依次后移并删除最旧一份。
/// 全部操作容错：失败不抛异常（日志/记录写入失败不应拖垮采样或策略）。
/// </summary>
public static class FileRotation
{
    public const int DefaultLogMaxBytes = 1024 * 1024;
    public const int DefaultLogMaxFiles = 3;
    public const int DefaultMaxJsonlBytes = 16 * 1024 * 1024;
    public const int DefaultMaxJsonlFiles = 3;
    public const int MinBytes = 16 * 1024;
    public const int MaxBytes = 512 * 1024 * 1024;
    public const int MinFiles = 1;
    public const int MaxFiles = 20;

    /// <summary>若追加 <paramref name="incomingBytes"/> 后超过上限则先轮转；返回是否发生了轮转。</summary>
    public static bool RotateIfNeeded(string path, int incomingBytes, JsonlRotation rotation)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var length = new FileInfo(path).Length;
            if (length <= 0 || length + incomingBytes <= rotation.MaxBytes) return false;
            RotateNow(path, rotation.MaxFiles);
            return true;
        }
        catch { return false; }
    }

    /// <summary>立即轮转：当前文件改名为 .1，旧编号依次后移，超过 maxFiles 的最旧一份被覆盖。</summary>
    public static void RotateNow(string path, int maxFiles)
    {
        // 降序改名并覆盖最旧一份：maxFiles 即保留的旧文件份数。
        for (int i = maxFiles - 1; i >= 1; i--)
        {
            var src = path + "." + i.ToString(CultureInfo.InvariantCulture);
            if (!File.Exists(src)) continue;
            var dst = path + "." + (i + 1).ToString(CultureInfo.InvariantCulture);
            File.Move(src, dst, overwrite: true);
        }
        File.Move(path, path + ".1", overwrite: true);
    }

    /// <summary>
    /// 返回按时间从旧到新排列的文件列表：轮转文件（编号大→小）在前，当前文件在后。
    /// 文件不存在时返回空列表。
    /// </summary>
    public static IReadOnlyList<string> EnumerateWithRotations(string path)
    {
        var list = new List<string>();
        try
        {
            var dir = Path.GetDirectoryName(path);
            var name = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && name.Length > 0)
            {
                var rotated = new List<(int Index, string File)>();
                // 不用通配符："name.*" 在 Windows 上会连基文件一起匹配（后缀切片越界会吞掉整个列表）。
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var fileName = Path.GetFileName(file);
                    if (fileName.Length <= name.Length + 1 || !fileName.StartsWith(name + ".", StringComparison.Ordinal))
                        continue;
                    var suffix = fileName[(name.Length + 1)..];
                    if (int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) && idx >= 1)
                        rotated.Add((idx, file));
                }
                foreach (var r in rotated.OrderByDescending(r => r.Index)) list.Add(r.File);
            }
            if (File.Exists(path)) list.Add(path);
        }
        catch { }
        return list;
    }
}
