using System.Reflection;
using MemPilot.Node.Cli;

namespace MemPilot.Node;

internal static class Program
{
    internal const int ExitOk = 0;
    internal const int ExitFailure = 1;
    internal const int ExitBadArgs = 2;

    public static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("mempilot: " + ex.Message);
            return ExitFailure;
        }
    }

    internal static string Version
    {
        get
        {
            var asm = typeof(Program).Assembly;
            var v = asm.GetName().Version;
            if (v != null) return v.Major + "." + v.Minor + "." + v.Build;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plus = info.IndexOf('+');
                return plus > 0 ? info[..plus] : info;
            }
            return "0.0.0";
        }
    }

    internal static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage(Console.Error);
            return ExitBadArgs;
        }

        // 以 mempilotd 名字调用（或 `mempilot daemon`）都进入守护模式。
        var exeName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
        var cmd = args[0];
        if (string.Equals(exeName, "mempilotd", StringComparison.OrdinalIgnoreCase))
            return DaemonCommand.Run(args);

        switch (cmd.ToLowerInvariant())
        {
            case "run":
                return RunCommand.Run(args[1..]);
            case "status":
                return StatusCommand.Run(args[1..]);
            case "sessions":
                return SessionsCommand.Run(args[1..]);
            case "jobs":
                return JobCommands.Run(args[1..]);
            case "doctor":
                return DoctorCommand.Run(args[1..]);
            case "daemon":
            case "mempilotd":
                return DaemonCommand.Run(args[1..]);
            case "policy":
                return PolicyCommand.Run(args[1..]);
            case "freeze":
                return PolicyCommand.Freeze(args[1..]);
            case "unfreeze":
                return PolicyCommand.Unfreeze(args[1..]);
            case "web":
                return WebCommand.Run(args[1..]);
            case "config":
                return ConfigCommand.Run(args[1..]);
            case "gpu":
                return GpuCommand.Run(args[1..]);
            case "token":
                return TokenCommand.Run(args[1..]);
            case "health":
                return HealthCommand.Run(args[1..]);
            case "logs":
                return LogsCommand.Run(args[1..]);
            case "version":
            case "--version":
            case "/version":
                Console.WriteLine(Version);
                return ExitOk;
            case "help":
            case "--help":
            case "-h":
            case "/?":
                PrintUsage(Console.Out);
                return ExitOk;
            default:
                Console.Error.WriteLine("mempilot: unknown command: " + cmd);
                PrintUsage(Console.Error);
                return ExitBadArgs;
        }
    }

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("mempilot " + Version + " (Linux compute node, cgroup v2)");
        w.WriteLine();
        w.WriteLine("usage: mempilot <command> [options]");
        w.WriteLine();
        w.WriteLine("  run [options] -- <command> [args...]   run a command in a transient cgroup v2 scope");
        w.WriteLine("  status [--json] [--pretty]             show host memory and live mempilot.slice scopes");
        w.WriteLine("  sessions [--json] [--pretty]           list recorded sessions");
        w.WriteLine("  jobs submit|list|show|logs|cancel|replay  background jobs and sampled timeline replay");
        w.WriteLine("  daemon [--once] [--interval-seconds N] sample mempilot.slice into history (mempilotd)");
        w.WriteLine("  policy [--json] [--pretty]             show policy groups and live scope state");
        w.WriteLine("  freeze --group <name> [--reason R]    freeze all scopes of a policy group");
        w.WriteLine("  unfreeze (--group <name> | --all)     unfreeze scopes");
        w.WriteLine("  web [--port N] [--host ADDR] [--token T]  serve the dashboard + /api/node/* (default 127.0.0.1)");
        w.WriteLine("  config [--json] [--pretty]             show effective node.json/policy.json config and sources");
        w.WriteLine("  gpu [--json] [--pretty]                show current GPU snapshot (nvidia-smi; unavailable is explicit)");
        w.WriteLine("  token [--rotate] [--json] [--pretty]   show or rotate the web bearer token file (never prints the token)");
        w.WriteLine("  health [--json] [--pretty]             doctor checks + daemon heartbeat (exit 0 only when ok)");
        w.WriteLine("  logs [--tail N] [--json] [--pretty]    show daemon/web run log tails");
        w.WriteLine("  doctor [--json] [--pretty]             check cgroup v2 / systemd prerequisites and node health");
        w.WriteLine("  version                                print version");
        w.WriteLine("  help                                   show this help");
        w.WriteLine();
        w.WriteLine("Data dir: $MEMPILOT_DATA_DIR, else $XDG_DATA_HOME/mempilot, else ~/.local/share/mempilot.");
        w.WriteLine("Runtime config: <data dir>/node.json (node name, daemon interval, retention, log rotation, web defaults, jobs).");
    }
}
