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

/// <summary>某条租约对项目声明的优先级（v0.69.0）。同一项目可有多条，分别展示、不互相覆盖。</summary>
public sealed record ProjectPriorityRequest(string Source, int Priority);

/// <summary>
/// 一条租约声明（v0.69.0）：项目名 + 根进程身份 + 声明量与优先级。
/// RootPid ≤ 0 表示无根声明：不按名称绑定任何进程（避免同名误绑），由调用方决定是否只观察。
/// </summary>
public sealed record LeaseDeclaration(
    string Project, int RootPid, double? DeclaredGb, int? Priority = null,
    string? LeaseId = null, DateTime? RootStartTime = null);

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
    /// <summary>项目排序/展示用的有效优先级（0–100）：用户偏好优先，其次请求声明，最后按分类推断。</summary>
    public int Priority { get; set; } = 50;
    /// <summary>用户的「项目偏好」优先级（v0.69.0，null = 未设置）。与租约请求分开显示、不互相覆盖。</summary>
    public int? PreferencePriority { get; set; }
    /// <summary>活跃租约对该项目的请求优先级（v0.69.0，按声明逐条展示）。</summary>
    public List<ProjectPriorityRequest> PriorityRequests { get; set; } = new();
    /// <summary>绑定到本项目的租约 id（v0.69.0）：同名项目用租约 id 区分归属，不靠名字猜。</summary>
    public List<string> LeaseIds { get; set; } = new();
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
        DateTime? nowUtc = null,
        IEnumerable<LeaseDeclaration>? leaseDeclarations = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var byPid = new Dictionary<int, ProcessInfo>();
        foreach (var p in procs)
            if (p.Pid > 0) byPid.TryAdd(p.Pid, p);

        var owner = new Dictionary<int, Owner>();
        // key = 稳定项目标识（含根进程身份），同名但不同根的声明不会被合并。
        var declaredGb = new Dictionary<string, double>(StringComparer.Ordinal);
        var priorityRequests = new Dictionary<string, List<ProjectPriorityRequest>>(StringComparer.Ordinal);
        var leaseIdsByKey = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        void BindDeclaration(string project, int rootPid, double? gb, int? priority,
            string? leaseId, DateTime? rootStartTime)
        {
            if (string.IsNullOrWhiteSpace(project)) return;
            var name = project.Trim();
            // v0.69.0（A03）：拒绝仅凭名称把无根声明绑定到同名进程；无根声明不占任何进程。
            if (rootPid <= 0) return;
            if (!byPid.TryGetValue(rootPid, out var root)) return;   // 根已退出：不得转给同名/新身份
            if (rootStartTime is { } expected &&
                root.StartTime.ToUniversalTime() != expected.ToUniversalTime()) return;   // PID 复用
            var key = $"declared:{name}:{rootPid}:{root.StartTime.Ticks}";
            foreach (var pid in ProcessTreeBuilder.BuildSubtreePids(procs, rootPid))
                if (byPid.ContainsKey(pid) && !owner.ContainsKey(pid))
                    owner[pid] = new Owner(key, name, ProjectSource.Declared,
                        $"declared by lease (pid {rootPid})");
            if (gb is { } g)
                declaredGb[key] = declaredGb.TryGetValue(key, out var cur) ? Math.Max(cur, g) : g;
            if (priority is { } pr)
            {
                if (!priorityRequests.TryGetValue(key, out var list))
                    priorityRequests[key] = list = new List<ProjectPriorityRequest>();
                list.Add(new ProjectPriorityRequest(leaseId ?? name, pr));
            }
            if (!string.IsNullOrEmpty(leaseId))
            {
                if (!leaseIdsByKey.TryGetValue(key, out var ids))
                    leaseIdsByKey[key] = ids = new List<string>();
                if (!ids.Contains(leaseId!)) ids.Add(leaseId!);
            }
        }

        // 1) 声明：最高证据，先占位
        if (declared != null)
        {
            foreach (var (project, rootPid, gb) in declared)
                BindDeclaration(project, rootPid, gb, priority: null, leaseId: null, rootStartTime: null);
        }
        if (leaseDeclarations != null)
        {
            foreach (var d in leaseDeclarations)
                BindDeclaration(d.Project, d.RootPid, d.DeclaredGb, d.Priority, d.LeaseId, d.RootStartTime);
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

            int? preference = priorityOverrides != null && priorityOverrides.TryGetValue(o.Name, out var ov)
                ? Math.Clamp(ov, 0, 100)
                : null;
            var requests = priorityRequests.TryGetValue(o.Key, out var reqs) ? reqs : new List<ProjectPriorityRequest>();
            int priority = preference
                ?? (requests.Count > 0 ? Math.Clamp(requests.Max(r => r.Priority), 0, 100)
                    : DefaultPriority(o.Source, first.Category));

            result.Add(new ProjectAccount
            {
                Id = StableId(o.Key),
                Name = o.Name,
                Priority = priority,
                PreferencePriority = preference,
                PriorityRequests = requests,
                LeaseIds = leaseIdsByKey.TryGetValue(o.Key, out var ids) ? ids : new List<string>(),
                Source = o.Source,
                Basis = o.Basis,
                Processes = g.Select(p => new ProjectProcessKey { Pid = p.Pid, StartTime = p.StartTime }).ToList(),
                DeclaredMemoryGb = declaredGb.TryGetValue(o.Key, out var dg) ? dg : null,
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
        DateTime? nowUtc = null,
        IEnumerable<LeaseDeclaration>? leaseDeclarations = null)
    {
        lock (_lock)
        {
            var built = ProjectGrouper.Build(procs, declared, _state.ManualGroups,
                findByPath, gpu, _state.PriorityByProject, nowUtc, leaseDeclarations);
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
