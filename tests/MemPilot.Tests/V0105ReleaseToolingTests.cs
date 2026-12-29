using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.105.0：发布一致性/节奏脚本的行为测试（临时夹具 + 负例）。
/// </summary>
public class V0105ReleaseToolingTests : IDisposable
{
    private readonly string _root = Path.Combine(TestTmp.Dir, "v0105-tools-" + Guid.NewGuid().ToString("N"));

    public V0105ReleaseToolingTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static (int Code, string Out, string Err) RunPs(string script, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = TestTmp.RepoRoot
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(Path.Combine(TestTmp.RepoRoot, "tools", script));
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(60000), script + " timed out");
        return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private string CreateConsistencyFixture(string version = "0.101.0", int tests = 2486)
    {
        var root = Path.Combine(_root, "fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        Directory.CreateDirectory(Path.Combine(root, "manifests", "s", "ShuiQiongChuYunQiShi", "MemPilot", version));
        File.WriteAllText(Path.Combine(root, "CHANGELOG.md"),
            $"# Changelog\n\n## [Unreleased]\n\n### 0.102.0 — candidate\n\n## [{version}] - 2026-12-28\n\nReleased. {tests} tests.\n");
        File.WriteAllText(Path.Combine(root, "docs", "RELEASE-READINESS.md"),
            $"# 检查单\n\n## v{version} 已发布（2026-12-28）\n\n- {tests} tests；compute-160 已用 {version} 验证。\n");
        File.WriteAllText(Path.Combine(root, "docs", "RELEASE-READINESS.en.md"),
            $"# Checklist\n\n## v{version} released (2026-12-28)\n\n- {tests} tests; compute-160 validated with {version}.\n");
        File.WriteAllText(Path.Combine(root, "docs", $"PLAN-v{version}.md"),
            $"# PLAN v{version}\n\n> 状态：✅ 实施完成\n\n- {tests} passed / 0 failed\n");
        File.WriteAllText(Path.Combine(root, "docs", "PLAN-E-LEASE-ROLLOUT.md"), "# Plan E\n\n- 已完成并随发布。\n");
        File.WriteAllText(Path.Combine(root, "docs", "ROADMAP-v0.33-plus.md"),
            $"# 路线\n\n| 本地 manifest 副本 | 有，最新 `{version}` | `manifests` |\n\n> v{version} 已发布\n");
        File.WriteAllText(Path.Combine(root, "docs", "ROADMAP-v0.33-plus.en.md"),
            $"# Roadmap\n\n| Local manifest copy | Yes, newest `{version}` | `manifests` |\n\n> v{version} released\n");
        var facts = new
        {
            schemaVersion = 1,
            latestReleased = version,
            releases = new object[]
            {
                new
                {
                    version, tag = "v" + version, date = "2026-12-28", commit = "ce5e465", tests,
                    status = "released", verified = new[] { "fixture verified" }, unverified = new[] { "fixture unverified" }
                },
                new { version = "0.102.0", status = "candidate" }
            }
        };
        File.WriteAllText(Path.Combine(root, "docs", "release-facts.json"),
            JsonSerializer.Serialize(facts, new JsonSerializerOptions { WriteIndented = true }));
        return root;
    }

    [Fact]
    public void ReleaseConsistency_ValidFixture_IsGreen_AndCurrentRepoIsGreen()
    {
        var root = CreateConsistencyFixture();
        var r = RunPs("check-release-consistency.ps1", "-Root", root, "-Tags", "v0.101.0");
        Assert.True(r.Code == 0, $"stdout={r.Out}\nstderr={r.Err}");
        Assert.Contains("release consistency ok", r.Out);

        // The real repository must stay consistent too.
        var real = RunPs("check-release-consistency.ps1");
        Assert.True(real.Code == 0, $"current repo inconsistent:\n{real.Out}\n{real.Err}");
    }

    [Fact]
    public void ReleaseConsistency_DetectsStaleReleasedChangelog_AndMissingTag_AndMissingEvidence()
    {
        var stale = CreateConsistencyFixture();
        var cl = Path.Combine(stale, "CHANGELOG.md");
        File.WriteAllText(cl, File.ReadAllText(cl).Replace("Released. 2486 tests.",
            "Release preparation only — release approval deferred."));
        var r1 = RunPs("check-release-consistency.ps1", "-Root", stale, "-Tags", "v0.101.0");
        Assert.NotEqual(0, r1.Code);
        Assert.Contains("CHANGELOG 0.101.0", r1.Out);

        var noTag = CreateConsistencyFixture();
        var r2 = RunPs("check-release-consistency.ps1", "-Root", noTag, "-Tags", "v0.100.0");
        Assert.NotEqual(0, r2.Code);
        Assert.Contains("no git tag v0.101.0", r2.Out);

        var noEvidence = CreateConsistencyFixture();
        var factsPath = Path.Combine(noEvidence, "docs", "release-facts.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(factsPath))!;
        node["releases"]![0]!.AsObject().Remove("verified");
        File.WriteAllText(factsPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var r3 = RunPs("check-release-consistency.ps1", "-Root", noEvidence, "-Tags", "v0.101.0");
        Assert.NotEqual(0, r3.Code);
        Assert.Contains("verified", r3.Out);
    }

    [Fact]
    public void ReleaseRhythm_RefusesThirdTagOnSameDay()
    {
        var repo = Path.Combine(_root, "git-repo");
        Directory.CreateDirectory(repo);
        RunGit(repo, "init", "-q");
        RunGit(repo, "config", "user.email", "test@example.com");
        RunGit(repo, "config", "user.name", "Test");
        RunGit(repo, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "a");
        RunGit(repo, "add", "a.txt");
        RunGit(repo, "commit", "-q", "-m", "a");
        RunGit(repo, "tag", "v0.1.0");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "b");
        RunGit(repo, "commit", "-q", "-am", "b");
        RunGit(repo, "tag", "v0.2.0");

        var blocked = RunPs("check-release-rhythm.ps1", "-Version", "v0.3.0", "-Date", "2026-12-30", "-Root", repo);
        Assert.NotEqual(0, blocked.Code);
        Assert.Contains("limit 2/day", blocked.Out + blocked.Err);

        var allowed = RunPs("check-release-rhythm.ps1", "-Version", "v0.3.0", "-Date", "2026-12-31", "-Root", repo);
        Assert.True(allowed.Code == 0, allowed.Out + allowed.Err);
        Assert.Contains("release rhythm ok", allowed.Out);
    }

    private static void RunGit(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_AUTHOR_DATE"] = "2026-12-30T10:00:00";
        psi.Environment["GIT_COMMITTER_DATE"] = "2026-12-30T10:00:00";
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(30000), "git timed out");
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)} failed: {outTask.GetAwaiter().GetResult()} {errTask.GetAwaiter().GetResult()}");
    }
}
