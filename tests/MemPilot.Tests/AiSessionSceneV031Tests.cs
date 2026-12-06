using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.31.0 AI 会话检测修复。
///
/// 用户报告的现象：「玩游戏时提示 AI 生成会话已结束」。
/// 实测根因：判据只有"显存 ≥8GB"，而 DeltaForce 稳定占 8.0–8.6 GB。
/// 决策日志里 244 次「AI 会话开始」有 9 次主导进程是 DeltaForce。
/// 连带伤害：AiSessionActive=true 会让 CommitReliefPolicy 一票否决，
/// 游戏最需要内存的时刻，提交兜底恰好被关掉。
/// </summary>
public class AiSessionSceneV031Tests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
    private const long Gb = 1024L * 1024 * 1024;

    private static GpuSampleProc Proc(string name, long dedicated, long shared = 0, int pid = 1)
        => new() { N = name, D = dedicated, S = shared, I = pid };

    /// <summary>喂 n 个采样，返回**第一个非 None 事件**（Started 只会在某一帧出现一次）。</summary>
    private static AiSessionUpdate Feed(AiSessionDetector d, long usedGb, long totalGb, int n,
        IReadOnlyList<GpuSampleProc>? top = null, IReadOnlySet<string>? nonAi = null)
    {
        AiSessionUpdate first = new(AiSessionEvent.None, null);
        for (int i = 0; i < n; i++)
        {
            var u = d.Push(usedGb * Gb, totalGb * Gb, T0.AddSeconds(30 * i), top, null, nonAi);
            if (u.Event != AiSessionEvent.None && first.Event == AiSessionEvent.None) first = u;
        }
        return first;
    }

    // ---------------- 主导进程身份排除 ----------------

    [Fact]
    public void GameDominated_HighVram_DoesNotStartSession()
    {
        var d = new AiSessionDetector();
        var top = new[] { Proc("DeltaForceClient-Win64-Shipping", 8L * Gb), Proc("dwm", 200L * 1024 * 1024, pid: 2) };
        var nonAi = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DeltaForceClient-Win64-Shipping" };

        var u = Feed(d, usedGb: 9, totalGb: 17, n: 5, top: top, nonAi: nonAi);

        Assert.Equal(AiSessionEvent.None, u.Event);
        Assert.False(d.Active);
    }

    [Fact]
    public void AiDominated_HighVram_StartsSession()
    {
        var d = new AiSessionDetector();
        var top = new[] { Proc("python", 13L * Gb), Proc("dwm", 200L * 1024 * 1024, pid: 2) };
        var nonAi = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DeltaForceClient-Win64-Shipping" };

        var u = Feed(d, usedGb: 14, totalGb: 17, n: 5, top: top, nonAi: nonAi);

        Assert.Equal(AiSessionEvent.Started, u.Event);
        Assert.True(d.Active);
    }

    [Fact]
    public void GameBecomesDominantMidSession_EndsSession()
    {
        var d = new AiSessionDetector();
        var aiTop = new[] { Proc("python", 13L * Gb) };
        var gameTop = new[] { Proc("DeltaForceClient-Win64-Shipping", 9L * Gb, pid: 9) };
        var nonAi = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DeltaForceClient-Win64-Shipping" };

        Feed(d, 14, 17, 5, aiTop, nonAi);
        Assert.True(d.Active);

        var u = d.Push(14 * Gb, 17 * Gb, T0.AddMinutes(5), gameTop, null, nonAi);

        Assert.Equal(AiSessionEvent.Ended, u.Event);
        Assert.False(d.Active);
        Assert.Equal("DeltaForceClient-Win64-Shipping", u.Summary!.DominantName);
    }

    [Fact]
    public void NullNonAiSet_KeepsLegacyBehaviour()
    {
        // 不传集合时按原逻辑（只看显存）——保证既有调用方与测试不受影响
        var d = new AiSessionDetector();
        var top = new[] { Proc("DeltaForceClient-Win64-Shipping", 9L * Gb) };
        var u = Feed(d, 9, 17, 5, top, nonAi: null);
        Assert.Equal(AiSessionEvent.Started, u.Event);
    }

    // ---------------- 阈值按显存总量归一 ----------------

    [Fact]
    public void Threshold_ScalesWithTotalVram()
    {
        var d = new AiSessionDetector();
        // 17GB 显卡：max(8, 8.5) = 8.5GB
        Assert.Equal((long)(17 * Gb * 0.5), d.EffectiveStartThreshold(17 * Gb));
        // 8GB 显卡：max(8, 4) = 8GB（保持原行为）
        Assert.Equal(8 * Gb, d.EffectiveStartThreshold(8 * Gb));
        // 24GB 显卡：max(8, 12) = 12GB
        Assert.Equal((long)(24 * Gb * 0.5), d.EffectiveStartThreshold(24 * Gb));
    }

    [Fact]
    public void DeltaForceVram_On17GbCard_NoLongerCrossesThreshold()
    {
        // 实测 DeltaForce 稳定占 8.0–8.6 GB。17GB 显卡上旧阈值 8GB 必触发，
        // 新阈值 8.5GB 刚好压过它。
        var d = new AiSessionDetector();
        var top = new[] { Proc("DeltaForceClient-Win64-Shipping", 8_400L * 1024 * 1024) };
        var u = Feed(d, usedGb: 8, totalGb: 17, n: 5, top: top, nonAi: null);
        Assert.Equal(AiSessionEvent.None, u.Event);
    }

    // ---------------- 场景识别的 AI 信号 ----------------

    [Fact]
    public void SceneDetector_AiSessionSignal_ContributesToAiScore()
    {
        var without = SceneDetector.Evaluate(new SceneSignals());
        var with = SceneDetector.Evaluate(new SceneSignals { AiSessionActive = true });
        Assert.Equal(without.AiScore + 20, with.AiScore);
        Assert.Contains("显存会话进行中", with.Signals);
    }

    // ---------------- 提交兜底不再被误判连坐 ----------------

    [Fact]
    public void CommitRelief_NotBlockedByRawAiSessionFlag_Alone()
    {
        // 显存检测器说"AI 会话活跃"但场景没确认 → 不否决。
        // 这正是 11-30 断网的放大器：游戏撞 8GB 阈值 → 误判 AI → 兜底关掉。
        var i = new ReliefInputs
        {
            CommitFreePct = 3.0, CommitGrowthGb = 10, FreeGb = 4,
            Confirmed = true, NowUtc = T0, LastActionUtc = DateTime.MinValue,
            LastAction = ReliefAction.None,
            AiSessionActive = true,     // 检测器活跃
            AiSceneConfirmed = false,   // 但场景没确认
            GameBusy = false, ForegroundFullscreen = false, AllowL3 = false,
        };
        // 本用例只关心"没有被一票否决"。
        // v0.37.0：这里是提交告急（3%），新分流会直接走压缩而不是 PurgeStandby——
        // 那正是本轮想要的改变，所以断言"会动手"而不是钉死具体动作。
        Assert.NotEqual(ReliefAction.None, CommitReliefPolicy.Decide(i));
    }

    [Fact]
    public void CommitRelief_BlockedByConfirmedAiScene()
    {
        var i = new ReliefInputs
        {
            CommitFreePct = 3.0, CommitGrowthGb = 10, FreeGb = 4,
            Confirmed = true, NowUtc = T0, LastActionUtc = DateTime.MinValue,
            LastAction = ReliefAction.None,
            AiSessionActive = true,
            AiSceneConfirmed = true,    // 场景确认是 AI → 真的别动
            GameBusy = false, ForegroundFullscreen = false, AllowL3 = false,
        };
        Assert.Equal(ReliefAction.None, CommitReliefPolicy.Decide(i));
    }
}
