using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace MemPilot.Tests;

/// <summary>
/// v0.42.0：**分发链路的结构守卫**。
///
/// ## 背景：README 已经在卖一个不存在的东西
/// `README.md:31` 把安装器列为 **recommended**，写着 `MemPilot-&lt;ver&gt;-setup.exe ~700 KB`。
/// 但每个 release 的实际资产只有 portable.zip + win-x64.exe + SHA256SUMS.txt——
/// **从来没有 setup.exe**。中文版 `docs/README-zh.md` 也没这条，两版不一致。
///
/// 这不是"功能没做"，是**对外承诺与事实不符**，比缺功能更难被原谅。
///
/// ## 为什么用源码/配置守卫而不是端到端测试
/// 构建安装器要跑 Inno Setup + 完整的 dotnet publish，不适合放进单元测试。
/// 但"接线有没有断"这类错误是**结构性的**，用文本断言就能守住，
/// 而且比"跑一次 CI 才知道"反馈快得多。
///
/// 关键纪律：**先剥注释再断言**。这个仓库里注释经常引用旧代码
/// （比如 "旧写法 `rec.Reason + ...`"），不剥注释的 Contains 会假绿也会假红。
/// </summary>
public class DistributionTests
{
    private readonly ITestOutputHelper _out;

    public DistributionTests(ITestOutputHelper output) => _out = output;

    private static string RepoRoot() => TestTmp.RepoRoot;

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    /// <summary>剥掉整行注释，避免命中注释里引用的旧代码。</summary>
    private static string StripComments(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var kept = lines.Where(l =>
        {
            var t = l.TrimStart();
            return !t.StartsWith("//", StringComparison.Ordinal)
                && !t.StartsWith(";", StringComparison.Ordinal)      // .iss 的注释符
                && !t.StartsWith("#", StringComparison.Ordinal);      // yml 注释
        });
        return string.Join("\n", kept);
    }

    // ================= installer/mempilot.iss =================

    [Fact]
    public void Iss_PacksSelfContainedSingleExe()
    {
        // 用户拍板：安装器打包 self-contained（零依赖）。
        // 若 Source 又指回 portable（framework-dependent），装完还需要用户自己装 runtime——
        // 那正是"陌生人第一步就卡住"的形态。
        var iss = StripComments(Read("installer", "mempilot.iss"));

        Assert.Contains(@"..\dist\single\MemPilot.exe", iss);
        Assert.DoesNotContain(@"..\dist\portable\*", iss);
    }

    [Fact]
    public void Iss_HasNoRuntimeCheckCode()
    {
        // self-contained 不需要 .NET 运行时检测。留着会对着零依赖的包问"你要装 .NET 吗"。
        var iss = StripComments(Read("installer", "mempilot.iss"));

        Assert.DoesNotContain("IsDotNet10DesktopInstalled", iss);
        Assert.DoesNotContain("NextButtonClick", iss);
    }

    [Fact]
    public void Iss_HasRequiredDirectives()
    {
        var iss = Read("installer", "mempilot.iss");

        // AppVersion 必须可注入（release.yml 传 /DAppVersion=$VERSION）
        Assert.Contains("#ifndef AppVersion", iss);
        // 产物名必须带版本号，否则每次覆盖同一个文件
        Assert.Contains("OutputBaseFilename=MemPilot-{#AppVersion}-setup", iss);
        // per-user 安装，不弹 UAC（既定设计）
        Assert.Contains("PrivilegesRequired=lowest", iss);
        // 输出目录必须与 release.yml 读取路径一致
        Assert.Contains(@"OutputDir=..\dist\installer", iss);
    }

    [Fact]
    public void Iss_KeepsVersionPlaceholderInOutputName()
    {
        // 防止回退成固定文件名：那会让 0.42 和 0.43 的安装包同名，用户分不清
        var iss = Read("installer", "mempilot.iss");
        var m = Regex.Match(iss, @"OutputBaseFilename=(.+)");
        Assert.True(m.Success);
        Assert.Contains("{#AppVersion}", m.Groups[1].Value);
    }

    [Fact]
    public void Iss_ReferencesBundledChineseLanguageFile_NotCompilerDir()
    {
        // Inno Setup 官方发行版**不含**中文语言文件（实测 6.7.1 的 29 个 .isl 里没有）。
        // 原写法 `compiler:Languages\ChineseSimplified.isl` 指向一个从不存在的文件，
        // 安装器从写出来那天起就编译不过——而 release.yml 里没有 ISCC 步骤，
        // 所以没人发现。现在改为引用仓库内的文件。
        var iss = StripComments(Read("installer", "mempilot.iss"));

        Assert.DoesNotContain(@"compiler:Languages\ChineseSimplified.isl", iss);
        Assert.Contains(@"MessagesFile: ""Languages\ChineseSimplified.isl""", iss);

        // 引用的文件必须真的在仓库里（否则编译时才炸）
        var path = Path.Combine(RepoRoot(), "installer", "Languages", "ChineseSimplified.isl");
        Assert.True(File.Exists(path), $"找不到 {path} —— iss 引用了不存在的语言文件");
        Assert.Contains("[LangOptions]", File.ReadAllText(path));   // 是合法的 .isl
    }

    [Fact]
    public void Iss_UninstallUsesExplicitDefaultOffCheckbox_AndSilentKeepsData()
    {
        // v0.69.0: the old Yes/No MsgBox ("delete user data too?") was ambiguous; user could not
        // tell whether Yes meant uninstall or delete. Replace with an explicit checkbox (default off)
        // on a custom uninstall form, and silent uninstalls (including upgrades) must keep data.
        var iss = StripComments(Read("installer", "mempilot.iss"));
        Assert.Contains("function InitializeUninstall(): Boolean", iss);
        Assert.Contains("TNewCheckBox", iss);
        Assert.Contains("ChkDeleteData.Checked := False", iss);
        Assert.Contains("if UninstallSilent then Exit", iss);
        Assert.Contains("if DeleteUserData then", iss);
        Assert.DoesNotContain("MsgBox(", iss);   // no ambiguous modal yes/no prompt remains
    }

    // ================= .github/workflows/release.yml =================

    private static string Workflow() => StripComments(Read(".github", "workflows", "release.yml"));

    [Fact]
    public void Workflow_BuildsInstallerAfterSelfContainedPublish()
    {
        // iss 读 dist\single\MemPilot.exe，所以 ISCC 必须在 self-contained publish **之后**。
        var yml = Workflow();

        int publishSingle = yml.IndexOf("Publish self-contained single exe", StringComparison.Ordinal);
        int buildInstaller = yml.IndexOf("Build installer (Inno Setup", StringComparison.Ordinal);

        Assert.True(publishSingle > 0, "找不到 self-contained 发布步骤");
        Assert.True(buildInstaller > 0, "找不到安装器构建步骤 —— README 承诺的 setup.exe 不会产出");
        Assert.True(publishSingle < buildInstaller,
            $"安装器构建(offset {buildInstaller}) 必须在 self-contained 发布(offset {publishSingle}) 之后");
    }

    [Fact]
    public void Workflow_BuildsInstallerBeforeSigning()
    {
        // 签名步骤在构建之后，setup.exe 才签得到
        var yml = Workflow();

        int buildInstaller = yml.IndexOf("Build installer (Inno Setup", StringComparison.Ordinal);
        int sign = yml.IndexOf("Sign artifacts (optional)", StringComparison.Ordinal);

        Assert.True(buildInstaller > 0);
        Assert.True(sign > 0);
        Assert.True(buildInstaller < sign,
            $"安装器构建(offset {buildInstaller}) 必须在签名(offset {sign}) 之前，否则 setup.exe 不会被签");
    }

    [Fact]
    public void Workflow_ThrowsWhenIsccMissing()
    {
        // 缺 ISCC 必须硬失败，不能 warn 后继续——
        // 那会发出一个没有安装器的 release，而 README 说它是 recommended。
        var yml = Workflow();

        Assert.Contains("ISCC.exe not found", yml);
        Assert.Matches(@"if\s*\(-not \$iscc\)\s*\{\s*throw", yml);
        // 不允许"找不到就跳过"的写法
        Assert.DoesNotContain("Write-Warning 'ISCC", yml);
    }

    [Fact]
    public void Workflow_InjectsAppVersion()
    {
        // 不传 /DAppVersion 的话，iss 的 #ifndef 默认值是 "0.0.0"
        // → 产物会叫 MemPilot-0.0.0-setup.exe。这是最容易被忽略的一处。
        var yml = Workflow();
        Assert.Contains("/DAppVersion=$env:VERSION", yml);
    }

    [Fact]
    public void Workflow_Sha256CoversSetup()
    {
        // SHA256SUMS 用 Get-ChildItem dist -File（非递归），
        // setup.exe 在 dist/installer/ 子目录 → 必须复制到根 + 加过滤条件
        var yml = Workflow();
        int sha = yml.IndexOf("SHA256SUMS", StringComparison.Ordinal);
        Assert.True(sha > 0);
        var block = yml[sha..Math.Min(yml.Length, sha + 600)];

        Assert.Contains("-setup.exe", block);
        // 必须复制到 dist 根（否则非递归扫不到）
        Assert.Contains(@"Copy-Item $setup ""dist/""", yml);
    }

    [Fact]
    public void Workflow_UploadsSetupAsset()
    {
        // gh release create 是三个显式路径，不加就永远不上传
        var yml = Workflow();
        int create = yml.IndexOf("gh release create", StringComparison.Ordinal);
        Assert.True(create > 0);
        var line = yml[create..Math.Min(yml.Length, create + 500)];

        Assert.Contains("-setup.exe", line);
    }

    [Fact]
    public void Workflow_SignsSetup()
    {
        // 签名 targets 是显式数组，不加就漏
        var yml = Workflow();
        int targets = yml.IndexOf("$targets = ", StringComparison.Ordinal);
        Assert.True(targets > 0);
        var block = yml[targets..Math.Min(yml.Length, targets + 400)];

        Assert.Contains("-setup.exe", block);
    }

    // ================= tools/verify-release.ps1 =================

    [Fact]
    public void VerifyRelease_RequiresAllFourAssets()
    {
        // 旧断言 `-lt 3` 是下界：少了 setup.exe 但总数仍 3 时会照样通过。
        // 必须逐个断言文件名。
        var ps = StripComments(Read("tools", "verify-release.ps1"));

        Assert.Contains("-setup.exe", ps);
        Assert.Contains("-linux-x64", ps);
        Assert.Contains("$required", ps);
        Assert.Contains("$missing", ps);
        // 不能再靠数量下界
        Assert.DoesNotContain("assets.Count -lt 3", ps);
    }

    [Fact]
    public void Workflow_BuildsAndUploadsLinuxNodeAsset()
    {
        var yml = Workflow();
        Assert.Contains("Publish Linux node", yml);
        Assert.Contains("MemPilot.Node.csproj", yml);
        Assert.Contains("PublishSingleFile=true", yml);
        var create = yml.IndexOf("gh release create", StringComparison.Ordinal);
        Assert.True(create > 0);
        var line = yml[create..Math.Min(yml.Length, yml.IndexOf('\n', create))];
        Assert.Contains("-linux-x64", line);
    }

    // ================= 资产清单三处一致性 =================

    /// <summary>
    /// 2026-12-09 复盘固化：资产清单此前分散在四处（verify-release.ps1 的 $required、
    /// README 中英下载表、release.yml 的 gh release create），全靠人工同步。
    /// 安装器就是这么空承诺了 9 个版本（v0.33→v0.42，bf30cb6）。
    /// 任一处改了而别处没跟上，这里就红。
    /// </summary>
    [Fact]
    public void AssetLists_AreConsistent_AcrossVerifyScriptReadmeAndWorkflow()
    {
        var required = RequiredAssetFragments();
        Assert.Contains("setup.exe", required);       // 安装器必须被断言，不能只是"总数够"
        Assert.Contains("linux-x64", required);       // v0.79.0 Linux compute node 资产
        Assert.Contains("SHA256SUMS.txt", required);

        var readme = Read("README.md");
        var readmeZh = Read("docs", "README-zh.md");
        foreach (var frag in required)
        {
            Assert.Contains(frag, readme);
            Assert.Contains(frag, readmeZh);
        }

        var yml = Workflow();
        int create = yml.IndexOf("gh release create", StringComparison.Ordinal);
        Assert.True(create > 0, "release.yml 里找不到 gh release create");
        // 只取这一行，不能取 N 字符窗口：release 正文的校验示例里也有 "setup.exe"，
        // 窗口会把它算进来，删掉上传参数也照样绿（打回旧代码时实测过这个假绿）。
        int eol = yml.IndexOf('\n', create);
        var line = eol > 0 ? yml[create..eol] : yml[create..];
        foreach (var frag in required)
            Assert.Contains(frag, line);
    }

    /// <summary>从 verify-release.ps1 的 $required 数组解析出资产名片段。</summary>
    private static string[] RequiredAssetFragments()
    {
        var ps = StripComments(Read("tools", "verify-release.ps1"));
        int start = ps.IndexOf("$required = @(", StringComparison.Ordinal);
        Assert.True(start >= 0, "找不到 $required 数组");
        // 不能找第一个 ')'：数组元素里有 $tag.TrimStart('v')。
        int end = ps.IndexOf("\n)", start, StringComparison.Ordinal);
        Assert.True(end > start, "$required 数组没有闭合行");
        var block = ps[start..end];

        return Regex.Matches(block, @"-(?:portable\.zip|win-x64\.exe|setup\.exe|linux-x64)|SHA256SUMS\.txt")
            .Select(m => m.Value.TrimStart('-'))
            .Distinct()
            .ToArray();
    }

    // ================= README 一致性 =================

    [Fact]
    public void Readme_InstallerSizeIsSelfContainedNotFrameworkDependent()
    {
        // 英文 README 曾写 "~700 KB"（framework-dependent 的体积），
        // 但用户选的是 self-contained（~35MB）。写错体积会让用户以为下载很轻。
        var en = Read("README.md");
        var zh = Read("docs", "README-zh.md");

        Assert.DoesNotContain("setup.exe` | ~700 KB", en);
        Assert.Contains("setup.exe", en);
        Assert.Contains("setup.exe", zh);      // 中文版也要有安装器行（此前缺失 → 中英不一致）
    }
}
