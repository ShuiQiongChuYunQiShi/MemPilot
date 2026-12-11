using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 审计报告生成器（v0.34.0）。重点锁住三件容易退化的事：
/// 1. 归一键**只用于分组**，展示必须是真实文本（数值不能被替换成 #）
/// 2. 原始时间线不隐藏任何条目
/// 3. 空数据不崩、不产出误导性内容
/// </summary>
public class AuditReportTests
{
    private static DecisionEntry Entry(
        string kind, string target, string decision, string reason, string? code = null,
        DateTime? at = null) => new()
    {
        Kind = kind,
        Target = target,
        Decision = decision,
        Reason = reason,
        Code = code,
        TimestampUtc = at ?? new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc),
    };

    // ---- 端到端：真实热文件格式 ----

    [Fact]
    public void AuditExport_ReadsSingleLineJsonArray_FromHotFile()
    {
        // v0.56.0：热文件是**单行 JSON 数组**（JsonFileStore.Compact）；
        // 旧读取器只认逐行对象，数组行反序列化失败后被静默跳过 → 实际导出 0 条。
        var dir = Path.Combine(TestTmp.Dir, "mt-tests-audit-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var entries = new[] { Entry("K1", "alpha", "执行", "r1"), Entry("K2", "beta", "跳过", "r2") };
            File.WriteAllText(Path.Combine(dir, "decisions.json"),
                System.Text.Json.JsonSerializer.Serialize(entries));   // 单行数组
            var outPath = Path.Combine(dir, "out.json");

            int rc = MemPilot.App.Cli.AuditExport.Run(
                new[] { "--data-dir", dir, "--format", "json", "--out", outPath });

            Assert.Equal(0, rc);
            var text = File.ReadAllText(outPath);
            Assert.Contains("alpha", text);
            Assert.Contains("beta", text);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ---- 归一化（分组键）----

    [Fact]
    public void NormalizeReason_UsesCode_WhenPresent()
    {
        var e = Entry("JunkAdvice", "a.exe", "跳过", "任意中文理由", code: "junk_advice.suggested");
        Assert.Equal("junk_advice.suggested", AuditReport.NormalizeReason(e));
    }

    [Fact]
    public void NormalizeReason_StripsNumbers_WhenCodeMissing()
    {
        // 旧记录没有 Code，Reason 里嵌着每次不同的数值。
        // 不剥离的话同一条规则会被拆成十几行，报告失去意义。
        var a = Entry("JunkAdvice", "x.exe", "建议", "预计释放 86 MB");
        var b = Entry("JunkAdvice", "x.exe", "建议", "预计释放 87 MB");

        Assert.Equal(AuditReport.NormalizeReason(a), AuditReport.NormalizeReason(b));
        Assert.DoesNotContain("86", AuditReport.NormalizeReason(a));
    }

    [Fact]
    public void NormalizeReason_HandlesEmptyReason()
    {
        var e = Entry("X", "y", "z", "   ");
        Assert.Equal("(未记录原因)", AuditReport.NormalizeReason(e));
    }

    // ---- 聚合 ----

    [Fact]
    public void GroupByReason_MergesSameRule_AcrossDifferentNumbers()
    {
        var entries = new[]
        {
            Entry("JunkAdvice", "a.exe", "建议", "预计释放 86 MB"),
            Entry("JunkAdvice", "a.exe", "建议", "预计释放 87 MB"),
            Entry("JunkAdvice", "a.exe", "建议", "预计释放 120 MB"),
        };

        var buckets = AuditReport.GroupByReason(entries);

        Assert.Single(buckets);                    // 三条同规则 → 一个桶
        Assert.Equal(3, buckets[0].Count);
    }

    [Fact]
    public void GroupByReason_OrdersByCountDescending()
    {
        var entries = new[]
        {
            Entry("A", "-", "跳过", "rare", code: "rare"),
            Entry("B", "-", "跳过", "common", code: "common"),
            Entry("B", "-", "跳过", "common", code: "common"),
            Entry("B", "-", "跳过", "common", code: "common"),
        };

        var buckets = AuditReport.GroupByReason(entries);

        Assert.Equal("common", buckets[0].Reason);
        Assert.Equal(3, buckets[0].Count);
        Assert.Equal("rare", buckets[1].Reason);
    }

    [Fact]
    public void GroupByReason_CapsSampleTargetsAtFive()
    {
        var entries = Enumerable.Range(0, 10)
            .Select(i => Entry("A", $"proc{i}.exe", "跳过", "r", code: "r"))
            .ToList();

        var bucket = Assert.Single(AuditReport.GroupByReason(entries));
        Assert.Equal(5, bucket.SampleTargets.Count);
    }

    [Fact]
    public void GroupByTarget_ExcludesDashPlaceholder()
    {
        var entries = new[]
        {
            Entry("A", "-", "切换", "r", code: "r"),
            Entry("A", "real.exe", "跳过", "r", code: "r"),
        };

        var top = AuditReport.GroupByTarget(entries);

        Assert.Single(top);
        Assert.Equal("real.exe", top[0].Target);
    }

    // ---- 报告内容 ----

    [Fact]
    public void ToMarkdown_ShowsRealText_NotNormalizedPlaceholder()
    {
        // 回归守卫：曾把归一键当展示文本，报告里出现「预计释放 # MB」
        var entries = new[] { Entry("JunkAdvice", "a.exe", "建议", "预计释放 86 MB") };

        var md = AuditReport.ToMarkdown(entries);

        Assert.Contains("预计释放 86 MB", md);
        Assert.DoesNotContain("预计释放 # MB", md);
    }

    [Fact]
    public void ToMarkdown_IncludesEveryEntryInTimeline()
    {
        // 聚合是摘要，原始时间线不能被过滤——否则报告会遮盖事实
        var entries = Enumerable.Range(0, 25)
            .Select(i => Entry("A", $"p{i}.exe", "跳过", $"原因 {i}", code: "same"))
            .ToList();

        var md = AuditReport.ToMarkdown(entries);

        foreach (var e in entries)
            Assert.Contains(e.Reason, md);
    }

    [Fact]
    public void ToMarkdown_HandlesEmptyInput()
    {
        var md = AuditReport.ToMarkdown(Array.Empty<DecisionEntry>());

        Assert.Contains("决策条目：0 条", md);
        Assert.Contains("_无决策记录。_", md);
        Assert.Contains("_无进程级记录。_", md);
    }

    [Fact]
    public void ToMarkdown_EscapesPipesInReason()
    {
        // 原因里含竖线会破坏 Markdown 表格，导致整行错位
        var entries = new[] { Entry("A", "x.exe", "跳过", "原因|含竖线") };

        var md = AuditReport.ToMarkdown(entries);

        Assert.Contains("原因\\|含竖线", md);
    }

    [Fact]
    public void ToMarkdown_RendersAuditDelta()
    {
        var audits = new[]
        {
            new AuditEntry
            {
                TimestampUtc = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc),
                Action = "Trim", Target = "a.exe", Result = "OK",
                MemoryBeforeBytes = 100 * 1024 * 1024,
                MemoryAfterBytes = 50 * 1024 * 1024,
            },
        };

        var md = AuditReport.ToMarkdown(Array.Empty<DecisionEntry>(), audits);

        Assert.Contains("-50.0 MB", md);
        Assert.Contains("Trim", md);
    }

    [Fact]
    public void ToMarkdown_ShowsNoActionNote_WhenAuditEmpty()
    {
        var md = AuditReport.ToMarkdown(Array.Empty<DecisionEntry>());
        Assert.Contains("没有条目意味着这段时间内没有执行过清理", md);
    }

    [Fact]
    public void ToMarkdown_StatesNothingWasUploaded()
    {
        // 隐私声明必须在报告里，否则外部读者无法确认数据没外发
        var md = AuditReport.ToMarkdown(Array.Empty<DecisionEntry>());
        Assert.Contains("未上传任何内容到网络", md);
    }
}
