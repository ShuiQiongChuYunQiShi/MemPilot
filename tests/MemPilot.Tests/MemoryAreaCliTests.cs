using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 守卫（v0.33.0）：<see cref="MemoryArea"/> 与命令行开关必须一一对应。
///
/// 背景 bug：UI 提权重启时用 <c>"/" + enumName</c> 拼参数，而 <c>RunConsoleMode</c> 用
/// 手写 switch 解析。两张表一分叉，用户在 UI 勾了某个区域、点「需要管理员」确认后，
/// 该项就被静默丢掉（不报错、不提示，只是没清）。<c>CombinedMemory</c> 漏了十几个版本。
///
/// 这些断言用 <see cref="Enum.GetValues{TEnum}()"/> 遍历——不是写死列表，所以**新增枚举值
/// 却忘记加映射**会在这里红，而不是在生产里静默漏项。
/// </summary>
public class MemoryAreaCliTests
{
    [Fact]
    public void EveryMemoryArea_HasASwitchMapping()
    {
        var unmapped = Enum.GetValues<MemoryArea>()
            .Where(a => !MemoryAreaCli.All.Contains(a))
            .ToList();

        Assert.True(unmapped.Count == 0,
            "MemoryArea 有值没有登记到 MemoryAreaCli.All（提权后会静默漏项）："
            + string.Join(", ", unmapped));
    }

    [Fact]
    public void EveryMemoryArea_RoundTripsThroughItsSwitch()
    {
        // 往返：enum → 开关 → enum，必须回到同一个值。
        foreach (var area in Enum.GetValues<MemoryArea>())
        {
            var sw = MemoryAreaCli.ToSwitch(area);
            Assert.True(MemoryAreaCli.TryParse(sw, out var parsed), $"{area} 的开关 {sw} 无法被解析回来");
            Assert.Equal(area, parsed);
        }
    }

    [Fact]
    public void SwitchNames_AreLowercaseWithLeadingSlash()
    {
        // 提权重启拼的是原始参数串，格式必须稳定（历史约定：/standbylist 全小写）。
        foreach (var area in Enum.GetValues<MemoryArea>())
        {
            var sw = MemoryAreaCli.ToSwitch(area);
            Assert.StartsWith("/", sw);
            Assert.Equal(sw.ToLowerInvariant(), sw);
            Assert.DoesNotContain(" ", sw);
        }
    }

    [Fact]
    public void SwitchNames_AreUnique()
    {
        // 两个区域共用一个开关 = 用户勾一项却清两项（或清错项）。
        var switches = Enum.GetValues<MemoryArea>().Select(MemoryAreaCli.ToSwitch).ToList();
        Assert.Equal(switches.Count, switches.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Parse_IsCaseInsensitive_AndRejectsNonAreaSwitches()
    {
        Assert.True(MemoryAreaCli.TryParse("/StandbyList", out var parsed));
        Assert.Equal(MemoryArea.StandbyList, parsed);

        // /reset 等非区域开关必须返回 false，交给 RunConsoleMode 自己的分支
        Assert.False(MemoryAreaCli.TryParse("/reset", out _));
        Assert.False(MemoryAreaCli.TryParse("--metrics", out _));
        Assert.False(MemoryAreaCli.TryParse("", out _));
    }

    [Fact]
    public void RemovedCombinedPageListSwitch_NoLongerParses()
    {
        // v0.33.0 删除了 CombinedPageList（实现与 StandbyList 重复）。
        // 旧参数不能再被当成有效区域，否则老命令行脚本会以为清了两块。
        Assert.False(MemoryAreaCli.TryParse("/combinedpagelist", out _));
        Assert.DoesNotContain("CombinedPageList", Enum.GetNames<MemoryArea>());
    }

    [Fact]
    public void CombinedMemory_IsMapped_ToItsOwnSwitch()
    {
        // 这个值就是历史上被漏掉的那个——单独钉一条，防止回归。
        Assert.Equal("/combinedmemory", MemoryAreaCli.ToSwitch(MemoryArea.CombinedMemory));
        Assert.True(MemoryAreaCli.TryParse("/combinedmemory", out var parsed));
        Assert.Equal(MemoryArea.CombinedMemory, parsed);
    }
}
