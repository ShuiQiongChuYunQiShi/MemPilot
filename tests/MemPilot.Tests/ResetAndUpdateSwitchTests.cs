using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// T07 / Q05 验收（2026-12-14 复盘）：
/// `/reset` 只删 config/feedback/audit 三个文件，但每个删除都在空 catch 里，
/// 无论结果如何都弹"已重置"——被占用/权限不足的文件静默残留。
/// 更新检查在 8 秒等待期间关闭开关仍然会发请求。
///
/// 守卫：逐项结果如实报告；失败项不得计入成功；不存在不算失败；
/// 更新检查的请求点在等待后重新读取开关（结构断言 + 真实开关行为）。
/// </summary>
public class ResetAndUpdateSwitchTests : IDisposable
{
    private readonly string _dir;

    public ResetAndUpdateSwitchTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "reset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Reset_RemovesDeclaredFiles_AndReportsEachOne()
    {
        File.WriteAllText(Path.Combine(_dir, "config.json"), "{}");
        File.WriteAllText(Path.Combine(_dir, "feedback.json"), "[]");
        // audit.json 不存在：不算失败，也不应出现在 Removed 里。
        File.WriteAllText(Path.Combine(_dir, "decisions.json"), "[]");

        var outcome = ResetService.Run(_dir, ResetService.DefaultFiles);

        Assert.True(outcome.AllRemoved);
        Assert.Equal(2, outcome.Removed.Count);
        Assert.False(File.Exists(Path.Combine(_dir, "config.json")));
        Assert.False(File.Exists(Path.Combine(_dir, "feedback.json")));
        // 名单外的数据必须原样保留（恢复/审计数据不是"配置"）。
        Assert.True(File.Exists(Path.Combine(_dir, "decisions.json")));
    }

    [Fact]
    public void Reset_LockedFile_IsReportedAsFailure_NotSuccess()
    {
        File.WriteAllText(Path.Combine(_dir, "config.json"), "{}");
        File.WriteAllText(Path.Combine(_dir, "audit.json"), "{}");
        using var hold = new FileStream(Path.Combine(_dir, "audit.json"), FileMode.Open,
            FileAccess.ReadWrite, FileShare.None);

        var outcome = ResetService.Run(_dir, ResetService.DefaultFiles);

        Assert.False(outcome.AllRemoved);
        var failed = Assert.Single(outcome.Failed);
        Assert.Equal("audit.json", failed.File);
        Assert.Contains("config.json", outcome.Removed);
    }

    [Fact]
    public void AutoUpdate_ReReadsTheSwitchAfterTheDelay()
    {
        // 结构断言：方法体内 CheckAsync 之前必须出现对 UpdateCheckEnabled 的再检查。
        var src = File.ReadAllText(
            Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "MainWindow.xaml.cs"));
        var start = src.IndexOf("private async void MaybeAutoCheckUpdate()", StringComparison.Ordinal);
        Assert.True(start >= 0, "找不到 MaybeAutoCheckUpdate");
        var next = src.IndexOf("private void StartTrayUpdateTimer", start, StringComparison.Ordinal);
        Assert.True(next > start, "找不到方法边界");
        var body = src[start..next];

        var delay = body.IndexOf("Task.Delay", StringComparison.Ordinal);
        var recheck = body.IndexOf("UpdateCheckEnabled", delay, StringComparison.Ordinal);
        var request = body.IndexOf("CheckAsync", StringComparison.Ordinal);
        Assert.True(delay >= 0, "找不到 8 秒延迟");
        Assert.True(recheck > delay, "等待后没有重新检查开关");
        Assert.True(request > recheck, "CheckAsync 必须在开关复检之后");
    }

    [Fact]
    public void DefaultUpdateCheck_IsOn_AndPersistedOffStaysOff()
    {
        // 默认开启是已拍板行为；旧配置里的 false 必须保持不变（不暗改用户偏好）。
        Assert.True(new MemPilot.Models.AppConfig().UpdateCheckEnabled);
        var cfg = new MemPilot.Models.AppConfig { UpdateCheckEnabled = false };
        var svc = new UpdateService(utcNow: () => new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc));
        Assert.False(svc.ShouldCheckNow(cfg));
    }
}
