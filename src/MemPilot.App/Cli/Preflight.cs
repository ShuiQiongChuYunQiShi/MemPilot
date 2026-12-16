using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MemPilot.Models;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot preflight [--ram-gib N] [--commit-gib N] [--vram-gib N] [--json]`
/// （v0.69.0 / A04）：只读任务前判断——给定用户声明的需求，输出当前观测、缺口、
/// 未知项与下一步。**零动作**：不清理/不压缩/不挂起/不申请租约/不联网/不写任何文件。
///
/// 语义（与 docs/LEASE-API.md 对齐）：
/// - `--ram-gib`：期望的系统可用物理内存水位（整机，不是独占分配）；
/// - `--commit-gib`：本任务额外需要的提交余量；
/// - `--vram-gib`：目标**单一**显卡额外需要的显存；多卡不可定位或用量未知记 unknown，
///   绝不用多卡合计顶替。
/// - 未知不映射为 0/安全；退出码 0 只表示检查完成，不代表"满足"（看 assessment）。
/// </summary>
internal static class Preflight
{
    internal const int ExitOk = 0;
    internal const int ExitCollectionFailed = 1;
    internal const int ExitBadArgs = 2;
    private const double MaxInputGib = 1_000_000;   // 防溢出/荒谬输入
    private const double MaxSnapshotAgeSeconds = 10;

    private const string Usage = """
        usage: MemPilot.exe preflight [--ram-gib N] [--commit-gib N] [--vram-gib N] [--json]

          --ram-gib N       expected system available physical memory watermark (GiB, whole machine)
          --commit-gib N    extra commit headroom this task needs (GiB)
          --vram-gib N      extra VRAM needed on a single target GPU (GiB)
          --json            emit one machine-readable JSON document to stdout
          --help, -h        show this help

        notes:
          - read-only: does not trim/suspend/lease/touch processes, does not write files or call the network
          - exit code 0 means the check completed; read "assessment" for the verdict
          - exit codes: 0 completed, 1 collection failed, 2 bad arguments
          - no requirement flags = report current state only (assessment "unknown")

        examples:
          MemPilot.exe preflight --ram-gib 16 --commit-gib 6 --vram-gib 8 --json
          MemPilot.exe preflight --ram-gib 16
          MemPilot.exe preflight --json
        """;

    // ---------------- 参数 ----------------

    internal sealed class Options
    {
        public double? RamGib;
        public double? CommitGib;
        public double? VramGib;
        public bool Json;
        public bool Help;

        public static Options? Parse(string[] args, out string? error)
        {
            error = null;
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (i == 0 && a is "preflight" or "/preflight") continue;
                switch (a.ToLowerInvariant())
                {
                    case "--json":
                        o.Json = true;
                        break;
                    case "--help" or "-h" or "/?":
                        o.Help = true;
                        break;
                    case "--ram-gib":
                        if (!TryValue(args, ref i, a, out var ram, out error, o.RamGib, v => o.RamGib = v)) return null;
                        break;
                    case "--commit-gib":
                        if (!TryValue(args, ref i, a, out _, out error, o.CommitGib, v => o.CommitGib = v)) return null;
                        break;
                    case "--vram-gib":
                        if (!TryValue(args, ref i, a, out _, out error, o.VramGib, v => o.VramGib = v)) return null;
                        break;
                    default:
                        error = $"unknown option: {a}";
                        return null;
                }
            }
            return o;
        }

        private static bool TryValue(string[] args, ref int i, string flag, out double value,
            out string? error, double? existing, Action<double> set)
        {
            error = null;
            value = 0;
            if (i + 1 >= args.Length)
            {
                error = $"{flag} needs a value";
                return false;
            }
            var raw = args[++i];
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || !double.IsFinite(value))
            {
                error = $"{flag} must be a finite number";
                return false;
            }
            if (value <= 0 || value > MaxInputGib)
            {
                error = $"{flag} must be > 0 and <= {MaxInputGib}";
                return false;
            }
            if (existing is { } prev && Math.Abs(prev - value) > 1e-9)
            {
                error = $"conflicting duplicate {flag}: {prev.ToString(CultureInfo.InvariantCulture)} vs {raw}";
                return false;
            }
            set(value);
            return true;
        }
    }

    // ---------------- 纯函数：判定 ----------------

    internal sealed class MachineSnapshot
    {
        public DateTime SampledAtUtc { get; set; }
        public double? AvailableRamGib { get; set; }
        public double? CommitHeadroomGib { get; set; }
        public double? SingleGpuFreeGib { get; set; }
        public string GpuSource { get; set; } = "none";
        /// <summary>GPU 未知时的原因码（null = 已知）。</summary>
        public string? GpuUnknownReason { get; set; }
    }

    internal sealed class DimResult
    {
        public double? Observed { get; set; }
        public double? Required { get; set; }
        public double? Shortfall { get; set; }
        public string State { get; set; } = "not_requested";
        public string Source { get; set; } = "";
    }

    internal sealed class Report
    {
        public int SchemaVersion { get; set; } = 1;
        public string Assessment { get; set; } = "unknown";
        public string Unit { get; set; } = "GiB";
        public string SampledAtUtc { get; set; } = "";
        public double SnapshotAgeSeconds { get; set; }
        public DimResult Ram { get; set; } = new();
        public DimResult CommitHeadroom { get; set; } = new();
        public DimResult TargetGpu { get; set; } = new();
        public List<string> Reasons { get; set; } = new();
        public List<string> ActionsTaken { get; set; } = new();
    }

    private static double R2(double v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    internal static (double? FreeGb, string Source, string? UnknownReason) EvaluateSingleGpu(
        IReadOnlyList<GpuAdapterInfo>? adapters)
    {
        if (adapters == null || adapters.Count == 0)
            return (null, "none", "target_gpu_unavailable");
        if (adapters.Count > 1)
            return (null, "multi-device", "target_gpu_unidentified");   // 不拿多卡合计顶替
        var a = adapters[0];
        if (a.DedicatedVideoMemoryBytes <= 0)
            return (null, "single-gpu-adapter", "target_gpu_capacity_unavailable");
        // 用量读不到 ≠ 空闲：非 pdh 来源（或为 0）一律记未知
        if (string.IsNullOrEmpty(a.UsageSource) || a.UsedVideoMemoryBytes <= 0)
            return (null, "single-gpu-adapter", "target_gpu_usage_unavailable");
        var freeBytes = Math.Max(0, a.DedicatedVideoMemoryBytes - a.UsedVideoMemoryBytes);
        return (R2(freeBytes / 1073741824.0), "single-gpu-adapter", null);
    }

    internal static MachineSnapshot FromSample(Metrics.MachineSample sample, DateTime nowUtc)
    {
        var mem = sample.Memory;
        double? ram = mem.TotalPhysicalBytes > 0 ? R2(mem.AvailablePhysicalBytes / 1073741824.0) : null;
        double? commit = mem.TotalCommitLimitBytes > 0
            ? R2(Math.Max(0, mem.TotalCommitLimitBytes - mem.TotalCommittedBytes) / 1073741824.0)
            : null;
        var (gpuFree, gpuSource, gpuReason) = EvaluateSingleGpu(sample.Adapters);
        return new MachineSnapshot
        {
            SampledAtUtc = nowUtc,
            AvailableRamGib = ram,
            CommitHeadroomGib = commit,
            SingleGpuFreeGib = gpuFree,
            GpuSource = gpuSource,
            GpuUnknownReason = gpuReason,
        };
    }

    internal static Report Evaluate(MachineSnapshot snapshot, double? ramReq, double? commitReq,
        double? vramReq, DateTime nowUtc, double maxSnapshotAgeSeconds = MaxSnapshotAgeSeconds)
    {
        var reasons = new List<string>();
        var report = new Report { Reasons = reasons };
        report.SampledAtUtc = snapshot.SampledAtUtc == default
            ? "" : snapshot.SampledAtUtc.ToString("O", CultureInfo.InvariantCulture);
        report.SnapshotAgeSeconds = snapshot.SampledAtUtc == default
            ? -1 : Math.Round(Math.Max(0, (nowUtc - snapshot.SampledAtUtc).TotalSeconds), 1);
        report.Ram = BuildDim(snapshot.AvailableRamGib, ramReq, "system-memory",
            "ram_below_target", "ram_unavailable", reasons);
        report.CommitHeadroom = BuildDim(snapshot.CommitHeadroomGib, commitReq, "commit-limit-minus-committed",
            "commit_headroom_below_requirement", "commit_headroom_unavailable", reasons);
        report.TargetGpu = BuildDim(snapshot.SingleGpuFreeGib, vramReq, snapshot.GpuSource,
            "target_gpu_memory_below_requirement",
            snapshot.GpuUnknownReason ?? "target_gpu_unavailable", reasons);

        bool stale = snapshot.SampledAtUtc == default
                     || (nowUtc - snapshot.SampledAtUtc).TotalSeconds > maxSnapshotAgeSeconds;
        if (stale) AddReason(report.Reasons, "snapshot_stale");

        bool anyRequested = ramReq != null || commitReq != null || vramReq != null;
        bool anyInsufficient = report.Ram.State == "insufficient"
                               || report.CommitHeadroom.State == "insufficient"
                               || report.TargetGpu.State == "insufficient";
        bool anyUnknown = report.Ram.State == "unknown"
                          || report.CommitHeadroom.State == "unknown"
                          || report.TargetGpu.State == "unknown";

        if (!anyRequested)
        {
            report.Assessment = anyInsufficient ? "insufficient" : "unknown";
            AddReason(report.Reasons, "no_requirements_provided");
        }
        else if (anyInsufficient)
        {
            report.Assessment = "insufficient";
        }
        else if (anyUnknown || stale)
        {
            report.Assessment = "unknown";
        }
        else
        {
            report.Assessment = "meets_declared_requirements";
        }
        return report;
    }

    private static DimResult BuildDim(double? observed, double? required, string source,
        string belowReason, string unknownReason, List<string> reasons)
    {
        var d = new DimResult { Observed = observed, Required = required, Source = source };
        if (required is not { } req)
        {
            d.State = "not_requested";
            d.Shortfall = null;
            return d;
        }
        d.Required = R2(req);
        if (observed is not { } obs)
        {
            d.State = "unknown";
            d.Shortfall = null;
            AddReason(reasons, unknownReason);
            return d;
        }
        var shortfall = R2(Math.Max(0, d.Required!.Value - obs));
        d.Shortfall = shortfall;
        if (shortfall > 0)
        {
            d.State = "insufficient";
            AddReason(reasons, belowReason);
        }
        else
        {
            d.State = "meets";
        }
        return d;
    }

    private static void AddReason(List<string> reasons, string reason)
    {
        if (!reasons.Contains(reason)) reasons.Add(reason);
    }

    // ---------------- 文本输出 ----------------

    private static string Num(double? v) => v is { } x ? x.ToString("0.##", CultureInfo.InvariantCulture) : "未知";

    private static string DescribeUnknown(string code) => code switch
    {
        "target_gpu_unavailable" => "未检测到可读取的 GPU 适配器（不是确认没有显卡）",
        "target_gpu_unidentified" => "存在多张显卡，无法确定目标单设备（未用多卡合计顶替）",
        "target_gpu_capacity_unavailable" => "无法读取目标显卡的显存容量",
        "target_gpu_usage_unavailable" => "无法读取目标显卡的显存用量",
        _ => "当前无法获取该维度",
    };

    internal static string FormatText(Report r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"采样时间: {r.SampledAtUtc}");
        sb.AppendLine($"物理可用: {Num(r.Ram.Observed)} GiB（整机水位，来源 {r.Ram.Source}）");
        sb.AppendLine($"提交余量: {Num(r.CommitHeadroom.Observed)} GiB（来源 {r.CommitHeadroom.Source}）");
        if (r.TargetGpu.Observed is { } gv)
            sb.AppendLine($"目标显卡可用显存: {Num(gv)} GiB（来源 {r.TargetGpu.Source}）");
        else
            sb.AppendLine($"目标显卡可用显存: 未知（{(r.TargetGpu.State == "not_requested" ? "未要求，且" : "")}" +
                          $"{DescribeUnknown(r.Reasons.FirstOrDefault(x => x.StartsWith("target_gpu_") || x == "snapshot_stale") ?? "target_gpu_unavailable")}）");
        sb.AppendLine();

        sb.AppendLine(r.Assessment switch
        {
            "insufficient" => "结论: 当前存在已声明的资源缺口（不代表任务一定会失败，但按当前观测不满足要求）",
            "meets_declared_requirements" => "结论: 当前观测满足已声明的条件（仅代表此刻已声明的需求）",
            _ => "结论: 信息不足，无法确认是否满足（未把未知当作 0 或安全）",
        });

        void Line(string label, DimResult d, string unit)
        {
            if (d.State == "not_requested") return;
            if (d.State == "unknown")
            {
                sb.AppendLine($"- {label}: 未知（缺少可靠观测；建议稍后重试或核实设备）");
                return;
            }
            if (d.State == "insufficient")
            {
                sb.AppendLine($"- {label}: 当前 {Num(d.Observed)} {unit}，距声明目标 {Num(d.Required)} {unit} 差 {Num(d.Shortfall)} {unit}；建议减少后台任务或降低需求后重测");
                return;
            }
            sb.AppendLine($"- {label}: 满足已填需求（{Num(d.Observed)} {unit} ≥ {Num(d.Required)} {unit}）");
        }
        Line("物理可用", r.Ram, "GiB");
        Line("提交余量", r.CommitHeadroom, "GiB");
        Line("目标显存", r.TargetGpu, "GiB");

        if (r.Reasons.Contains("no_requirements_provided"))
            sb.AppendLine("- 未声明任何需求：本次只报告现状，不猜测所需容量。可用 --ram-gib / --commit-gib / --vram-gib 声明。");
        if (r.Reasons.Contains("snapshot_stale"))
            sb.AppendLine("- 采样快照已过期：请稍后重采再看。");
        if (r.Ram.Observed == null) sb.AppendLine("- 物理内存计数器不可读。");
        if (r.CommitHeadroom.Observed == null) sb.AppendLine("- 提交余量计数器不可读。");

        sb.AppendLine("本次未修改系统或任何进程（未清理/未压缩/未挂起/未申请租约；只读检查）。");
        return sb.ToString().TrimEnd();
    }

    // ---------------- 入口 ----------------

    public static int Run(string[] args)
    {
        var opt = Options.Parse(args, out var error);
        if (opt == null)
        {
            Console.Error.WriteLine("preflight: " + error);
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
            var sample = Metrics.SampleMachineForCli();
            if (sample.Memory.TotalPhysicalBytes <= 0)
            {
                Console.Error.WriteLine("preflight: system memory counters unavailable");
                return ExitCollectionFailed;
            }
            var now = DateTime.UtcNow;
            var snapshot = FromSample(sample, now);
            var report = Evaluate(snapshot, opt.RamGib, opt.CommitGib, opt.VramGib, now);
            var text = opt.Json ? Serialize(report) : FormatText(report);
            using var stdout = Console.OpenStandardOutput();
            using var writer = new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true };
            writer.Write(text);
            writer.Write('\n');
            return ExitOk;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"preflight collection failed: {ex.GetType().Name}: {ex.Message}");
            return ExitCollectionFailed;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static string Serialize(Report report) => JsonSerializer.Serialize(report, JsonOptions);
}
