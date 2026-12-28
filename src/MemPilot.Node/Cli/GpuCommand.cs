using System.Globalization;
using MemPilot.Node.Gpu;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;

namespace MemPilot.Node.Cli;

/// <summary>
/// v0.98.0：`mempilot gpu` —— 只读输出当前 GPU 快照（NVIDIA nvidia-smi / AMD sysfs + 可选 rocm-smi）；
/// 不可用明确说明。
/// v0.101.0：`mempilot gpu leases [--json] [--pretty]` 只读列出节点本地 GPU 租约（active/未过期）。
/// </summary>
internal static class GpuCommand
{
    public static int Run(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "leases", StringComparison.OrdinalIgnoreCase))
            return Leases(args[1..]);

        bool json = false, pretty = false, help = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            Console.Error.WriteLine("mempilot gpu: unknown option: " + args[i]);
            return Program.ExitBadArgs;
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot gpu [--json] [--pretty]");
            Console.WriteLine("       mempilot gpu leases [--json] [--pretty]");
            Console.WriteLine();
            Console.WriteLine("Shows the current GPU snapshot (NVIDIA nvidia-smi, or AMD sysfs + optional rocm-smi processes).");
            Console.WriteLine("Unavailable is reported explicitly (available=false + error); exit 0 only when available.");
            Console.WriteLine("'gpu leases' lists node-local active GPU leases (shared/exclusive) from <data>/gpu-leases.jsonl.");
            return Program.ExitOk;
        }

        var snapshot = GpuProbe.Collect();
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(snapshot, pretty));
        }
        else if (!snapshot.Available)
        {
            Console.WriteLine("gpu: unavailable" + (string.IsNullOrWhiteSpace(snapshot.Error) ? "" : " (" + snapshot.Error.Trim() + ")"));
        }
        else
        {
            foreach (var g in snapshot.Devices)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "gpu {0}: {1} · mem {2} / {3} · util {4}% · temp {5}C · power {6}",
                    g.Index, g.Name, ByteText.Human(g.MemoryUsedBytes), ByteText.Human(g.MemoryTotalBytes),
                    g.UtilizationGpuPercent?.ToString(CultureInfo.InvariantCulture) ?? "-",
                    g.TemperatureC?.ToString(CultureInfo.InvariantCulture) ?? "-",
                    g.PowerDrawW is double pw ? pw.ToString("0.#", CultureInfo.InvariantCulture) + "W" : "-"));
            }
            if (snapshot.Processes.Length == 0 && !string.IsNullOrWhiteSpace(snapshot.ProcessNote))
                Console.WriteLine("  processes: " + snapshot.ProcessNote);
            foreach (var p in snapshot.Processes)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  pid {0} · gpu {1} · mem {2} · unit {3}",
                    p.Pid, p.GpuIndex?.ToString(CultureInfo.InvariantCulture) ?? "-",
                    ByteText.Human(p.UsedMemoryBytes), p.Unit ?? "-"));
            }
        }
        return snapshot.Available ? Program.ExitOk : Program.ExitFailure;
    }

    private static int Leases(string[] args)
    {
        bool json = false, pretty = false, help = false;
        string? dataDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            switch (args[i])
            {
                case "--data-dir":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("mempilot gpu leases: --data-dir needs a value");
                        return Program.ExitBadArgs;
                    }
                    dataDir = args[++i];
                    break;
                default:
                    Console.Error.WriteLine("mempilot gpu leases: unknown option: " + args[i]);
                    return Program.ExitBadArgs;
            }
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot gpu leases [--json] [--pretty] [--data-dir <dir>]");
            Console.WriteLine("Lists node-local active GPU leases (shared/exclusive) from <data>/gpu-leases.jsonl.");
            return Program.ExitOk;
        }
        var dir = dataDir ?? NodePaths.ResolveDataDir();
        var leases = GpuLeaseStore.List(dir, DateTime.UtcNow);
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(new { schemaVersion = 1, count = leases.Count, leases }, pretty));
            return Program.ExitOk;
        }
        Console.WriteLine("gpu leases: " + leases.Count.ToString(CultureInfo.InvariantCulture) + " active");
        foreach (var l in leases)
        {
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  {0} · project {1} · {2} · gpu {3} · {4} MB · {5} · expires {6:o}",
                l.Id, l.Project ?? "-", l.Mode, l.GpuIndex, l.MemoryMb, l.OwnerKind,
                l.ExpiresUtc.ToUniversalTime()));
        }
        return Program.ExitOk;
    }
}
