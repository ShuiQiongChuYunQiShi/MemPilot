using System.IO;

namespace MemPilot.Services;

/// <summary>
/// 数据目录解析（v0.25.0，从 App.ResolveDataDir 提取到 Core）。
///
/// 为什么搬进来：`mempilot lease run` 是命令行模式，不启动 WPF，但需要和 GUI 读同一个
/// 数据目录（token / config / history）。两份实现迟早漂移——而漂移的后果是"读不到令牌"这种
/// 让人查半天的故障。
///
/// 顺序与旧实现完全一致：AppData → LocalAppData → exe 同级 data → %TEMP%。
/// 已存在但不可写的目录会被跳过（比如受限的 AppData）。
/// </summary>
public static class MemPilotPaths
{
    private static string? _resolved;

    /// <summary>
    /// v0.67.0：显式数据目录覆盖（测试 / 便携模式）。
    /// Windows 上 `GetFolderPath(ApplicationData)` 走 SHGetKnownFolderPath，
    /// **不受 APPDATA 环境变量影响**，所以测试无法靠改 APPDATA 重定向数据目录
    /// （旧的 CLI 零副作用测试因此在断言一个产品根本不会用的目录）。
    /// </summary>
    private static string? DataDirOverride()
    {
        var v = Environment.GetEnvironmentVariable("MEMPILOT_DATA_DIR");
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }

    private static string[] Candidates()
    {
        var list = new List<string>();
        var o = DataDirOverride();
        if (o != null) list.Add(o);
        list.AddRange(new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MemPilot"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MemPilot"),
            Path.Combine(AppContext.BaseDirectory, "data"),
            Path.Combine(Path.GetTempPath(), "MemPilot")
        });
        return list.ToArray();
    }

    /// <summary>
    /// 只读解析（v0.54.0）：同样的候选顺序，但**不创建目录、不写探测文件**。
    /// `--metrics` / `network export` 这类入口必须保持零副作用，不能用可写版。
    /// </summary>
    public static string ResolveDataDirReadOnly()
    {
        if (_resolved != null) return _resolved;
        // An explicit override is authoritative even when the directory does not
        // exist yet: read-only callers must not silently fall back to the real
        // user data directory (and then assert against the wrong path).
        var o = DataDirOverride();
        if (o != null) return o;
        var candidates = Candidates();
        foreach (var c in candidates)
            if (Directory.Exists(c)) return c;
        return candidates[0];   // 与可写解析的首选一致
    }

    /// <summary>解析并缓存数据目录。首次调用会顺带把 Diag 的日志路径指向该目录。</summary>
    public static string ResolveDataDir()
    {
        if (_resolved != null) return _resolved;

        var candidates = Candidates();

        foreach (var c in candidates)
        {
            try
            {
                Directory.CreateDirectory(c);
                var test = Path.Combine(c, ".writetest");
                File.WriteAllText(test, "x");
                File.Delete(test);
                // 落盘失败诊断（JsonFileStore）写这里；只在首次可用目录时确定
                if (Helpers.Diag.LogPath == null)
                    Helpers.Diag.LogPath = Path.Combine(c, "diag.log");
                _resolved = c;
                return c;
            }
            catch { }
        }

        _resolved = candidates[^1];
        return _resolved;
    }
}
