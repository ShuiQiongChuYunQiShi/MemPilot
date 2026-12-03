using System.Text.RegularExpressions;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 诊断全局状态的并行隔离守卫（v0.31.0）。
///
/// ## 故障
/// 发版 job 的测试门禁挂了：`JsonFileStoreTests.LoadEmptyFile_ReturnsNull_WithoutDiagnostic`
/// 断言 `Diag.Total == 0`。
///
/// ## 根因（假设，未完全证实）
/// `Diag` 是进程级静态计数。`[CollectionDefinition("diag-global")]` 原来**缺**
/// `DisableParallelization = true`，而 xUnit 的集合语义是「同集合内的类串行，
/// 不同集合之间并行」——所以其他测试类仍可能同时写 `Diag`。
///
/// **诚实标注**：本地连跑十余次（含清空 bin 重建、带修复与不带修复）都无法稳定复现，
/// 所以这只是最合理的解释，未被证实。已在 `DiagTests.cs` 的集合定义上补了
/// `DisableParallelization = true`（沿用 `LocalizationCollection` 的既有写法），
/// 并在该断言前加了 `Diag.Reset()` 让它自证清白。
///
/// ## 这条守卫做什么
/// 扫描测试源码，凡是**真正调用** MemPilot `Diag` API 的类，必须带
/// `[Collection("diag-global")]`。新测试类忘了标注时这里会红，
/// 而不是等到发版 job 里偶发失败。
///
/// 注意：只匹配 `Diag.Record/Reset/Total/...` 这类真实调用，
/// 不匹配 `using System.Diagnostics;`（那是另一个命名空间）。
/// </summary>
public class DiagCollectionGuardTests
{
    private static readonly Regex DiagUsage = new(
        @"\bDiag\.(Record|Reset|Total|Summary|Recent|LogPath|SetLogPath|Flush)\b",
        RegexOptions.Compiled);

    [Fact]
    public void EveryTestClassTouchingDiag_IsInTheDiagCollection()
    {
        var root = Path.Combine(Directory.GetParent(TestTmp.Dir)!.FullName, "tests", "MemPilot.Tests");
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.TopDirectoryOnly))
        {
            // 守卫文件自身只在字符串/注释里提到 Diag，不算消费方
            if (Path.GetFileName(file) == nameof(DiagCollectionGuardTests) + ".cs") continue;

            var text = File.ReadAllText(file);
            if (!DiagUsage.IsMatch(text)) continue;
            if (text.Contains("[Collection(\"diag-global\")]")) continue;
            offenders.Add(Path.GetFileName(file));
        }

        Assert.True(offenders.Count == 0,
            "以下测试类调用全局 Diag 计数但没有标 [Collection(\"diag-global\")]，"
            + "并行执行时会互相污染：\n  "
            + string.Join("\n  ", offenders));
    }

    [Fact]
    public void DiagCollection_DisablesParallelization()
    {
        // 集合定义必须带 DisableParallelization —— 否则它只串行化"同集合内"的类，
        // 对"其他集合并行写 Diag"毫无作用。
        var src = File.ReadAllText(Path.Combine(
            Directory.GetParent(TestTmp.Dir)!.FullName,
            "tests", "MemPilot.Tests", "DiagTests.cs"));
        Assert.Contains("[CollectionDefinition(\"diag-global\", DisableParallelization = true)]", src);
    }
}
