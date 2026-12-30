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

    [Fact]
    public void PublishScript_ChecksCandidateIdentityBeforeTagging()
    {
        // v0.68.0（Q09）：tag 之前必须核对"请求版本 = csproj = CHANGELOG 段"。
        // 旧链只在公开后跑 -RequireRelease，错版时已经发出去了。
        var ps = StripComments(Read("tools", "publish-release.ps1"));
        var candidate = ps.IndexOf("-Candidate", StringComparison.Ordinal);
        var tag = ps.IndexOf("git tag -f", StringComparison.Ordinal);
        Assert.True(candidate >= 0, "publish-release.ps1 must run check-version-identity.ps1 -Candidate");
        Assert.True(tag >= 0, "publish-release.ps1 must still tag");
        Assert.True(candidate < tag, "candidate identity check must run BEFORE tagging");
    }

    [Fact]
    public void ReleaseWorkflow_VerifiesEmbeddedVersionsBeforeCreate()
    {
        // v0.68.0（Q09）：产物内嵌版本与 tag 不一致时，不能先把 release 发出去。
        var yml = StripComments(Read(".github", "workflows", "release.yml"));
        var step = StepBlock(yml, "Verify embedded versions match the tag");
        Assert.Contains("VersionInfo.FileVersion", step);
        var stepStart = yml.IndexOf("Verify embedded versions match the tag", StringComparison.Ordinal);
        var create = yml.IndexOf("gh release create", StringComparison.Ordinal);
        Assert.True(step.Contains("FileVersion") && stepStart >= 0 && stepStart < create,
            "embedded version check must run before 'gh release create'");
    }

    [Fact]
    public void PublishScript_WaitsForRelease_WithRelaxedErrorPreference()
    {
        // v0.68.0 真实现场：PS 5.1 + Stop 下 gh 的 stderr（release 未就绪）被当成终止错误，
        // job 在 dispatch 后立刻 exit 1（tag 已推、workflow 正常运行）。
        var ps = StripComments(Read("tools", "publish-release.ps1"));
        var deadline = ps.IndexOf("$deadline = (Get-Date).AddMinutes(20)", StringComparison.Ordinal);
        Assert.True(deadline >= 0, "wait deadline not found");
        var relax = ps.IndexOf("$ErrorActionPreference = 'Continue'", deadline, StringComparison.Ordinal);
        Assert.True(relax > deadline, "wait loop must relax ErrorActionPreference");
        var timeout = ps.IndexOf("timed out waiting for release", relax, StringComparison.Ordinal);
        Assert.True(timeout > relax, "timeout path must be inside the relaxed window");
    }

    [Fact]
    public void MutationCheck_HasControlGroupTypedFailuresAndRestoreHash()
    {
        // v0.68.0（Q10）：非零退出不等于守卫变红——必须有控制组、失败分类与恢复校验。
        var ps = StripComments(Read("tools", "mutation-check.ps1"));
        Assert.Contains("Invoke-TestFilter", ps);
        Assert.Contains("$control.Code", ps);
        Assert.Contains("TOOL ERROR", ps);
        Assert.Contains("COMPILE ERROR", ps);
        Assert.Contains("SURVIVED", ps);
        Assert.Contains("hashAfter", ps);
        // 零匹配必须显式标记"未验证"，不能与"通过"混为一谈。
        Assert.Contains("mutation-coverage: skipped", ps);
        Assert.Contains("NOT verified", ps);
        Assert.Contains("$RequireMatch", ps);
    }

    [Fact]
    public void PublishScript_AcceptsVersionWithOrWithoutVPrefix()
    {
        // v0.72.0（2026-12-21 复盘 B1）：2026-12-04（0.33.0）与 2026-12-20（0.71.0）两次
        // 因 wharf release 传入的版本无 v 前缀、在人工批准后 0.86s 失败并消耗审批。
        // 脚本现在入口归一化为 vX.Y.Z，审批版本用去 v 等值比较。
        var ps = StripComments(Read("tools", "publish-release.ps1"));
        Assert.Contains("^[vV]?\\d+\\.\\d+\\.\\d+$", ps);   // 两种形态都接受
        Assert.Contains("$Version = 'v' +", ps);              // 归一化到 v 形态
        Assert.Contains("$approvalVersionNorm", ps);          // 审批版本去 v 后比较
        Assert.DoesNotContain("if ([string]$doc.version -ne $Version)", ps);
    }

    [Fact]
    public void PublishScript_RetriesGitPush()
    {
        // v0.72.0（复盘 B2）：代理 7890 瞬时 TLS EOF 让 git push main 失败并消耗审批。
        var ps = StripComments(Read("tools", "publish-release.ps1"));
        Assert.Contains("function Push-WithRetry", ps);
        Assert.Contains("$attempt -le 3", ps);
        Assert.True(ps.Contains("Push-WithRetry ($gitProxyArgs + @('push'))"),
            "main push must use Push-WithRetry");
        Assert.True(ps.Contains("Push-WithRetry ($gitProxyArgs + @('push', 'origin', $Version))"),
            "tag push must use Push-WithRetry");
    }

    [Fact]
    public void PublishScript_WaitsForPublishedReleaseNotJustAssets()
    {
        // v0.77.1（2026-12-22 真实现场）：v0.77.0 的 job 在 release 资产刚出现、release 仍是 draft 的
        // 那一秒通过等待循环 → verify-release 立刻读到 isDraft=true 报 "no published release" → job
        // 记 failed（实际 release 已发布并通过复核）。等待条件必须是 isDraft == false（已发布）。
        var ps = StripComments(Read("tools", "publish-release.ps1"));
        var wait = ps.IndexOf("waiting for assets", StringComparison.Ordinal);
        Assert.True(wait > 0, "waiting-for-assets marker not found");
        var verify = ps.IndexOf("verify-release.ps1", wait, StringComparison.Ordinal);
        Assert.True(verify > wait, "verify-release.ps1 call must come after the wait loop");
        var window = ps[wait..verify];
        Assert.Contains("--json isDraft", window);
        Assert.Contains("-eq 'false'", window);
        Assert.DoesNotContain("--json assets", window);
    }

    // ---------- v0.87.0（R23-02）：影子守卫 —— 「看起来有门禁、实际不会红」的四类 ----------

    [Fact]
    public void SigningStep_ChecksPasswordAndSigntoolExitCode()
    {
        // 旧实现只查 PFX_BASE64：密码错或 signtool 失败时会静默发出未签名包。
        var yml = StripComments(Read(".github", "workflows", "release.yml"));
        var step = StepBlock(yml, "Sign artifacts (optional)");
        Assert.Contains("PFX_PASSWORD", step);
        Assert.Contains("if (-not $env:PFX_PASSWORD)", step);
        Assert.Contains("signtool failed", step);
        Assert.Contains("$LASTEXITCODE -ne 0", step);
    }

    [Fact]
    public void CiWorkflow_DoesNotPathIgnoreDocsOrManifests()
    {
        // 旧 paths-ignore 忽略 **.md/docs/**/manifests/** → 纯文档/回执提交无 CI，
        // 而 DocsGuardTests 正读这些文件（回执提交 ca72f18 没有任何 CI run）。
        var yml = StripComments(Read(".github", "workflows", "ci.yml"));
        var onBlock = yml[..yml.IndexOf("concurrency:", StringComparison.Ordinal)];
        Assert.DoesNotContain("paths-ignore", onBlock);
    }

    [Fact]
    public void CiWorkflow_MutationCheckRequiresMatch_ForSrcChangesOnly()
    {
        // -Changed 无匹配只 warning 退出 0 = 影子门禁；必须带 -RequireMatch。
        // v0.87.0：只对改了 src/ 的提交强制匹配——纯测试/文档/CI 提交没有注毒项是正常的
        // （f1a4842 只改 KillPlanTests.cs 曾被 -RequireMatch 误挡）。
        var yml = Read(".github", "workflows", "ci.yml");
        var step = StepBlock(yml, "Mutation check (guards must go red)");
        Assert.Contains("-RequireMatch", step);
        Assert.Contains("mutation-check.ps1", step);
        var ps = StripComments(Read("tools", "mutation-check.ps1"));
        Assert.Contains("$srcChanged", ps);
        Assert.Contains("src/*", ps);
    }

    [Fact]
    public void VerifyRelease_ChecksSha256SumsAgainstDigests()
    {
        // 旧 verify-release.ps1 只查五个文件名是否存在，不校验 SHA256SUMS 内容。
        var ps = StripComments(Read("tools", "verify-release.ps1"));
        Assert.Contains("SHA256SUMS.txt", ps);
        Assert.Contains("digest", ps);
        Assert.Contains("$sums[", ps);
    }

    // ---------- v0.88.0（R23-11）：winget 级联 + release 四项目 locked-mode ----------

    [Fact]
    public void ReleaseWorkflow_DispatchesWinget_AndHasActionsWritePermission()
    {
        // 旧实现依赖 release: published 事件，但 GITHUB_TOKEN 创建的 release 不会级联触发其他 workflow。
        var yml = Read(".github", "workflows", "release.yml");
        var stripped = StripComments(yml);
        Assert.Contains("actions: write", stripped);
        Assert.Contains("gh workflow run winget.yml", stripped);
        // dispatch 必须在 release 创建（gh release create）之后，避免资产未就绪。
        var create = stripped.IndexOf("gh release create", StringComparison.Ordinal);
        var dispatch = stripped.IndexOf("gh workflow run winget.yml", StringComparison.Ordinal);
        Assert.True(create >= 0 && dispatch > create, "winget dispatch must run after 'gh release create'");
    }

    [Fact]
    public void ReleaseWorkflow_RestoresAllFourProjectsLocked()
    {
        // 旧实现只对 tests 做 --locked-mode；v0.88.0 起逐个项目 restore --locked-mode；
        // v0.106.0 新增共享库 MemPilot.Contracts → 五个项目，CI 与 release 同口径。
        var projects = new[] { "MemPilot.Contracts", "MemPilot.Core", "MemPilot.App", "MemPilot.Node", "MemPilot.Tests" };
        foreach (var file in new[] { ".github/workflows/release.yml", ".github/workflows/ci.yml" })
        {
            var raw = Read(file);
            var block = StepBlock(raw, "Restore (locked)");
            foreach (var proj in projects)
            {
                var prefix = proj == "MemPilot.Tests" ? "tests" : "src";
                Assert.Contains($"{prefix}/{proj}/{proj}.csproj --locked-mode", block);
            }
        }
    }

    // ---------- v0.105.0：CI 门禁 / 审批 fail-closed / 发布预检 ----------

    [Fact]
    public void PublishScript_ApprovalCommitAndService_AreFailClosed()
    {
        // v0.105.0 (D08): missing commit/service used to be accepted (fail-open).
        var ps = StripComments(Read("tools", "publish-release.ps1"));
        Assert.Contains("approval missing commit", ps);
        Assert.Contains("approval missing service", ps);
        Assert.DoesNotContain("if ($approvalCommit)", ps);
        Assert.DoesNotContain("if ($approvalService)", ps);
        Assert.Contains("if ([string]::IsNullOrWhiteSpace($approvalCommit))", ps);
        Assert.Contains("if ([string]::IsNullOrWhiteSpace([string]$approvalService)", ps);
    }

    [Fact]
    public void PublishScript_RunsConsistencyRhythmAndFullMutation_BeforeTagging()
    {
        var ps = StripComments(Read("tools", "publish-release.ps1"));
        // Last occurrence = the real tagging step (earlier lines mention git tag -f in DRY RUN output).
        var tag = ps.LastIndexOf("git tag -f $Version", StringComparison.Ordinal);
        Assert.True(tag > 0);
        foreach (var script in new[]
                 {
                     "check-release-consistency.ps1", "check-release-rhythm.ps1", "mutation-check.ps1"
                 })
        {
            var idx = ps.LastIndexOf(script, StringComparison.Ordinal);
            Assert.True(idx > 0, $"publish-release.ps1 must call {script}");
            Assert.True(idx < tag, $"{script} must run BEFORE tagging");
        }
    }

    [Fact]
    public void ReleaseWorkflow_DocumentsDirectDispatchBoundary()
    {
        var yml = Read(".github", "workflows", "release.yml");
        Assert.Contains("NOT the approval path", yml);
        Assert.Contains("workflow gate against", yml);
        Assert.Contains("adversarial", yml);
    }

    [Fact]
    public void CiWorkflow_TestStep_IsReleaseWarnAsError_WithBashPath_AndPythonTests()
    {
        var yml = Read(".github", "workflows", "ci.yml");
        var test = StepBlock(yml, "Test");
        Assert.Contains("-c Release", test);
        Assert.Contains("-warnaserror", test);
        Assert.Contains("MEMTEST_BASH", test);
        var py = StepBlock(yml, "Python tool tests");
        Assert.Contains("unittest discover -s tools/tests", py);
        Assert.Contains("linux-node:", yml);
        Assert.Contains("runs-on: ubuntu-latest", yml);
        Assert.Contains("dotnet build src/MemPilot.Node/MemPilot.Node.csproj -c Release -v q -warnaserror", yml);
        Assert.Contains("bash -n tools/install-linux-node.sh", yml);
    }

    [Fact]
    public void ReleaseWorkflow_TestGate_MatchesCiContract()
    {
        var yml = Read(".github", "workflows", "release.yml");
        var test = StepBlock(yml, "Test gate (release blocked by failing tests)");
        Assert.Contains("-c Release", test);
        Assert.Contains("-warnaserror", test);
        Assert.Contains("MEMTEST_BASH", test);
        Assert.Contains("Python tool tests", yml);
    }

    [Fact]
    public void CoverageGate_CoversCoreNodeAndApp_NoFailOpen()
    {
        var block = StepBlock(Read(".github", "workflows", "ci.yml"), "Coverage summary");
        Assert.Contains("MemPilot.Core", block);
        Assert.Contains("MemPilot.Node", block);
        Assert.Contains("'MemPilot' = 0.35", block);
        Assert.Contains("exit 1", block);
        Assert.DoesNotContain("exit 0", block);
    }

    [Fact]
    public void WharfTestChains_IncludeConsistencyAndPythonTests()
    {
        var manifest = Read("wharf.project.json");
        Assert.Contains("check-release-consistency.ps1", manifest);
        Assert.Contains("\"tools/tests\"", manifest);
        Assert.Contains("\"test_*.py\"", manifest);
    }
}
