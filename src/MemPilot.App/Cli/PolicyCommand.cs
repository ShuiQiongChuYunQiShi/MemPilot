using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot policy set|list`（v0.100.0）：管理策略规则（policies.json，原子落盘）。
/// set 支持 path/directory/name/app/project 目标与 mode/priority/budget/pressure-action/source/note；
/// 更新既有规则时未指定的字段保留原值；新建规则默认 mode=inherit（中性，不改变自动清理档位）。
/// list 输出全部规则（--json 给机器可读）。
/// 退出码：0 成功，1 失败，2 参数错误。
/// </summary>
internal static class PolicyCommand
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
        usage: mempilot policy set <kind> <target> [options]
               mempilot policy list [--json] [--data-dir <dir>]

          kind: path | directory | name | app | project
          options for set:
            --mode inherit|allow|trim|whitelist|protect      (new rule default: inherit)
            --priority <0-100>
            --budget-mb <N|0>                                 (0 clears; omitted keeps existing)
            --pressure-action inherit|none|trim|suspend|close (new rule default: inherit)
            --source <manual|precheck|priority|import>
            --note <text>
            --data-dir <dir>

        pressure actions: none = no automatic pressure action; trim = L1 only;
          suspend = L1+L2 (resumable); close = L1+L2+L3 (must be explicit);
          L4 force-kill is never automatic (manual double-confirm only).
        update keeps unspecified fields of an existing rule; writes policies.json atomically.
        exit codes: 0 ok, 1 failed, 2 bad arguments
        """;

    public static int Run(string[] args) => RunWithIO(args, Console.Out, Console.Error);

    internal static int RunWithIO(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var list = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (i == 0 && (args[i] is "policy" or "/policy")) continue;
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
            stderr.WriteLine($"unknown policy command: {list[0]}");
            stderr.WriteLine(Usage);
            return ExitUsage;
        }

        string? dataDir = null;
        bool json = false;
        string? mode = null, pressureAction = null, source = null, note = null;
        string? budgetRaw = null;
        int? priority = null;
        var positional = new List<string>();
        var rest = list.Skip(1).ToList();
        for (int i = 0; i < rest.Count; i++)
        {
            var a = rest[i];
            switch (a.ToLowerInvariant())
            {
                case "--data-dir":
                    if (i + 1 >= rest.Count) { stderr.WriteLine("--data-dir needs a value"); return ExitUsage; }
                    dataDir = rest[++i];
                    break;
                case "--mode":
                    if (i + 1 >= rest.Count) { stderr.WriteLine("--mode needs a value"); return ExitUsage; }
                    mode = rest[++i].Trim().ToLowerInvariant();
                    break;
                case "--pressure-action":
                    if (i + 1 >= rest.Count) { stderr.WriteLine("--pressure-action needs a value"); return ExitUsage; }
                    pressureAction = rest[++i].Trim().ToLowerInvariant();
                    break;
                case "--source":
                    if (i + 1 >= rest.Count) { stderr.WriteLine("--source needs a value"); return ExitUsage; }
                    source = rest[++i].Trim().ToLowerInvariant();
                    break;
                case "--note":
                    if (i + 1 >= rest.Count) { stderr.WriteLine("--note needs a value"); return ExitUsage; }
                    note = rest[++i];
                    break;
                case "--priority":
                    if (i + 1 >= rest.Count || !int.TryParse(rest[++i], out var pri) || pri < 0 || pri > 100)
                    { stderr.WriteLine("--priority needs an integer 0-100"); return ExitUsage; }
                    priority = pri;
                    break;
                case "--budget-mb":
                    if (i + 1 >= rest.Count) { stderr.WriteLine("--budget-mb needs a value"); return ExitUsage; }
                    budgetRaw = rest[++i].Trim();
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
                ? Set(store, positional, mode, priority, budgetRaw, pressureAction, source, note, stdout, stderr)
                : List(store, positional, json, stdout, stderr);
        }
        catch (Exception ex)
        {
            stderr.WriteLine("policy failed: " + ex.Message);
            return ExitFailed;
        }
    }

    private static int Set(PolicyStore store, List<string> positional, string? modeOpt, int? priorityOpt,
        string? budgetRaw, string? pressureOpt, string? sourceOpt, string? noteOpt,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Count != 2)
        {
            stderr.WriteLine("policy set needs <kind> <target>");
            stderr.WriteLine(Usage);
            return ExitUsage;
        }
        var kind = positional[0].Trim().ToLowerInvariant();
        var target = positional[1].Trim();
        if (!PolicyTargetKinds.IsValid(kind))
        {
            stderr.WriteLine("kind must be path, directory, name, app or project");
            return ExitUsage;
        }
        if (target.Length == 0)
        {
            stderr.WriteLine("target must not be empty");
            return ExitUsage;
        }
        if (modeOpt != null && !PolicyModes.IsValid(modeOpt))
        {
            stderr.WriteLine("mode must be inherit, allow, trim, whitelist or protect");
            return ExitUsage;
        }
        if (pressureOpt != null && !PolicyPressureActions.IsValid(pressureOpt))
        {
            stderr.WriteLine("pressure-action must be inherit, none, trim, suspend or close");
            return ExitUsage;
        }

        var rules = store.Rules();
        var existing = rules.FirstOrDefault(r =>
            string.Equals(r.TargetKind, kind, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Target, NormalizeTarget(kind, target), StringComparison.OrdinalIgnoreCase));

        string mode = modeOpt ?? existing?.Mode ?? PolicyModes.Inherit;
        int? priority = priorityOpt ?? existing?.Priority;
        int? budget = existing?.BudgetMb;
        if (budgetRaw != null)
        {
            if (budgetRaw.Equals("none", StringComparison.OrdinalIgnoreCase) || budgetRaw == "0")
            {
                budget = null;
            }
            else if (!int.TryParse(budgetRaw, out var mb) || mb <= 0 || mb > 1024 * 1024)
            {
                stderr.WriteLine("--budget-mb must be 0 or 1-1048576");
                return ExitUsage;
            }
            else budget = mb;
        }
        string pressure = pressureOpt ?? existing?.PressureAction ?? PolicyPressureActions.Inherit;
        string source = sourceOpt ?? existing?.Source ?? PolicySources.Manual;
        string note = noteOpt ?? existing?.Note ?? "";

        var saved = store.AddOrUpdate(kind, target, mode, budget, note, existing?.Id,
            priority, pressure, source);
        if (saved == null)
        {
            stderr.WriteLine("policy save failed (invalid rule)");
            return ExitFailed;
        }
        stdout.WriteLine($"policy set: {saved.TargetKind} {saved.Target} mode={saved.Mode} " +
                         $"priority={(saved.Priority is { } p ? p.ToString(CultureInfo.InvariantCulture) : "-")} " +
                         $"pressureAction={saved.PressureAction} source={saved.Source}");
        return ExitOk;
    }

    private static int List(PolicyStore store, List<string> positional, bool json, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Count != 0)
        {
            stderr.WriteLine("policy list takes no positional arguments");
            return ExitUsage;
        }
        var rules = store.Rules();
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(rules, Json));
            return ExitOk;
        }
        if (rules.Count == 0)
        {
            stdout.WriteLine("policy: no rules");
            return ExitOk;
        }
        stdout.WriteLine($"policy: {rules.Count} rule(s)");
        foreach (var r in rules)
        {
            stdout.WriteLine($"  {r.TargetKind} {r.Target} · mode={r.Mode} · " +
                             $"priority={(r.Priority is { } p ? "P" + p : "-")} · " +
                             $"pressureAction={r.PressureAction} · source={r.Source} · " +
                             $"budget={(r.BudgetMb is { } b ? b + " MB" : "-")}" +
                             (r.Note.Length > 0 ? $" · {r.Note}" : ""));
        }
        return ExitOk;
    }

    private static string NormalizeTarget(string kind, string target)
    {
        var t = (target ?? "").Trim();
        if (kind is PolicyTargetKinds.Name or PolicyTargetKinds.App)
            return PolicyStore.NormalizeName(t);
        if (kind is PolicyTargetKinds.Path or PolicyTargetKinds.Directory)
            return PolicyStore.NormalizePath(t);
        return t;
    }
}
