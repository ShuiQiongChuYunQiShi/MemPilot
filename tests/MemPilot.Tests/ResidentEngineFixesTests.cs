using System.Reflection;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.103.0（D13–D16）ResidentEngine 修复：
/// - 阶段失败按阶段计数（其它阶段成功不得清零）；
/// - CommitRelief RequestL3 记录上次动作（避免每 tick 重复建议/日志）；
/// - AutoJunkSweep 传 AiActive；L3 走统一异步入口（有界并发 + 异常记录）。
/// </summary>
[Collection("diag-global")]
public class ResidentEngineFixesTests : IDisposable
{
    private readonly string _dir;

    public ResidentEngineFixesTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "re-fixes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private (ResidentEngine engine, DecisionLog decisions) CreateEngine()
    {
        var (engine, decisions, _) = CreateEngineCore(_dir);
        return (engine, decisions);
    }

    private (ResidentEngine engine, DecisionLog decisions, ConfigStore config) CreateEngineCore(string dir)
    {
        var config = new ConfigStore(dir);
        var audit = new AuditLogger(dir);
        var decisions = new DecisionLog(dir);
        var cleanup = new CleanupEngine(new ProcessService(), audit, dir);
        var engine = new ResidentEngine(config, cleanup, new NativeMemoryCleanerService(), audit, decisions,
            new UsageRecorder(dir), BehaviorLedger.Load(Path.Combine(dir, "behavior.json")));
        return (engine, decisions, config);
    }

    private static SystemMemoryInfo TestMem() => new()
    {
        TotalPhysicalBytes = 16L * 1024 * 1024 * 1024,
        AvailablePhysicalBytes = 8L * 1024 * 1024 * 1024,
        TotalCommitLimitBytes = 20L * 1024 * 1024 * 1024,
        TotalCommittedBytes = 1L * 1024 * 1024 * 1024
    };

    private static string ReadCore(string file)
        => File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.Core", "Services", file));

    [Fact]
    public void RunStage_FailingStage_AlertsEvenWhenOtherStagesSucceed()
    {
        var (engine, _) = CreateEngine();
        var notices = new List<AlertNotice>();
        engine.Notice += n => notices.Add(n);
        var runStage = typeof(ResidentEngine).GetMethod("RunStage", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(runStage);
        Action fail = () => throw new InvalidOperationException("boom");
        Action ok = () => { };

        for (int i = 0; i < 3; i++)
        {
            runStage!.Invoke(engine, new object[] { "flaky-stage", fail });
            runStage.Invoke(engine, new object[] { "ok-stage", ok });   // 其它阶段成功不得清零
        }

        Assert.Contains(notices, n => n.Code == AlertNotice.CodeEngineUnhealthy);
    }

    [Fact]
    public void CommitRelief_RequestL3_RecordsLastAction()
    {
        var src = ReadCore("ResidentEngine.Pressure.cs");
        Assert.Contains("l3Suggested = true;", src);
        Assert.Contains("if (reliefDelivered || l3Suggested)", src);
    }

    [Fact]
    public void AutoJunkSweep_PassesAiActive_AndRoutesL3ToBoundedAsyncHelper()
    {
        var src = ReadCore("ResidentEngine.AutoActions.cs");
        Assert.Contains("AiActive = IsAiActive(procs)", src);
        var sweepStart = src.IndexOf("private void AutoJunkSweep", StringComparison.Ordinal);
        Assert.True(sweepStart > 0);
        var sweepBlock = src[sweepStart..];
        Assert.Contains("AiActive = IsAiActive(procs)", sweepBlock);
        Assert.Contains("if (item.Action == CleanupActionLevel.L3GracefulClose)", src);
        Assert.Contains("QueueL3Cleanup(target,", src);
        Assert.Contains("private readonly SemaphoreSlim _autoL3Gate = new(2, 2);", src);
        Assert.Contains("Helpers.Diag.Record(diagKey, ex)", src);
        Assert.Contains("Task.Run(async () =>", src);
        Assert.DoesNotContain("Task.Run(() =>", src);   // 旧的裸 AutoCleanup L3 投递已移除
    }

    // v0.106.0（D29）：全屏/游戏/AI 会话活跃时跳过自动优化，并记录跳过原因。
    [Fact]
    public void RunAutoOptimize_SkipsDuringAiSession_AndGame_WithReasonLogged()
    {
        var aiDir = Path.Combine(_dir, "autoopt-ai"); Directory.CreateDirectory(aiDir);
        var (engine, decisions, config) = CreateEngineCore(aiDir);
        config.Config.AutoOptimizeEnabled = true;
        config.Config.AutoOptimizeIntervalEnabled = true;
        config.Config.AutoOptimizeOnLowMemory = false;
        engine.AiSessionActive = true;
        engine.AfterRefresh(new List<ProcessInfo>(), TestMem());
        decisions.Flush();
        Assert.Contains(decisions.Recent(50), e =>
            e.Kind == "AutoOptimize" && e.Code == "auto_optimize.skipped_guard" && e.Reason.Contains("AI"));

        var gameDir = Path.Combine(_dir, "autoopt-game"); Directory.CreateDirectory(gameDir);
        var (engine2, decisions2, config2) = CreateEngineCore(gameDir);
        config2.Config.AutoOptimizeEnabled = true;
        config2.Config.AutoOptimizeIntervalEnabled = true;
        config2.Config.AutoOptimizeOnLowMemory = false;
        var gameProcs = new List<ProcessInfo>
        {
            new()
            {
                Pid = 4242, Name = "game.exe", Category = ProcessCategory.Game,
                StartTime = DateTime.Now.AddMinutes(-5),
                Memory = new MemoryMetrics { CpuPercent = 20 }
            }
        };
        engine2.AfterRefresh(gameProcs, TestMem());
        decisions2.Flush();
        Assert.Contains(decisions2.Recent(50), e =>
            e.Kind == "AutoOptimize" && e.Code == "auto_optimize.skipped_guard" && e.Reason.Contains("游戏"));
    }

    // v0.106.0（D30）：策略文件损坏降级时暂停自动处置并记录降级原因。
    [Fact]
    public void PolicyDegraded_DisallowsAutoDisposal_AndLogsDegradedOnce()
    {
        Assert.True(ResidentEngine.AutoDisposalAllowed(false));
        Assert.False(ResidentEngine.AutoDisposalAllowed(true));

        var dir = Path.Combine(_dir, "policy-degraded"); Directory.CreateDirectory(dir);
        var (engine, decisions, config) = CreateEngineCore(dir);
        config.Config.AutoOptimizeEnabled = true;
        config.Config.AutoOptimizeIntervalEnabled = true;
        config.Config.AutoOptimizeOnLowMemory = false;
        engine.PolicyDataUnreliable = true;
        engine.AfterRefresh(new List<ProcessInfo>(), TestMem());
        decisions.Flush();
        var log = decisions.Recent(50);
        Assert.Contains(log, e => e.Kind == "Policy" && e.Code == "policy.degraded_auto_paused");
        Assert.DoesNotContain(log, e => e.Kind == "AutoOptimize");
    }
}
