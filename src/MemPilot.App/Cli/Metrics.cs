using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `--metrics --json`：一次性输出机器状态快照后退出（v0.31.0）。
///
/// ## 为什么需要
/// 码头（wharf）要画趋势：内存、显存、进程级 RSS/分类。MemPilot 的采集比码头自带的更细
/// （内存按刷新周期、显存 30 秒），但此前没有给外部程序读的标准接口——
/// `/api/status` 只有内存，`--mcp` 只有 3 个租约工具，落盘 JSONL 没有 schema。
///
/// ## 只读约束（不可逾越）
/// - 不写任何文件：**不构造** `UsageRecorder` / `GpuRecorder` / `GpuMonitor`
///   （构造函数会 prune，Write/RecordSample 会追加 JSONL）
/// - `ProgramCatalogService` 用 `TryLoad`（只读）而不是 `LoadOrBuild`（会写缓存）
/// - 不启动 GUI、不改任何现有行为、不做定时调度
///
/// ## 输出纪律
/// - stdout **只有 JSON**，日志/横幅一律不许进
/// - 不可用一律 `null`，绝不写 0 冒充（`GpuMemorySnapshot.UsedBytes` 本身就是 `long?`）
/// - 错误只写 stderr，exit 1；参数错误 exit 2
/// </summary>
internal static class Metrics
{
    /// <summary>schema 版本。独立常量——不要复用应用版本，两者演进节奏不同。</summary>
    internal const int SchemaVersion = 1;

    private const int DefaultTop = 20;
    private const int MaxTop = 500;

    public static int Run(string[] args)
    {
        var opts = Options.Parse(args, out var error);
        if (opts == null)
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        try
        {
            // 只读解析：--metrics 不得创建目录（MemPilotPaths 可写版会写探测文件）
            var dataDir = MemPilotPaths.ResolveDataDirReadOnly();
            var snapshot = Collect(dataDir, opts.TopN);
            var json = Serialize(snapshot, opts.Pretty);

            // 沿用 MCP 的 stdio 写法：WinExe 在管道/重定向下用 OpenStandardOutput 才可靠
            using var stdout = Console.OpenStandardOutput();
            using var writer = new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true };
            writer.Write(json);
            writer.Write('\n');
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"metrics collection failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private const string Usage = """
        usage: MemPilot.exe --metrics --json [--pretty] [--top N]

          --metrics, /metrics   required trigger
          --json                emit JSON (this is the only supported format today)
          --pretty              indent the JSON (default: compact single line)
          --top N               process list size, default 20; 0 = all; max 500

        exit codes: 0 ok, 1 collection failed, 2 bad arguments
        """;

    // ---------------- 采集 ----------------

    /// <summary>机器级采样结果（v0.69.0，`preflight` 复用同一采集口径）。</summary>
    internal sealed record MachineSample(
        SystemMemoryInfo Memory, bool GpuAvailable, string GpuSource, long? GpuUsedBytes,
        List<GpuAdapterInfo> Adapters);

    /// <summary>
    /// 只采内存 + 显存（不枚举进程、不构造分类器、不写任何文件）。
    /// `preflight` 复用本方法，保证与 `--metrics` 的采样口径一致。
    /// </summary>
    internal static MachineSample SampleMachineForCli()
    {
        var mem = new ProcessService().GetSystemMemory();
        using var gpuSvc = new GpuMemoryService();
        var gpuMem = gpuSvc.Sample();
        var adapters = new GpuInfoService().GetAdapters(gpuMem);
        return new MachineSample(mem, gpuMem.Available, gpuMem.Source, gpuMem.UsedBytes, adapters);
    }

    /// <summary>采一次快照。纯读：不写文件、不改进程状态。</summary>
    internal static Snapshot Collect(string dataDir, int topN)
    {
        var probe = new ProcessService();
        var mem = probe.GetSystemMemory();

        // ---- 进程 + 分类 ----
        // 照 MainViewModel 的刷新管线：服务枚举 → MapByPid → 逐进程 Classify。
        // 不跑 WorkloadClassifier：它需要 workload-rules.json 与用户反馈，
        // 而这一列对趋势图价值不大，且引入额外 IO。
        var services = new ServiceService();
        var svcByPid = services.MapByPid(services.EnumerateServices());
        var config = new ConfigStore(dataDir, readOnly: true);   // v0.67.0：只读，绝不落盘
        var protectedNames = new HashSet<string>(config.Config.ProtectedNames, StringComparer.OrdinalIgnoreCase);
        var feedback = new FeedbackStore(dataDir);
        var catalog = ProgramCatalogService.TryLoad(Path.Combine(dataDir, "programs.json"));
        var classifier = new ClassificationEngine(feedback, catalog);

        var procs = probe.EnumerateProcesses();
        foreach (var p in procs)
            classifier.Classify(p, svcByPid, protectedNames);

        // 按 RSS 降序，截断到 topN
        var ordered = procs.OrderByDescending(p => p.Memory.WorkingSetBytes).ToList();
        bool truncated = false;
        if (topN > 0 && ordered.Count > topN)
        {
            ordered = ordered.Take(topN).ToList();
            truncated = true;
        }

        // ---- 显存 ----
        var gpuMem = new GpuMemoryService().Sample();
        var adapters = new GpuInfoService().GetAdapters(gpuMem);
        long? totalVram = adapters.Count > 0
            ? adapters.Sum(a => a.DedicatedVideoMemoryBytes)
            : (long?)null;
        if (totalVram is <= 0) totalVram = null;

        var gpuProcs = new List<GpuProcessDto>();
        bool gpuTruncated = false;
        if (gpuMem.Available)
        {
            var byPid = procs.ToDictionary(p => p.Pid, p => p.Name);
            foreach (var (pid, dedicated) in gpuMem.ProcessDedicated.OrderByDescending(kv => kv.Value))
            {
                if (topN > 0 && gpuProcs.Count >= topN) { gpuTruncated = true; break; }
                gpuMem.ProcessShared.TryGetValue(pid, out var shared);
                gpuProcs.Add(new GpuProcessDto
                {
                    Pid = pid,
                    Name = byPid.TryGetValue(pid, out var n) ? n : "",
                    DedicatedBytes = dedicated,
                    SharedBytes = shared,
                    Percent = totalVram is > 0
                        ? Math.Round(dedicated * 100.0 / totalVram.Value, 1)
                        : null,
                });
            }
        }

        return new Snapshot
        {
            SchemaVersion = SchemaVersion,
            Ts = DateTime.UtcNow.ToString("O"),
            Version = AppVersion(),
            Memory = new MemoryDto
            {
                TotalBytes = mem.TotalPhysicalBytes,
                AvailableBytes = mem.AvailablePhysicalBytes,
                CommitBytes = mem.TotalCommittedBytes,
                CommitLimitBytes = mem.TotalCommitLimitBytes,
                AvailableGb = Math.Round(mem.AvailablePhysicalBytes / 1073741824.0, 2),
                CommitFreePct = mem.TotalCommitLimitBytes > 0
                    ? Math.Round((mem.TotalCommitLimitBytes - mem.TotalCommittedBytes) * 100.0 / mem.TotalCommitLimitBytes, 1)
                    : null,
            },
            Gpu = new GpuDto
            {
                Available = gpuMem.Available,
                // 不可用时一律 null —— GpuMemorySnapshot.UsedBytes 本身就是 long?，
                // 写 0 会让下游把"读不到"当成"显存空闲"。
                UsedBytes = gpuMem.Available ? gpuMem.UsedBytes : null,
                TotalBytes = gpuMem.Available ? totalVram : null,
                FreeBytes = gpuMem.Available && totalVram is > 0 && gpuMem.UsedBytes is { } used
                    ? Math.Max(0, totalVram.Value - used)
                    : null,
                Source = gpuMem.Source,
                Processes = gpuProcs,
            },
            Processes = ordered.Select(p => new ProcessDto
            {
                Pid = p.Pid,
                Name = p.Name,
                Path = string.IsNullOrEmpty(p.ExecutablePath) ? null : p.ExecutablePath,
                RssMb = Math.Round(p.Memory.WorkingSetBytes / 1048576.0, 1),
                PrivateRssMb = Math.Round(p.Memory.PrivateWorkingSetBytes / 1048576.0, 1),
                Category = p.Category.ToString(),
                Workload = p.Workload.ToString(),
                IsProtected = p.IsProtected,
                AccessDenied = p.AccessDenied,
            }).ToList(),
            Truncated = new TruncatedDto { Processes = truncated, GpuProcesses = gpuTruncated },
        };
    }


    /// <summary>
    /// 应用版本。单一来源 <see cref="UpdateService.CurrentVersion"/>：
    /// 此前这里读 EntryAssembly，而更新器读 Core 程序集，同一进程两个接口给出两个版本号
    /// （v0.42.0 复盘）。现在 --metrics / --version / 更新器 / 审计基线同值。
    /// </summary>
    internal static string AppVersion() => UpdateService.CurrentVersion;

    // ---------------- 序列化 ----------------

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        // 本地管道，不经 HTML：中文原样输出（进程名/路径里常见），否则全是 \uXXXX
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions PrettyJson = new(CompactJson) { WriteIndented = true };

    internal static string Serialize(Snapshot s, bool pretty)
        => JsonSerializer.Serialize(s, pretty ? PrettyJson : CompactJson);

    // ---------------- DTO ----------------

    internal sealed class Options
    {
        public bool Pretty;
        public int TopN = DefaultTop;

        public static Options? Parse(string[] args, out string? error)
        {
            error = null;
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "--metrics" or "/metrics":
                        break;                       // 触发符，由 App.xaml.cs 已判定
                    case "--json":
                        break;                       // 目前只有 JSON 一种格式
                    case "--pretty":
                        o.Pretty = true;
                        break;
                    case "--top":
                        if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out var n))
                        { error = "--top needs an integer"; return null; }
                        if (n < 0 || n > MaxTop)
                        { error = $"--top must be between 0 and {MaxTop}"; return null; }
                        o.TopN = n;
                        i++;
                        break;
                    default:
                        error = $"unknown option: {args[i]}";
                        return null;
                }
            }
            return o;
        }
    }

    internal sealed class Snapshot
    {
        public int SchemaVersion { get; set; }
        public string Ts { get; set; } = "";
        public string Version { get; set; } = "";
        public MemoryDto Memory { get; set; } = new();
        public GpuDto Gpu { get; set; } = new();
        public List<ProcessDto> Processes { get; set; } = new();
        public TruncatedDto Truncated { get; set; } = new();
    }

    internal sealed class MemoryDto
    {
        public long TotalBytes { get; set; }
        public long AvailableBytes { get; set; }
        public long CommitBytes { get; set; }
        public long CommitLimitBytes { get; set; }
        public double AvailableGb { get; set; }
        public double? CommitFreePct { get; set; }
    }

    internal sealed class GpuDto
    {
        public bool Available { get; set; }
        public long? UsedBytes { get; set; }
        public long? TotalBytes { get; set; }
        public long? FreeBytes { get; set; }
        public string Source { get; set; } = "none";
        public List<GpuProcessDto> Processes { get; set; } = new();
    }

    internal sealed class GpuProcessDto
    {
        public int Pid { get; set; }
        public string Name { get; set; } = "";
        public long DedicatedBytes { get; set; }
        public long SharedBytes { get; set; }
        public double? Percent { get; set; }
    }

    internal sealed class ProcessDto
    {
        public int Pid { get; set; }
        public string Name { get; set; } = "";
        public string? Path { get; set; }
        public double RssMb { get; set; }
        public double PrivateRssMb { get; set; }
        public string Category { get; set; } = "Unknown";
        public string Workload { get; set; } = "None";
        public bool IsProtected { get; set; }
        public bool AccessDenied { get; set; }
    }

    internal sealed class TruncatedDto
    {
        public bool Processes { get; set; }
        public bool GpuProcesses { get; set; }
    }
}
