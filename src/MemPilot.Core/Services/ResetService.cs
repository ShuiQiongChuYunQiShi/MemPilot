using System.IO;

namespace MemPilot.Services;

/// <summary>
/// 出厂重置的逐项结果（v0.68.0）。旧实现直接把三处 File.Delete 包在空 catch 里，
/// 无论成功失败都弹"已重置"——被占用/权限不足的文件会被静默留下。
/// </summary>
public sealed record ResetOutcome(
    IReadOnlyList<string> Removed,
    IReadOnlyList<(string File, string Error)> Failed)
{
    public bool AllRemoved => Failed.Count == 0;
}

/// <summary>
/// 出厂重置（v0.68.0）：只删除本工具明确声明的状态文件，并如实报告每一项结果。
///
/// 边界：不删除 decisions/killed/suspended/history/日志等恢复与审计数据——它们不是
/// "配置"，删掉会让挂起记录与恢复义务一起消失。想彻底清除请删除整个数据目录。
/// </summary>
public static class ResetService
{
    /// <summary>`/reset` 的默认名单（与既有文案和帮助保持一致）。</summary>
    public static readonly string[] DefaultFiles = { "config.json", "feedback.json", "audit.json" };

    public static ResetOutcome Run(string dataDir, IEnumerable<string> files)
    {
        var removed = new List<string>();
        var failed = new List<(string, string)>();
        foreach (var file in files)
        {
            var path = Path.Combine(dataDir, file);
            try
            {
                if (!File.Exists(path)) continue;   // 不存在不算失败
                File.Delete(path);
                removed.Add(file);
            }
            catch (Exception ex)
            {
                failed.Add((file, ex.Message));
            }
        }
        return new ResetOutcome(removed, failed);
    }
}
