using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot report export [--out &lt;path&gt;] [--preview] [--yes] [--days N] [--data-dir &lt;path&gt;]`
/// （v0.69.0 / A06）：**主动脱敏导出**入口，与本地完整排查用的 `audit export` 分开。
///
/// 字段白名单由 <see cref="RedactedReport.Build"/> 硬编码：只输出工具版本、时间区间、
/// 固定枚举分类/结果、资源区间（可用字节）与必要计数；不复制 Target/Reason/Details/Code/Args 等
/// 任何自由文本，因此不含进程名、路径、用户名、命令行、令牌、提示词或客户素材。
///
/// 预览与确认：无 --out 或带 --preview 时只打印预览、绝不写文件；带 --out 时先打印预览并询问，
/// 输入非 y 则取消且不创建目录/不写任何文件；写盘只有成功后才打印完成消息。
/// 退出码：0 成功（含用户取消），1 读写失败，2 参数错误。
/// </summary>
public static class RedactedReportExport
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    public static int Run(string[] args) => RunWithIO(args, Console.In, Console.Out, Console.Error);

    internal static int RunWithIO(string[] args, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        string? outPath = null, dataDirArg = null;
        bool preview = false, yes = false;
        int? days = null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "report":
                case "export":
                    break;
                case "--out" or "-o":
                    if (i + 1 >= args.Length) return Usage(stderr, "--out 需要一个路径");
                    outPath = args[++i];
                    break;
                case "--preview":
                    preview = true;
                    break;
                case "--yes" or "-y":
                    yes = true;
                    break;
                case "--days":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out var d) || d < 1 || d > 3650)
                        return Usage(stderr, "--days 需要 1–3650 的整数");
                    days = d;
                    break;
                case "--data-dir":
                    if (i + 1 >= args.Length) return Usage(stderr, "--data-dir 需要一个路径");
                    dataDirArg = args[++i];
                    break;
                case "--help" or "-h" or "/?":
                    PrintUsage(stdout);
                    return 0;
                default:
                    return Usage(stderr, $"未知参数：{a}");
            }
        }

        try
        {
            var dir = dataDirArg ?? MemPilotPaths.ResolveDataDirReadOnly();
            var decisions = AuditExport.LoadJsonl<DecisionEntry>(Path.Combine(dir, "decisions.json"));
            var audits = AuditExport.LoadJsonl<AuditEntry>(Path.Combine(dir, "audit.json"));
            var report = RedactedReport.Build(decisions, audits, UpdateService.CurrentVersion,
                DateTime.UtcNow, days);
            var json = JsonSerializer.Serialize(report, Json) + "\n";

            if (preview || outPath == null)
            {
                stdout.Write(json);
                return 0;
            }

            if (!yes)
            {
                stdout.Write(json);
                stdout.Flush();
                stderr.Write($"即将写入脱敏报告到 {Path.GetFullPath(outPath)}，继续？[y/N] ");
                stderr.Flush();
                var answer = stdin.ReadLine()?.Trim();
                var confirmed = string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase);
                if (!confirmed)
                {
                    stderr.WriteLine();
                    stderr.WriteLine("已取消：未写入任何文件。");
                    return 0;
                }
            }

            var full = Path.GetFullPath(outPath);
            var parent = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            var tmp = full + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                File.Move(tmp, full, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            stdout.WriteLine($"已导出脱敏报告 → {full}");
            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"导出失败：{ex.Message}");
            return 1;
        }
    }

    private static int Usage(TextWriter stderr, string message)
    {
        stderr.WriteLine(message);
        PrintUsage(stderr);
        return 2;
    }

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("""
            用法：mempilot report export [选项]

              --out, -o <path>      写入文件（默认只打印预览，不落盘）
              --preview             只预览，不写任何文件（与 --out 同用时以预览为准）
              --yes, -y             跳过确认（脚本化导出；仍需 --out）
              --days <N>            只包含最近 N 天（1–3650；默认全部本地日志）
              --data-dir <path>     数据目录（默认 %APPDATA%\MemPilot，只读）
              --help, -h            显示本帮助

            字段白名单（不含任何自由文本）：schemaVersion / tool / toolVersion / generatedUtc /
            timeRange / counts（固定分类与结果枚举计数）/ resourceRange（可用字节区间）/
            events（时间、固定分类、固定结果、可用字节；最多 200 条，eventsTruncated 标明截断）。

            不含：进程名、路径、用户名、命令行、令牌、提示词、客户素材、原始 Reason/Details。
            预览后输入非 y 即取消，不创建目录、不写文件、不创建数据目录。
            退出码：0 成功（含取消），1 读写失败，2 参数错误。
            """);
    }
}
