using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 外部项目清单的进程内缓存与项目身份解析（v0.72.0）。
///
/// 为什么需要它：v0.71.0 的清单只在「项目」页里按 mtime 自缓存；租约 API（LeaseApiService）与
/// `lease run` 完全不知道外部项目 id。统一到这里后：
/// - 租约的 `project` 命中外部项目 id（忽略大小写）→ 规范化为清单里的规范 Id（项目身份统一）；
/// - 未命中 → 保留原样自由字符串（向后兼容）；
/// - 页面/CLI/租约读同一份清单结果（路径 + mtime 缓存，只在文件变化时重读）。
///
/// 只读本机文件；不写盘、不联网、不参与任何处置/保护判断。
/// </summary>
public sealed class ExternalProjectStore
{
    private readonly object _lock = new();
    private string? _path;
    private DateTime _mtimeUtc = DateTime.MinValue;
    private bool _existed;
    private bool _loaded;
    private ExternalProjectSourceResult _result = new() { Ok = false, Error = "not_found" };

    public ExternalProjectSourceResult Result
    {
        get { lock (_lock) return _result; }
    }

    public string? Path
    {
        get { lock (_lock) return _path; }
    }

    public DateTime MtimeUtc
    {
        get { lock (_lock) return _mtimeUtc; }
    }

    /// <summary>
    /// 按 mtime 缓存刷新清单：路径、文件存在性、最后修改时间都没变就复用上次结果。
    /// 返回当前结果（解析失败时 Ok=false + 短错误码，不抛异常）。
    /// </summary>
    public ExternalProjectSourceResult Refresh(string path)
    {
        lock (_lock)
        {
            DateTime mtime = DateTime.MinValue;
            bool existed = false;
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists) { existed = true; mtime = fi.LastWriteTimeUtc; }
            }
            catch { /* 路径非法：按不可读处理 */ }

            if (!_loaded
                || !string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)
                || mtime != _mtimeUtc
                || existed != _existed)
            {
                _result = existed
                    ? ExternalProjectSource.LoadFile(path)
                    : new ExternalProjectSourceResult { Ok = false, Error = "not_found" };
                _path = path;
                _mtimeUtc = mtime;
                _existed = existed;
                _loaded = true;
            }
            return _result;
        }
    }

    /// <summary>按项目 id 查找（忽略大小写、trim）；清单不可用或未命中返回 null。</summary>
    public ExternalProjectSpec? FindById(string? id)
    {
        lock (_lock) return ExternalProjectSource.FindById(_result.Projects, id);
    }

    /// <summary>
    /// 项目身份规范化：命中外部清单 id（忽略大小写）→ 清单里的规范 Id；
    /// 未命中 → 原样 trim/截断（自由字符串兼容）；空 → null。
    /// </summary>
    public string? CanonicalizeProject(string? project)
    {
        lock (_lock) return ExternalProjectSource.CanonicalizeProject(_result.Projects, project);
    }

    /// <summary>清单是否过期：文件存在且最后修改时间超过 <see cref="ExternalProjectSource.StaleAfterHours"/> 小时。</summary>
    public bool IsStale(DateTime nowUtc)
    {
        lock (_lock)
            return _existed && _mtimeUtc != DateTime.MinValue && ExternalProjectSource.IsStale(_mtimeUtc, nowUtc);
    }
}
