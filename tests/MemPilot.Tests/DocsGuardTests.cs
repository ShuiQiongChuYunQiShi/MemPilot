using System.Text.RegularExpressions;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 文档治理守卫（v0.13.1）。历史教训：README 写 "~3 MB"（实际 440KB）、
/// docs/README-zh-v0.9.md 声称"未声明开源许可"而仓库早已 Apache-2.0——
/// 文档与现实矛盾是最伤信任的一类缺陷。本守卫把已纠正过的错误数字/说法挡回去。
/// </summary>
public class DocsGuardTests
{
    private static string RepoRoot() => TestTmp.RepoRoot;
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    [Fact]
    public void Readme_SizeNumbers_MatchReality()
    {
        var readme = Read("README.md");
        // 挡回历史错误：曾写 "~3 MB"（实际 440KB）、"65 MB"（实际 62MB）
        Assert.DoesNotContain("~3 MB", readme);
        Assert.DoesNotContain("65 MB", readme);
        Assert.Contains("~62 MB", readme);

        // v0.31.0：不再把 zip 体积写死成具体数字（v0.30 起是 ~600 KB，v0.22 时是 ~500 KB，
        // 每次发版都可能变）。守卫的意图是"写的是真实量级"，不是"永远 500 KB"。
        // 改为断言存在一个真实的 portable 量级描述。
        // v0.54.0：不再只认 KB——实测 portable zip 约 0.7 MB，写 MB 同样真实。
        Assert.Matches(@"~\d+(\.\d+)?\s*(KB|MB)", readme);
    }

    [Fact]
    public void CurrentZhDoc_TracksCurrentRelease_AndBilingualReality()
    {
        var current = Read("docs", "README-zh.md");
        // 历史教训：中文文档曾停在 v0.13.1，还写着"英文界面字符串抽取中"——与 v0.19 起的双语矛盾
        Assert.DoesNotContain("v0.13.1", current);
        Assert.DoesNotContain("英文界面字符串抽取中", current);
        Assert.Contains("双语", current);

        // v0.31.0：不钉死具体版本号（每版都会变），改为断言"声明了当前版本"且与 csproj 一致。
        // 这样文档忘记更新时仍会红，但不会因为正常发版而红。
        var csproj = Read("src", "MemPilot.App", "MemPilot.App.csproj");
        var m = Regex.Match(csproj, @"<Version>([\d.]+)</Version>");
        Assert.True(m.Success, "csproj 里找不到 Version");
        var version = m.Groups[1].Value;          // e.g. 0.31.0
        var minor = version[..version.LastIndexOf('.')];   // 0.31
        Assert.Contains($"v{minor}", current);

        Assert.Matches(@"~\d+(\.\d+)?\s*(KB|MB)", current);
    }

    [Fact]
    public void ReleaseReadiness_TitleMatchesCsprojVersion()
    {
        // v0.72.0（2026-12-21 复盘 B4）：RELEASE-READINESS 的标题/产物清单曾停在旧版本且无守卫。
        // 标题必须跟随 csproj 版本（zh `# 交付与准入检查单（vX.Y.Z / A06）`, en 同构）。
        var csproj = Read("src", "MemPilot.App", "MemPilot.App.csproj");
        var m = Regex.Match(csproj, @"<Version>([\d.]+)</Version>");
        Assert.True(m.Success, "csproj 里找不到 Version");
        var version = m.Groups[1].Value;
        var zhTitle = Read("docs", "RELEASE-READINESS.md").Split('\n')[0];
        var enTitle = Read("docs", "RELEASE-READINESS.en.md").Split('\n')[0];
        Assert.Contains($"v{version}", zhTitle);
        Assert.Contains($"v{version}", enTitle);
    }

    [Fact]
    public void CurrentDocs_DoNotHardcodeTestCounts()
    {
        // v0.54.0：测试数曾同时出现 835 / 893 / 907 / 698。当前声明型文档改为引用
        // CHANGELOG 或 CI；写死的数字必然漂移（且守卫钉死数字会随每次发版误报）。
        foreach (var text in new[]
                 {
                     Read("README.md"),
                     Read("docs", "README-zh.md"),
                     Read("docs", "CODE-SIGNING-POLICY.md"),
                 })
        {
            Assert.DoesNotMatch(@"\d{3,4}\s*tests\b", text);
            Assert.DoesNotMatch(@"测试[：: ]*\s*\d{3,4}", text);
            Assert.DoesNotMatch(@"\d{3,4}\s*条测试", text);
        }
    }

    [Fact]
    public void Readme_PointsToCurrentChineseDoc()
    {
        var readme = Read("README.md");
        Assert.Contains("docs/README-zh.md", readme);   // 当前中文说明
        Assert.DoesNotContain("README-zh-v0.9.md", readme);
    }

    [Fact]
    public void ArchivedZhDoc_IsMarkedHistorical_AndCurrentOneIsClean()
    {
        var archived = Read("docs", "archive", "README-zh-v0.9.md");
        Assert.Contains("历史", archived[..400]);       // 归档头在前 400 字符内

        var current = Read("docs", "README-zh.md");
        Assert.DoesNotContain("未声明开源许可", current); // 与 Apache-2.0 矛盾的旧说法
        Assert.DoesNotContain("腾挪", current);           // 术语已统一为「腾内存」
        Assert.Contains("腾内存", current);
    }

    [Fact]
    public void MissingDocs_NowExist()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot(), "docs", "PRIVACY.md")));
        Assert.True(File.Exists(Path.Combine(RepoRoot(), "docs", "LEASE-API.md")));
        Assert.True(File.Exists(Path.Combine(RepoRoot(), "docs", "NOTIFICATION-POLICY.md")));
        // 隐私文档必须回答三个核心问题（v0.68.0：默认行为改为"版本检查 + 其余零出站"，
        // 断言意图不变——必须明确写出默认的网络行为，而不是含糊带过）。
        var privacy = Read("docs", "PRIVACY.md");
        Assert.Contains("30 天", privacy);
        Assert.Contains("%APPDATA%", privacy);
        Assert.Contains("没有任何出站请求", privacy);
    }

    [Fact]
    public void Readme_DoesNotUseRetiredWorkflowTerm()
    {
        // "腾挪工作流"曾在 README-zh 里重复出现两次——术语统一后的英文 README 不得回潮
        var readme = Read("README.md");
        Assert.DoesNotContain("腾挪", readme);
    }

    [Fact]
    public void Architecture_DataLayout_CoversNewFiles()
    {
        var arch = Read("docs", "ARCHITECTURE.md");
        // v0.72.0：新数据文件（external-projects.json / projects.json / startup-actions.json）
        // 曾漏进 ARCHITECTURE 数据布局；守卫名单补上，防止下次再漏。
        // v0.73.0：加 history/projects-*.jsonl（项目占用历史）。
        foreach (var f in new[]
                 {
                     "ai-session.json", "feedback.json", "behavior.json", "killed.json",
                     "projects.json", "external-projects.json", "startup-actions.json",
                     "projects-*.jsonl"
                 })
            Assert.Contains(f, arch);
        Assert.Contains("FloorTrim", arch);             // v0.13 语义
    }

    [Fact]
    public void Roadmap_FactBaseline_MatchesLatestManifest()
    {
        // v0.77.0（复盘 B1）：ROADMAP 事实基线两次过期（日期 / manifest 版本停在旧版），
        // 发布清单里有更新步骤但没有守卫。从 manifests/s/.../MemPilot/<ver> 目录推导最新版本，
        // 断言中英 ROADMAP 都写到了它——不硬编码版本号，正常发版不会误报。
        var manifestRoot = Path.Combine(RepoRoot(), "manifests", "s", "ShuiQiongChuYunQiShi", "MemPilot");
        Assert.True(Directory.Exists(manifestRoot), "manifests/s/.../MemPilot 目录不存在");
        var versions = new List<Version>();
        foreach (var dir in Directory.GetDirectories(manifestRoot))
            if (Version.TryParse(Path.GetFileName(dir), out var v)) versions.Add(v);
        Assert.NotEmpty(versions);
        var latest = versions.Max()!.ToString(3);
        Assert.Contains(latest, Read("docs", "ROADMAP-v0.33-plus.md"));
        Assert.Contains(latest, Read("docs", "ROADMAP-v0.33-plus.en.md"));
    }
}
