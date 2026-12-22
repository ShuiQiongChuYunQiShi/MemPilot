using System.IO;
using System.Text;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot audit export`：把决策日志与审计日志导出成人类可读的报告（v0.34.0）。
///
/// ## 为什么需要
/// B 端尽调会问：「这个工具动过什么？它**拒绝**了什么？」后者比前者更能证明安全。
/// 原始 `decisions.json` / `audit.json` 是 JSONL，回答不了这个问题——得自己 group by。
/// 已有 <see cref="DecisionExport"/> 输出 CSV/JSON（给程序读），本命令输出 Markdown
/// （给人读，按拒绝原因聚合）。
///
/// ## 只读约束（不可逾越）
/// - 只**读** `decisions.json` / `audit.json`，不写、不构造任何 Recorder
///   （它们的构造函数会 prune，等同于修改文件）
/// - 不启动 GUI、不碰单实例 Mutex、不联网
/// - 输出到 stdout 或 `--out <file>`；不传 `--out` 时不落盘
///
/// ## 退出码
/// 0 = 成功；1 = 读取失败；2 = 参数错误。
/// </summary>
public static class AuditExport
{
    public static int Run(string[] args)
    {
        string? outPath = null;
        string format = "markdown";
        string? dataDirArg = null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "audit":
                case "export":
                    break;                       // 命令名词，跳过
                case "--out" or "-o":
                    if (i + 1 >= args.Length) return Usage("--out 需要一个路径");
                    outPath = args[++i];
                    break;
                case "--format" or "-f":
                    if (i + 1 >= args.Length) return Usage("--format 需要 markdown 或 json");
                    format = args[++i].ToLowerInvariant();
                    break;
                case "--data-dir":
                    if (i + 1 >= args.Length) return Usage("--data-dir 需要一个路径");
                    dataDirArg = args[++i];
                    break;
                case "--help" or "-h" or "/?":
                    PrintUsage();
                    return 0;
                default:
                    return Usage($"未知参数：{a}");
            }
        }

        if (format is not ("markdown" or "md" or "json"))
            return Usage($"--format 只支持 markdown 或 json（收到 {format}）");

        try
        {
            var dir = dataDirArg ?? MemPilotPaths.ResolveDataDirReadOnly();   // v0.67.0：只读入口不建目录
            var decisions = LoadJsonl<DecisionEntry>(Path.Combine(dir, "decisions.json"));
            var audits = LoadJsonl<AuditEntry>(Path.Combine(dir, "audit.json"));

            string content = format == "json"
                ? BuildJson(decisions, audits)
                : AuditReport.ToMarkdown(decisions, audits);

            if (outPath != null)
            {
                var full = Path.GetFullPath(outPath);
                var parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.WriteAllText(full, content, new UTF8Encoding(false));
                Console.WriteLine($"已导出 {decisions.Count} 条决策 / {audits.Count} 条审计 → {full}");
            }
            else
            {
                Console.Write(content);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"导出失败：{ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// 读 JSONL。文件不存在返回空列表（首次使用没有日志是正常状态，不是错误）。
    /// 单行解析失败就跳过该行——一条坏记录不该让整份报告失败。
    /// </summary>
    internal static List<T> LoadJsonl<T>(string path) where T : class
    {
        var list = new List<T>();
        if (!File.Exists(path)) return list;

        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;

            // v0.56.0：热文件是**单行 JSON 数组**（JsonFileStore.Compact 的落盘形态），
            // 归档 .jsonl 才是逐行对象。旧实现只按对象反序列化 → 数组行永远失败并被静默跳过，
            // 于是 `audit export` 对热文件实际导出 0 条。
            if (trimmed[0] == '[')
            {
                try
                {
                    var arr = System.Text.Json.JsonSerializer.Deserialize<List<T>>(trimmed);
                    if (arr != null) list.AddRange(arr);
                }
                catch { /* 跳过坏行 */ }
                continue;
            }

            try
            {
                var item = System.Text.Json.JsonSerializer.Deserialize<T>(trimmed);
                if (item != null) list.Add(item);
            }
            catch { /* 跳过坏行，不中断导出 */ }
        }
        return list;
    }

    private static string BuildJson(List<DecisionEntry> decisions, List<AuditEntry> audits)
    {
        var payload = new
        {
            schemaVersion = 1,
            generatedUtc = DateTime.UtcNow.ToString("O"),
            decisions = decisions.OrderBy(d => d.TimestampUtc).Select(d => new
            {
                timeUtc = d.TimestampUtc.ToString("O"),
                kind = d.Kind,
                target = d.Target,
                decision = d.Decision,
                reason = d.Reason,
                code = d.Code,
            }),
            audit = audits.OrderBy(a => a.TimestampUtc).Select(a => new
            {
                timeUtc = a.TimestampUtc.ToString("O"),
                action = a.Action,
                target = a.Target,
                level = a.Level,
                result = AuditText.Render(a),
                memoryBeforeBytes = a.MemoryBeforeBytes,
                memoryAfterBytes = a.MemoryAfterBytes,
                details = a.Details,
            }),
        };
        return System.Text.Json.JsonSerializer.Serialize(payload,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    private static int Usage(string message)
    {
        Console.Error.WriteLine(message);
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("""
            用法：mempilot audit export [选项]

              --out, -o <path>      写入文件（默认输出到 stdout）
              --format, -f <fmt>    markdown（默认）或 json
              --data-dir <path>     数据目录（默认 %APPDATA%\\MemPilot）
              --help, -h            显示本帮助

            报告内容：按原因聚合、进程排行、处置审计、完整时间线。
            只读：不修改任何文件，不联网。
            """);
    }
}
