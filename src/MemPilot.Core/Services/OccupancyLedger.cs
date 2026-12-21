using System.Globalization;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>占用账本里一行：一个项目或一个应用族（v0.76.0，纯数据）。</summary>
public sealed class OccupancyRow
{
    /// <summary>行键：<c>project:&lt;id&gt;</c> 或 <c>app:&lt;familyKey&gt;</c>。</summary>
    public string Key { get; set; } = "";
    /// <summary>project / app（不本地化，XAML 用）。</summary>
    public string Kind { get; set; } = "app";
    public string DisplayName { get; set; } = "";
    public int ProcessCount { get; set; }
    public long TotalWorkingSetBytes { get; set; }
    public long TotalCommitBytes { get; set; }
    /// <summary>不可用为 null（不伪造 0）。</summary>
    public long? GpuBytes { get; set; }
    public double? CpuPercent { get; set; }
    /// <summary>归属进程明细（按工作集降序）。</summary>
    public List<OccupancyProcess> Processes { get; set; } = new();
    public bool HasIdentityMatch { get; set; }
}

/// <summary>占用账本里的一行里的一个进程（v0.76.0）。</summary>
public sealed class OccupancyProcess
{
    public ProcessInfo Process { get; set; } = new();
    public string Name { get; set; } = "";
    public int Pid { get; set; }
    public long WorkingSetBytes { get; set; }
    /// <summary>归属依据：项目用 unit/path/cmdline/port/tree；应用族用 family:pkg 或 family:name 或 family:publisher。</summary>
    public string Basis { get; set; } = "none";
    /// <summary>进程启动时间（UTC；读不到为 null）。</summary>
    public DateTime? StartTimeUtc { get; set; }
    public long? GpuBytes { get; set; }
    public double? CpuPercent { get; set; }
}

/// <summary>占用账本快照（v0.76.0）。</summary>
public sealed class OccupancyLedgerSnapshot
{
    public List<OccupancyRow> Rows { get; set; } = new();
}

/// <summary>
/// 统一占用账本（v0.76.0，纯函数、无 IO、不执行动作、不读系统）。
///
/// 输入：当前进程快照 + 码头外部项目清单（可为 null/空）+ 显存快照（可选）+ 本机监听端口表（可选）+ 时间。
/// 归属顺序（一行只进一个对象、一个 PID 只进一行）：
/// 1. <see cref="ExternalProjectLedger.Observe"/> 的外部项目归属（unit → path → cmdline → port → tree）优先；
/// 2. 未归属外部项目的进程用 <see cref="AppIdentityCatalog.Resolve"/> 归应用族（MultiProcessApps + download-guard 身份目录）；
/// 3. 其余进程不进入账本（不猜）。
///
/// 排序：工作集降序。空输入返回空快照。不修改任何进程、不写任何文件。
/// </summary>
public static class OccupancyLedger
{
    public const string KindProject = "project";
    public const string KindApp = "app";

    public static OccupancyLedgerSnapshot Build(
        IReadOnlyList<ProcessInfo>? procs,
        IReadOnlyList<ExternalProjectSpec>? externalSpecs,
        GpuMemorySnapshot? gpu = null,
        IReadOnlyDictionary<int, HashSet<int>>? listeningPortsByPid = null,
        DateTime? nowUtc = null,
        bool cpuMeasured = true)
    {
        var snapshot = new OccupancyLedgerSnapshot();
        if (procs == null || procs.Count == 0) return snapshot;

        var now = nowUtc ?? DateTime.UtcNow;
        var byPid = new Dictionary<int, ProcessInfo>();
        foreach (var p in procs)
            if (p != null && p.Pid > 0) byPid.TryAdd(p.Pid, p);

        var projectPids = new HashSet<int>();
        var rows = new List<OccupancyRow>();
        var rowByKey = new Dictionary<string, OccupancyRow>(StringComparer.OrdinalIgnoreCase);

        // 1) 外部项目（复用 ExternalProjectLedger，仅当有清单时）
        if (externalSpecs != null && externalSpecs.Count > 0)
        {
            var observations = ExternalProjectLedger.Observe(procs, externalSpecs, gpu, listeningPortsByPid, cpuMeasured);
            foreach (var o in observations)
            {
                if (!o.Running || o.Processes.Count == 0) continue;
                var key = "project:" + o.Id;
                var row = new OccupancyRow
                {
                    Key = key,
                    Kind = KindProject,
                    DisplayName = string.IsNullOrWhiteSpace(o.Name) ? o.Id : o.Name,
                    ProcessCount = o.ProcessCount,
                    TotalWorkingSetBytes = o.WorkingSetBytes ?? 0,
                    TotalCommitBytes = o.PrivateBytes ?? 0,
                    GpuBytes = o.GpuBytes,
                    CpuPercent = o.CpuPercent,
                    HasIdentityMatch = true,
                };
                foreach (var op in o.Processes)
                {
                    projectPids.Add(op.Pid);
                    if (!byPid.TryGetValue(op.Pid, out var live)) continue;
                    row.Processes.Add(new OccupancyProcess
                    {
                        Process = live,
                        Name = live.Name,
                        Pid = live.Pid,
                        WorkingSetBytes = Math.Max(0L, op.WorkingSetBytes),
                        Basis = string.IsNullOrWhiteSpace(op.Basis) ? "none" : op.Basis,
                        StartTimeUtc = op.StartTimeUtc,
                        GpuBytes = op.GpuBytes,
                        CpuPercent = op.CpuPercent,
                    });
                }
                if (row.Processes.Count == 0) continue;
                row.Processes = row.Processes.OrderByDescending(x => x.WorkingSetBytes).ThenBy(x => x.Pid).ToList();
                rowByKey[key] = row;
                rows.Add(row);
            }
        }

        // 2) 应用族（未被项目归属的进程）
        var appGroups = new Dictionary<string, List<(ProcessInfo Live, AppIdentityMatch Match, string Basis)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in byPid.Values)
        {
            if (projectPids.Contains(p.Pid)) continue;
            var match = AppIdentityCatalog.Resolve(p.Name, p.Company, p.SignatureSubject, now);
            if (match == null) continue;
            if (!appGroups.TryGetValue(match.FamilyKey, out var list))
                appGroups[match.FamilyKey] = list = new List<(ProcessInfo, AppIdentityMatch, string)>();
            list.Add((p, match, match.Source == AppIdentitySource.MultiProcess ? "family:multi" : "family:dg"));
        }

        foreach (var kv in appGroups)
        {
            var list = kv.Value;
            var display = list[0].Match.DisplayName;
            var key = "app:" + kv.Key;
            var row = new OccupancyRow
            {
                Key = key,
                Kind = KindApp,
                DisplayName = display,
                ProcessCount = list.Count,
                HasIdentityMatch = true,
            };
            long ws = 0, commit = 0;
            long? gpuSum = null;
            double cpuSum = 0;
            bool cpuAll = cpuMeasured;
            foreach (var (live, _, basis) in list)
            {
                var w = Math.Max(0L, live.Memory.WorkingSetBytes);
                var c = Math.Max(0L, live.Memory.CommitBytes);
                ws += w;
                commit += c;
                long? g = null;
                if (gpu is { ProcessDedicatedAvailable: true } && gpu.ProcessDedicated.TryGetValue(live.Pid, out var gv))
                {
                    g = Math.Max(0L, gv);
                    gpuSum = (gpuSum ?? 0) + g.Value;
                }
                if (cpuMeasured) cpuSum += Math.Max(0.0, live.Memory.CpuPercent);
                else cpuAll = false;

                row.Processes.Add(new OccupancyProcess
                {
                    Process = live,
                    Name = live.Name,
                    Pid = live.Pid,
                    WorkingSetBytes = w,
                    Basis = basis,
                    StartTimeUtc = ToUtcOrNull(live.StartTime),
                    GpuBytes = g,
                    CpuPercent = cpuMeasured ? Math.Round(Math.Max(0.0, live.Memory.CpuPercent), 1) : null,
                });
            }
            row.TotalWorkingSetBytes = ws;
            row.TotalCommitBytes = commit;
            row.GpuBytes = gpuSum;
            row.CpuPercent = cpuAll ? Math.Round(cpuSum, 1) : null;
            row.Processes = row.Processes.OrderByDescending(x => x.WorkingSetBytes).ThenBy(x => x.Pid).ToList();
            rowByKey[key] = row;
            rows.Add(row);
        }

        snapshot.Rows = rows
            .OrderByDescending(r => r.TotalWorkingSetBytes)
            .ThenBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return snapshot;
    }

    /// <summary>
    /// 把账本的某一行转成可交给 <see cref="KillPlan"/> 的候选（PID + 名称 + 依据 + 启动时间，及 live ProcessInfo 引用）。
    /// </summary>
    public static List<KillCandidate> ToKillCandidates(OccupancyRow? row)
    {
        var list = new List<KillCandidate>();
        if (row == null) return list;
        foreach (var p in row.Processes)
        {
            list.Add(new KillCandidate(p.Pid, p.Name, p.Basis, p.StartTimeUtc, p.Process));
        }
        return list;
    }

    private static DateTime? ToUtcOrNull(DateTime t)
    {
        if (t == DateTime.MinValue) return null;
        return t.Kind == DateTimeKind.Utc ? t : t.ToUniversalTime();
    }

    /// <summary>本地化用的依据键前缀（app 行：family:multi / family:dg）。</summary>
    public static string BasisLabelKey(string basis) => basis switch
    {
        "family:multi" => "Projects_Basis_family_multi",
        "family:dg" => "Projects_Basis_family_dg",
        _ => "Projects_Basis_" + basis
    };

    /// <summary>方便诊断/测试：把行键拆成 (Kind, Id)。</summary>
    public static (string Kind, string Id) ParseKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return ("", "");
        var i = key.IndexOf(':');
        if (i <= 0) return ("", key);
        return (key[..i], key[(i + 1)..]);
    }
}
