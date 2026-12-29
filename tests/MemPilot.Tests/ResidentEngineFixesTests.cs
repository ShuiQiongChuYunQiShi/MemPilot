using System.Reflection;
using MemPilot.Helpers;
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
        var config = new ConfigStore(_dir);
        var audit = new AuditLogger(_dir);
        var decisions = new DecisionLog(_dir);
        var cleanup = new CleanupEngine(new ProcessService(), audit, _dir);
        var engine = new ResidentEngine(config, cleanup, new NativeMemoryCleanerService(), audit, decisions,
            new UsageRecorder(_dir), BehaviorLedger.Load(Path.Combine(_dir, "behavior.json")));
        return (engine, decisions);
    }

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
}
