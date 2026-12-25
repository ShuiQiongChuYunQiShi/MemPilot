using System.IO;
using System.Text;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot lease export [--out &lt;path&gt;] [--format json|csv] [--limit N] [--data-dir &lt;dir&gt;]`（v0.93.0）：
/// 只读租约账本（`%APPDATA%\MemPilot\lease-ledger.jsonl`）并导出 JSON/CSV；无 --out 时打印到 stdout。
/// 退出码：0 成功，1 读写失败，2 参数错误。
/// </summary>
internal static class LeaseExport
{
    public static int Run(string[] args) => RunWithIO(args, Console.Out, Console.Error);

    internal static int RunWithIO(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? outPath = null, dataDirArg = null;
        string format = "json";
        int? limit = null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "lease":
                case "export":
                    break;
                case "--out" or "-o":
                    if (i + 1 >= args.Length) return Usage(stderr, "--out needs a path");
                    outPath = args[++i];
                    break;
                case "--format" or "-f":
                    if (i + 1 >= args.Length) return Usage(stderr, "--format needs json or csv");
                    format = args[++i].Trim().ToLowerInvariant();
                    if (format is not ("json" or "csv")) return Usage(stderr, "--format must be json or csv");
                    break;
                case "--limit":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out var n) || n < 1)
                        return Usage(stderr, "--limit needs a positive integer");
                    limit = n;
                    break;
                case "--data-dir":
                    if (i + 1 >= args.Length) return Usage(stderr, "--data-dir needs a path");
                    dataDirArg = args[++i];
                    break;
                case "--help" or "-h" or "/?":
                    PrintUsage(stdout);
                    return 0;
                default:
                    return Usage(stderr, $"unknown option: {a}");
            }
        }

        try
        {
            var dir = dataDirArg ?? MemPilotPaths.ResolveDataDirReadOnly();
            var store = new LeaseLedgerStore(dir);
            string text = format == "csv" ? store.ExportCsv(limit) : store.ExportJson(limit);
            if (string.IsNullOrEmpty(outPath))
            {
                stdout.Write(text);
                return 0;
            }
            var full = Path.GetFullPath(outPath);
            var parent = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            // CSV 带 BOM（Excel 打开中文不乱码）；JSON 不带 BOM。
            File.WriteAllText(full, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: format == "csv"));
            stdout.WriteLine($"exported {store.Count} lease ledger entries ({format}) -> {full}");
            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine("lease export failed: " + ex.Message);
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
            usage: mempilot lease export [options]

              --out, -o <path>     write to a file (default: print to stdout)
              --format, -f <fmt>   json (default) or csv (UTF-8 with BOM)
              --limit <N>          export only the newest N entries (chronological order)
              --data-dir <path>    data directory (default %APPDATA%\MemPilot; read-only)
              --help, -h           show this help

            Reads lease-ledger.jsonl (terminal lease/queue evidence, max 1000 entries / 30 days).
            Exit codes: 0 ok, 1 read/write failed, 2 bad arguments.
            """);
    }
}
