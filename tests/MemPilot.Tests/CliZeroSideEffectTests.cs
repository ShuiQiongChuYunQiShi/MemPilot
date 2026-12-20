using System.Diagnostics;
using System.Security.Cryptography;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 8499822 的行为级守卫（v0.45.0 补，v0.67.0 加固）。
///
/// 背景：`--version` 曾经会构造整个 GUI（App.xaml 的 StartupUri 在 OnStartup 返回后
/// 无条件建窗），于是 MainViewModel → JunkRuleSet.LoadOrCreate 改写了用户的
/// junk-rules.json。当时的守卫是两条**源码断言**（AppXaml_HasNoStartupUri /
/// OnStartup_CreatesWindowExplicitly）——它们能防回归，但不能证明"整条初始化链零副作用"。
///
/// v0.67.0 发现旧版这里有个假绿：它用 `psi.Environment["APPDATA"]` 重定向数据目录，
/// 但 Windows 上 `Environment.GetFolderPath(ApplicationData)` 走 SHGetKnownFolderPath，
/// 不读 APPDATA 环境变量——断言的是一个产品根本不会用的目录。
/// 现在改用产品显式支持的 `MEMPILOT_DATA_DIR`（MemPilotPaths），并补上
/// "已存在的旧 schema 规则文件不得被改写" 的 hash 断言。
/// </summary>
public class CliZeroSideEffectTests
{
    private static string ProductExe() => Path.Combine(AppContext.BaseDirectory, "MemPilot.exe");

    private sealed record CliResult(int ExitCode, string StdOut, string StdErr);

    private static CliResult RunCli(string arguments, string dataDir, bool closeStdin = false)
    {
        var exe = ProductExe();
        Assert.True(File.Exists(exe), $"找不到产品 exe：{exe}");

        var psi = new ProcessStartInfo(exe, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = closeStdin,
            CreateNoWindow = true,
        };
        psi.Environment["MEMPILOT_DATA_DIR"] = dataDir;

        using var p = Process.Start(psi)!;
        if (closeStdin) p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(30_000))
        {
            try { p.Kill(true); } catch { }
            Assert.Fail($"{arguments} 30 秒未退出（stdout: {stdout}, stderr: {stderr}）");
        }
        return new CliResult(p.ExitCode, stdout, stderr);
    }

    private static string NewDataDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mempilot-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Theory]
    [InlineData("--version", 0)]
    [InlineData("--metrics", 0)]        // 不带 --json 也应在单实例/窗口之前返回
    [InlineData("--mcp", 0)]            // 空 stdin → EOF → 退出
    [InlineData("corpus stats", 0)]
    [InlineData("audit export", 0)]     // 不带 --out 时只写 stdout
    [InlineData("lease run", 2)]        // 缺 --gb：打印用法后退出
    [InlineData("preflight --json", 0)]
    [InlineData("preflight", 0)]
    [InlineData("preflight --ram-gib 16 --json", 0)]
    [InlineData("preflight --ram-gib -1", 2)]
    [InlineData("preflight --unknown-flag", 2)]
    [InlineData("report export --preview", 0)]
    [InlineData("projects --json --sample-ms 0", 0)]   // v0.71.0：外部项目观测，清单缺失也 exit 0
    [InlineData("projects", 0)]
    public void CliEntry_DoesNotCreateUserData(string arg, int expectedExit)
    {
        var dataDir = NewDataDir();
        try
        {
            var r = RunCli(arg, dataDir, closeStdin: arg == "--mcp");
            Assert.True(r.ExitCode == expectedExit, $"{arg} 退出码 {r.ExitCode}，期望 {expectedExit}（stderr: {r.StdErr}）");
            if (arg == "--version")
                Assert.Matches(@"^\d+\.\d+\.\d+", r.StdOut.Trim());

            var written = Directory.GetFiles(dataDir, "*", SearchOption.AllDirectories);
            Assert.True(written.Length == 0,
                $"{arg} 声称只读，却写入了：{string.Join(", ", written)}");
        }
        finally
        {
            try { Directory.Delete(dataDir, true); } catch { }
        }
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("--metrics")]
    [InlineData("corpus stats")]
    [InlineData("audit export")]
    [InlineData("preflight --json")]
    [InlineData("report export --preview")]
    [InlineData("projects --json --sample-ms 0")]
    public void ReadOnlyEntry_DoesNotCreateTheDataDirectory(string arg)
    {
        // 目录不存在时也必须保持不存在：只读入口不得 Directory.CreateDirectory。
        var dataDir = Path.Combine(Path.GetTempPath(), "mempilot-cli-" + Guid.NewGuid().ToString("N"));
        try
        {
            var r = RunCli(arg, dataDir);
            Assert.True(r.ExitCode == 0, $"{arg} 退出码 {r.ExitCode}（stderr: {r.StdErr}）");
            Assert.False(Directory.Exists(dataDir), $"{arg} 声称只读，却创建了数据目录 {dataDir}");
        }
        finally
        {
            try { Directory.Delete(dataDir, true); } catch { }
        }
    }

    [Fact]
    public void CliEntry_DoesNotMigrateExistingRuleFile()
    {
        // 旧 schema（无 schemaVersion）的规则文件。若 CLI 入口仍构造 MainViewModel，
        // LoadOrCreate 会迁移它：写 schemaVersion、upsert 内置规则、并留下 .bak。
        const string legacy = """
            {"comment":"legacy","rules":[{"id":"V-WETYPE-UPDATE","kind":"NamePattern","pattern":"^(wetype_update|wetype_server|wetype_renderer)$","weight":35,"tier":"A","description":"legacy","verifiedOn":"2026-11-30","reviewDue":"2027-02-28"}]}
            """;
        var dataDir = NewDataDir();
        var rulesPath = Path.Combine(dataDir, "junk-rules.json");
        File.WriteAllText(rulesPath, legacy);
        var before = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(rulesPath)));
        try
        {
            var r = RunCli("--version", dataDir);
            Assert.True(r.ExitCode == 0, $"--version 退出码 {r.ExitCode}（stderr: {r.StdErr}）");

            var after = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(rulesPath)));
            Assert.Equal(before, after);
            Assert.False(File.Exists(rulesPath + ".bak"), "CLI 入口不得迁移/备份用户的规则文件");
        }
        finally
        {
            try { Directory.Delete(dataDir, true); } catch { }
        }
    }
}
