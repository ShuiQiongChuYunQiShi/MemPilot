using MemPilot.Models;

namespace MemPilot.ViewModels;

/// <summary>
/// 未识别复核队列的一行（v0.89.0，T02）：按可执行文件路径聚合，同一程序多进程合成一行
/// （空路径回退进程名）。选一行操作覆盖该组全部进程（反馈按路径精确匹配，一次覆盖同路径全部）。
/// </summary>
public sealed class ReviewQueueRow
{
    /// <summary>聚合键：exe 路径（忽略大小写）；空路径时为进程名；都没有时回退 pid:{pid}。</summary>
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>展示名：多进程为「名称 ×N」，单进程为名称。</summary>
    public string DisplayName { get; init; } = "";
    public int ProcessCount { get; init; }
    public long TotalWorkingSetBytes { get; init; }
    public string Company { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    /// <summary>该组全部 PID（逗号分隔；展示/提示用）。</summary>
    public string PidText { get; init; } = "";
    public IReadOnlyList<ProcessInfo> Processes { get; init; } = Array.Empty<ProcessInfo>();
    /// <summary>代表进程（工作集最大的那个），用于标记/联网核实等动作。</summary>
    public ProcessInfo Representative { get; init; } = new();
}

/// <summary>复核队列聚合纯函数（v0.89.0）：只筛 Unknown 且未拒绝访问且**非自有项目**的进程。</summary>
public static class ReviewQueueBuilder
{
    public const int MaxRows = 15;

    public static List<ReviewQueueRow> Build(IEnumerable<ProcessInfo>? procs, int maxRows = MaxRows)
    {
        var result = new List<ReviewQueueRow>();
        if (procs == null) return result;

        var groups = new Dictionary<string, List<ProcessInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in procs)
        {
            if (p == null) continue;
            if (p.Category != ProcessCategory.Unknown || p.AccessDenied || p.IsOwnProject) continue;
            var path = (p.ExecutablePath ?? "").Trim();
            var name = (p.Name ?? "").Trim();
            var key = path.Length > 0 ? path : name.Length > 0 ? name : "pid:" + p.Pid;
            if (!groups.TryGetValue(key, out var list))
                groups[key] = list = new List<ProcessInfo>();
            list.Add(p);
        }

        foreach (var kv in groups)
        {
            var list = kv.Value
                .OrderByDescending(p => p.Memory.WorkingSetBytes)
                .ThenBy(p => p.Pid)
                .ToList();
            var rep = list[0];
            var name = string.IsNullOrWhiteSpace(rep.Name) ? kv.Key : rep.Name;
            var count = list.Count;
            result.Add(new ReviewQueueRow
            {
                Key = kv.Key,
                Name = name,
                DisplayName = count > 1 ? $"{name} ×{count}" : name,
                ProcessCount = count,
                TotalWorkingSetBytes = list.Sum(p => Math.Max(0L, p.Memory.WorkingSetBytes)),
                Company = list.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.Company))?.Company ?? "",
                ExecutablePath = rep.ExecutablePath ?? "",
                PidText = string.Join(", ", list.Select(p => p.Pid)),
                Processes = list,
                Representative = rep,
            });
        }

        return result
            .OrderByDescending(r => r.TotalWorkingSetBytes)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, maxRows))
            .ToList();
    }
}
