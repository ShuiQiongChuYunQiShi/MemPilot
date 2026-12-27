using System.Globalization;
using MemPilot.Node.Gpu;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;

namespace MemPilot.Node.Cli;

/// <summary>v0.98.0：`mempilot gpu` —— 只读输出当前 GPU 快照（nvidia-smi）；不可用明确说明。</summary>
internal static class GpuCommand
{
    public static int Run(string[] args)
    {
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
            Console.WriteLine();
            Console.WriteLine("Shows the current GPU snapshot (devices + compute processes via nvidia-smi).");
            Console.WriteLine("Unavailable is reported explicitly (available=false + error); exit 0 only when available.");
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
}
