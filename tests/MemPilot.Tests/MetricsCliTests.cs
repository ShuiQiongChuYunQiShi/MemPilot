using MemPilot.App.Cli;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// `--metrics --json` 接口的契约测试（v0.31.0）。
///
/// 只测**低成本、稳定**的部分：参数解析与序列化形状。
/// 不测 `Collect()` 的具体数值——那依赖机器状态与权限，必然 flaky。
///
/// 这个接口是给码头（wharf）用的外部契约，字段名不能随意改；
/// 所以这里把 schema 的关键字段逐个钉住。
/// </summary>
public class MetricsCliTests
{
    // ---------------- 参数解析 ----------------

    [Fact]
    public void Parse_MinimalArgs_UsesDefaults()
    {
        var o = Metrics.Options.Parse(new[] { "--metrics", "--json" }, out var err);
        Assert.Null(err);
        Assert.NotNull(o);
        Assert.Equal(20, o!.TopN);      // 默认 20
        Assert.False(o.Pretty);
    }

    [Fact]
    public void Parse_Pretty_And_Top()
    {
        var o = Metrics.Options.Parse(new[] { "--metrics", "--json", "--pretty", "--top", "5" }, out var err);
        Assert.Null(err);
        Assert.True(o!.Pretty);
        Assert.Equal(5, o.TopN);
    }

    [Theory]
    [InlineData("0")]      // 全部
    [InlineData("500")]    // 上限
    public void Parse_TopBoundaries_Accepted(string value)
    {
        var o = Metrics.Options.Parse(new[] { "--metrics", "--json", "--top", value }, out var err);
        Assert.Null(err);
        Assert.Equal(int.Parse(value), o!.TopN);
    }

    [Theory]
    [InlineData("-1")]     // 负数
    [InlineData("501")]    // 超上限
    [InlineData("abc")]    // 非数字
    public void Parse_TopInvalid_Rejected(string value)
    {
        var o = Metrics.Options.Parse(new[] { "--metrics", "--json", "--top", value }, out var err);
        Assert.Null(o);
        Assert.NotNull(err);
    }

    [Fact]
    public void Parse_UnknownOption_Rejected()
    {
        var o = Metrics.Options.Parse(new[] { "--metrics", "--json", "--bogus" }, out var err);
        Assert.Null(o);
        Assert.Contains("unknown option", err);
    }

    [Fact]
    public void Parse_TopWithoutValue_Rejected()
    {
        var o = Metrics.Options.Parse(new[] { "--metrics", "--top" }, out var err);
        Assert.Null(o);
        Assert.Contains("--top", err);
    }

    [Fact]
    public void Parse_SlashMetrics_AlsoAccepted()
    {
        var o = Metrics.Options.Parse(new[] { "/metrics", "--json" }, out var err);
        Assert.Null(err);
        Assert.NotNull(o);
    }

    // ---------------- 序列化形状（对外契约） ----------------

    private static Metrics.Snapshot Sample() => new()
    {
        SchemaVersion = Metrics.SchemaVersion,
        Ts = "2026-12-03T02:30:00.0000000Z",
        Version = "0.31.0",
        Memory = new Metrics.MemoryDto
        {
            TotalBytes = 34_028_793_856,
            AvailableBytes = 5_253_791_744,
            CommitBytes = 38_017_716_224,
            CommitLimitBytes = 67_314_790_400,
            AvailableGb = 4.89,
            CommitFreePct = 43.5,
        },
        Gpu = new Metrics.GpuDto
        {
            Available = true,
            UsedBytes = 2_250_489_856,
            TotalBytes = 17_103_323_136,
            FreeBytes = 14_852_833_280,
            Source = "pdh-adapter",
            Processes =
            {
                new Metrics.GpuProcessDto
                {
                    Pid = 2160, Name = "dwm", DedicatedBytes = 454_406_144,
                    SharedBytes = 16_187_392, Percent = 2.7,
                },
            },
        },
        Processes =
        {
            new Metrics.ProcessDto
            {
                Pid = 9836, Name = "ZCode", Path = @"C:\Program Files\ZCode\ZCode.exe",
                RssMb = 928.9, PrivateRssMb = 823.0,
                Category = "ThirdPartyApp", Workload = "Unknown",
                IsProtected = false, AccessDenied = false,
            },
        },
        Truncated = new Metrics.TruncatedDto { Processes = true, GpuProcesses = false },
    };

    [Fact]
    public void Serialize_ContainsContractFields()
    {
        var json = Metrics.Serialize(Sample(), pretty: false);
        foreach (var key in new[]
                 {
                     "\"schemaVersion\":1", "\"ts\":", "\"version\":",
                     "\"memory\":", "\"totalBytes\":", "\"availableGb\":", "\"commitFreePct\":",
                     "\"gpu\":", "\"available\":", "\"usedBytes\":", "\"source\":",
                     "\"processes\":", "\"rssMb\":", "\"privateRssMb\":",
                     "\"category\":", "\"workload\":", "\"isProtected\":", "\"accessDenied\":",
                     "\"truncated\":",
                 })
            Assert.Contains(key, json);
    }

    [Fact]
    public void Serialize_IsCamelCase()
    {
        var json = Metrics.Serialize(Sample(), pretty: false);
        Assert.DoesNotContain("\"SchemaVersion\"", json);
        Assert.DoesNotContain("\"AvailableBytes\"", json);
        Assert.Contains("\"availableBytes\"", json);
    }

    [Fact]
    public void Serialize_GpuUnavailable_EmitsNullNotZero()
    {
        // 契约核心：读不到就写 null，绝不写 0 冒充。
        // 写 0 会让下游把"读不到显存"当成"显存全空"。
        var s = Sample();
        s.Gpu = new Metrics.GpuDto
        {
            Available = false, UsedBytes = null, TotalBytes = null, FreeBytes = null, Source = "none",
        };
        var json = Metrics.Serialize(s, pretty: false);
        Assert.Contains("\"usedBytes\":null", json);
        Assert.Contains("\"totalBytes\":null", json);
        Assert.Contains("\"freeBytes\":null", json);
        Assert.Contains("\"available\":false", json);
    }

    [Fact]
    public void Serialize_PrettyIsIndented()
    {
        var compact = Metrics.Serialize(Sample(), pretty: false);
        var pretty = Metrics.Serialize(Sample(), pretty: true);
        Assert.DoesNotContain("\n", compact);
        Assert.Contains("\n", pretty);
        Assert.True(pretty.Length > compact.Length);
    }

    [Fact]
    public void Serialize_CategoryIsEnumName_NotNumber()
    {
        var json = Metrics.Serialize(Sample(), pretty: false);
        Assert.Contains("\"category\":\"ThirdPartyApp\"", json);
        Assert.DoesNotContain("\"category\":4", json);
    }

    [Fact]
    public void SchemaVersion_IsOne_IndependentOfAppVersion()
    {
        // schema 版本与应用版本演进节奏不同，不能复用
        Assert.Equal(1, Metrics.SchemaVersion);
    }

    [Fact]
    public void Serialize_ChinesePath_IsReadable()
    {
        // 本地管道不经 HTML：中文应原样输出，否则全是 \uXXXX
        var s = Sample();
        s.Processes[0].Path = @"D:\工作\示例.exe";
        var json = Metrics.Serialize(s, pretty: false);
        Assert.Contains("工作", json);
        Assert.DoesNotContain("\\u5de5", json);
    }
}
