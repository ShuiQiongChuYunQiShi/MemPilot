using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 外部项目清单的一条单元进程声明（v0.71.0）。
/// <paramref name="StartTimeUtc"/> 为 null 表示导出方只有 PID、无法校验复用（v0.106.0/D28 起
/// 这类 unit 不再归属：没有启动时间就无法排除 PID 复用，宁可少归属）。
/// </summary>
public sealed record ExternalUnitPid(int Pid, DateTime? StartTimeUtc);

/// <summary>外部项目清单里的一个单元（v0.71.0；例如 code 里的 unit）。</summary>
public sealed class ExternalUnit
{
    public string Id { get; set; } = "";
    public List<ExternalUnitPid> Pids { get; set; } = new();
}

/// <summary>外部项目清单里的一个项目条目（v0.71.0，只读观测；契约见 docs/PROJECT-SOURCE.md）。</summary>
public sealed class ExternalProjectSpec
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Kind { get; set; }
    public string? Root { get; set; }
    /// <summary>内存预算（MB，1 MB = 1024×1024 bytes，与码头 memBudgetMb/rssMb 同口径）。不可用为 null。</summary>
    public double? MemoryBudgetMb { get; set; }
    /// <summary>显存预算（MB）；不可用为 null。</summary>
    public double? VramBudgetMb { get; set; }
    public List<int> Ports { get; set; } = new();
    /// <summary>项目默认优先级（v0.99.0，0–100；null = 未设，回落策略规则/50）。</summary>
    public int? Priority { get; set; }
    /// <summary>服务自动附着（v0.99.0）：true 时宿主按导出端口找监听 pid 自动建 Service=true 租约。</summary>
    public bool ServiceAttach { get; set; }
    public List<ExternalUnit> Units { get; set; } = new();
}

/// <summary>
/// 外部项目清单解析结果（v0.71.0）。失败时 <see cref="Ok"/> 为 false 且 <see cref="Error"/> 是
/// 短错误码（not_found / too_large / invalid_json / missing_schema / unsupported_schema /
/// missing_projects / too_many_projects），绝不抛异常。
/// </summary>
public sealed class ExternalProjectSourceResult
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public IReadOnlyList<ExternalProjectSpec> Projects { get; init; } = Array.Empty<ExternalProjectSpec>();
    public string? GeneratedAt { get; init; }
    public string? DeclaredSource { get; init; }
    /// <summary>清单文件最后修改时间（UTC；v0.72.0，仅 LoadFile 设置；Parse 无此信息为 null）。</summary>
    public DateTime? FileMtimeUtc { get; init; }
}

/// <summary>
/// 外部项目清单（v0.71.0）的加载与解析。
///
/// 第一轮来源是码头导出的只读 JSON（tools/wharf-projects-export.py），但契约与码头无关：
/// 任何工具都可以生成同格式文件。只读本机文件；不联网、不写盘；未知字段忽略、
/// 缺省字段为 null/空；schemaVersion 只接受 1。
/// </summary>
public static class ExternalProjectSource
{
    public const int SupportedSchemaVersion = 1;
    public const int MaxBytes = 4 * 1024 * 1024;
    public const int MaxProjects = 2000;

    /// <summary>配置了路径就用它，否则用数据目录下的 external-projects.json（同样只读，不存在则 not_found）。</summary>
    public static string ResolveDefaultPath(string? configured, string dataDir)
    {
        var c = (configured ?? "").Trim();
        return c.Length > 0 ? c : Path.Combine(dataDir, "external-projects.json");
    }

    /// <summary>清单超过该小时数未更新视为过期（v0.72.0；只用于提示，不改变数据）。</summary>
    public const double StaleAfterHours = 24;

    /// <summary>按项目 id 查找（trim + 忽略大小写）；空/未命中返回 null。</summary>
    public static ExternalProjectSpec? FindById(IReadOnlyList<ExternalProjectSpec> projects, string? id)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0) return null;
        for (int i = 0; i < projects.Count; i++)
            if (string.Equals(projects[i].Id, key, StringComparison.OrdinalIgnoreCase)) return projects[i];
        return null;
    }

    /// <summary>
    /// 把租约/声明里的 project 规范化为项目 id（v0.72.0）：命中外部清单 id（忽略大小写）→ 清单里的
    /// 规范 Id；未命中 → 原样 trim/截断（自由字符串向后兼容）；空/空白 → null。
    /// </summary>
    public static string? CanonicalizeProject(IReadOnlyList<ExternalProjectSpec> projects, string? project)
    {
        var spec = FindById(projects, project);
        return spec != null ? spec.Id : LeaseManager.NormalizeProject(project);
    }

    /// <summary>清单最后更新时间距今超过 <see cref="StaleAfterHours"/> 小时即过期；无时间戳返回 false。</summary>
    public static bool IsStale(DateTime? lastUpdatedUtc, DateTime nowUtc)
        => lastUpdatedUtc is { } t && (nowUtc.ToUniversalTime() - t.ToUniversalTime()) > TimeSpan.FromHours(StaleAfterHours);

    public static ExternalProjectSourceResult LoadFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Fail("not_configured");
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return Fail("not_found");
            if (fi.Length > MaxBytes) return Fail("too_large");
            var parsed = Parse(File.ReadAllText(path));
            return new ExternalProjectSourceResult
            {
                Ok = parsed.Ok,
                Error = parsed.Error,
                Projects = parsed.Projects,
                GeneratedAt = parsed.GeneratedAt,
                DeclaredSource = parsed.DeclaredSource,
                FileMtimeUtc = fi.LastWriteTimeUtc
            };
        }
        catch (FileNotFoundException) { return Fail("not_found"); }
        catch (DirectoryNotFoundException) { return Fail("not_found"); }
        catch (Exception ex) { return Fail("read_failed: " + ex.GetType().Name); }
    }

    public static ExternalProjectSourceResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Fail("empty");
        if (json.Length > MaxBytes) return Fail("too_large");
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Fail("invalid_root");
            if (!root.TryGetProperty("schemaVersion", out var sv)
                || sv.ValueKind != JsonValueKind.Number || !sv.TryGetInt32(out var ver))
                return Fail("missing_schema");
            if (ver != SupportedSchemaVersion) return Fail($"unsupported_schema: {ver}");

            if (!root.TryGetProperty("projects", out var pj) || pj.ValueKind != JsonValueKind.Array)
                return Fail("missing_projects");
            if (pj.GetArrayLength() > MaxProjects) return Fail("too_many_projects");

            var list = new List<ExternalProjectSpec>();
            foreach (var item in pj.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var id = GetString(item, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                var name = GetString(item, "name");
                list.Add(new ExternalProjectSpec
                {
                    Id = id!.Trim(),
                    Name = string.IsNullOrWhiteSpace(name) ? id.Trim() : name!.Trim(),
                    Kind = GetString(item, "kind"),
                    Root = TrimOrNull(GetString(item, "root")),
                    MemoryBudgetMb = GetPositiveNumber(item, "memoryBudgetMb"),
                    VramBudgetMb = GetPositiveNumber(item, "vramBudgetMb"),
                    Ports = ReadPorts(item),
                    Priority = ReadPriority(item),
                    ServiceAttach = GetBool(item, "serviceAttach"),
                    Units = ReadUnits(item)
                });
            }

            return new ExternalProjectSourceResult
            {
                Ok = true,
                Projects = list,
                GeneratedAt = GetString(root, "generatedAt"),
                DeclaredSource = GetString(root, "source")
            };
        }
        catch (JsonException) { return Fail("invalid_json"); }
    }

    private static ExternalProjectSourceResult Fail(string error)
        => new() { Ok = false, Error = error };

    private static string? GetString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? TrimOrNull(string? s)
    {
        var t = (s ?? "").Trim();
        return t.Length > 0 ? t : null;
    }

    private static int? ReadPriority(JsonElement obj)
    {
        if (!obj.TryGetProperty("priority", out var v) || v.ValueKind != JsonValueKind.Number) return null;
        return v.TryGetInt32(out var p) && p is >= 0 and <= 100 ? p : null;
    }

    private static bool GetBool(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static double? GetPositiveNumber(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) return null;
        if (!v.TryGetDouble(out var d) || !double.IsFinite(d) || d <= 0) return null;
        return d;
    }

    private static List<int> ReadPorts(JsonElement obj)
    {
        var ports = new List<int>();
        if (!obj.TryGetProperty("ports", out var arr) || arr.ValueKind != JsonValueKind.Array) return ports;
        foreach (var e in arr.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt32(out var port)) continue;
            if (port is >= 1 and <= 65535 && !ports.Contains(port)) ports.Add(port);
        }
        return ports;
    }

    private static List<ExternalUnit> ReadUnits(JsonElement obj)
    {
        var units = new List<ExternalUnit>();
        if (!obj.TryGetProperty("units", out var arr) || arr.ValueKind != JsonValueKind.Array) return units;
        foreach (var u in arr.EnumerateArray())
        {
            if (u.ValueKind != JsonValueKind.Object) continue;
            var unit = new ExternalUnit { Id = (GetString(u, "id") ?? "").Trim() };
            if (u.TryGetProperty("pids", out var pids) && pids.ValueKind == JsonValueKind.Array)
            {
                foreach (var pe in pids.EnumerateArray())
                {
                    var parsed = ReadUnitPid(pe);
                    if (parsed != null) unit.Pids.Add(parsed);
                }
            }
            units.Add(unit);
        }
        return units;
    }

    private static ExternalUnitPid? ReadUnitPid(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number)
        {
            if (e.TryGetInt32(out var p) && p > 0) return new ExternalUnitPid(p, null);
            return null;
        }
        if (e.ValueKind != JsonValueKind.Object) return null;
        if (!e.TryGetProperty("pid", out var pv) || pv.ValueKind != JsonValueKind.Number || !pv.TryGetInt32(out var pid) || pid <= 0)
            return null;
        DateTime? start = null;
        if (e.TryGetProperty("startTime", out var st)) start = ParseTime(st);
        return new ExternalUnitPid(pid, start);
    }

    private static DateTime? ParseTime(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var ms))
        {
            try { return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime; }
            catch { return null; }
        }
        if (e.ValueKind == JsonValueKind.String)
        {
            var s = e.GetString();
            if (!string.IsNullOrWhiteSpace(s) &&
                DateTime.TryParse(s, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
                return dt;
        }
        return null;
    }
}

/// <summary>归属证据（v0.71.0）。名称用于 JSON 输出（unit/port/path/cmdline/tree）。</summary>
public enum ExternalBasis
{
    None = 0,
    Unit = 1,
    Path = 2,
    Cmdline = 3,
    Port = 4,
    Tree = 5
}

public enum ProjectRatingLevel
{
    Ok,
    High,
    Over,
    Idle,
    Unknown
}

/// <summary>
/// 项目评级（v0.71.0，纯函数、只读展示、不驱动任何动作）。
///
/// 口径：内存用 working set 对标码头 memoryBudgetMb（同口径）；显存用 dedicated 对标 vramBudgetMb。
/// 等级：无进程 = idle；观测缺失或无预算 = unknown；比值 &gt; 1.0 = over，≥ 0.7 = high，否则 ok。
/// CPU 只展示、不参与评级。
/// </summary>
public sealed record ProjectRating(ProjectRatingLevel Level, double? MemoryRatio, double? GpuRatio)
{
    public const double HighRatio = 0.7;
    public const double OverRatio = 1.0;

    public static ProjectRating Evaluate(bool running, long? workingSetBytes, double? memoryBudgetMb,
        long? gpuBytes, double? vramBudgetMb)
    {
        if (!running) return new ProjectRating(ProjectRatingLevel.Idle, null, null);
        var memRatio = Ratio(workingSetBytes, memoryBudgetMb);
        var gpuRatio = Ratio(gpuBytes, vramBudgetMb);
        if (memRatio == null && gpuRatio == null)
            return new ProjectRating(ProjectRatingLevel.Unknown, null, null);

        double worst = -1;
        if (memRatio is { } mr && mr > worst) worst = mr;
        if (gpuRatio is { } gr && gr > worst) worst = gr;
        var level = worst > OverRatio ? ProjectRatingLevel.Over
            : worst >= HighRatio ? ProjectRatingLevel.High
            : ProjectRatingLevel.Ok;
        return new ProjectRating(level, memRatio, gpuRatio);
    }

    private static double? Ratio(long? usedBytes, double? budgetMb)
    {
        if (usedBytes is not { } u || budgetMb is not { } b || b <= 0 || !double.IsFinite(b)) return null;
        return Math.Round(u / (b * 1048576.0), 4);
    }
}

/// <summary>一个归属到外部项目的进程明细（v0.73.0，项目详情面板用；只含名称/PID/数值，不含路径与命令行）。</summary>
public sealed class ExternalProjectProcess
{
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public long WorkingSetBytes { get; set; }
    public long PrivateBytes { get; set; }
    public long? GpuBytes { get; set; }
    public double? CpuPercent { get; set; }
    /// <summary>归属依据（unit/path/cmdline/port/tree）。</summary>
    public string Basis { get; set; } = "none";
    /// <summary>进程启动时间（UTC；v0.75.0 用于点击强制结束时的身份复核；读不到为 null）。不进入 CLI JSON。</summary>
    public DateTime? StartTimeUtc { get; set; }
}

/// <summary>一个外部项目的观测结果（v0.71.0）。不可用一律 null，不写 0 冒充。</summary>
public sealed class ExternalProjectObservation
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Kind { get; set; }
    public string? Root { get; set; }
    public double? MemoryBudgetMb { get; set; }
    public double? VramBudgetMb { get; set; }
    public bool Running { get; set; }
    public int ProcessCount { get; set; }
    public long? WorkingSetBytes { get; set; }
    public long? PrivateBytes { get; set; }
    public long? GpuBytes { get; set; }
    public double? CpuPercent { get; set; }
    public Dictionary<string, int> BasisCounts { get; set; } = new(StringComparer.Ordinal);
    public ProjectRating Rating { get; set; } = new(ProjectRatingLevel.Unknown, null, null);
    public List<int> Pids { get; set; } = new();
    /// <summary>归属进程明细（v0.73.0；按工作集降序；仅内存内使用，不进入 projects --json 输出）。</summary>
    public List<ExternalProjectProcess> Processes { get; set; } = new();
}

/// <summary>
/// 外部项目账本（v0.71.0，纯函数）：把进程归到外部项目清单里的项目，并聚合内存/显存/CPU。
///
/// 归属证据优先级（不可混用、一条进程只归一个项目）：
/// 1. unit（项目单元实例 pid，可带启动时间校验 PID 复用）；
/// 2. path（可执行路径在项目 root 下，最长 root 优先）；
/// 3. cmdline（命令行引用项目 root，带路径边界，最长 root 优先）；
/// 4. port（项目声明的本机端口被该 pid 监听）；
/// 5. tree（父进程已归属则子树继承）。
/// 都不匹配 = 未归属，不猜。归组只用于观测与评级，**不授予任何处置/保护权限**。
/// </summary>
public static class ExternalProjectLedger
{
    private const int TcpStateListen = 2;

    public static List<ExternalProjectObservation> Observe(
        IReadOnlyList<ProcessInfo> procs,
        IReadOnlyList<ExternalProjectSpec> specs,
        GpuMemorySnapshot? gpu = null,
        IReadOnlyDictionary<int, HashSet<int>>? listeningPortsByPort = null,
        bool cpuMeasured = true,
        IReadOnlyDictionary<string, int>? memoryBudgetOverrides = null)
    {
        var byPid = new Dictionary<int, ProcessInfo>();
        foreach (var p in procs)
            if (p.Pid > 0) byPid.TryAdd(p.Pid, p);

        var roots = new List<(int SpecIndex, string Root)>();
        for (int i = 0; i < specs.Count; i++)
        {
            var r = NormalizeRoot(specs[i].Root);
            if (r.Length > 0) roots.Add((i, r));
        }
        roots.Sort((a, b) => b.Root.Length.CompareTo(a.Root.Length));   // 最长（最具体）root 优先

        var assigned = new Dictionary<int, (int SpecIndex, ExternalBasis Basis)>();
        int n = specs.Count;

        // 1) unit instance pids
        for (int i = 0; i < n; i++)
        {
            foreach (var unit in specs[i].Units)
            {
                foreach (var up in unit.Pids)
                {
                    if (up.Pid <= 0 || assigned.ContainsKey(up.Pid)) continue;
                    if (!byPid.TryGetValue(up.Pid, out var proc)) continue;
                    if (!UnitStartMatches(proc, up.StartTimeUtc)) continue;
                    assigned[up.Pid] = (i, ExternalBasis.Unit);
                }
            }
        }

        // 2) executable path under root
        foreach (var p in byPid.Values)
        {
            if (assigned.ContainsKey(p.Pid)) continue;
            foreach (var (si, root) in roots)
            {
                if (PathUnderRoot(p.ExecutablePath, root))
                {
                    assigned[p.Pid] = (si, ExternalBasis.Path);
                    break;
                }
            }
        }

        // 3) command line mentions root
        foreach (var p in byPid.Values)
        {
            if (assigned.ContainsKey(p.Pid)) continue;
            foreach (var (si, root) in roots)
            {
                if (CmdlineMentionsRoot(p.CommandLine, root))
                {
                    assigned[p.Pid] = (si, ExternalBasis.Cmdline);
                    break;
                }
            }
        }

        // 4) declared local port -> listening pid
        if (listeningPortsByPort != null)
        {
            for (int i = 0; i < n; i++)
            {
                foreach (var port in specs[i].Ports)
                {
                    if (!listeningPortsByPort.TryGetValue(port, out var pids)) continue;
                    foreach (var pid in pids)
                    {
                        if (assigned.ContainsKey(pid) || !byPid.ContainsKey(pid)) continue;
                        assigned[pid] = (i, ExternalBasis.Port);
                    }
                }
            }
        }

        // 5) process tree inheritance (fixed point)
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var p in byPid.Values)
            {
                if (assigned.ContainsKey(p.Pid)) continue;
                if (p.ParentPid > 0 && assigned.TryGetValue(p.ParentPid, out var parent))
                {
                    assigned[p.Pid] = (parent.SpecIndex, ExternalBasis.Tree);
                    changed = true;
                }
            }
        }

        var result = new List<ExternalProjectObservation>(n);
        for (int i = 0; i < n; i++)
        {
            var spec = specs[i];
            var mine = new List<(ProcessInfo Proc, ExternalBasis Basis)>();
            var basisCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var kv in assigned)
            {
                if (kv.Value.SpecIndex != i) continue;
                if (!byPid.TryGetValue(kv.Key, out var p)) continue;
                mine.Add((p, kv.Value.Basis));
                var b = BasisName(kv.Value.Basis);
                basisCounts[b] = basisCounts.TryGetValue(b, out var c) ? c + 1 : 1;
            }

            bool running = mine.Count > 0;
            long? ws = running ? mine.Sum(x => Math.Max(0L, x.Proc.Memory.WorkingSetBytes)) : null;
            long? priv = running ? mine.Sum(x => Math.Max(0L, x.Proc.Memory.CommitBytes)) : null;

            long? gpuBytes = null;
            if (gpu is { ProcessDedicatedAvailable: true })
            {
                if (running)
                {
                    long sum = 0;
                    foreach (var x in mine)
                        if (gpu.ProcessDedicated.TryGetValue(x.Proc.Pid, out var v)) sum += Math.Max(0L, v);
                    gpuBytes = sum;
                }
            }

            double? cpu = !running ? null
                : cpuMeasured ? Math.Round(mine.Sum(x => Math.Max(0.0, x.Proc.Memory.CpuPercent)), 1)
                : null;

            // v0.73.0：逐进程明细（按工作集降序）；只在内存里给项目详情用，CLI JSON 不映射。
            var processes = running
                ? mine.Select(x => new ExternalProjectProcess
                {
                    Pid = x.Proc.Pid,
                    Name = x.Proc.Name,
                    WorkingSetBytes = Math.Max(0L, x.Proc.Memory.WorkingSetBytes),
                    PrivateBytes = Math.Max(0L, x.Proc.Memory.CommitBytes),
                    GpuBytes = gpu is { ProcessDedicatedAvailable: true }
                        && gpu.ProcessDedicated.TryGetValue(x.Proc.Pid, out var gv)
                        ? Math.Max(0L, gv) : null,
                    CpuPercent = cpuMeasured ? Math.Round(Math.Max(0.0, x.Proc.Memory.CpuPercent), 1) : null,
                    Basis = BasisName(x.Basis),
                    StartTimeUtc = ToUtcOrNull(x.Proc.StartTime)
                }).OrderByDescending(p => p.WorkingSetBytes).ThenBy(p => p.Pid).ToList()
                : new List<ExternalProjectProcess>();

            // v0.91.0：本地项目策略预算覆盖外部清单的 memoryBudgetMb（在评级前生效，告警/历史/趋势同口径）。
            double? effectiveBudgetMb = spec.MemoryBudgetMb;
            if (memoryBudgetOverrides != null && !string.IsNullOrWhiteSpace(spec.Id)
                && memoryBudgetOverrides.TryGetValue(spec.Id, out var overrideMb) && overrideMb > 0)
                effectiveBudgetMb = overrideMb;

            result.Add(new ExternalProjectObservation
            {
                Id = spec.Id,
                Name = spec.Name,
                Kind = spec.Kind,
                Root = spec.Root,
                MemoryBudgetMb = effectiveBudgetMb,
                VramBudgetMb = spec.VramBudgetMb,
                Running = running,
                ProcessCount = mine.Count,
                WorkingSetBytes = ws,
                PrivateBytes = priv,
                GpuBytes = gpuBytes,
                CpuPercent = cpu,
                BasisCounts = basisCounts,
                Rating = ProjectRating.Evaluate(running, ws, effectiveBudgetMb, gpuBytes, spec.VramBudgetMb),
                Pids = mine.Select(x => x.Proc.Pid).OrderBy(x => x).ToList(),
                Processes = processes
            });
        }

        return result
            .OrderBy(o => RatingRank(o.Rating.Level))
            .ThenByDescending(o => o.WorkingSetBytes ?? -1)
            .ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 当前本机 TCP 监听端口 → 监听 PID 集合（只读；取不到返回空字典，不抛）。
    /// v0.106.0（D28）：同时查询 IPv4 与 IPv6 监听表——只查 IPv4 时 IPv6-only 服务（如只绑 :: 的项目）
    /// 完全不会被端口证据归属。
    /// </summary>
    public static Dictionary<int, HashSet<int>> SnapshotListeningTcpPortsByPid()
    {
        var result = new Dictionary<int, HashSet<int>>();
        CollectTcpTable(NativeMethods.AF_INET, ipv6: false, result);
        CollectTcpTable(NativeMethods.AF_INET6, ipv6: true, result);
        return result;
    }

    private static void CollectTcpTable(uint af, bool ipv6, Dictionary<int, HashSet<int>> result)
    {
        try
        {
            uint size = 0;
            NativeMethods.GetExtendedTcpTable(IntPtr.Zero, ref size, true, af,
                NativeMethods.TCP_TABLE_OWNER_PID_ALL, 0);
            if (size == 0) return;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (NativeMethods.GetExtendedTcpTable(buf, ref size, true, af,
                        NativeMethods.TCP_TABLE_OWNER_PID_ALL, 0) != 0)
                    return;
                var bytes = new byte[size];
                Marshal.Copy(buf, bytes, 0, (int)size);
                ParseTcpTableBuffer(bytes, ipv6, result);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { /* 端口表读取失败：返回空，不影响其他归属证据 */ }
    }

    private const int Tcp4RowSize = 24;   // MIB_TCPROW_OWNER_PID
    private const int Tcp6RowSize = 56;   // MIB_TCP6ROW_OWNER_PID

    /// <summary>
    /// v0.106.0（D28）：解析 <c>GetExtendedTcpTable(TCP_TABLE_OWNER_PID_ALL)</c> 原始缓冲
    /// （前 4 字节行数 + 定长行）；只收集 LISTEN 行。IPv4 行：state@0 / localPort@8 / pid@20；
    /// IPv6 行（56 字节）：ucLocalAddr[16] state@48 / localPort@20 / pid@52。internal 供测试直接钉布局。
    /// </summary>
    internal static void ParseTcpTableBuffer(byte[] buffer, bool ipv6, Dictionary<int, HashSet<int>> result)
    {
        if (buffer == null || buffer.Length < 4) return;
        int count = BitConverter.ToInt32(buffer, 0);
        int rowSize = ipv6 ? Tcp6RowSize : Tcp4RowSize;
        int maxRows = (buffer.Length - 4) / rowSize;
        if (count < 0) count = 0;
        if (count > maxRows) count = maxRows;
        for (int i = 0; i < count; i++)
        {
            int off = 4 + i * rowSize;
            uint state = BitConverter.ToUInt32(buffer, off + (ipv6 ? 48 : 0));
            if (state != TcpStateListen) continue;
            uint localPort = BitConverter.ToUInt32(buffer, off + (ipv6 ? 20 : 8));
            int pid = BitConverter.ToInt32(buffer, off + (ipv6 ? 52 : 20));
            int port = NetworkHealthSampler.PortOf(localPort);
            if (port <= 0) continue;
            if (!result.TryGetValue(port, out var set))
                result[port] = set = new HashSet<int>();
            set.Add(pid);
        }
    }

    // ---------------- 匹配原语（internal 供测试直接钉边界） ----------------

    internal static string NormalizeRoot(string? root)
        => (root ?? "").Replace('/', '\\').Trim().TrimEnd('\\').ToLowerInvariant();

    internal static bool PathUnderRoot(string? path, string normalizedRoot)
    {
        if (normalizedRoot.Length == 0 || string.IsNullOrWhiteSpace(path)) return false;
        var p = path!.Replace('/', '\\').Trim().ToLowerInvariant();
        return p.Equals(normalizedRoot, StringComparison.Ordinal)
            || p.StartsWith(normalizedRoot + "\\", StringComparison.Ordinal);
    }

    internal static bool CmdlineMentionsRoot(string? cmdline, string normalizedRoot)
    {
        if (normalizedRoot.Length == 0 || string.IsNullOrWhiteSpace(cmdline)) return false;
        var c = cmdline!.Replace('/', '\\').ToLowerInvariant();
        int from = 0;
        while (true)
        {
            int idx = c.IndexOf(normalizedRoot, from, StringComparison.Ordinal);
            if (idx < 0) return false;
            int after = idx + normalizedRoot.Length;
            bool startOk = idx == 0 || !IsPathWordChar(c[idx - 1]);
            bool endOk = after >= c.Length || c[after] == '\\' || IsDelimiter(c[after]);
            if (startOk && endOk) return true;
            from = idx + 1;
        }
    }

    private static bool IsPathWordChar(char c)
        => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.';

    private static bool IsDelimiter(char c)
        => char.IsWhiteSpace(c) || c is '"' or '\'' or ';' or ',' or ')' or ']';

    private static bool UnitStartMatches(ProcessInfo proc, DateTime? expectedUtc)
    {
        // v0.106.0（D28）：清单没给启动时间就无法校验 PID 复用——默认不归属（宁可少归属），
        // 不再把「只有 PID」当成匹配（PID 复用会把新进程算到旧项目上）。
        if (expectedUtc is not { } expected) return false;
        try
        {
            if (proc.StartTime == DateTime.MinValue) return false;   // 身份不可核对：宁可不归属
            var actual = proc.StartTime.Kind == DateTimeKind.Utc
                ? proc.StartTime
                : proc.StartTime.ToUniversalTime();
            var want = expected.Kind == DateTimeKind.Utc ? expected : expected.ToUniversalTime();
            return Math.Abs((actual - want).TotalSeconds) <= 2.0;
        }
        catch { return false; }
    }

    private static DateTime? ToUtcOrNull(DateTime t)
    {
        if (t == DateTime.MinValue) return null;
        return t.Kind == DateTimeKind.Utc ? t : t.ToUniversalTime();
    }

    private static string BasisName(ExternalBasis basis) => basis switch
    {
        ExternalBasis.Unit => "unit",
        ExternalBasis.Path => "path",
        ExternalBasis.Cmdline => "cmdline",
        ExternalBasis.Port => "port",
        ExternalBasis.Tree => "tree",
        _ => "none"
    };

    private static int RatingRank(ProjectRatingLevel level) => level switch
    {
        ProjectRatingLevel.Over => 0,
        ProjectRatingLevel.High => 1,
        ProjectRatingLevel.Ok => 2,
        ProjectRatingLevel.Idle => 3,
        _ => 4
    };
}
