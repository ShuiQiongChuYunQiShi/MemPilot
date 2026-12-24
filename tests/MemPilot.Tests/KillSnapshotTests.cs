using MemPilot.Models;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.88.1（真机安装版 L4 重放现场）：执行时刻重新枚举的进程未经分类（Category 默认 Unknown），
/// 直接用会被 DisposalGuard 以 Category 拒绝。WithClassification 用上一 tick 已分类快照补齐同身份记录。
/// </summary>
public class KillSnapshotTests
{
    private static readonly DateTime T = new(2026, 12, 24, 3, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int pid, DateTime start, ProcessCategory cat = ProcessCategory.Unknown) => new()
    {
        Pid = pid,
        Name = "mpdummy",
        ExecutablePath = @"C:\Users\Administrator\AppData\Local\Temp\dummy\mpdummy.exe",
        StartTime = start,
        Category = cat,
    };

    [Fact]
    public void WithClassification_CopiesCategoryAndProtection_ForSameIdentity()
    {
        var old = P(100, T, ProcessCategory.ThirdPartyApp);
        old.CategoryReason = "third_party_path";
        old.IsProtected = false;
        var fresh = P(100, T.AddMilliseconds(300), ProcessCategory.Unknown);
        fresh.CategoryReason = "";

        var merged = MainViewModel.WithClassification(fresh, new[] { old });

        Assert.Equal(ProcessCategory.ThirdPartyApp, merged.Category);
        Assert.Equal("third_party_path", merged.CategoryReason);
        Assert.Equal(fresh.StartTime, merged.StartTime);   // 身份时间保留 fresh 的
    }

    [Fact]
    public void WithClassification_NoMatchingIdentity_LeavesUnknown()
    {
        var old = P(100, T, ProcessCategory.ThirdPartyApp);
        var fresh = P(100, T.AddSeconds(10), ProcessCategory.Unknown);   // 同 PID 不同启动时间

        var merged = MainViewModel.WithClassification(fresh, new[] { old });

        Assert.Equal(ProcessCategory.Unknown, merged.Category);
    }

    [Fact]
    public void WithClassification_NullOrMissing_IsSafe()
    {
        var fresh = P(100, T);
        Assert.Same(fresh, MainViewModel.WithClassification(fresh, null));
        Assert.Equal(ProcessCategory.Unknown, MainViewModel.WithClassification(fresh, new[] { P(200, T, ProcessCategory.ThirdPartyApp) }).Category);
    }
}
