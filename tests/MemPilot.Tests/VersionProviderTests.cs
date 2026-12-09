using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 2026-12-09 复盘固化：版本号曾经有多个来源。
/// v0.42.0 现场：--metrics 报 0.41.0，而更新器用 GetExecutingAssembly 读到 Core 的 1.0.0，
/// 两个接口对同一进程给出两个版本号（bf30cb6）。
///
/// 现在唯一允许解析程序集版本的地方是 UpdateService（它处理了 Core 程序集与
/// xunit testhost 两种错误来源）。其他任何文件出现 GetEntryAssembly/GetExecutingAssembly
/// 都是新长出来的第二套口径。
/// </summary>
public class VersionProviderTests
{
    private static string RepoRoot() => Directory.GetParent(TestTmp.Dir)!.FullName;

    [Fact]
    public void OnlyUpdateServiceResolvesAssemblyVersion()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var allowed = "UpdateService.cs";
        var offenders = new List<string>();

        foreach (var file in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var full = file.Replace('/', '\\');
            if (full.Contains(@"\obj\") || full.Contains(@"\bin\")) continue;
            if (Path.GetFileName(file) == allowed) continue;

            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                var code = lines[i].Trim();
                if (code.StartsWith("//", StringComparison.Ordinal)) continue;   // 注释里引用旧代码不算
                if (code.Contains("GetEntryAssembly") || code.Contains("GetExecutingAssembly"))
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1}");
            }
        }

        Assert.True(offenders.Count == 0,
            $"版本号必须只从 UpdateService.CurrentVersion 取，以下位置又出现了裸程序集版本：{string.Join(", ", offenders)}");
    }
}
