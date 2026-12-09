using System.Text;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 2026-12-09 复盘固化：PowerShell 5.1 对无 BOM 的 .ps1 按系统 ANSI（中文机器为 GBK）解码。
/// 中文注释被错解后，其中的引号/括号字节会被当成语法符号，报错却指向一行完全合法的代码。
/// 本轮因此踩了两次（verify-release.ps1 → cd84a9f，publish-release.ps1 → 71f09b7）。
///
/// 规则（与 CI 的 PowerShell script gate 同一口径）：
/// - 无 BOM 的脚本必须纯 ASCII；
/// - 需要中文注释的脚本，必须存成 UTF-8 with BOM。
///
/// 这里检查编码这一半（C# 侧即可）；语法解析那一半由 CI 的 Parser 门禁负责。
/// </summary>
public class ToolsScriptEncodingTests
{
    private static string RepoRoot() => Directory.GetParent(TestTmp.Dir)!.FullName;

    [Fact]
    public void NoBomScripts_AreAsciiOnly()
    {
        var tools = Path.Combine(RepoRoot(), "tools");
        var offenders = new List<string>();

        foreach (var file in Directory.GetFiles(tools, "*.ps1"))
        {
            var bytes = File.ReadAllBytes(file);
            bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            if (hasBom) continue;

            var text = File.ReadAllText(file, Encoding.UTF8);
            if (text.Any(c => c > 127))
                offenders.Add(Path.GetFileName(file));
        }

        Assert.True(offenders.Count == 0,
            $"无 BOM 但含非 ASCII 字符（PowerShell 5.1 会按 ANSI 解码）：{string.Join(", ", offenders)}");
    }
}
