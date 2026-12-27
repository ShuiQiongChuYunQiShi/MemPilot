using System.Globalization;
using System.Net;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Config;
using MemPilot.Node.Gpu;
using MemPilot.Node.Helpers;
using MemPilot.Node.Logging;
using MemPilot.Node.Recording;
using MemPilot.Node.Web;

namespace MemPilot.Node.Cli;

/// <summary>
/// v0.81.0：`mempilot web` 本地看板 + HTTP API；v0.95.0 起默认 host/port/readOnly 可由 node.json 配置。
/// 默认只监听 127.0.0.1；非回环监听强制 Bearer token（--token 或 &lt;data&gt;/node-token.txt）。
/// </summary>
internal static class WebCommand
{
    public const int DefaultPort = NodeConfigFile.DefaultWebPort;

    internal sealed class Options
    {
        public int Port = DefaultPort;
        public bool PortSet;
        public string Host = "127.0.0.1";
        public bool HostSet;
        public string? Token;
        public bool ReadOnly;
        public bool Open;
        public bool Json;
        public bool Help;
    }

    internal static Options? Parse(string[] args, out string? error)
    {
        error = null;
        var o = new Options();
        bool prettyDummy = false;   // web 没有 --pretty 输出，但公共解析器需要 ref 参数
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref o.Json, ref prettyDummy, ref o.Help))
            {
                if (o.Help) return o;
                continue;
            }
            switch (args[i])
            {
                case "--port":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ||
                        port < 0 || port > 65535)
                    {
                        error = "--port must be an integer between 0 and 65535";
                        return null;
                    }
                    o.Port = port;
                    o.PortSet = true;
                    break;
                case "--host":
                    if (i + 1 >= args.Length) { error = "--host needs a value"; return null; }
                    o.Host = args[++i].Trim();
                    o.HostSet = true;
                    break;
                case "--token":
                    if (i + 1 >= args.Length) { error = "--token needs a value"; return null; }
                    var tokenValue = args[++i];
                    if (string.IsNullOrWhiteSpace(tokenValue))
                    {
                        error = "--token must not be empty";
                        return null;
                    }
                    o.Token = tokenValue;
                    break;
                case "--read-only": o.ReadOnly = true; break;
                case "--open": o.Open = true; break;
                default:
                    error = "unknown option: " + args[i];
                    return null;
            }
        }
        return o;
    }

    public static bool IsLoopbackHost(string host)
        => string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
           (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));

    public static int Run(string[] args)
    {
        var o = Parse(args, out var err);
        if (o == null)
        {
            Console.Error.WriteLine("mempilot web: " + err);
            PrintUsage(Console.Error);
            return Program.ExitBadArgs;
        }
        if (o.Help)
        {
            PrintUsage(Console.Out);
            return Program.ExitOk;
        }
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("mempilot web: requires Linux with cgroup v2 and systemd");
            return Program.ExitFailure;
        }
        var dataDir = NodePaths.ResolveDataDir();
        var nodeCfg = NodeConfigFile.LoadWithStatus(dataDir);
        var effectiveHost = o.HostSet ? o.Host : nodeCfg.Config.Web.Host;
        var effectivePort = o.PortSet ? o.Port : nodeCfg.Config.Web.Port;
        var readOnly = o.ReadOnly || nodeCfg.Config.Web.ReadOnly;
        if (!IPAddress.TryParse(effectiveHost, out var address))
        {
            if (string.Equals(effectiveHost, "localhost", StringComparison.OrdinalIgnoreCase)) address = IPAddress.Loopback;
            else
            {
                Console.Error.WriteLine("mempilot web: invalid host: " + effectiveHost);
                return Program.ExitBadArgs;
            }
        }
        var manager = SystemdCli.ResolveManagerCgroup();
        if (manager == null)
        {
            Console.Error.WriteLine("mempilot web: cannot resolve the systemd user manager cgroup; run 'mempilot doctor'");
            return Program.ExitFailure;
        }

        try { Directory.CreateDirectory(dataDir); } catch { }
        var log = NodeLog.ForDataDir(dataDir, nodeCfg.Config, "web");
        var loopback = IsLoopbackHost(effectiveHost);
        var token = o.Token;
        if (string.IsNullOrEmpty(token) && !loopback)
        {
            token = NodeTokenStore.LoadOrCreate(dataDir);
            if (!o.Json)
                Console.WriteLine("token file: " + NodeTokenStore.PathFor(dataDir)
                    + " (send 'Authorization: Bearer <token>' for non-loopback access)");
        }
        else if (!string.IsNullOrEmpty(token) && !loopback && !o.Json)
        {
            Console.WriteLine("token: provided via --token (send 'Authorization: Bearer <token>')");
        }
        // v0.88.0（R23-04）：非回环监听必须有非空 token，否则拒绝启动（不提供「无鉴权局域网写接口」）。
        if (!loopback && string.IsNullOrWhiteSpace(token))
        {
            Console.Error.WriteLine("mempilot web: non-loopback --host requires a non-empty token");
            return Program.ExitBadArgs;
        }

        var cgroup = new CgroupV2(CgroupV2.DefaultRoot, manager);
        var ctx = new NodeWebContext
        {
            Cgroup = cgroup,
            Store = new SessionStore(dataDir, NodeConfigFile.ToJsonlRotation(nodeCfg.Config)),
            DataDir = dataDir,
            ReadOnly = readOnly,
            Token = token,
            RequireToken = !loopback,
            IsLinux = true,
            Version = Program.Version,
            StartedUtc = DateTime.UtcNow,
            DashboardHtml = DashboardResource.Load(),
            NodeName = NodeConfigFile.EffectiveNodeName(nodeCfg.Config),
            NodeId = NodeIdStore.GetOrCreate(dataDir),
            AllowRemoteCancel = nodeCfg.Config.Web.AllowRemoteCancel,
            // v0.98.0：GPU 探测的进程归属用同一个 CgroupV2。
            GpuSnapshotProvider = () => GpuProbe.Collect(null, cgroup, () => DateTime.UtcNow)
        };

        using var server = new NodeWebServer(ctx, address, effectivePort);
        try { server.Start(); }
        catch (Exception ex)
        {
            log.Error("cannot listen on " + effectiveHost + ":" + effectivePort.ToString(CultureInfo.InvariantCulture) + ": " + ex.Message);
            Console.Error.WriteLine("mempilot web: cannot listen on " + effectiveHost + ":" + effectivePort.ToString(CultureInfo.InvariantCulture) + ": " + ex.Message);
            return Program.ExitFailure;
        }

        var boundHost = address.Equals(IPAddress.Any) ? "0.0.0.0" : address.ToString();
        // IPv6 字面量在 URL 里必须带方括号（v0.84.0）。
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !boundHost.StartsWith("["))
            boundHost = "[" + boundHost + "]";
        var url = "http://" + boundHost + ":" + server.Endpoint.Port.ToString(CultureInfo.InvariantCulture) + "/";
        log.Info("listening on " + url + " readOnly=" + readOnly.ToString().ToLowerInvariant()
            + " token=" + (token != null).ToString().ToLowerInvariant());
        // --json 时 stdout 必须是纯 JSON，人类可读提示只在不带 --json 时输出（v0.84.0）。
        if (!o.Json)
        {
            Console.WriteLine("mempilot web " + Program.Version + ": " + url
                + " (data " + dataDir + ", readOnly " + readOnly.ToString().ToLowerInvariant()
                + ", token " + (token != null).ToString().ToLowerInvariant() + ")");
        }
        else
        {
            Console.WriteLine(NodeJson.Serialize(new
            {
                schemaVersion = 1,
                url,
                host = effectiveHost,
                port = server.Endpoint.Port,
                readOnly,
                tokenRequired = token != null
            }));
        }
        if (o.Open) TryOpenBrowser(server.Endpoint.Port);

        using var stop = new ManualResetEventSlim(false);
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Set(); };
        Console.CancelKeyPress += handler;
        using var sigterm = OperatingSystem.IsLinux()
            ? System.Runtime.InteropServices.PosixSignalRegistration.Create(
                System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Set(); })
            : null;
        try { stop.Wait(); }
        finally
        {
            Console.CancelKeyPress -= handler;
            log.Info("stopped");
        }
        return Program.ExitOk;
    }

    private static void TryOpenBrowser(int port)
    {
        var url = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/";
        try
        {
            var opener = SystemdCli.FindOnPath("xdg-open");
            if (opener == null)
            {
                Console.WriteLine("xdg-open not found; open " + url + " manually");
                return;
            }
            var psi = new System.Diagnostics.ProcessStartInfo { FileName = opener, UseShellExecute = false };
            psi.ArgumentList.Add(url);
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex)
        {
            Console.WriteLine("cannot open browser: " + ex.Message);
        }
    }

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("usage: mempilot web [--port N] [--host ADDR] [--token T] [--read-only] [--open] [--json]");
        w.WriteLine();
        w.WriteLine("  --port N        listen port (0 = pick a free one; default per node.json, else " + DefaultPort + ")");
        w.WriteLine("  --host ADDR     bind address (default per node.json, else 127.0.0.1); non-loopback requires a Bearer token");
        w.WriteLine("  --token T       token to require (default: <data>/node-token.txt when non-loopback)");
        w.WriteLine("  --read-only     disable freeze/unfreeze POST actions");
        w.WriteLine("  --open          open the dashboard in a browser (xdg-open)");
        w.WriteLine("  --json          print a machine-readable startup line");
        w.WriteLine("  --help, -h      show this help");
        w.WriteLine();
        w.WriteLine("Serves the embedded dashboard at / and a read-mostly JSON API under /api/node/.");
        w.WriteLine("Defaults for --host/--port/--read-only may be set in <data>/node.json (web section);");
        w.WriteLine("explicit command-line options win. Linux only.");
    }
}
