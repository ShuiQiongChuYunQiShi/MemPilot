using System.Text.Json.Serialization;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>项目来源。数值越大证据越强：Declared &gt; Manual &gt; Inferred。</summary>
public enum ProjectSource
{
    /// <summary>按进程树/安装目录/命令行推断——可能合错，只能用于统计与「建议」。</summary>
    Inferred = 0,
    /// <summary>用户手动标记。</summary>
    Manual = 1,
    /// <summary>程序通过租约 API 自己声明的项目名（最强证据）。</summary>
    Declared = 2,
}

/// <summary>项目里的一个进程身份（PID + 启动时间，防 PID 复用）。</summary>
public sealed class ProjectProcessKey
{
    public int Pid { get; set; }
    public DateTime StartTime { get; set; }
}

/// <summary>
/// 一个"项目"的资源账本条目（v0.61.0）。
///
/// 注意它能做什么、不能做什么：
/// - 内存：真实可腾挪，账本记声明量与实测量，缺口可用于建议；
/// - GPU / CPU：<see cref="Allocatable"/> 恒为 false——显存不能压缩、CPU 不能预留，
///   我们只**观测与记录**，任何"分配"承诺都是撒谎。
/// - 归组本身不授予处置权限：处置仍逐个进程过 DisposalGuard。
/// </summary>
public sealed class ProjectAccount
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>项目优先级（0–100）。缺省按分类推断，用户可覆盖。</summary>
    public int Priority { get; set; } = 50;
    public ProjectSource Source { get; set; } = ProjectSource.Inferred;
    /// <summary>归组依据（人可读，如 "installed program: C:\...\Chrome"）。</summary>
    public string Basis { get; set; } = "";
    public List<ProjectProcessKey> Processes { get; set; } = new();

    /// <summary>程序声明的需求（来自租约；未知为 null）。</summary>
    public double? DeclaredMemoryGb { get; set; }
    public double? DeclaredGpuGb { get; set; }
    public double? DeclaredCpuPct { get; set; }

    /// <summary>实测占用（不可用为 null，绝不用 0 冒充）。</summary>
    public long? ObservedMemoryBytes { get; set; }
    public long? ObservedGpuBytes { get; set; }
    public double? ObservedCpuPct { get; set; }

    /// <summary>GPU/CPU 只观测不分配；保留字段是为了让下游 UI/建议不会误以为可以"预留"。</summary>
    public bool Allocatable => false;

    public DateTime UpdatedUtc { get; set; }

    [JsonIgnore] public int ProcessCount => Processes.Count;

    /// <summary>声明与实测的缺口（GB）；缺任一侧为 null。</summary>
    [JsonIgnore]
    public double? MemoryShortfallGb => DeclaredMemoryGb is { } d && ObservedMemoryBytes is { } o
        ? Math.Round(Math.Max(0, d - o / 1073741824.0), 2)
        : null;
}

/// <summary>
/// 项目归组（v0.61.0，纯函数）。
///
/// 证据分级（每条都写进 Basis，可解释）：
/// 1. Declared：租约声明 project + requesterPid 子树；
/// 2. Manual：用户手动标记；
/// 3. Inferred：安装目录（ProgramCatalog）优先，其次进程树根。
///
/// 关键约束：未归组进程也会成为"单项项目"（自己的树根），否则大量第三方程序会从账本里消失。
/// 归组只用于统计和建议；多进程应用不会被因此允许整体挂起。
/// </summary>
public static class ProjectGrouper
{
    private const double Gb = 1073741824.0;

    private sealed record Owner(string Key, string Name, ProjectSource Source, string Basis);

    public static List<ProjectAccount> Build(
        IReadOnlyList<ProcessInfo> procs,
        IEnumerable<(string project, int rootPid, double? declaredGb)>? declared = null,
        IReadOnlyDictionary<string, List<int>>? manual = null,
        Func<string?, InstalledProgram?>? findByPath = null,
        GpuMemorySnapshot? gpu = null,
        IReadOnlyDictionary<string, int>? priorityOverrides = null,
        DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var byPid = new Dictionary<int, ProcessInfo>();
        foreach (var p in procs)
            if (p.Pid > 0) byPid.TryAdd(p.Pid, p);

        var owner = new Dictionary<int, Owner>();
        var declaredGb = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        // 1) 声明：最高证据，先占位
        if (declared != null)
        {
            foreach (var (project, rootPid, gb) in declared)
            {
                if (string.IsNullOrWhiteSpace(project)) continue;
                var name = project.Trim();
                if (gb is { } g) declaredGb[name] = g;
                if (rootPid <= 0) continue;
                foreach (var pid in ProcessTreeBuilder.BuildSubtreePids(procs, rootPid))
                    if (byPid.ContainsKey(pid))
                        owner[pid] = new Owner("declared:" + name, name, ProjectSource.Declared,
                            $"declared by lease (pid {rootPid})");
            }
        }

        // 2) 手动标记
        if (manual != null)
        {
            foreach (var (project, pids) in manual)
            {
                if (string.IsNullOrWhiteSpace(project)) continue;
                foreach (var pid in pids)
                    if (byPid.ContainsKey(pid) && !owner.ContainsKey(pid))
                        owner[pid] = new Owner("manual:" + project, project.Trim(), ProjectSource.Manual,
                            "marked by user");
            }
        }

        // 3) 推断：安装目录 → 进程树根
        foreach (var p in byPid.Values)
        {
            if (owner.ContainsKey(p.Pid)) continue;
            InstalledProgram? prog = null;
            try { prog = findByPath?.Invoke(p.ExecutablePath); } catch { /* 清单查询失败不影响归组 */ }
            if (prog != null && !string.IsNullOrWhiteSpace(prog.InstallLocation))
            {
                var key = "inst:" + prog.InstallLocation!.Trim().ToLowerInvariant();
                var name = string.IsNullOrWhiteSpace(prog.DisplayName) ? p.Name : prog.DisplayName!;
                owner[p.Pid] = new Owner(key, name, ProjectSource.Inferred, "installed program: " + prog.InstallLocation);
                continue;
            }
            var root = RootOf(p, byPid);
            owner[p.Pid] = new Owner(
                $"tree:{root.Pid}:{root.StartTime.Ticks}", root.Name, ProjectSource.Inferred,
                $"process tree root {root.Name} (pid {root.Pid})");
        }

        // 4) 聚合
        var result = new List<ProjectAccount>();
        foreach (var g in byPid.Values.GroupBy(p => owner[p.Pid].Key))
        {
            var first = g.First();
            var o = owner[first.Pid];
            var pids = g.Select(p => p.Pid).ToList();

            long? gpuBytes = null;
            if (gpu != null && gpu.ProcessDedicatedAvailable)
            {
                long sum = 0;
                foreach (var pid in pids)
                    if (gpu.ProcessDedicated.TryGetValue(pid, out var v)) sum += v;
                gpuBytes = sum;
            }

            double cpu = 0;
            foreach (var p in g) cpu += Math.Max(0, p.Memory.CpuPercent);

            var priority = priorityOverrides != null && priorityOverrides.TryGetValue(o.Name, out var ov)
                ? Math.Clamp(ov, 0, 100)
                : DefaultPriority(o.Source, first.Category);

            result.Add(new ProjectAccount
            {
                Id = StableId(o.Key),
                Name = o.Name,
                Priority = priority,
                Source = o.Source,
                Basis = o.Basis,
                Processes = g.Select(p => new ProjectProcessKey { Pid = p.Pid, StartTime = p.StartTime }).ToList(),
                DeclaredMemoryGb = declaredGb.TryGetValue(o.Name, out var dg) ? dg : null,
                ObservedMemoryBytes = g.Sum(p => Math.Max(0, p.Memory.CommitBytes)),
                ObservedGpuBytes = gpuBytes,
                ObservedCpuPct = Math.Round(cpu, 1),
                UpdatedUtc = now,
            });
        }

        return result
            .OrderByDescending(p => p.Priority)
            .ThenByDescending(p => p.ObservedMemoryBytes ?? 0)
            .ToList();
    }

    /// <summary>默认优先级：按进程分类推断；声明型项目略高于普通推断。</summary>
    public static int DefaultPriority(ProjectSource source, ProcessCategory category) => category switch
    {
        ProcessCategory.SystemCritical or ProcessCategory.SystemService
            or ProcessCategory.SecuritySoftware or ProcessCategory.AntiCheat => 90,
        ProcessCategory.Game or ProcessCategory.GameLauncher => 80,
        ProcessCategory.DevTool or ProcessCategory.AiImageVideo => 70,
        ProcessCategory.ContainerVm => 60,
        ProcessCategory.BackgroundService => 40,
        ProcessCategory.Bloatware => 20,
        _ => source == ProjectSource.Declared ? 60 : 50,
    };

    private static ProcessInfo RootOf(ProcessInfo p, Dictionary<int, ProcessInfo> byPid)
    {
        var cur = p;
        var seen = new HashSet<int> { cur.Pid };
        while (cur.ParentPid > 0 && byPid.TryGetValue(cur.ParentPid, out var parent) && seen.Add(parent.Pid))
            cur = parent;
        return cur;
    }

    /// <summary>稳定 id（不能用 string.GetHashCode：.NET 每次启动随机化）。FNV-1a。</summary>
    private static string StableId(string key)
    {
        uint h = 2166136261;
        foreach (var ch in key) { h ^= ch; h *= 16777619; }
        return "proj_" + h.ToString("x8");
    }
}

/// <summary>
/// 项目账本的持久化与偏好（v0.61.0）。
///
/// 只持久化**用户偏好**（优先级覆盖、手动分组、忽略列表），不存每 tick 的观测快照——
/// 后者每秒都在变，写盘会把磁盘和 IO 都吃掉。观测值只在内存里给 UI 用。
/// </summary>
public sealed class ProjectCatalogService
{
    public sealed class State
    {
        public int SchemaVersion { get; set; } = 1;
        public Dictionary<string, int> PriorityByProject { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<int>> ManualGroups { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Dismissed { get; set; } = new();
        public DateTime UpdatedUtc { get; set; }
    }

    private readonly string? _path;
    private readonly object _lock = new();
    private State _state;
    private List<ProjectAccount> _current = new();

    public ProjectCatalogService(string? dataDirectory)
    {
        _path = string.IsNullOrEmpty(dataDirectory) ? null : Path.Combine(dataDirectory, "projects.json");
        _state = (_path != null ? JsonFileStore.Load<State>(_path) : null) ?? new State();
    }

    public IReadOnlyList<ProjectAccount> Current
    {
        get { lock (_lock) return _current.ToList(); }
    }

    public State Preferences
    {
        get { lock (_lock) return _state; }
    }

    /// <summary>用最新进程快照重建账本。纯内存，不写盘。</summary>
    public IReadOnlyList<ProjectAccount> Observe(
        IReadOnlyList<ProcessInfo> procs,
        IEnumerable<(string project, int rootPid, double? declaredGb)>? declared = null,
        Func<string?, InstalledProgram?>? findByPath = null,
        GpuMemorySnapshot? gpu = null,
        DateTime? nowUtc = null)
    {
        lock (_lock)
        {
            var built = ProjectGrouper.Build(procs, declared, _state.ManualGroups,
                findByPath, gpu, _state.PriorityByProject, nowUtc);
            _current = built.Where(p => !_state.Dismissed.Contains(p.Name)).ToList();
            return _current.ToList();
        }
    }

    public bool SetPriority(string name, int priority)
    {
        lock (_lock)
        {
            _state.PriorityByProject[name] = Math.Clamp(priority, 0, 100);
            _state.UpdatedUtc = DateTime.UtcNow;
        }
        return Save();
    }

    public bool MarkManual(string project, IEnumerable<int> pids)
    {
        lock (_lock)
        {
            if (!_state.ManualGroups.TryGetValue(project, out var list))
                _state.ManualGroups[project] = list = new List<int>();
            foreach (var pid in pids) if (!list.Contains(pid)) list.Add(pid);
            _state.UpdatedUtc = DateTime.UtcNow;
        }
        return Save();
    }

    public bool Dismiss(string name)
    {
        lock (_lock)
        {
            if (!_state.Dismissed.Contains(name)) _state.Dismissed.Add(name);
            _state.UpdatedUtc = DateTime.UtcNow;
        }
        return Save();
    }

    public bool Save()
    {
        lock (_lock)
        {
            if (_path == null) return true;
            return JsonFileStore.Save(_path, _state);
        }
    }
}
