using System.Diagnostics;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 8499822 的行为级守卫（v0.45.0 补）。
///
/// 背景：`--version` 曾经会构造整个 GUI（App.xaml 的 StartupUri 在 OnStartup 返回后
/// 无条件建窗），于是 MainViewModel → JunkRuleSet.LoadOrCreate 改写了用户的
/// junk-rules.json。当时的守卫是两条**源码断言**（AppXaml_HasNoStartupUri /
/// OnStartup_CreatesWindowExplicitly）——它们能防回归，但不能证明"整条初始化链零副作用"。
///
/// 这里跑真实 exe，把 APPDATA 指到空目录，断言 CLI 退出后没有产生数据文件。
/// 原样再跑一次仍应通过：它只依赖 exe 的 CLI 分支，不依赖 GUI 或桌面窗口。
/// </summary>
public class CliZeroSideEffectTests
{
    private static string ProductExe() => Path.Combine(AppContext.BaseDirectory, "MemPilot.exe");

    [Theory]
    [InlineData("--version")]
    [InlineData("--metrics")]   // 不带 --json 也应在单实例/窗口之前返回
    public void CliEntry_DoesNotCreateUserData(string arg)
    {
        var exe = ProductExe();
        Assert.True(File.Exists(exe), $"找不到产品 exe：{exe}");

        var fakeAppData = Path.Combine(Path.GetTempPath(), "mempilot-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fakeAppData);
        try
        {
            var psi = new ProcessStartInfo(exe, arg)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.Environment["APPDATA"] = fakeAppData;

            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(30_000))
            {
                try { p.Kill(true); } catch { }
                Assert.Fail($"{arg} 30 秒未退出（stdout: {stdout}, stderr: {stderr}）");
            }

            Assert.True(p.ExitCode == 0, $"{arg} 退出码 {p.ExitCode}（stderr: {stderr}）");
            if (arg == "--version")
                Assert.Matches(@"^\d+\.\d+\.\d+", stdout.Trim());

            var dataDir = Path.Combine(fakeAppData, "MemPilot");
            var written = Directory.Exists(dataDir)
                ? Directory.GetFiles(dataDir, "*", SearchOption.AllDirectories)
                : Array.Empty<string>();
            Assert.True(written.Length == 0,
                $"{arg} 声称只读，却写入了：{string.Join(", ", written)}");
        }
        finally
        {
            try { Directory.Delete(fakeAppData, true); } catch { }
        }
    }
}
