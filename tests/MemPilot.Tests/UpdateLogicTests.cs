using MemPilot.Helpers;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 自动更新的两条安全边界（v0.33.0）。这些断言是"绝不把旧版装下去"和
/// "绝不装校验不过的包"的唯一证明——它们不碰网络，所以必须穷举。
/// </summary>
public class UpdateLogicTests
{
    // ---- 版本比较 ----

    [Theory]
    [InlineData("0.32.0", "0.33.0", true)]       // 新版 → 升级
    [InlineData("0.33.0", "0.32.0", false)]      // 旧版 → 拒绝（降级防护）
    [InlineData("0.33.0", "0.33.0", false)]      // 同版本不算升级
    [InlineData("0.32.0", "v0.33.0", true)]      // 前导 v 忽略
    [InlineData("0.33", "0.33.0", false)]        // 段数不同按缺位补齐
    [InlineData("0.33.9", "0.34.0", true)]
    [InlineData("0.99.99", "1.0.0", true)]
    [InlineData("0.33.0", "0.33.0.1", true)]     // 第四段
    public void ShouldUpgrade_OnlyAcceptsStrictlyNewer(string current, string candidate, bool expected)
    {
        Assert.Equal(expected, VersionCompare.ShouldUpgrade(current, candidate));
    }

    [Theory]
    [InlineData("0.33.0", "nightly-20261204")]  // 非数字段
    [InlineData("0.33.0", "0.34.0-beta")]
    [InlineData("0.33.0", "")]
    [InlineData("0.33.0", null)]
    [InlineData("abc", "0.34.0")]
    [InlineData(null, "0.34.0")]
    [InlineData("0.35.0", "0.34")]              // 两段合法但不比 0.35.0 新
    public void ShouldUpgrade_RejectsUnparseable_InsteadOfGuessing(string? current, string? candidate)
    {
        Assert.False(VersionCompare.ShouldUpgrade(current, candidate));
    }

    [Fact]
    public void Compare_ReturnsNull_WhenEitherSideUnparseable()
    {
        Assert.Null(VersionCompare.Compare("0.33.0", "garbage"));
        Assert.Null(VersionCompare.Compare("garbage", "0.33.0"));
        Assert.Null(VersionCompare.Compare(null, null));
    }

    [Fact]
    public void Compare_IsSymmetric()
    {
        // 比较必须是反对称的，否则排序/判断会随调用顺序漂移
        var pairs = new[] { ("0.33.0", "0.32.0"), ("0.9.0", "0.10.0"), ("1.2.3", "1.2.3") };
        foreach (var (a, b) in pairs)
        {
            var ab = VersionCompare.Compare(a, b)!.Value;
            var ba = VersionCompare.Compare(b, a)!.Value;
            Assert.Equal(Math.Sign(ab), -Math.Sign(ba));
        }
    }

    [Fact]
    public void VersionParsing_DoesNotUseStringComparison()
    {
        // "0.9.0" < "0.10.0" 只有按数字段比较才成立；字符串比较会得出相反结论。
        Assert.True(VersionCompare.ShouldUpgrade("0.9.0", "0.10.0"));
        Assert.False(VersionCompare.ShouldUpgrade("0.10.0", "0.9.0"));
    }

    // ---- SHA256SUMS 解析 ----

    private const string SampleSums = """
        9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08  MemPilot-0.33.0-win-x64.exe
        B94D27B9934D3E08A52E52D7DA7DABFAC484EFE37A5380EE9088F7ACE2EFCDE9 *MemPilot-0.33.0-portable.zip
        not-a-checksum-line
        """;

    [Fact]
    public void Parse_ReadsBothSpaceAndBsdStarStyle()
    {
        var sums = ChecksumFile.Parse(SampleSums);

        Assert.Equal(2, sums.Count);
        Assert.Equal("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08",
            ChecksumFile.FindFor(sums, "MemPilot-0.33.0-win-x64.exe"));
        // 大写 hex 统一转小写，'*' 前缀被剥掉
        Assert.Equal("b94d27b9934d3e08a52e52d7da7dabfac484efe37a5380ee9088f7ace2efcde9",
            ChecksumFile.FindFor(sums, "MemPilot-0.33.0-portable.zip"));
    }

    [Fact]
    public void Parse_IgnoresMalformedLines()
    {
        var sums = ChecksumFile.Parse("not-a-checksum-line\n\n   \n");
        Assert.Empty(sums);
    }

    [Fact]
    public void Parse_HandlesNullAndEmpty()
    {
        Assert.Empty(ChecksumFile.Parse(null));
        Assert.Empty(ChecksumFile.Parse(""));
        Assert.Empty(ChecksumFile.Parse("   \r\n  "));
    }

    [Fact]
    public void FindFor_MatchesOnFileNameIgnoringPath()
    {
        var sums = ChecksumFile.Parse(SampleSums);
        // 下载到临时目录后路径会变，比对必须只看文件名
        var found = ChecksumFile.FindFor(sums, @"C:\Users\x\AppData\Local\Temp\MemPilot-0.33.0-win-x64.exe");
        Assert.NotNull(found);
    }

    [Fact]
    public void FindFor_ReturnsNull_WhenAssetNotListed()
    {
        var sums = ChecksumFile.Parse(SampleSums);
        Assert.Null(ChecksumFile.FindFor(sums, "MemPilot-0.99.0-win-x64.exe"));
    }

    [Fact]
    public void Matches_IsCaseInsensitive_AndRejectsMismatch()
    {
        var expected = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
        Assert.True(ChecksumFile.Matches(expected, expected.ToUpperInvariant()));
        Assert.True(ChecksumFile.Matches("  " + expected + "  ", expected));
        Assert.False(ChecksumFile.Matches("deadbeef", expected));
        Assert.False(ChecksumFile.Matches("", expected));
        Assert.False(ChecksumFile.Matches(expected, null));
    }

    [Fact]
    public void MissingManifestEntry_MeansRefuseToInstall()
    {
        // 端到端语义：清单里查不到该资产 → FindFor 返回 null → Matches 返回 false。
        // 更新器必须把 false 当成"拒绝替换"，不能当成"没有清单就跳过校验"。
        var sums = ChecksumFile.Parse(SampleSums);
        var expected = ChecksumFile.FindFor(sums, "MemPilot-0.34.0-win-x64.exe");
        Assert.Null(expected);
        Assert.False(ChecksumFile.Matches("whatever", expected));
    }
}
