using System.IO;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot network export [--out &lt;dir&gt;]`（v0.48.0）：打包断连现场。
///
/// 断连最难的不是分析，是"出事那一刻的数据还在不在"。这个命令把最近的
/// netinc-*.jsonl（异常前后 1 秒粒度帧）、最近一天平时帧和 audit.json 复制到
/// 一个目录，方便事后离线核对。
///
/// 只读源目录：构造 Recorder 时 pruneOnCreate:false，不创建、不清理 history。
/// </summary>
internal static class NetworkExport
{
    public static int Run(string[] args)
    {
        string? outDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--out" or "-o")
            {
                if (i + 1 < args.Length) outDir = args[++i];
            }
            else if (args[i] is "--help" or "-h")
            {
                Console.WriteLine("usage: mempilot network export [--out <dir>]");
                return 0;
            }
        }

        var dataDir = MemPilotPaths.ResolveDataDirReadOnly();
        outDir ??= Path.Combine(dataDir, "exports", $"network-{DateTime.Now:yyyyMMdd-HHmmss}");

        var recorder = new NetworkHealthRecorder(dataDir, pruneOnCreate: false);
        var result = recorder.ExportIncidentBundle(outDir);
        if (result == null)
        {
            Console.WriteLine("nothing to export (no incident files and no frames)");
            return 1;
        }
        Console.WriteLine("exported to " + result);
        return 0;
    }
}
