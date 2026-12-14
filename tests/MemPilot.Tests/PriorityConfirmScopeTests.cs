using System.Reflection;
using MemPilot.Models;
using MemPilot.Services;
using MemPilot.ViewModels;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// T02 / Q01 验收（2026-12-14 复盘）：
/// 优先级让出确认卡只展示 Take(4) 行，而确认处理器遍历全部建议并以
/// manualOverride:true 进入处置——用户没看见的项目也会被挂起（可恢复，但仍是
/// "看到什么就授权什么"的破坏）。整改后确认入口必须只读：不遍历、不挂起。
///
/// 守卫分两层：
/// 1) 结构层：XAML 不再有可执行确认按钮；确认方法体不再含挂起调用与建议遍历；
/// 2) 行为层：即使注入了建议，调用确认也不产生挂起记录，只留"已暂停"决策。
/// </summary>
public class PriorityConfirmScopeTests : IDisposable
{
    private readonly string _dir;
    private readonly MainViewModel _vm;

    public PriorityConfirmScopeTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "prio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _vm = new MainViewModel(new ConfigStore(_dir), new AuditLogger(_dir), new FeedbackStore(_dir),
            backgroundScan: false);
    }

    public void Dispose()
    {
        try { _vm.Shutdown(); } catch { }
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static PriorityAdvice FiveSuggestionsAdvice()
    {
        var advice = new PriorityAdvice
        {
            RequestingProject = "P80",
            RequestingPriority = 80,
            ShortfallGb = 0.5,
        };
        for (int i = 0; i < 5; i++)
        {
            var s = new PrioritySuggestion
            {
                ProjectId = "p" + i,
                ProjectName = "P30-" + i,
                Priority = 30,
                ReclaimableBytes = 1L << 30,
            };
            s.Candidates.Add(new PriorityCandidate
            {
                Pid = 900001 + i,
                Name = "fake" + i,
                StartTime = DateTime.UtcNow.AddHours(-1),
                PrivateBytes = 1L << 30,
            });
            advice.Suggestions.Add(s);
        }
        return advice;
    }

    private void InjectAdvice(PriorityAdvice advice)
    {
        var field = typeof(MainViewModel).GetField("_priorityAdvice",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        field!.SetValue(_vm, advice);
    }

    [Fact]
    public void Card_NoLongerHasAnExecutableConfirmButton()
    {
        var xaml = File.ReadAllText(
            Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "MainWindow.xaml"));
        // 可执行入口必须消失；"忽略"仍是合法动作。
        Assert.DoesNotContain("ConfirmPriorityRelief_Click", xaml);
        Assert.Contains("DismissPriorityRelief_Click", xaml);
    }

    [Fact]
    public void ConfirmHandler_DoesNotIterateSuggestionsOrSuspend()
    {
        var src = File.ReadAllText(
            Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "ViewModels", "MainViewModel.Relief.cs"));
        var start = src.IndexOf("public void ConfirmPriorityRelief()", StringComparison.Ordinal);
        Assert.True(start >= 0, "找不到 ConfirmPriorityRelief");
        // 方法体到下一个 public 方法为止（唯一锚点，不用猜窗口长度）。
        var next = src.IndexOf("public void DismissPriorityRelief", start, StringComparison.Ordinal);
        Assert.True(next > start, "找不到 DismissPriorityRelief 边界");
        var body = src[start..next];

        Assert.DoesNotContain("SuspendTimed", body);
        Assert.DoesNotContain("advice.Suggestions", body);
        Assert.DoesNotContain("manualOverride: true", body);
        Assert.Contains("priority.paused", body);
    }

    [Fact]
    public void ConfirmEntry_WithInjectedAdvice_PerformsNoAction()
    {
        InjectAdvice(FiveSuggestionsAdvice());
        var before = _vm.Cleanup.Suspended.LiveRecords().Count;
        _vm.ConfirmPriorityRelief();
        Assert.Equal(before, _vm.Cleanup.Suspended.LiveRecords().Count);
        Assert.False(_vm.PriorityReliefPending);

        // DecisionLog 是 1.5 秒合并落盘；测试显式 Flush 后再读文件。
        _vm.Decisions.Flush();
        var path = Path.Combine(_dir, "decisions.json");
        Assert.True(File.Exists(path), "决策日志未落盘");
        var text = File.ReadAllText(path);
        Assert.Contains("priority.paused", text);
    }
}
