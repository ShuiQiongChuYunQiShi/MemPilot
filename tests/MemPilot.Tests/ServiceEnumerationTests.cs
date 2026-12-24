using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.90.0：服务只读盘点的系统枚举回归 + 启动项内置任务过滤。
/// 背景：ServiceService 之前把 0xFFFFFFFF 当 SERVICE_TYPE/STATE 传给 EnumServicesStatusEx
/// （非法值 → ERROR_INVALID_PARAMETER=87，needed 恒 0 → 服务枚举永远为空，分类 svcByPid 也一直为空）。
/// </summary>
public class ServiceEnumerationTests
{
    [Fact]
    public void EnumerateServices_ReturnsServices_RegressionForValidScmFlags()
    {
        Assert.Equal(0x3Fu, ServiceService.ServiceTypeAll);
        Assert.Equal(0x03u, ServiceService.ServiceStateAll);

        var list = new ServiceService().EnumerateServices();

        Assert.True(list.Count > 0, "服务枚举为空：SCM 标志可能又传了非法值（0xFFFFFFFF → ERROR_INVALID_PARAMETER）");
        Assert.Contains(list, s => s.Name.Length > 0 && s.DisplayName.Length > 0);
        Assert.Contains(list, s => s.StartType is 2 or 3 or 4);   // 至少有一部分服务读到了 SCM 启动类型
        Assert.Contains(list, s => !s.IsDriver);
        // 驱动条目应被标记
        Assert.Contains(list, s => s.IsDriver);
    }

    [Fact]
    public void StartupEnumeration_SkipsBuiltinWindowsTasks_KeepsThirdPartyTasks()
    {
        var tasks = new List<ScheduledTaskInfo>
        {
            new() { Name = @"\Microsoft\Windows\Maintenance\WinSAT", Path = @"C:\Windows\System32\WinSAT.exe", Status = "就绪" },
            new() { Name = @"\AliProctectUpdate", Path = @"C:\Program Files\Ali\updater.exe", Status = "就绪" },
        };
        var entries = new StartupService().EnumerateDetailed(null, tasks, null);

        Assert.DoesNotContain(entries, e => e.Id == @"task|\microsoft\windows\maintenance\winsat");
        var thirdParty = Assert.Single(entries, e => e.Id == @"task|\aliproctectupdate");
        Assert.Equal(StartupSource.ScheduledTask, thirdParty.Source);
        Assert.False(thirdParty.CanDisable);
        Assert.True(StartupImpact.IsReadOnly(thirdParty));
        Assert.Equal(StartupImpactLevel.ReadOnlyTask, StartupImpact.LevelOf(thirdParty));
    }
}
