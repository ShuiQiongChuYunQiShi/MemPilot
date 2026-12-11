using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.52.0：开机垃圾清理的分级判定。核心纪律是**宁可漏杀**：
/// 有窗口不 Kill、网关拒绝只记录、没有启动项来源不参与。
/// </summary>
public class StartupJunkPolicyTests
{
    private static ProcessInfo P(int pid, string name,
        AxisVerdict grade = AxisVerdict.Unknown, int score = 0, EvidenceTier tier = EvidenceTier.Stale,
        ProcessCategory cat = ProcessCategory.ThirdPartyApp, string reason = "", bool window = false)
        => new()
        {
            Pid = pid,
            Name = name,
            JunkGrade = grade,
            JunkEvidenceScore = score,
            JunkTier = tier,
            Category = cat,
            CategoryReason = reason,
            HasVisibleWindow = window,
            Memory = new MemoryMetrics(),
        };

    private static Dictionary<int, StartupEntry> StartupOf(params int[] pids)
        => pids.ToDictionary(pid => pid, pid => new StartupEntry
        {
            Id = $"run|hkcu|run|p{pid}", Name = $"p{pid}", SourceLabel = "HKCU Run",
        });

    private static Func<ProcessInfo, StartupJunkTier, (bool, string)> AllowAll => (_, _) => (true, "");

    [Fact]
    public void ProcessWithoutStartupSource_IsIgnored()
    {
        var actions = StartupJunkPolicy.Decide(
            new[] { P(1, "x", AxisVerdict.Fail, 90, EvidenceTier.A, ProcessCategory.Bloatware, "junk_name") },
            new Dictionary<int, StartupEntry>(), AllowAll);
        Assert.Empty(actions);
    }

    [Fact]
    public void StrongEvidence_Headless_IsKill()
    {
        var actions = StartupJunkPolicy.Decide(
            new[] { P(1, "x", AxisVerdict.Fail, 80, EvidenceTier.B) },
            StartupOf(1), AllowAll);
        var a = Assert.Single(actions);
        Assert.Equal(StartupJunkTier.Kill, a.Tier);
        Assert.True(a.Allowed);
        Assert.Equal("HKCU Run", a.StartupSource);
    }

    [Fact]
    public void KnownBloatware_Headless_IsKill()
    {
        var actions = StartupJunkPolicy.Decide(
            new[] { P(1, "x", cat: ProcessCategory.Bloatware, reason: "junk_name") },
            StartupOf(1), AllowAll);
        Assert.Equal(StartupJunkTier.Kill, Assert.Single(actions).Tier);
    }

    [Fact]
    public void Windowed_IsNeverKill_OnlyClose()
    {
        var actions = StartupJunkPolicy.Decide(
            new[] { P(1, "x", AxisVerdict.Fail, 90, EvidenceTier.A, ProcessCategory.Bloatware, "junk_vendor", window: true) },
            StartupOf(1), AllowAll);
        Assert.Equal(StartupJunkTier.Close, Assert.Single(actions).Tier);
    }

    [Fact]
    public void WeakEvidence_IsTrimOnly()
    {
        var actions = StartupJunkPolicy.Decide(
            new[] { P(1, "x", score: 45) }, StartupOf(1), AllowAll);
        Assert.Equal(StartupJunkTier.Trim, Assert.Single(actions).Tier);
    }

    [Fact]
    public void NoEvidence_NoAction()
    {
        var actions = StartupJunkPolicy.Decide(
            new[] { P(1, "x", score: 0) }, StartupOf(1), AllowAll);
        Assert.Empty(actions);
    }

    private static StartupJunkAction Ok(StartupJunkTier t) => new(
        1, "x", t, true, "", Array.Empty<string>(), null, null, 80, AxisVerdict.Fail);

    [Fact]
    public void ExecutableActions_ShadowModeIsAlwaysEmpty()
    {
        // v0.56.0：影子模式绝不执行。这条是策略的硬约束，不是调用方的自觉。
        var actions = new[] { Ok(StartupJunkTier.Kill), Ok(StartupJunkTier.Trim) };
        Assert.Empty(StartupJunkPolicy.ExecutableActions(actions, shadow: true, allowKill: true));
    }

    [Fact]
    public void ExecutableActions_ExcludesKillUntilAllowed_AndNeverSuspends()
    {
        var actions = new[]
        {
            Ok(StartupJunkTier.Kill), Ok(StartupJunkTier.Close),
            Ok(StartupJunkTier.Trim), Ok(StartupJunkTier.Suspend),
        };

        var limited = StartupJunkPolicy.ExecutableActions(actions, shadow: false, allowKill: false);
        Assert.DoesNotContain(limited, a => a.Tier == StartupJunkTier.Kill);
        Assert.DoesNotContain(limited, a => a.Tier == StartupJunkTier.Suspend);
        Assert.Equal(2, limited.Count);

        var full = StartupJunkPolicy.ExecutableActions(actions, shadow: false, allowKill: true);
        Assert.Contains(full, a => a.Tier == StartupJunkTier.Kill);
        Assert.DoesNotContain(full, a => a.Tier == StartupJunkTier.Suspend);
    }

    [Fact]
    public void ExecutableActions_ExcludesGuardDenied()
    {
        var denied = new StartupJunkAction(1, "x", StartupJunkTier.Kill, false, "RecentlyActive",
            Array.Empty<string>(), null, null, 80, AxisVerdict.Fail);
        Assert.Empty(StartupJunkPolicy.ExecutableActions(new[] { denied }, shadow: false, allowKill: true));
    }

    [Fact]
    public void GuardDenial_IsRecorded_ButNotExecutable()
    {
        // 影子日志必须能显示"会 L4，但被 RecentlyActive 拦住"。
        var actions = StartupJunkPolicy.Decide(
            new[] { P(1, "x", AxisVerdict.Fail, 80, EvidenceTier.B) },
            StartupOf(1),
            (_, tier) => tier == StartupJunkTier.Kill ? (false, "RecentlyActive：今天用过") : (true, ""));

        var a = Assert.Single(actions);
        Assert.Equal(StartupJunkTier.Kill, a.Tier);
        Assert.False(a.Allowed);
        Assert.Contains("RecentlyActive", a.BlockedBy);
    }
}
