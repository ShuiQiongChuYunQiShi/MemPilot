using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot resources precheck [--json] [--apply] [--source &lt;file&gt;] [--data-dir &lt;dir&gt;]`（v0.100.0）：
/// 只读采集当前进程/外部清单/策略，输出三域分类与优先级/动作建议；
/// **默认不写盘**；只有显式 `--apply` 才把缺失的规则写入 policies.json（绝不覆盖既有规则）。
/// 退出码：0 成功，1 失败，2 参数错误。
/// </summary>
internal static class ResourcesCommand
{
    private const int ExitOk = 0;
    private const int ExitFailed = 1;
    private const int ExitUsage = 2;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private const string Usage = """
        usage: mempilot resources precheck [--json] [--apply] [--source <file>] [--data-dir <dir>]

          --json            machine-readable report (camelCase)
          --apply           write missing suggested rules to policies.json (does not overwrite existing rules)
          --source <file>   external project manifest (default: config ExternalProjectsPath, else <data dir>/external-projects.json)
          --data-dir <dir>  data directory for policies/config (read-only unless --apply)

        classifies known external projects and running third-party app families into three domains
        (project / third_party / system), suggesting priority and pressure action. Nothing is
        persisted until the user confirms in the UI or passes --apply.
        exit codes: 0 ok, 1 failed, 2 bad arguments
        """;

    internal sealed class PrecheckInput
    {
        public IReadOnlyList<ProcessInfo> Procs { get; init; } = Array.Empty<ProcessInfo>();
        public IReadOnlyList<ExternalProjectSpec> Specs { get; init; } = Array.Empty<ExternalProjectSpec>();
        public string SourcePath { get; init; } = "";
        public bool SourceOk { get; init; } = true;
        public string SourceError { get; init; } = "";
    }

    public static int Run(string[] args) => RunWithIO(args, Console.Out, Console.Error);

    internal static int RunWithIO(string[] args, TextWriter stdout, TextWriter stderr,
        Func<string?, string?, PrecheckInput>? collector = null)
    {
        var list = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (i == 0 && (args[i] is "resources" or "/resources")) continue;
            list.Add(args[i]);
        }
        if (list.Count == 0 || list[0] is "--help" or "-h" or "/?" or "help")
        {
            stdout.WriteLine(Usage);
            return list.Count == 0 ? ExitUsage : ExitOk;
        }
        if (list[0].ToLowerInvariant() != "precheck")
        {
            stderr.WriteLine($"unknown resources command: {list[0]}");
            stderr.WriteLine(Usage);
            return ExitUsage;
        }

        bool json = false, apply = false;
        string? sourcePathArg = null, dataDir = null;
        for (int i = 1; i < list.Count; i++)
        {
            var a = list[i];
            switch (a.ToLowerInvariant())
            {
                case "--json": json = true; break;
                case "--apply": apply = true; break;
                case "--source":
                    if (i + 1 >= list.Count) { stderr.WriteLine("--source needs a file path"); return ExitUsage; }
                    sourcePathArg = list[++i];
                    break;
                case "--data-dir":
                    if (i + 1 >= list.Count) { stderr.WriteLine("--data-dir needs a value"); return ExitUsage; }
                    dataDir = list[++i];
                    break;
                case "--help" or "-h" or "/?":
                    stdout.WriteLine(Usage);
                    return ExitOk;
                default:
                    stderr.WriteLine($"unknown option: {a}");
                    return ExitUsage;
            }
        }
        var dir = dataDir ?? MemPilotPaths.ResolveDataDirReadOnly();
        try
        {
            var input = collector != null ? collector(dir, sourcePathArg) : Collect(dir, sourcePathArg);
            var rules = new PolicyStore(dir).Rules();
            IReadOnlyList<ExternalProjectObservation> observations = input.SourceOk && input.Specs.Count > 0 && input.Procs.Count > 0
                ? ExternalProjectLedger.Observe(input.Procs, input.Specs, null, null, cpuMeasured: false)
                : Array.Empty<ExternalProjectObservation>();
            var report = ResourcePrecheck.Build(input.Procs, input.Specs, observations, rules, DateTime.UtcNow);
            if (apply)
            {
                var store = new PolicyStore(dir);
                report.Applied = ResourcePrecheck.Apply(store, report);
            }
            if (json)
            {
                stdout.WriteLine(JsonSerializer.Serialize(report, Json));
                return ExitOk;
            }
            WriteText(report, input, stdout);
            return ExitOk;
        }
        catch (Exception ex)
        {
            stderr.WriteLine("resources precheck failed: " + ex.GetType().Name + ": " + ex.Message);
            return ExitFailed;
        }
    }

    private static void WriteText(ResourcePrecheckReport report, PrecheckInput input, TextWriter stdout)
    {
        if (!input.SourceOk)
            stdout.WriteLine($"source: {input.SourcePath} · {input.SourceError}");
        stdout.WriteLine($"resources precheck: {report.Suggestions.Count} suggestion(s) " +
                         $"(add {report.AddCount}, keep {report.KeepCount})");
        foreach (var s in report.Suggestions)
        {
            stdout.WriteLine($"  [{s.Action}] {s.Kind} {s.Target} · domain={s.Domain} · " +
                             $"priority=P{s.SuggestedPriority} · action={s.SuggestedPressureAction} · " +
                             $"mode={s.SuggestedMode} · reason={s.ReasonCode}" +
                             (s.WorkingSetBytes is { } ws ? $" · ws={ws / 1048576.0:F0} MB" : "") +
                             (s.Running ? " · running" : ""));
        }
        if (report.Applied.HasValue)
            stdout.WriteLine($"applied {report.Applied.Value} rule(s) to policies.json");
    }

    private static PrecheckInput Collect(string dataDir, string? sourceArg)
    {
        var config = new ConfigStore(dataDir, readOnly: true).Config;
        var sourcePath = sourceArg ?? ExternalProjectSource.ResolveDefaultPath(config.ExternalProjectsPath, dataDir);
        var source = ExternalProjectSource.LoadFile(sourcePath);

        var probe = new ProcessService();
        var services = new ServiceService();
        var svcByPid = services.MapByPid(services.EnumerateServices());
        var protectedNames = new HashSet<string>(config.ProtectedNames, StringComparer.OrdinalIgnoreCase);
        var feedback = new FeedbackStore(dataDir);
        var catalog = ProgramCatalogService.TryLoad(Path.Combine(dataDir, "programs.json"));
        var policies = new PolicyStore(dataDir);
        var classifier = new ClassificationEngine(feedback, catalog, policies);
        var procs = probe.EnumerateProcesses();
        foreach (var p in procs) classifier.Classify(p, svcByPid, protectedNames);
        return new PrecheckInput
        {
            Procs = procs,
            Specs = source.Projects,
            SourcePath = sourcePath,
            SourceOk = source.Ok,
            SourceError = source.Error ?? ""
        };
    }
}
