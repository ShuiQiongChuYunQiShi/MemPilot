using System.Windows.Media;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.88.0（R23-13）：页面状态收敛（1 点趋势不消失、节点页不双刷新）。</summary>
public class PageStateTests
{
    [Fact]
    public void OverviewSpark_OnePoint_IsHorizontalLine_ZeroPoint_IsEmpty()
    {
        var t = new DateTime(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);
        var one = MainViewModel.BuildOverviewSparkPointsForTests(new[] { new ProjectOverviewPoint(t, 1000, 1, 0) });
        Assert.Equal(2, one.Count);
        Assert.Equal(one[0].Y, one[1].Y, 3);
        Assert.True(one.IsFrozen);

        var zero = MainViewModel.BuildOverviewSparkPointsForTests(Array.Empty<ProjectOverviewPoint>());
        Assert.Empty(zero);
    }

    [Fact]
    public void Tabs_DoesNotRefreshNodePageTwiceOnSelection()
    {
        // v0.88.0（R23-13）：旧实现在 SelectionChanged 里对 tag=="node" 调了两次 RefreshNodePageAsync
        // （行 99 与行 123），一次切页 8+8 个 API 请求。现在只保留一处。
        var tabs = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "MainWindow.Tabs.cs"));
        var calls = System.Text.RegularExpressions.Regex.Matches(tabs, @"RefreshNodePageAsync\(").Count;
        Assert.Equal(1, calls);
    }
}
