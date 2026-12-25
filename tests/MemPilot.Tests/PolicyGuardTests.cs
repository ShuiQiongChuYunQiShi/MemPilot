using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.91.0（程序管理 III）：策略规则在 DisposalGuard 偏好层的效果（四档模式 / PolicyOptIn /
/// 安全不变式不放宽 / TrimSelection 契约映射 / UnusedDetector 排除 / AutoCleanup 匹配与降级）。
/// </summary>
public class PolicyGuardTests
{
    private static readonly DateTime OldStart = DateTime.Now.AddHours(-1);

    private static ProcessInfo P(string name = "foo", string path = @"C:\apps\foo\foo.exe",
        ProcessCategory cat = ProcessCategory.ThirdPartyApp, WorkloadKind wl = WorkloadKind.Unknown)
        => new()
        {
            Pid = 4242,
            Name = name,
            ExecutablePath = path,
            StartTime = OldStart,
            Category = cat,
            Workload = wl,
            Memory = new MemoryMetrics
            {
                CpuPercent = 0,
                IoReadRateBytesPerSec = 0,
                IoWriteRateBytesPerSec = 0,
                WorkingSetBytes = 100L * 1024 * 1024,
                PrivateWorkingSetBytes = 100L * 1024 * 1024,
                PrivateBytes = 100L * 1024 * 1024,
            },
        };

    private static DisposalContext Ctx(bool manual = false, bool policyOptIn = false,
        IReadOnlySet<string>? todayActive = null, int foregroundPid = 0)
        => new()
        {
            ForegroundPid = foregroundPid,
            AudioPids = new HashSet<int>(),
            Whitelist = Array.Empty<string>(),
            MinAgeSeconds = 120,
            Now = DateTime.Now,
            ManualOverride = manual,
            PolicyOptIn = policyOptIn,
            TodayActiveNames = todayActive,
        };

    [Fact]
    public void Baseline_UnpoliciedProcess_IsAllowedForAllKinds()
    {
        var p = P();
        foreach (var kind in new[] { DisposalKind.L1Trim, DisposalKind.L2Suspend, DisposalKind.L3Close, DisposalKind.L4Kill })
        {
            var v = DisposalGuard.Check(p, kind, Ctx());
            Assert.True(v.Allowed, $"{kind} 应允许：{v.Reason}/{v.Detail}");
        }
    }

    [Theory]
    [InlineData(PolicyMode.Whitelist)]
    [InlineData(PolicyMode.Protect)]
    public void WhitelistAndProtect_BlockAllAutomaticKinds_ButManualOverrideAllows(PolicyMode mode)
    {
        var p = P();
        p.PolicyMode = mode;
        foreach (var kind in new[] { DisposalKind.L1Trim, DisposalKind.L2Suspend, DisposalKind.L3Close, DisposalKind.L4Kill })
        {
            var auto = DisposalGuard.Check(p, kind, Ctx(manual: false));
            Assert.False(auto.Allowed);
            Assert.Equal(DisposalReject.Policy, auto.Reason);

            var manual = DisposalGuard.Check(p, kind, Ctx(manual: true));
            Assert.True(manual.Allowed, $"手动处置应可越过策略 {mode}（{kind}）");
        }
    }

    [Fact]
    public void TrimOnly_AllowsL1_BlocksL2ToL4_ManualStillAllows()
    {
        var p = P();
        p.PolicyMode = PolicyMode.TrimOnly;
        Assert.True(DisposalGuard.Check(p, DisposalKind.L1Trim, Ctx()).Allowed);
        foreach (var kind in new[] { DisposalKind.L2Suspend, DisposalKind.L3Close, DisposalKind.L4Kill })
        {
            var v = DisposalGuard.Check(p, kind, Ctx());
            Assert.False(v.Allowed);
            Assert.Equal(DisposalReject.Policy, v.Reason);
        }
        Assert.True(DisposalGuard.Check(p, DisposalKind.L4Kill, Ctx(manual: true)).Allowed);
    }

    [Fact]
    public void AllowAuto_RelaxesWorkloadAndRecentlyActive_OnlyWhenPolicyOptIn()
    {
        var work = P(wl: WorkloadKind.Work);
        work.PolicyMode = PolicyMode.AllowAuto;
        Assert.Equal(DisposalReject.Workload, DisposalGuard.Check(work, DisposalKind.L1Trim, Ctx()).Reason);
        Assert.True(DisposalGuard.Check(work, DisposalKind.L1Trim, Ctx(policyOptIn: true)).Allowed);

        var today = P();
        today.PolicyMode = PolicyMode.AllowAuto;
        var todaySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "foo" };
        Assert.Equal(DisposalReject.RecentlyActive,
            DisposalGuard.Check(today, DisposalKind.L1Trim, Ctx(todayActive: todaySet)).Reason);
        Assert.True(DisposalGuard.Check(today, DisposalKind.L1Trim, Ctx(policyOptIn: true, todayActive: todaySet)).Allowed);

        // AllowAuto 但没有 PolicyOptIn（租约/批量压缩等上下文）→ 不放宽
        Assert.Equal(DisposalReject.Workload, DisposalGuard.Check(work, DisposalKind.L1Trim, Ctx(policyOptIn: false)).Reason);
    }

    [Fact]
    public void TrimOnly_WithPolicyOptIn_RelaxesPreference_ButStillCapsAtL1()
    {
        var p = P(wl: WorkloadKind.Entertainment);
        p.PolicyMode = PolicyMode.TrimOnly;
        Assert.True(DisposalGuard.Check(p, DisposalKind.L1Trim, Ctx(policyOptIn: true)).Allowed);
        var l3 = DisposalGuard.Check(p, DisposalKind.L3Close, Ctx(policyOptIn: true));
        Assert.False(l3.Allowed);
        Assert.Equal(DisposalReject.Policy, l3.Reason);
    }

    [Fact]
    public void PolicyOptIn_NeverRelaxesSafetyInvariants()
    {
        var opts = Ctx(policyOptIn: true);

        var unknown = P(cat: ProcessCategory.Unknown);
        unknown.PolicyMode = PolicyMode.AllowAuto;
        Assert.Equal(DisposalReject.Category, DisposalGuard.Check(unknown, DisposalKind.L1Trim, opts).Reason);

        var game = P(name: "game-x", cat: ProcessCategory.Game);
        game.PolicyMode = PolicyMode.AllowAuto;
        Assert.Equal(DisposalReject.Category, DisposalGuard.Check(game, DisposalKind.L1Trim, opts).Reason);

        var prot = P();
        prot.PolicyMode = PolicyMode.AllowAuto;
        ProtectionEvidence.Grant(prot, ProtectionBasis.UserProtectedName);
        Assert.Equal(DisposalReject.Protected, DisposalGuard.Check(prot, DisposalKind.L1Trim, opts).Reason);

        var fg = P();
        fg.PolicyMode = PolicyMode.AllowAuto;
        Assert.Equal(DisposalReject.InUse, DisposalGuard.Check(fg, DisposalKind.L1Trim, Ctx(policyOptIn: true, foregroundPid: fg.Pid)).Reason);

        var audio = P();
        audio.PolicyMode = PolicyMode.AllowAuto;
        audio.AudioActive = true;
        Assert.Equal(DisposalReject.InUse, DisposalGuard.Check(audio, DisposalKind.L1Trim, opts).Reason);

        var net = P(name: "FlClashCore", path: @"C:\apps\flclash\FlClashCore.exe");
        net.PolicyMode = PolicyMode.AllowAuto;
        Assert.Equal(DisposalReject.NetworkInfra, DisposalGuard.Check(net, DisposalKind.L1Trim, opts).Reason);

        var ime = P(name: "wetype_server", path: @"C:\apps\ime\wetype_server.exe");
        ime.PolicyMode = PolicyMode.AllowAuto;
        Assert.Equal(DisposalReject.InputMethod, DisposalGuard.Check(ime, DisposalKind.L1Trim, opts).Reason);

        // 多进程应用：L1 仍允许，L2+ 仍被拒（AllowAuto 不放宽这条）
        var mp = P(name: "msedge", path: @"C:\Program Files\Microsoft\Edge\msedge.exe");
        mp.PolicyMode = PolicyMode.AllowAuto;
        Assert.True(DisposalGuard.Check(mp, DisposalKind.L1Trim, opts).Allowed);
        Assert.Equal(DisposalReject.MultiProcessApp, DisposalGuard.Check(mp, DisposalKind.L3Close, opts).Reason);
    }

    [Fact]
    public void TrimSelection_MapsPolicyRejectToProtected_AndDoesNotOptInLeaseContext()
    {
        var whitelisted = P();
        whitelisted.PolicyMode = PolicyMode.Whitelist;
        var reject = TrimSelection.ExplainUnsafe(whitelisted, 0, new HashSet<int>(), DateTime.Now,
            minAgeSeconds: 0);
        Assert.Equal(TrimSelection.TrimReject.Protected, reject);

        // TrimSelection 不传 PolicyOptIn：AllowAuto 的工作用途进程在租约/批量压缩路径仍被 Workload 拒绝
        var work = P(wl: WorkloadKind.Work);
        work.PolicyMode = PolicyMode.AllowAuto;
        var rejectWork = TrimSelection.ExplainUnsafe(work, 0, new HashSet<int>(), DateTime.Now,
            minAgeSeconds: 0);
        Assert.Equal(TrimSelection.TrimReject.Workload, rejectWork);
    }

    [Fact]
    public void UnusedDetector_ExcludesWhitelistedAndPolicyWhitelistProtect_ButNotAllowAuto()
    {
        var cfg = new AppConfig
        {
            UnusedCpuThresholdPercent = 2,
            UnusedIdleMinutes = 0,
            MinProcessAgeSeconds = 120,
            RequiredIdleObservations = 3,
            UnusedNoIoSeconds = 30,
            RefreshIntervalSeconds = 10,
            Whitelist = new List<string>(),
            Blacklist = new List<string>(),
        };
        var mem = new SystemMemoryInfo
        {
            TotalPhysicalBytes = 32L * 1024 * 1024 * 1024,
            AvailablePhysicalBytes = 4L * 1024 * 1024 * 1024,
            TotalCommitLimitBytes = 48L * 1024 * 1024 * 1024,
            TotalCommittedBytes = 20L * 1024 * 1024 * 1024,
        };

        ProcessInfo Idle(string name, Action<ProcessInfo>? tweak = null)
        {
            var p = new ProcessInfo
            {
                Pid = 5000 + name.Length,
                Name = name,
                ExecutablePath = $@"D:\apps\{name}\{name}.exe",
                StartTime = OldStart,
                Category = ProcessCategory.BackgroundService,
                CategoryReason = "test",
                Memory = new MemoryMetrics
                {
                    PrivateWorkingSetBytes = 128L * 1024 * 1024,
                    PrivateBytes = 256L * 1024 * 1024,
                    WorkingSetBytes = 150L * 1024 * 1024,
                },
            };
            tweak?.Invoke(p);
            return p;
        }

        List<UnusedCandidate> Run(ProcessInfo p)
        {
            var d = new UnusedDetector { Config = cfg };
            List<UnusedCandidate> last = new();
            for (int i = 0; i < 3; i++) last = d.Detect(new List<ProcessInfo> { p }, mem, 0, new HashSet<int>(), new HashSet<int>());
            return last;
        }

        // 对照：普通空闲后台进程 → 成为候选
        Assert.Single(Run(Idle("plainbg")));

        // 反馈「保留」（IsWhitelisted）→ 不再进候选（v0.91.0 修既有缺口）
        Assert.Empty(Run(Idle("keepbg", p => p.IsWhitelisted = true)));

        // 策略白名单 / 保护 → 不进候选
        Assert.Empty(Run(Idle("polwl", p => p.PolicyMode = PolicyMode.Whitelist)));
        Assert.Empty(Run(Idle("polprot", p => p.PolicyMode = PolicyMode.Protect)));

        // 策略「允许自动」不排除候选（它显式允许自动清理）
        Assert.Single(Run(Idle("polauto", p => p.PolicyMode = PolicyMode.AllowAuto)));
    }

    [Fact]
    public void AutoCleanupPolicy_MatchesPatternOrPolicy_AndTrimOnlyDowngradesCloseToTrim()
    {
        var cfg = new AppConfig { AutoCloseCleanMatches = true };
        var profile = new ModeProfile
        {
            CleanPatterns = new List<string> { "junkapp" },
        };

        var pattern = P(name: "junkapp", path: @"C:\apps\junkapp\junkapp.exe");
        pattern.HasVisibleWindow = true;
        Assert.True(AutoCleanupPolicy.Matches(profile, pattern));
        Assert.True(AutoCleanupPolicy.MatchedByPattern(profile, pattern));
        Assert.True(AutoCleanupPolicy.WantClose(cfg, pattern));

        // 不在模式名单，但策略允许自动 / 仅压缩 → 视为命中
        var allow = P(name: "goodapp", path: @"C:\apps\goodapp\goodapp.exe");
        allow.PolicyMode = PolicyMode.AllowAuto;
        allow.HasVisibleWindow = true;
        Assert.True(AutoCleanupPolicy.Matches(profile, allow));
        Assert.False(AutoCleanupPolicy.MatchedByPattern(profile, allow));
        Assert.True(AutoCleanupPolicy.WantClose(cfg, allow));

        // TrimOnly：即使有窗口 + AutoCloseCleanMatches 也降为 L1
        var trim = P(name: "trimapp", path: @"C:\apps\trimapp\trimapp.exe");
        trim.PolicyMode = PolicyMode.TrimOnly;
        trim.HasVisibleWindow = true;
        Assert.True(AutoCleanupPolicy.Matches(profile, trim));
        Assert.False(AutoCleanupPolicy.WantClose(cfg, trim));

        // 开关关闭 → 不关（L1）
        Assert.False(AutoCleanupPolicy.WantClose(new AppConfig { AutoCloseCleanMatches = false }, pattern));
        // 无窗口 → L1
        pattern.HasVisibleWindow = false;
        Assert.False(AutoCleanupPolicy.WantClose(cfg, pattern));
    }
}
