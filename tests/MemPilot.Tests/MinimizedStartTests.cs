using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 启动最小化参数守卫（v0.69.1）。
///
/// 真机缺陷（2026-12-19）：安装器开机自启写 `"MemPilot.exe" --minimized`，
/// 但 App 从未解析该参数；开机自启实际会弹出主窗口（只认默认关闭的 StartMinimizedToTray 配置）。
/// 守卫：`--minimized` 参数可识别，且参数与配置任一为真都应最小化。
/// </summary>
public class MinimizedStartTests
{
    [Theory]
    [InlineData("--minimized", true)]
    [InlineData("--MINIMIZED", true)]
    [InlineData("--metrics", false)]
    [InlineData("--version", false)]
    [InlineData("preflight", false)]
    public void HasStartMinimizedFlag_RecognizesOnlyTheFlag(string arg, bool expected)
    {
        Assert.Equal(expected, global::MemPilot.App.App.HasStartMinimizedFlag(new[] { arg }));
    }

    [Fact]
    public void HasStartMinimizedFlag_EmptyOrNull_IsFalse()
    {
        Assert.False(global::MemPilot.App.App.HasStartMinimizedFlag(Array.Empty<string>()));
        Assert.True(global::MemPilot.App.App.HasStartMinimizedFlag(new[] { "--minimized", "--metrics" }));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    public void ShouldStartMinimized_ArgOrConfig(bool argFlag, bool configFlag, bool expected)
    {
        Assert.Equal(expected, global::MemPilot.App.App.ShouldStartMinimized(argFlag, configFlag));
    }
}
