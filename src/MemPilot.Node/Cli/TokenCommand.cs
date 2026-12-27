using System.Globalization;
using MemPilot.Node.Helpers;

namespace MemPilot.Node.Cli;

/// <summary>
/// v0.97.0：`mempilot token [--rotate] [--json] [--pretty]` —— 查看或轮换节点 Web 的 Bearer token。
/// 安全约束：任何输出都只报告路径/存在性/长度，绝不打印 token 值。
/// </summary>
internal static class TokenCommand
{
    public static int Run(string[] args)
    {
        bool json = false, pretty = false, help = false, rotate = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (CliCommon.TryConsume(args, ref i, ref json, ref pretty, ref help)) continue;
            if (args[i] == "--rotate") { rotate = true; continue; }
            Console.Error.WriteLine("mempilot token: unknown option: " + args[i]);
            return Program.ExitBadArgs;
        }
        if (help)
        {
            Console.WriteLine("usage: mempilot token [--rotate] [--json] [--pretty]");
            Console.WriteLine();
            Console.WriteLine("Shows the node web token file state (path/exists/length; the token value is never printed).");
            Console.WriteLine("  --rotate   generate a new token and overwrite <data>/node-token.txt (0600);");
            Console.WriteLine("             restart mempilot-web.service to apply it");
            return Program.ExitOk;
        }

        var dataDir = NodePaths.ResolveDataDir();
        var path = NodeTokenStore.PathFor(dataDir);
        if (rotate)
        {
            var token = NodeTokenStore.Rotate(dataDir);
            if (json)
            {
                Console.WriteLine(NodeJson.Serialize(new
                {
                    schemaVersion = 1,
                    path,
                    rotated = true,
                    length = token.Length
                }, pretty));
            }
            else
            {
                Console.WriteLine("rotated token: " + path + " (" + token.Length.ToString(CultureInfo.InvariantCulture) + " chars)");
                Console.WriteLine("restart mempilot-web.service to apply the new token");
            }
            return Program.ExitOk;
        }

        var existing = NodeTokenStore.ReadExisting(dataDir);
        if (json)
        {
            Console.WriteLine(NodeJson.Serialize(new
            {
                schemaVersion = 1,
                path,
                exists = existing != null,
                length = existing?.Length ?? 0
            }, pretty));
        }
        else if (existing == null)
        {
            Console.WriteLine("no token file at " + path
                + " (run 'mempilot token --rotate' or start 'mempilot web' with a non-loopback host)");
        }
        else
        {
            Console.WriteLine("token file: " + path + " (exists, "
                + existing.Length.ToString(CultureInfo.InvariantCulture) + " chars; value not printed)");
        }
        return Program.ExitOk;
    }
}
