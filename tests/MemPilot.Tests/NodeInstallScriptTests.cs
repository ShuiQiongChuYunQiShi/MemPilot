using System.Diagnostics;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.95.0：Linux 节点安装/升级/卸载脚本的真实执行测试。
/// 在 Git Bash（或 Linux bash）下用临时目录 + fake systemctl 跑脚本，断言落盘文件与调用序列；
/// 真实 systemd/linger/cgroup 仍只能在 Linux 上验证。
/// </summary>
public class NodeInstallScriptTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-install-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed record RunResult(int Code, string Out, string Err);

    private static string P(string path) => path.Replace('\\', '/');

    private static string Script(string name) => Path.Combine(TestTmp.RepoRoot, "tools", name);

    private static string FindBash()
    {
        // v0.95.0 修正：wharf 发布 job 的 PATH 可能很精简，且 C:\Windows\System32\bash.exe 是
        // WSL 启动器（没装发行版时直接失败）。必须先找 Git for Windows 安装路径，再回退 PATH
        // 并跳过 System32/WindowsApps 的 WSL 占位。
        var candidates = new List<string>();
        // v0.105.0 (S5): explicit bash path wins (CI/release set MEMTEST_BASH); otherwise probe
        // Git for Windows locations, then PATH (skipping the WSL stubs in System32/WindowsApps).
        var explicitBash = Environment.GetEnvironmentVariable("MEMTEST_BASH");
        if (!string.IsNullOrWhiteSpace(explicitBash)) candidates.Add(explicitBash.Trim());
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var root in new[] { pf, pf86 })
        {
            if (string.IsNullOrEmpty(root)) continue;
            candidates.Add(Path.Combine(root, "Git", "bin", "bash.exe"));
            candidates.Add(Path.Combine(root, "Git", "usr", "bin", "bash.exe"));
        }
        if (!string.IsNullOrEmpty(local))
        {
            candidates.Add(Path.Combine(local, "Programs", "Git", "bin", "bash.exe"));
            candidates.Add(Path.Combine(local, "Programs", "Git", "usr", "bin", "bash.exe"));
        }
        candidates.Add(@"C:\Program Files\Git\bin\bash.exe");
        candidates.Add(@"C:\Program Files\Git\usr\bin\bash.exe");
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in new[] { "bash.exe", "bash" })
            {
                try
                {
                    var c = Path.Combine(dir.Trim(), name);
                    var lower = c.ToLowerInvariant();
                    if (lower.Contains(@"\windows\system32\bash") || lower.Contains(@"\windowsapps\bash")) continue;
                    if (File.Exists(c)) candidates.Add(c);
                }
                catch { }
            }
        }
        if (File.Exists("/bin/bash")) candidates.Add("/bin/bash");
        if (File.Exists("/usr/bin/bash")) candidates.Add("/usr/bin/bash");
        var found = candidates.FirstOrDefault(File.Exists);
        if (found == null)
            TestSkip.Because("bash not found (set MEMTEST_BASH or install Git Bash)");
        return found!;
    }

    private static RunResult RunBash(string? failMatch, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = FindBash(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (failMatch != null) psi.Environment["FAKE_FAIL_MATCH"] = failMatch;
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(60000), "bash script timed out");
        return new RunResult(p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private string FakeSystemctl(out string logPath)
    {
        Directory.CreateDirectory(_dir);
        logPath = P(Path.Combine(_dir, "systemctl.log"));
        var fake = Path.Combine(_dir, "fake-systemctl");
        File.WriteAllText(fake,
            "#!/usr/bin/env bash\n"
            + "printf '%s\\n' \"$*\" >> \"" + logPath + "\"\n"
            + "if [ -n \"${FAKE_FAIL_MATCH:-}\" ]; then\n"
            + "  case \"$*\" in *\"$FAKE_FAIL_MATCH\"*) exit 3 ;; esac\n"
            + "fi\n"
            + "exit 0\n");
        var chmod = RunBash(null, "-c", "chmod +x '" + P(fake) + "'");
        Assert.Equal(0, chmod.Code);
        return fake;
    }

    [EnvironmentFact("bash")]
    public void AllScripts_PassBashSyntaxCheck()
    {
        foreach (var name in new[] { "install-linux-node.sh", "upgrade-linux-node.sh", "uninstall-linux-node.sh" })
        {
            var r = RunBash(null, "-n", P(Script(name)));
            Assert.True(r.Code == 0, name + " syntax: " + r.Err);
        }
    }

    [EnvironmentFact("bash")]
    public void Install_WritesBinaryAndUnits_CallsSystemctl_IsIdempotent()
    {
        var fake = FakeSystemctl(out var log);
        var bin = Path.Combine(_dir, "MemPilot-0.95.0-linux-x64");
        var prefix = Path.Combine(_dir, "prefix");
        var units = Path.Combine(_dir, "units");
        var data = Path.Combine(_dir, "data");
        File.WriteAllText(bin, "old-binary-content");

        var r = RunBash(null, P(Script("install-linux-node.sh")), "--bin", P(bin), "--prefix", P(prefix),
            "--unit-dir", P(units), "--data-dir", P(data), "--web-host", "0.0.0.0", "--web-port", "52799",
            "--allow-non-linux", "--systemctl", fake);
        Assert.True(r.Code == 0, r.Err + "\n" + r.Out);
        Assert.Contains("installed", r.Out);
        Assert.Equal("old-binary-content", File.ReadAllText(Path.Combine(prefix, "mempilot")));
        Assert.True(File.Exists(Path.Combine(prefix, "mempilotd")));

        var daemonUnit = File.ReadAllText(Path.Combine(units, "mempilotd.service"));
        Assert.Contains("Restart=always", daemonUnit);
        Assert.Contains("RestartSec=3", daemonUnit);
        Assert.Contains($"ExecStart=\"{P(prefix)}/mempilot\" daemon", daemonUnit);
        Assert.Contains($"Environment=\"MEMPILOT_DATA_DIR={P(data)}\"", daemonUnit);
        Assert.Contains("WantedBy=default.target", daemonUnit);
        var webUnit = File.ReadAllText(Path.Combine(units, "mempilot-web.service"));
        Assert.Contains($"ExecStart=\"{P(prefix)}/mempilot\" web --host 0.0.0.0 --port 52799", webUnit);
        Assert.Contains("Restart=always", webUnit);

        var logText = File.ReadAllText(log);
        foreach (var expected in new[]
                 {
                     "--user daemon-reload",
                     "--user enable mempilotd.service",
                     "--user restart mempilotd.service",
                     "--user enable mempilot-web.service",
                     "--user restart mempilot-web.service",
                     "--user is-active --quiet mempilotd.service",
                     "--user is-active --quiet mempilot-web.service"
                 })
            Assert.Contains(expected, logText);

        // 幂等重装：新二进制覆盖、仍是同一套 unit、服务再次 restart
        File.WriteAllText(bin, "newer-binary-content");
        var r2 = RunBash(null, P(Script("install-linux-node.sh")), "--bin", P(bin), "--prefix", P(prefix),
            "--unit-dir", P(units), "--data-dir", P(data), "--web-host", "0.0.0.0", "--web-port", "52799",
            "--allow-non-linux", "--systemctl", fake);
        Assert.True(r2.Code == 0, r2.Err);
        Assert.Equal("newer-binary-content", File.ReadAllText(Path.Combine(prefix, "mempilot")));
    }

    [EnvironmentFact("bash")]
    public void Install_DryRun_WritesNothing()
    {
        var fake = FakeSystemctl(out var log);
        var bin = Path.Combine(_dir, "bin");
        var prefix = Path.Combine(_dir, "dry-prefix");
        var units = Path.Combine(_dir, "dry-units");
        File.WriteAllText(bin, "dummy");

        var r = RunBash(null, P(Script("install-linux-node.sh")), "--bin", P(bin), "--prefix", P(prefix),
            "--unit-dir", P(units), "--allow-non-linux", "--systemctl", fake, "--dry-run");
        Assert.True(r.Code == 0, r.Err);
        Assert.Contains("[dry-run]", r.Out);
        Assert.False(Directory.Exists(prefix));
        Assert.False(Directory.Exists(units));
        Assert.False(File.Exists(log));
    }

    [EnvironmentFact("bash")]
    public void Install_NoWeb_InstallsOnlyDaemon_AndOmitsDataDirEnvironment()
    {
        var fake = FakeSystemctl(out var log);
        var bin = Path.Combine(_dir, "bin");
        var prefix = Path.Combine(_dir, "prefix");
        var units = Path.Combine(_dir, "units");
        File.WriteAllText(bin, "dummy");

        var r = RunBash(null, P(Script("install-linux-node.sh")), "--bin", P(bin), "--prefix", P(prefix),
            "--unit-dir", P(units), "--no-web", "--allow-non-linux", "--systemctl", fake);
        Assert.True(r.Code == 0, r.Err);
        Assert.True(File.Exists(Path.Combine(units, "mempilotd.service")));
        Assert.False(File.Exists(Path.Combine(units, "mempilot-web.service")));
        Assert.DoesNotContain("MEMPILOT_DATA_DIR", File.ReadAllText(Path.Combine(units, "mempilotd.service")));
        var logText = File.ReadAllText(log);
        Assert.Contains("mempilotd.service", logText);
        Assert.DoesNotContain("mempilot-web.service", logText);
    }

    [EnvironmentFact("bash")]
    public void Install_BadArgs_AndPlatformCheck()
    {
        Assert.Equal(2, RunBash(null, P(Script("install-linux-node.sh")), "--no-web", "--no-daemon", "--allow-non-linux").Code);
        Assert.Equal(2, RunBash(null, P(Script("install-linux-node.sh")), "--web-port", "70000", "--allow-non-linux").Code);
        Assert.Equal(2, RunBash(null, P(Script("install-linux-node.sh")), "--bogus").Code);
        Assert.Equal(0, RunBash(null, P(Script("install-linux-node.sh")), "--help").Code);
        if (!OperatingSystem.IsLinux())
        {
            var bin = Path.Combine(_dir, "bin");
            Directory.CreateDirectory(_dir);
            File.WriteAllText(bin, "dummy");
            var nonLinux = RunBash(null, P(Script("install-linux-node.sh")), "--bin", P(bin));
            Assert.Equal(1, nonLinux.Code);
            Assert.Contains("Linux", nonLinux.Err);
        }
    }

    [EnvironmentFact("bash")]
    public void Upgrade_ReplacesBinary_KeepsPrev_AndRestarts()
    {
        var fake = FakeSystemctl(out var log);
        var oldBin = Path.Combine(_dir, "old.bin");
        var newBin = Path.Combine(_dir, "new.bin");
        var prefix = Path.Combine(_dir, "prefix");
        var units = Path.Combine(_dir, "units");
        File.WriteAllText(oldBin, "old-version");
        File.WriteAllText(newBin, "new-version");
        var install = RunBash(null, P(Script("install-linux-node.sh")), "--bin", P(oldBin), "--prefix", P(prefix),
            "--unit-dir", P(units), "--allow-non-linux", "--systemctl", fake);
        Assert.Equal(0, install.Code);

        var up = RunBash(null, P(Script("upgrade-linux-node.sh")), "--bin", P(newBin), "--prefix", P(prefix),
            "--unit-dir", P(units), "--allow-non-linux", "--systemctl", fake);
        Assert.True(up.Code == 0, up.Err + "\n" + up.Out);
        Assert.Contains("upgraded", up.Out);
        Assert.Equal("new-version", File.ReadAllText(Path.Combine(prefix, "mempilot")));
        Assert.Equal("old-version", File.ReadAllText(Path.Combine(prefix, "mempilot.prev")));
        var logText = File.ReadAllText(log);
        Assert.Contains("--user restart mempilotd.service", logText);
        Assert.Contains("--user is-active --quiet mempilot-web.service", logText);
    }

    [EnvironmentFact("bash")]
    public void Upgrade_RollsBack_WhenServiceDoesNotBecomeActive()
    {
        var fake = FakeSystemctl(out var log);
        var oldBin = Path.Combine(_dir, "old.bin");
        var newBin = Path.Combine(_dir, "new.bin");
        var prefix = Path.Combine(_dir, "prefix");
        var units = Path.Combine(_dir, "units");
        File.WriteAllText(oldBin, "old-version");
        File.WriteAllText(newBin, "new-version");
        Assert.Equal(0, RunBash(null, P(Script("install-linux-node.sh")), "--bin", P(oldBin), "--prefix", P(prefix),
            "--unit-dir", P(units), "--allow-non-linux", "--systemctl", fake).Code);
        File.Delete(log);

        var up = RunBash("is-active", P(Script("upgrade-linux-node.sh")), "--bin", P(newBin), "--prefix", P(prefix),
            "--unit-dir", P(units), "--allow-non-linux", "--systemctl", fake);
        Assert.True(up.Code == 1, up.Out + "\n" + up.Err);
        Assert.Contains("rolling back", up.Err);
        Assert.Equal("old-version", File.ReadAllText(Path.Combine(prefix, "mempilot")));
        var logText = File.ReadAllText(log);
        // 每个服务至少两次 restart：升级一次 + 回滚一次
        Assert.True(logText.Split("--user restart mempilotd.service").Length - 1 >= 2, logText);
    }

    [EnvironmentFact("bash")]
    public void Upgrade_NotInstalled_FailsWithClearMessage()
    {
        var bin = Path.Combine(_dir, "new.bin");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(bin, "new-version");
        var r = RunBash(null, P(Script("upgrade-linux-node.sh")), "--bin", P(bin),
            "--prefix", P(Path.Combine(_dir, "empty-prefix")), "--unit-dir", P(Path.Combine(_dir, "units")),
            "--allow-non-linux");
        Assert.Equal(1, r.Code);
        Assert.Contains("not installed", r.Err);
        Assert.Equal(2, RunBash(null, P(Script("upgrade-linux-node.sh")), "--allow-non-linux").Code);
        Assert.Equal(0, RunBash(null, P(Script("upgrade-linux-node.sh")), "--help").Code);
    }

    [EnvironmentFact("bash")]
    public void Uninstall_RemovesUnitsAndBinary_KeepsDataByDefault_ThenPurge()
    {
        var fake = FakeSystemctl(out var log);
        var bin = Path.Combine(_dir, "bin");
        var prefix = Path.Combine(_dir, "prefix");
        var units = Path.Combine(_dir, "units");
        var data = Path.Combine(_dir, "data");
        File.WriteAllText(bin, "dummy");
        Assert.Equal(0, RunBash(null, P(Script("install-linux-node.sh")), "--bin", P(bin), "--prefix", P(prefix),
            "--unit-dir", P(units), "--data-dir", P(data), "--allow-non-linux", "--systemctl", fake).Code);
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "keep.txt"), "data");

        // dry-run 不删除
        var dry = RunBash(null, P(Script("uninstall-linux-node.sh")), "--prefix", P(prefix), "--unit-dir", P(units),
            "--data-dir", P(data), "--allow-non-linux", "--systemctl", fake, "--dry-run");
        Assert.Equal(0, dry.Code);
        Assert.True(File.Exists(Path.Combine(prefix, "mempilot")));
        Assert.True(File.Exists(Path.Combine(units, "mempilotd.service")));

        File.Delete(log);
        var r = RunBash(null, P(Script("uninstall-linux-node.sh")), "--prefix", P(prefix), "--unit-dir", P(units),
            "--data-dir", P(data), "--allow-non-linux", "--systemctl", fake);
        Assert.True(r.Code == 0, r.Err);
        Assert.False(File.Exists(Path.Combine(prefix, "mempilot")));
        Assert.False(File.Exists(Path.Combine(prefix, "mempilotd")));
        Assert.False(File.Exists(Path.Combine(units, "mempilotd.service")));
        Assert.False(File.Exists(Path.Combine(units, "mempilot-web.service")));
        Assert.True(File.Exists(Path.Combine(data, "keep.txt")));
        var logText = File.ReadAllText(log);
        Assert.Contains("--user disable --now mempilotd.service", logText);
        Assert.Contains("--user disable --now mempilot-web.service", logText);
        Assert.Contains("--user daemon-reload", logText);

        var purge = RunBash(null, P(Script("uninstall-linux-node.sh")), "--prefix", P(prefix), "--unit-dir", P(units),
            "--data-dir", P(data), "--purge-data", "--allow-non-linux", "--systemctl", fake);
        Assert.True(purge.Code == 0, purge.Err);
        Assert.False(Directory.Exists(data));
        Assert.Contains("purged", purge.Out);

        // 拒绝危险路径
        var unsafePurge = RunBash(null, P(Script("uninstall-linux-node.sh")), "--prefix", P(prefix),
            "--unit-dir", P(units), "--data-dir", "/", "--purge-data", "--allow-non-linux", "--systemctl", fake);
        Assert.Equal(1, unsafePurge.Code);
        Assert.Equal(2, RunBash(null, P(Script("uninstall-linux-node.sh")), "--bogus").Code);
        Assert.Equal(0, RunBash(null, P(Script("uninstall-linux-node.sh")), "--help").Code);
    }
}
