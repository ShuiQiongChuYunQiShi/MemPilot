namespace MemPilot.Node.Cli;

/// <summary>
/// 各子命令共用的选项（v0.82.0）：<c>--json</c> / <c>--pretty</c> / <c>--help</c>。
/// 此前 6 个命令各自重复同一段 switch；集中后行为与报错口径只有一份。
/// </summary>
internal static class CliCommon
{
    /// <summary>若 <c>args[i]</c> 是公共选项则消费（i 不变）并返回 true。</summary>
    public static bool TryConsume(string[] args, ref int i, ref bool json, ref bool pretty, ref bool help)
    {
        switch (args[i])
        {
            case "--json": json = true; return true;
            case "--pretty": pretty = true; return true;
            case "--help" or "-h" or "/?": help = true; return true;
            default: return false;
        }
    }
}
