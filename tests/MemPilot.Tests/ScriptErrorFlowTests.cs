using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.65.0：脚本错误流契约。
///
/// PS 5.1 在 <c>$ErrorActionPreference = 'Stop'</c> 下会把原生命令写到 stderr 的
/// 输出变成终止错误，即使已经 <c>2>&amp;1</c> 重定向。`15598df` 的 mutation-check
/// 就是这样被中断的：失败测试写 stderr，正是它要观察的情形。
///
/// 规则：任何 <c>2>&amp;1</c> 调用都必须在同一段代码里显式放宽
/// <c>$ErrorActionPreference = 'Continue'</c>，并通过 <c>$LASTEXITCODE</c> 判定结果。
/// </summary>
public class ScriptErrorFlowTests
{
    private static string RepoRoot() => TestTmp.RepoRoot;

    [Fact]
    public void Every2And1Redirect_IsInsideRelaxedErrorAction()
    {
        var scripts = Directory.GetFiles(Path.Combine(RepoRoot(), "tools"), "*.ps1");
        Assert.NotEmpty(scripts);

        var violations = new List<string>();
        foreach (var path in scripts)
        {
            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("#", StringComparison.Ordinal)) continue; // comment mentions are not calls
                if (!lines[i].Contains("2>&1", StringComparison.Ordinal)) continue;

                var start = Math.Max(0, i - 40);
                var window = string.Join("\n", lines[start..(i + 1)]);
                var relaxed = window.Contains("$ErrorActionPreference = 'Continue'", StringComparison.Ordinal)
                           || window.Contains("$ErrorActionPreference = \"Continue\"", StringComparison.Ordinal);
                if (!relaxed)
                    violations.Add($"{Path.GetFileName(path)}:{i + 1}: '2>&1' without $ErrorActionPreference='Continue'");
            }
        }

        Assert.True(violations.Count == 0,
            "PS 5.1 turns native stderr into a terminating error under 'Stop':\n" + string.Join("\n", violations));
    }
}
