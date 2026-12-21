using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.74.0 项目超预算静默时段：HH:mm 解析、同日/跨午夜区间、边界（左闭右开）、
/// 非法或起点等于终点不静默（fail-open）。
/// </summary>
public class ProjectQuietHoursTests
{
    private static DateTime At(int hour, int minute, int second = 0)
        => new(2026, 12, 21, hour, minute, second, DateTimeKind.Local);

    [Theory]
    [InlineData("22:00", 22, 0)]
    [InlineData("8:00", 8, 0)]
    [InlineData("08:05", 8, 5)]
    [InlineData("00:00", 0, 0)]
    [InlineData("23:59", 23, 59)]
    public void TryParse_Valid(string text, int h, int m)
    {
        Assert.True(ProjectQuietHours.TryParse(text, out var t));
        Assert.Equal(new TimeSpan(h, m, 0), t);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("24:00")]
    [InlineData("12:60")]
    [InlineData("22:0")]
    [InlineData("abc")]
    [InlineData("22:00:00")]
    public void TryParse_Invalid(string text)
    {
        Assert.False(ProjectQuietHours.TryParse(text, out _));
    }

    [Fact]
    public void Normalize_PadsHour()
    {
        Assert.Equal("08:05", ProjectQuietHours.Normalize("8:05"));
        Assert.Equal("22:00", ProjectQuietHours.Normalize(" 22:00 "));
        Assert.Null(ProjectQuietHours.Normalize("bad"));
    }

    [Fact]
    public void IsQuiet_OvernightWindow_IsLeftClosedRightOpen()
    {
        // 22:00–08:00 跨午夜
        Assert.False(ProjectQuietHours.IsQuiet(At(21, 59, 59), "22:00", "08:00"));
        Assert.True(ProjectQuietHours.IsQuiet(At(22, 0, 0), "22:00", "08:00"));
        Assert.True(ProjectQuietHours.IsQuiet(At(23, 30), "22:00", "08:00"));
        Assert.True(ProjectQuietHours.IsQuiet(At(0, 0), "22:00", "08:00"));
        Assert.True(ProjectQuietHours.IsQuiet(At(7, 59, 59), "22:00", "08:00"));
        Assert.False(ProjectQuietHours.IsQuiet(At(8, 0, 0), "22:00", "08:00"));
        Assert.False(ProjectQuietHours.IsQuiet(At(12, 0), "22:00", "08:00"));
    }

    [Fact]
    public void IsQuiet_SameDayWindow_IsLeftClosedRightOpen()
    {
        Assert.False(ProjectQuietHours.IsQuiet(At(8, 59, 59), "09:00", "17:00"));
        Assert.True(ProjectQuietHours.IsQuiet(At(9, 0, 0), "09:00", "17:00"));
        Assert.True(ProjectQuietHours.IsQuiet(At(12, 0), "09:00", "17:00"));
        Assert.True(ProjectQuietHours.IsQuiet(At(16, 59, 59), "09:00", "17:00"));
        Assert.False(ProjectQuietHours.IsQuiet(At(17, 0, 0), "09:00", "17:00"));
    }

    [Fact]
    public void IsQuiet_InvalidOrEqualEndpoints_IsFalse()
    {
        Assert.False(ProjectQuietHours.IsQuiet(At(22, 0), "22:00", "22:00"));   // 起止相同 = 禁用
        Assert.False(ProjectQuietHours.IsQuiet(At(22, 0), "bad", "08:00"));
        Assert.False(ProjectQuietHours.IsQuiet(At(22, 0), "22:00", ""));
        Assert.False(ProjectQuietHours.IsQuiet(At(22, 0), null, null));
    }
}
