using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot projects [--source &lt;file&gt;] [--json] [--pretty] [--sample-ms N]`
/// （v0.71.0）：外部项目清单（第一轮为码头管理的项目）只读观测与评级。
///
/// 只读约束（不可逾越）：
/// - 不写任何文件：不建数据目录（`ResolveDataDirReadOnly`）、`ConfigStore(readOnly: true)`；
/// - 不联网、不清理/压缩/挂起/申请租约、不改变任何进程状态；
/// - 输出不含命令行与进程路径（只输出项目聚合与证据计数）。
///
/// 输出纪律：不可用一律 null，绝不写 0 冒充；JSON 里字段名是外部契约（见 docs/PROJECT-SOURCE.md）。
/// 清单缺失/不可读不是崩溃：`source.ok=false` + 错误码，退出码仍为 0。
/// </summary>
internal static class Projects
{
    internal const int SchemaVersion = 1;
    internal const int ExitOk = 0;
    internal const int ExitCollectionFailed = 1;
    internal const int ExitBadArgs = 2;

    private const string Usage = """
        usage: MemPilot.exe projects [--source <file>] [--json] [--pretty] [--sample-ms N] [--help]

          --source <file>   external project manifest JSON
                            (default: config ExternalProjectsPath, else <data dir>/external-projects.json)
          --json            emit one machine-readable JSON document to stdout (camelCase)
          --pretty          indent JSON (only meaningful with --json)
          --sample-ms N     CPU sampling window in milliseconds, 0..10000 (default 1000; 0 = no sampling, cpu null)
          --help, -h        show this help

        read-only: writes no files, opens no network connections, changes no process.
        exit codes: 0 completed (a missing/unreadable manifest is reported in source.ok, not an error),
                    1 collection failed, 2 bad arguments
        """;

    // ---------------- 参数 ----------------

    internal sealed class Options
    {
        public string? Source;
        public bool Json;
        public bool Pretty;
        public int SampleMs = 1000;
        public bool Help;

        public static Options? Parse(string[] args, out string? error)
        {
            error = null;
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (i == 0 && (a is "projects" or "/projects")) continue;
                switch (a.ToLowerInvariant())
                {
                    case "--json":
                        o.Json = true;
                        break;
                    case "--pretty":
                        o.Pretty = true;
                        break;
                    case "--help" or "-h" or "/?":
                        o.Help = true;
                        break;
                    case "--source":
                        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                        {
                            error = "--source needs a file path";
                            return null;
                        }
                        o.Source = args[++i].Trim();
                        break;
                    case "--sample-ms":
                        if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out var ms))
                        {
                            error = "--sample-ms needs an integer";
                            return null;
                        }
                        if (ms < 0 || ms > 10000)
                        {
                            error = "--sample-ms must be between 0 and 10000";
                            return null;
                        }
                        o.SampleMs = ms;
                        i++;
                        break;
                    default:
                        error = $"unknown option: {a}";
                        return null;
                }
            }
            return o;
        }
    }

    // ---------------- 入口 ----------------

    public static int Run(string[] args)
    {
        var opt = Options.Parse(args, out var error);
        if (opt == null)
        {
            Console.Error.WriteLine("projects: " + error);
            Console.Error.WriteLine(Usage);
            return ExitBadArgs;
        }
        if (opt.Help)
        {
            Console.WriteLine(Usage);
            return ExitOk;
        }
        try
        {
            var dataDir = MemPilotPaths.ResolveDataDirReadOnly();
            var config = new ConfigStore(dataDir, readOnly: true).Config;
            var sourcePath = opt.Source ?? ExternalProjectSource.ResolveDefaultPath(config.ExternalProjectsPath, dataDir);
            var report = Collect(sourcePath, opt.SampleMs);
            var text = opt.Json ? Serialize(report, opt.Pretty) : FormatText(report);
            using var stdout = Console.OpenStandardOutput();
            using var writer = new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true };
            writer.Write(text);
            writer.Write('\n');
            return ExitOk;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"projects collection failed: {ex.GetType().Name}: {ex.Message}");
            return ExitCollectionFailed;
        }
    }

    /// <summary>采一次外部项目观测（只读）。清单不可读时仍返回整机信息与 source.ok=false。</summary>
    internal static ProjectsReport Collect(string sourcePath, int sampleMs)
    {
        var source = ExternalProjectSource.LoadFile(sourcePath);
        var probe = new ProcessService();
        var mem = probe.GetSystemMemory();
        var procs = probe.EnumerateProcesses();

        bool cpuSampled = false;
        if (sampleMs > 0)
        {
            // CPU 需要两次采样差（与 GUI 的 UnusedDetector 同一公式：delta / dt * 100 / ProcessorCount）。
            // 同一个实例保留上一次的 TotalCpuTime 基线；第二次枚举后写入 CpuPercent。
            var detector = new UnusedDetector();
            detector.SampleRates(procs, DateTime.UtcNow);
            Thread.Sleep(sampleMs);
            procs = probe.EnumerateProcesses();
            detector.SampleRates(procs, DateTime.UtcNow);
            cpuSampled = true;
        }

        GpuMemorySnapshot gpu;
        using (var gpuSvc = new GpuMemoryService())
            gpu = gpuSvc.Sample();

        var listening = ExternalProjectLedger.SnapshotListeningTcpPortsByPid();
        var observations = ExternalProjectLedger.Observe(
            procs, source.Projects, gpu, listening, cpuMeasured: cpuSampled);

        return BuildReport(sourcePath, source, mem, gpu, observations, cpuSampled);
    }

    internal static ProjectsReport BuildReport(string sourcePath, ExternalProjectSourceResult source,
        SystemMemoryInfo mem, GpuMemorySnapshot gpu, IReadOnlyList<ExternalProjectObservation> observations,
        bool cpuSampled)
    {
        var now = DateTime.UtcNow;
        var report = new ProjectsReport
        {
            SchemaVersion = SchemaVersion,
            Ts = now.ToString("O"),
            Version = Metrics.AppVersion(),
            CpuSampled = cpuSampled,
            Source = new SourceDto
            {
                Path = sourcePath,
                Ok = source.Ok,
                Error = source.Error,
                GeneratedAt = source.GeneratedAt,
                DeclaredSource = source.DeclaredSource,
                ProjectCount = source.Projects.Count,
                // v0.72.0：清单文件超过 StaleAfterHours 未更新为 true；无文件时间戳（Parse/内存构造）为 null。
                Stale = source.FileMtimeUtc is { } mt ? ExternalProjectSource.IsStale(mt, now) : null
            },
            Machine = new MachineDto
            {
                TotalMemoryBytes = mem.TotalPhysicalBytes,
                AvailableMemoryBytes = mem.AvailablePhysicalBytes,
                GpuAvailable = gpu.Available,
                GpuProcessDataAvailable = gpu.ProcessDedicatedAvailable,
                GpuUsedBytes = gpu.UsedBytes
            }
        };

        foreach (var o in observations)
        {
            report.Projects.Add(new ProjectDto
            {
                Id = o.Id,
                Name = o.Name,
                Kind = o.Kind,
                Running = o.Running,
                ProcessCount = o.ProcessCount,
                Budget = new BudgetDto
                {
                    MemoryBytes = MbToBytes(o.MemoryBudgetMb),
                    VramBytes = MbToBytes(o.VramBudgetMb)
                },
                Observed = new ObservedDto
                {
                    WorkingSetBytes = o.WorkingSetBytes,
                    PrivateBytes = o.PrivateBytes,
                    GpuBytes = o.GpuBytes,
                    CpuPercent = o.CpuPercent
                },
                Rating = new RatingDto
                {
                    Level = o.Rating.Level.ToString().ToLowerInvariant(),
                    MemoryRatio = o.Rating.MemoryRatio,
                    GpuRatio = o.Rating.GpuRatio
                },
                Basis = o.BasisCounts
            });
        }
        return report;
    }

    private static long? MbToBytes(double? mb)
        => mb is { } m && m > 0 ? (long?)Math.Round(m * 1048576.0) : null;

    // ---------------- 输出 ----------------

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions PrettyOptions = new(JsonOptions) { WriteIndented = true };

    internal static string Serialize(ProjectsReport report, bool pretty)
        => JsonSerializer.Serialize(report, pretty ? PrettyOptions : JsonOptions);

    internal static string FormatText(ProjectsReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"外部项目清单：{r.Source.Path}");
        if (r.Source.Ok)
            sb.AppendLine($"  已加载 {r.Source.ProjectCount} 个项目" +
                          (string.IsNullOrEmpty(r.Source.GeneratedAt) ? "" : $"（生成于 {r.Source.GeneratedAt}）"));
        else
            sb.AppendLine($"  不可用：{r.Source.Error}");
        sb.AppendLine($"整机：可用 {r.Machine.AvailableMemoryBytes / 1073741824.0:F1} GB / 总 {r.Machine.TotalMemoryBytes / 1073741824.0:F1} GB；" +
                      (r.Machine.GpuProcessDataAvailable ? "显存逐进程数据可用" : "显存逐进程数据不可用"));
        if (!r.CpuSampled) sb.AppendLine("CPU：未采样（--sample-ms 0），显示为 —");
        sb.AppendLine();
        sb.AppendLine($"{"项目",-16}{"评级",-8}{"内存(工作集)",-22}{"显存",-12}{"CPU",-8}{"进程",-5}依据");
        foreach (var p in r.Projects)
        {
            var ws = p.Observed.WorkingSetBytes is { } w ? $"{w / 1048576.0:F0} MB" : "—";
            var budget = p.Budget.MemoryBytes is { } b ? $"{b / 1048576.0:F0} MB" : "—";
            var ratio = p.Rating.MemoryRatio is { } mr ? $" {mr * 100:F0}%" : "";
            var gpu = p.Observed.GpuBytes is { } g ? $"{g / 1048576.0:F0} MB" : "—";
            var cpu = p.Observed.CpuPercent is { } c ? $"{c:F1}%" : "—";
            var basis = p.Basis.Count == 0 ? "-" : string.Join("+", p.Basis.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}"));
            sb.AppendLine($"{Trunc(p.Name, 15),-16}{p.Rating.Level,-8}{$"{ws} / {budget}{ratio}",-22}{gpu,-12}{cpu,-8}{p.ProcessCount,-5}{basis}");
        }
        sb.AppendLine();
        sb.AppendLine("只读观测：不处置进程、不申请租约、不预留 GPU/CPU；评级只用于展示。");
        return sb.ToString().TrimEnd();
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..Math.Max(0, max - 1)] + "…";

    // ---------------- DTO（JSON 契约，camelCase） ----------------

    internal sealed class ProjectsReport
    {
        public int SchemaVersion { get; set; }
        public string Ts { get; set; } = "";
        public string Version { get; set; } = "";
        public bool CpuSampled { get; set; }
        public SourceDto Source { get; set; } = new();
        public MachineDto Machine { get; set; } = new();
        public List<ProjectDto> Projects { get; set; } = new();
    }

    internal sealed class SourceDto
    {
        public string Path { get; set; } = "";
        public bool Ok { get; set; }
        public string? Error { get; set; }
        public string? GeneratedAt { get; set; }
        public string? DeclaredSource { get; set; }
        public int ProjectCount { get; set; }
        /// <summary>清单是否超过 24 小时未更新（v0.72.0 增量字段；无时间戳为 null）。</summary>
        public bool? Stale { get; set; }
    }

    internal sealed class MachineDto
    {
        public long TotalMemoryBytes { get; set; }
        public long AvailableMemoryBytes { get; set; }
        public bool GpuAvailable { get; set; }
        public bool GpuProcessDataAvailable { get; set; }
        public long? GpuUsedBytes { get; set; }
    }

    internal sealed class ProjectDto
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Kind { get; set; }
        public bool Running { get; set; }
        public int ProcessCount { get; set; }
        public BudgetDto Budget { get; set; } = new();
        public ObservedDto Observed { get; set; } = new();
        public RatingDto Rating { get; set; } = new();
        public Dictionary<string, int> Basis { get; set; } = new();
    }

    internal sealed class BudgetDto
    {
        public long? MemoryBytes { get; set; }
        public long? VramBytes { get; set; }
    }

    internal sealed class ObservedDto
    {
        public long? WorkingSetBytes { get; set; }
        public long? PrivateBytes { get; set; }
        public long? GpuBytes { get; set; }
        public double? CpuPercent { get; set; }
    }

    internal sealed class RatingDto
    {
        public string Level { get; set; } = "unknown";
        public double? MemoryRatio { get; set; }
        public double? GpuRatio { get; set; }
    }
}
