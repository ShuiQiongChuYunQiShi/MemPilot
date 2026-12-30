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
        // 挡回历史错误：曾写 "~3 MB"（实际 440KB）。
        // v0.82.0：自包含单文件实测已是 65.4 MB，旧守卫钉死 "~62 MB" 反而成了过时断言。
        Assert.DoesNotContain("~3 MB", readme);
        Assert.Contains("~65 MB", readme);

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

    [Fact]
    public void ReleaseReadiness_HasReceiptForEveryReleasedVersion_AndMatchingNumbers()
    {
        // v0.82.0：v0.79 回执曾被漏写、EN 还缺 v0.69 节且编号不齐。回执版本必须与 CHANGELOG 对齐，
        // 中英编号从 §6 起连续。
        static List<(int Number, Version Version)> Receipts(string text) =>
            Regex.Matches(text, @"^## (\d+)\. v(\d+\.\d+\.\d+)", RegexOptions.Multiline)
                .Select(m => (int.Parse(m.Groups[1].Value), Version.Parse(m.Groups[2].Value)))
                .ToList();

        var zh = Receipts(Read("docs", "RELEASE-READINESS.md"));
        var en = Receipts(Read("docs", "RELEASE-READINESS.en.md"));
        Assert.Equal(zh.Select(r => r.Version), en.Select(r => r.Version));
        Assert.Equal(Enumerable.Range(6, zh.Count), zh.Select(r => r.Number));

        var changelog = Read("CHANGELOG.md");
        var csproj = Read("src", "MemPilot.App", "MemPilot.App.csproj");
        var pending = Version.Parse(Regex.Match(csproj, @"<Version>([\d.]+)</Version>").Groups[1].Value);
        var released = Regex.Matches(changelog, @"^## \[(\d+\.\d+\.\d+)\](.*)$", RegexOptions.Multiline)
            .Where(m => !m.Groups[2].Value.Contains("not released") && !m.Groups[2].Value.Contains("merged into"))
            .Select(m => Version.Parse(m.Groups[1].Value))
            .Where(v => v >= new Version(0, 69, 0) && v != pending)   // 当前开发中的版本还没有回执
            .ToList();
        Assert.NotEmpty(released);
        var receiptVersions = zh.Select(r => r.Version).ToList();
        foreach (var v in released) Assert.Contains(receiptVersions, x => x == v);
    }

    [Fact]
    public void Roadmap_FactBaseline_IsNotStale()
    {
        // v0.82.0：事实基线曾长期停在旧体积/旧键数/旧来源。只检查「事实基线」节，避免误伤历史行。
        foreach (var file in new[] { "ROADMAP-v0.33-plus.md", "ROADMAP-v0.33-plus.en.md" })
        {
            var text = Read("docs", file);
            var start = text.IndexOf("## 事实基线", StringComparison.Ordinal);
            if (start < 0) start = text.IndexOf("## Fact baseline", StringComparison.Ordinal);
            Assert.True(start >= 0, file + ": 找不到事实基线节");
            var next = text.IndexOf("\n## ", start + 5, StringComparison.Ordinal);
            var section = next < 0 ? text[start..] : text[start..next];
            Assert.DoesNotContain("~0.7 MB", section);
            Assert.DoesNotContain("62 MB", section);
            Assert.DoesNotContain("987 键", section);
            Assert.DoesNotContain("987 keys", section);
            Assert.DoesNotContain("Localization/WpfStrings.cs", section);
        }
    }

    [Fact]
    public void PlanDocs_HaveStatusLine()
    {
        // v0.82.0：PLAN 状态行靠人记（v0.79–v0.81 都有，但没有守卫）。只要求 v0.71 起的计划。
        var dir = Path.Combine(RepoRoot(), "docs");
        int checkedCount = 0;
        foreach (var file in Directory.GetFiles(dir, "PLAN-v*.md"))
        {
            var m = Regex.Match(Path.GetFileName(file), @"^PLAN-v(\d+)\.(\d+)");
            if (!m.Success) continue;
            if (int.Parse(m.Groups[1].Value) == 0 && int.Parse(m.Groups[2].Value) < 71) continue;
            var head = string.Join("\n", File.ReadLines(file).Take(5));
            Assert.Contains("状态", head);
            checkedCount++;
        }
        Assert.True(checkedCount >= 10, "expected at least 10 recent PLAN docs");
    }

    [Fact]
    public void Readme_LinuxAssetRow_IsCurrent()
    {
        // v0.82.0：Linux 下载行曾停在「v0.79 preview / 仅 CLI/JSON」，而 v0.81 已有 web 看板。
        var readme = Read("README.md");
        var readmeZh = Read("docs", "README-zh.md");
        Assert.DoesNotContain("v0.79 preview", readme);
        Assert.DoesNotContain("v0.79 预览", readmeZh);
        Assert.Contains("linux-x64", readme);
        Assert.Contains("linux-x64", readmeZh);
        Assert.Contains("mempilot web", readme);
        Assert.Contains("mempilot web", readmeZh);
    }

    // ---------- v0.85.0（R-07）：从源码推导，而不是钉死字面 ----------

    [Fact]
    public void I18nKeyCounts_InDocs_MatchResourceFiles()
    {
        // 键数曾 987 → 1022 → 1070 一路漂移：旧守卫只钉了一个历史字面。
        var en = Read("src", "MemPilot.App", "Resources", "Strings.en.xaml");
        var zh = Read("src", "MemPilot.App", "Resources", "Strings.zh-CN.xaml");
        int Count(string xaml) => Regex.Matches(xaml, "x:Key=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).Count();
        var enCount = Count(en);
        Assert.Equal(enCount, Count(zh));

        var i18n = Read("docs", "I18N.md");
        var m = Regex.Match(i18n, @"\|\s*英文 `en`\s*\|\s*(\d+)\s*\|");
        Assert.True(m.Success, "I18N.md 找不到英文键数行");
        Assert.Equal(enCount, int.Parse(m.Groups[1].Value));

        foreach (var (doc, pattern) in new[]
        {
            (Read("docs", "ROADMAP-v0.33-plus.md"), @"en/zh 各 (\d+) 键"),
            (Read("docs", "ROADMAP-v0.33-plus.en.md"), @"en/zh (\d+) keys each"),
        })
        {
            var mm = Regex.Match(doc, pattern);
            Assert.True(mm.Success, "ROADMAP 找不到多语言键数声明");
            Assert.Equal(enCount, int.Parse(mm.Groups[1].Value));
        }
    }

    [Fact]
    public void Architecture_VisiblePageCount_MatchesTabsAndHiddenSet()
    {
        // 页数曾写死 9，而实际是 15 个 Tab、默认隐藏 3 个 = 12 可见。
        var xaml = Read("src", "MemPilot.App", "MainWindow.xaml");
        var tabs = xaml.Split("<TabItem").Length - 1;
        var tabsCs = Read("src", "MemPilot.App", "MainWindow.Tabs.cs");
        var hidden = Regex.Match(tabsCs, @"hiddenTags\s*=\s*new HashSet<string>\s*\{([^}]*)\}");
        Assert.True(hidden.Success, "找不到 hiddenTags 集合");
        var hiddenCount = Regex.Matches(hidden.Groups[1].Value, "\"").Count / 2;

        var arch = Read("docs", "ARCHITECTURE.md");
        var m = Regex.Match(arch, @"(\d+) visible pages");
        Assert.True(m.Success, "ARCHITECTURE 找不到可见页数");
        Assert.Equal(tabs - hiddenCount, int.Parse(m.Groups[1].Value));
    }

    [Fact]
    public void PlanStatus_IsNotInProgress_ForVersionsWithChangelog()
    {
        // PLAN-v0.82 曾停在「实施中」。
        var changelog = Read("CHANGELOG.md");
        var dir = Path.Combine(RepoRoot(), "docs");
        int checkedCount = 0;
        foreach (var file in Directory.GetFiles(dir, "PLAN-v*.md"))
        {
            var m = Regex.Match(Path.GetFileName(file), @"^PLAN-v(\d+)\.(\d+)");
            if (!m.Success) continue;
            var version = $"{m.Groups[1].Value}.{m.Groups[2].Value}";
            if (!Regex.IsMatch(changelog, @"## \[" + Regex.Escape(version) + @"\.\d+\]")) continue;
            var head = string.Join("\n", File.ReadLines(file).Take(6));
            Assert.DoesNotContain("🚧", head);
            checkedCount++;
        }
        Assert.True(checkedCount >= 5, "expected several released PLAN docs");
    }

    [Fact]
    public void ReadmeBilingual_CurrentReleaseSummaryIsSymmetric()
    {
        // 中文 README 有「当前版本」摘要而英文没有（v0.85.0 修）。
        // v0.87.0：找不到摘要时不再静默 return（那是假绿）；强约束两边都必须声明当前版本。
        // v0.88.1：允许补丁版本 vX.Y.Z（0.88.1 起有补丁发布）。
        var zh = Read("docs", "README-zh.md");
        var en = Read("README.md");
        var m = Regex.Match(zh, @"当前版本 \*\*v(\d+\.\d+(?:\.\d+)?)\*\*");
        Assert.True(m.Success, "docs/README-zh.md 找不到「当前版本 **vX.Y[.Z]**」摘要");
        Assert.Contains("v" + m.Groups[1].Value, en);
    }

    // ---------- v0.87.0（R23-07）：声称值全部从源码/数据推导，缺一即红 ----------

    [Fact]
    public void Roadmap_VersionTable_ListsRecentTags()
    {
        // v0.87.0：v0.84–v0.86 曾漏掉版本规划行（ROADMAP 停在 v0.83）。从 manifests/ 最新三个
        // 目录（版本单一来源之一）推导，要求中英 ROADMAP 都覆盖最近三个已发布版本。
        var manifestRoot = Path.Combine(RepoRoot(), "manifests", "s", "ShuiQiongChuYunQiShi", "MemPilot");
        Assert.True(Directory.Exists(manifestRoot), "找不到 winget manifest 根目录");
        var recent = Directory.GetDirectories(manifestRoot)
            .Select(d => Path.GetFileName(d))
            .Where(v => Version.TryParse(v, out _))
            .Select(v => Version.Parse(v))
            .OrderByDescending(v => v)
            .Take(3)
            .Select(v => v.ToString(3))
            .ToList();
        Assert.Equal(3, recent.Count);
        foreach (var file in new[] { "ROADMAP-v0.33-plus.md", "ROADMAP-v0.33-plus.en.md" })
        {
            var text = Read("docs", file);
            foreach (var v in recent)
                Assert.Contains($"v{v}", text);
        }
    }

    [Fact]
    public void I18n_Percentages_InDocs_MatchPartialLanguages()
    {
        // v0.87.0：44/1082 曾被写死 5.3%（应为 4.1%）。按 XAML 键数计算百分比。
        var en = Read("src", "MemPilot.App", "Resources", "Strings.en.xaml");
        var ja = Read("src", "MemPilot.App", "Resources", "Strings.ja.xaml");
        int Count(string xaml) => Regex.Matches(xaml, "x:Key=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).Count();
        var enCount = Count(en);
        var jaCount = Count(ja);
        var pct = Math.Round(jaCount * 100.0 / enCount, 1).ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
        var i18n = Read("docs", "I18N.md");
        var m = Regex.Match(i18n, @"\|\s*日本語 `ja`\s*\|\s*(\d+)\s*\|\s*\*\*([\d.]+)%\*\*");
        Assert.True(m.Success, "I18N.md 找不到日本語行");
        Assert.Equal(jaCount, int.Parse(m.Groups[1].Value));
        Assert.Equal(pct, m.Groups[2].Value);
    }

    [Fact]
    public void Architecture_ProjectCount_MatchesCsprojDirectories()
    {
        // v0.87.0：ARCHITECTURE 曾写「two .NET 10 projects」，实际已有 App/Core/Node 三个；
        // v0.106.0 新增共享库 MemPilot.Contracts → 四个。
        var count = Directory.GetFiles(Path.Combine(RepoRoot(), "src"), "MemPilot.*.csproj", SearchOption.AllDirectories)
            .Count(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        var arch = Read("docs", "ARCHITECTURE.md");
        Assert.Contains($"four .NET 10 projects", arch);
        Assert.Equal(4, count);
    }
}
