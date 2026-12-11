using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.63.0：**门禁与发布链的结构守卫**。
///
/// 背景（2026-12-11 复盘，HEAD~20..HEAD）：main 上 CI 连续红着，v0.54.0 与
/// v0.59.0 仍然发布成功。原因不是"没人看见"，而是门禁红了没有任何后果：
/// release.yml 不查询 CI 结论，publish-release.ps1 只跑本地测试。
///
/// 这些断言守护"门禁接线没有断"。与 DistributionTests 同一纪律：
/// **先剥注释再断言**，否则会命中注释里引用的旧代码而假绿/假红。
/// </summary>
public class ReleaseGateTests
{
    private static string RepoRoot() => TestTmp.RepoRoot;

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    private static string StripComments(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var kept = lines.Where(l =>
        {
            var t = l.TrimStart();
            return !t.StartsWith("//", StringComparison.Ordinal)
                && !t.StartsWith(";", StringComparison.Ordinal)
                && !t.StartsWith("#", StringComparison.Ordinal);
        });
        return string.Join("\n", kept);
    }

    /// <summary>取出 yml 中一个 step 的正文（到下一个 step 或 job 结束）。</summary>
    private static string StepBlock(string yml, string stepName)
    {
        var lines = yml.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimStart().StartsWith($"- name: {stepName}"));
        Assert.True(start >= 0, $"step '{stepName}' not found");
        var end = lines.Length;
        for (var i = start + 1; i < lines.Length; i++)
        {
            var t = lines[i].TrimStart();
            if (t.StartsWith("- name: ") || t.StartsWith("- uses: ")) { end = i; break; }
        }
        return string.Join("\n", lines[start..end]);
    }

    [Fact]
    public void ReleaseWorkflow_GatesOnCiConclusion()
    {
        // workflow_dispatch 可被直接触发，所以门禁必须在 workflow 内部，而不只在发布脚本里。
        var yml = StripComments(Read(".github", "workflows", "release.yml"));
        Assert.Contains("check-ci-status.ps1", yml);
        Assert.Contains("-Wait", yml);
    }

    [Fact]
    public void PublishScript_WaitsForCiBeforeTagging_AndVerifiesRelease()
    {
        var ps = StripComments(Read("tools", "publish-release.ps1"));
        var ci = ps.IndexOf("check-ci-status.ps1", StringComparison.Ordinal);
        var tag = ps.IndexOf("git tag -f", StringComparison.Ordinal);
        Assert.True(ci >= 0, "publish-release.ps1 must call check-ci-status.ps1");
        Assert.True(tag >= 0, "publish-release.ps1 must still tag");
        Assert.True(ci < tag, "CI gate must run BEFORE tagging (the tag is what gets released)");
        Assert.Contains("verify-release.ps1", ps);
    }

    [Fact]
    public void CoverageGate_DoesNotFailOpen()
    {
        // 找不到覆盖率文件 / 找不到 Core 条目时必须红：否则门槛在收集失败时被静默跳过。
        var block = StepBlock(Read(".github", "workflows", "ci.yml"), "Coverage summary");
        Assert.DoesNotContain("exit 0", block);
        Assert.Contains("exit 1", block);
    }

    [Fact]
    public void CiBuild_SkipsLocalSigning_AndCsprojHonorsIt()
    {
        // runner 没有自签证书；-warnaserror 不应因环境缺失而红。
        Assert.Contains("-p:SkipLocalSign=true", Read(".github", "workflows", "ci.yml"));
        Assert.Contains("'$(SkipLocalSign)' != 'true'", Read("src", "MemPilot.App", "MemPilot.App.csproj"));
    }

    [Fact]
    public void ReleaseWorkflow_VerifiesAssetsAfterUpload()
    {
        var yml = StripComments(Read(".github", "workflows", "release.yml"));
        var create = yml.IndexOf("gh release create", StringComparison.Ordinal);
        var verify = yml.IndexOf("verify-release.ps1", StringComparison.Ordinal);
        Assert.True(create >= 0, "release.yml must create the release");
        Assert.True(verify > create, "verify-release.ps1 must run after the assets are uploaded");
    }

    [Fact]
    public void SigningPolicy_NamesTheVariableReleaseActuallyUses()
    {
        // 文档曾写 SIGNPATH_ENABLED，而 release.yml 实际用 SIGN_ENABLED + PFX secrets。
        var doc = Read("docs", "CODE-SIGNING-POLICY.md");
        Assert.Contains("SIGN_ENABLED", doc);
        Assert.DoesNotContain("SIGNPATH_ENABLED", doc);
    }
}
