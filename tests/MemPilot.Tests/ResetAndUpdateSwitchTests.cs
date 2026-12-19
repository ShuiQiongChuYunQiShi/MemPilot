using MemPilot.Localization;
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
    public void ResetDialogText_UsesLocalizedResources_NotRawKeys()
    {
        // 真机缺陷（2026-12-19）：`/reset` 的结果弹窗显示字面 key `App_ResetDone`。
        // 根因是控制台分支在 WpfStrings.Apply 之前执行、UiStrings.Resolver 未注入。
        // 守卫：结果文案必须来自已解析的本地化模板（含数量/失败文件名），不能回退成裸 key。
        var zh = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App_ResetDone"] = "已重置为出厂配置（config/feedback/audit 已删除）。",
            ["App_ResetPartial"] = "重置部分完成：已删除 {0} 项；{1} 项失败（{2}，可能被占用）。其余数据未受影响。",
        };
        UiStrings.Resolver = k => zh.TryGetValue(k, out var v) ? v : null;
        try
        {
            var allOk = global::MemPilot.App.App.BuildResetMessage(new ResetOutcome(new[] { "config.json", "feedback.json" }, []));
            Assert.Contains("已重置为出厂配置", allOk);
            Assert.DoesNotContain("App_ResetDone", allOk);

            var partial = global::MemPilot.App.App.BuildResetMessage(new ResetOutcome(
                new[] { "config.json" }, new[] { ("audit.json", "locked") }));
            Assert.Contains("已删除 1 项", partial);
            Assert.Contains("1 项失败", partial);
            Assert.Contains("audit.json", partial);
            Assert.DoesNotContain("App_ResetPartial", partial);
        }
        finally { UiStrings.ResetForTests(); }
    }

    [Fact]
    public void ConsoleMode_AppliesLocalizationBeforeResetMessage()
    {
        // 结构顺序守卫：App.xaml.cs 中语言字典必须在 RunConsoleMode(args2) 之前加载，
        // 否则 `/reset` 的控制台分支拿不到 UiStrings.Resolver，文案退化成资源 key。
        var src = File.ReadAllText(
            Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "App.xaml.cs"));
        var apply = src.IndexOf("ApplyConfiguredLanguage();", StringComparison.Ordinal);
        var run = src.IndexOf("RunConsoleMode(args2);", StringComparison.Ordinal);
        Assert.True(apply > 0, "找不到 ApplyConfiguredLanguage();");
        Assert.True(run > apply, "语言字典必须在 RunConsoleMode(args2) 之前加载");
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
