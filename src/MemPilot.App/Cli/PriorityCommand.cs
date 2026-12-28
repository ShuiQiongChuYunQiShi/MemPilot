using System.Globalization;
using System.IO;
using System.Text.Json;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot priority set &lt;project|app&gt; &lt;target&gt; &lt;low|normal|high|0-100&gt;`
/// `mempilot priority list [--json]`
/// （v0.99.0）：设置/查看项目/应用有效优先级（写 policies.json，原子落盘）。
///
/// 生命周期：租约与影子租约默认取项目/应用规则优先级（wharf 显式传入优先）；
/// 软/硬租约的候选排序按有效优先级升序（低优先级先让出）。
/// 退出码：0 成功，1 失败，2 参数错误。
/// </summary>
internal static class PriorityCommand
{
    private const int ExitOk = 0;
    private const int ExitFailed = 1;
    private const int ExitUsage = 2;

    private const string Usage = """
        usage: mempilot priority set <project|app> <target> <low|normal|high|0-100> [--note <text>] [--data-dir <dir>]
               mempilot priority list [--json] [--data-dir <dir>]

          low = 20, normal = 50, high = 80 (or an explicit 0-100 integer)
          project target matches external project ids (case-insensitive)
          app target matches an application rule target (name or AppIdentityCatalog family key)
          set writes policies.json atomically; existing rule mode/budget are preserved
          existing rules without explicit priority are shown with effective 50

        exit codes: 0 ok, 1 failed, 2 bad arguments
        """;

    public static int Run(string[] args) => RunWithIO(args, Console.Out, Console.Error);

    internal static int RunWithIO(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var list = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (i == 0 && (args[i] is "priority" or "/priority")) continue;
            list.Add(args[i]);
        }
        if (list.Count == 0 || list[0] is "--help" or "-h" or "/?" or "help")
        {
            stdout.WriteLine(Usage);
            return list.Count == 0 ? ExitUsage : ExitOk;
        }
        var sub = list[0].ToLowerInvariant();
        if (sub is not ("set" or "list"))
        {
            stderr.WriteLine($"unknown priority command: {list[0]}");
            stderr.WriteLine(Usage);
            return ExitUsage;
        }
        var rest = list.Skip(1).ToList();
        string? dataDir = null;
        string? note = null;
        bool json = false;
        var positional = new List<string>();
        for (int i = 0; i < rest.Count; i++)
        {
            var a = rest[i];
            switch (a.ToLowerInvariant())
            {
                case "--data-dir":
                    if (i + 1 >= rest.Count) { stderr.WriteLine("--data-dir needs a value"); return ExitUsage; }
                    dataDir = rest[++i];
                    break;
                case "--note":
                    if (i + 1 >= rest.Count) { stderr.WriteLine("--note needs a value"); return ExitUsage; }
                    note = rest[++i];
                    break;
                case "--json":
                    json = true;
                    break;
                case "--help" or "-h" or "/?":
                    stdout.WriteLine(Usage);
                    return ExitOk;
                default:
                    if (a.StartsWith("-", StringComparison.Ordinal))
                    {
                        stderr.WriteLine($"unknown option: {a}");
                        return ExitUsage;
                    }
                    positional.Add(a);
                    break;
            }
        }
        dataDir ??= MemPilotPaths.ResolveDataDirReadOnly();
        try
        {
            var store = new PolicyStore(dataDir);
            return sub == "set"
                ? Set(store, positional, note, json, stdout, stderr)
                : List(store, positional, json, stdout, stderr);
        }
        catch (Exception ex)
        {
            stderr.WriteLine("priority failed: " + ex.Message);
            return ExitFailed;
        }
    }

    private static int Set(PolicyStore store, List<string> positional, string? note, bool json,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Count != 3)
        {
            stderr.WriteLine("priority set needs <project|app> <target> <low|normal|high|0-100>");
            stderr.WriteLine(Usage);
            return ExitUsage;
        }
        var kindRaw = positional[0].Trim().ToLowerInvariant();
        var target = positional[1].Trim();
        if (kindRaw is not ("project" or "app"))
        {
            stderr.WriteLine("kind must be project or app");
            return ExitUsage;
        }
        if (target.Length == 0)
        {
            stderr.WriteLine("target must not be empty");
            return ExitUsage;
        }
        if (!LeasePriorityPolicy.TryParseLevel(positional[2], out var value))
        {
            stderr.WriteLine("level must be low, normal, high or an integer 0-100");
            return ExitUsage;
        }
        var targetKind = kindRaw == "project" ? PolicyTargetKinds.Project : PolicyTargetKinds.App;
        var rules = store.Rules();
        var existing = rules.FirstOrDefault(r =>
            string.Equals(r.TargetKind, targetKind, StringComparison.OrdinalIgnoreCase)
            && TargetsEqual(r, targetKind, target));
        PolicyRule? saved;
        if (existing != null)
        {
            var updated = new PolicyRule
            {
                Id = existing.Id,
                TargetKind = existing.TargetKind,
                Target = existing.Target,
                Mode = existing.Mode,
                BudgetMb = existing.BudgetMb,
                Priority = value,
                PressureAction = existing.PressureAction,
                Source = existing.Source,
                Note = string.IsNullOrWhiteSpace(note) ? existing.Note : note!.Trim(),
                UpdatedUtc = DateTime.UtcNow
            };
            saved = store.Upsert(updated);
        }
        else
        {
            saved = store.Upsert(new PolicyRule
            {
                TargetKind = targetKind,
                Target = target,
                Mode = PolicyModes.Inherit,   // 中性模式：只设优先级，不改变自动处置档位
                Priority = value,
                Source = PolicySources.Priority,
                Note = note?.Trim() ?? "",
                UpdatedUtc = DateTime.UtcNow
            });
        }
        if (saved == null)
        {
            stderr.WriteLine("priority set failed: invalid rule or target");
            return ExitFailed;
        }
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true,
                targetKind = saved.TargetKind,
                target = saved.Target,
                priority = saved.Priority ?? LeasePriorityPolicy.Default,
                level = LeasePriorityPolicy.LevelName(saved.Priority ?? LeasePriorityPolicy.Default),
                mode = saved.Mode,
                budgetMb = saved.BudgetMb
            }, CompactJson));
        }
        else
        {
            var p = saved.Priority ?? LeasePriorityPolicy.Default;
            stdout.WriteLine($"priority set: {saved.TargetKind} {saved.Target} -> {p} ({LeasePriorityPolicy.LevelName(p)})");
        }
        return ExitOk;
    }

    private static int List(PolicyStore store, List<string> positional, bool json,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Count > 0)
        {
            stderr.WriteLine("priority list takes no positional arguments");
            return ExitUsage;
        }
        var rows = store.Rules()
            .Where(r => r.TargetKind is PolicyTargetKinds.Project or PolicyTargetKinds.App)
            .OrderBy(r => r.TargetKind == PolicyTargetKinds.Project ? 0 : 1)
            .ThenBy(r => r.Target, StringComparer.OrdinalIgnoreCase)
            .Select(r =>
            {
                int effective = r.Priority ?? LeasePriorityPolicy.Default;
                return new
                {
                    targetKind = r.TargetKind,
                    target = r.Target,
                    priority = r.Priority,
                    effectivePriority = effective,
                    level = LeasePriorityPolicy.LevelName(effective),
                    mode = r.Mode,
                    budgetMb = r.BudgetMb,
                    note = r.Note
                };
            })
            .ToList();
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(rows, PrettyJson));
            return ExitOk;
        }
        if (rows.Count == 0)
        {
            stdout.WriteLine("no project/app priority rules (all use default 50)");
            return ExitOk;
        }
        stdout.WriteLine("kind     target                           priority  level   mode      budget");
        foreach (var r in rows)
        {
            var pr = r.priority is { } p ? $"{p} (set)" : $"{r.effectivePriority} (default)";
            stdout.WriteLine($"{r.targetKind,-8} {r.target,-32} {pr,-18} {r.level,-7} {r.mode,-9} " +
                             (r.budgetMb is { } b ? $"{b} MB" : "—"));
        }
        return ExitOk;
    }

    private static bool TargetsEqual(PolicyRule rule, string targetKind, string target)
    {
        if (string.Equals(rule.Target, target, StringComparison.OrdinalIgnoreCase)) return true;
        if (targetKind == PolicyTargetKinds.App)
        {
            var a = rule.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? rule.Target[..^4] : rule.Target;
            var b = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target[..^4] : target;
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}
