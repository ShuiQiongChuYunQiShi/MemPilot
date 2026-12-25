using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.91.0（程序管理 III）：处置前预览（纯函数）——四条路径（模式自动清理 / 垃圾常驻清扫 /
/// 开机垃圾清理 / 未用候选）与真实执行同口径：开关状态、L3 降级、影子模式、Kill 未放开、安全网关拦截、截断。
/// </summary>
public class PolicyPreviewTests
{
    private static readonly DateTime OldStart = DateTime.Now.AddHours(-2);

    private static ProcessInfo P(int pid, string name, string path, long wsMb = 100,
        ProcessCategory cat = ProcessCategory.ThirdPartyApp, bool window = false)
        => new()
        {
            Pid = pid,
            Name = name,
            ExecutablePath = path,
            StartTime = OldStart,
            Category = cat,
            CategoryReason = cat == ProcessCategory.Bloatware ? "junk_name" : "test",
            HasVisibleWindow = window,
            Memory = new MemoryMetrics
            {
                WorkingSetBytes = wsMb * 1024 * 1024,
                PrivateWorkingSetBytes = wsMb * 1024 * 1024,
                PrivateBytes = wsMb * 1024 * 1024,
            },
        };

    private static DisposalContext Ctx(bool policyOptIn)
        => new()
        {
            ForegroundPid = 0,
            AudioPids = new HashSet<int>(),
            Whitelist = Array.Empty<string>(),
            MinAgeSeconds = 0,
            Now = DateTime.Now,
            PolicyOptIn = policyOptIn,
        };

    private static PolicyPreviewInput Input(
        AppConfig cfg, ModeProfile? profile, IReadOnlyList<ProcessInfo> procs,
        IReadOnlyDictionary<int, StartupEntry>? startup = null,
        IReadOnlyList<UnusedCandidate>? unused = null, int cap = 20)
        => new()
        {
            Processes = procs,
            Config = cfg,
            Profile = profile,
            ForegroundPid = 0,
            AutoContext = Ctx(policyOptIn: true),
            StrictContext = Ctx(policyOptIn: false),
            StartupByPid = startup,
            UnusedCandidates = unused,
            PerSourceCap = cap,
        };

    [Fact]
    public void AutoClean_Disabled_EmitsNothing_AndEnabledEmitsPolicyAndPatternRows()
    {
        var profile = new ModeProfile { CleanPatterns = new List<string> { "junkapp" } };
        var patProc = P(1, "junkapp", @"C:\apps\junkapp\junkapp.exe");
        var allowProc = P(2, "allowapp", @"C:\apps\allowapp\allowapp.exe");
        allowProc.PolicyMode = PolicyMode.AllowAuto;
        var trimProc = P(3, "trimapp", @"C:\apps\trimapp\trimapp.exe", window: true);
        trimProc.PolicyMode = PolicyMode.TrimOnly;
        var wlProc = P(4, "whiteapp", @"C:\apps\whiteapp\whiteapp.exe");
        wlProc.PolicyMode = PolicyMode.Whitelist;
        var procs = new List<ProcessInfo> { patProc, allowProc, trimProc, wlProc };

        // 关闭 → 无行
        var off = PolicyPreview.Build(Input(new AppConfig { AutoCleanupEnabled = false }, profile, procs));
        Assert.DoesNotContain(off.Items, i => i.SourceKey == "autoclean");

        // 开启 + Development + 允许 L3
        var cfg = new AppConfig
        {
            AutoCleanupEnabled = true,
            CurrentMode = AppMode.Development,
            AutoCloseCleanMatches = true,
            ModeProfiles = new Dictionary<AppMode, ModeProfile> { [AppMode.Development] = profile },
        };
        var r = PolicyPreview.Build(Input(cfg, profile, procs));
        var auto = r.Items.Where(i => i.SourceKey == "autoclean").ToList();

        // pattern 命中（AllowClose + 无窗口 → L1）
        var pat = auto.Single(i => i.Pid == 1);
        Assert.Equal(CleanupActionLevel.L1Trim, pat.Action);
        Assert.True(pat.Allowed);
        Assert.Equal("pattern", pat.ReasonId);

        // 策略 AllowAuto 不在名单内也命中，走 L3（有窗口 + AutoCloseCleanMatches）
        var allow = auto.Single(i => i.Pid == 2);
        Assert.Equal(CleanupActionLevel.L1Trim, allow.Action);   // allowProc 无窗口

        // TrimOnly 有窗口：降为 L1，不被策略 L3 拒绝
        var trim = auto.Single(i => i.Pid == 3);
        Assert.Equal(CleanupActionLevel.L1Trim, trim.Action);
        Assert.True(trim.Allowed);
        Assert.Equal(PolicyModes.Trim, trim.ReasonId);

        // 白名单不在名单内 → 不入选（不 opt-in）；若名单命中的白名单进程 → 进门禁后被策略拦
        Assert.DoesNotContain(auto, i => i.Pid == 4);
        var wlPat = P(5, "junkapp3", @"C:\apps\junkapp3\junkapp3.exe");
        wlPat.PolicyMode = PolicyMode.Whitelist;
        var r2 = PolicyPreview.Build(Input(cfg, profile, new List<ProcessInfo> { wlPat }));
        var blocked = Assert.Single(r2.Items, i => i.SourceKey == "autoclean");
        Assert.False(blocked.Allowed);
        Assert.Equal("guard", blocked.BlockId);
        Assert.Equal(DisposalReject.Policy, blocked.Reject);
    }

    [Fact]
    public void JunkSweep_OnlyWhenEnabled_ActionByWindow_AndDimensions()
    {
        var cfgOff = new AppConfig { AutoJunkSweepEnabled = false, MinProcessAgeSeconds = 0 };
        var bloat = P(10, "junkapp", @"C:\apps\junkapp\junkapp.exe", cat: ProcessCategory.Bloatware);
        Assert.DoesNotContain(PolicyPreview.Build(Input(cfgOff, null, new List<ProcessInfo> { bloat })).Items,
            i => i.SourceKey == "junksweep");

        var cfg = new AppConfig { AutoJunkSweepEnabled = true, MinProcessAgeSeconds = 0 };
        var winBloat = P(11, "junkwin", @"C:\apps\junkwin\junkwin.exe", cat: ProcessCategory.Bloatware, window: true);
        var r = PolicyPreview.Build(Input(cfg, null, new List<ProcessInfo> { bloat, winBloat }));
        var sweep = r.Items.Where(i => i.SourceKey == "junksweep").ToList();
        var noWin = sweep.Single(i => i.Pid == 10);
        Assert.Equal(CleanupActionLevel.L1Trim, noWin.Action);
        Assert.True(noWin.Allowed);
        Assert.Equal("exact-name", noWin.ReasonId);
        var win = sweep.Single(i => i.Pid == 11);
        Assert.Equal(CleanupActionLevel.L3GracefulClose, win.Action);
    }

    [Fact]
    public void StartupJunk_ShadowKillDisabled_AndEnabled_ReportMatchesExecutableActionsSemantics()
    {
        var proc = P(20, "junkapp", @"C:\apps\junkapp\junkapp.exe", cat: ProcessCategory.Bloatware);
        var entry = new StartupEntry { Id = "run|hkcu|run|junkapp", Name = "junkapp", Source = StartupSource.RunKey };
        var byPid = new Dictionary<int, StartupEntry> { [20] = entry };

        // 影子 + 未放开 Kill → kill_disabled（不可执行）
        var shadowNoKill = new AppConfig
        {
            StartupJunkPolicyEnabled = true, StartupJunkShadowMode = true,
            StartupJunkAllowKill = false, MinProcessAgeSeconds = 0,
        };
        var a = PolicyPreview.Build(Input(shadowNoKill, null, new List<ProcessInfo> { proc }, byPid));
        var row = Assert.Single(a.Items, i => i.SourceKey == "startupjunk");
        Assert.Equal(CleanupActionLevel.L4ForceKill, row.Action);
        Assert.False(row.Allowed);
        Assert.Equal("kill_disabled", row.BlockId);
        Assert.True(row.Shadow);

        // 影子 + 放开 Kill → 允许（但 Shadow=true，VM 显示「影子记录不执行」）
        var shadowKill = new AppConfig
        {
            StartupJunkPolicyEnabled = true, StartupJunkShadowMode = true,
            StartupJunkAllowKill = true, MinProcessAgeSeconds = 0,
        };
        var b = PolicyPreview.Build(Input(shadowKill, null, new List<ProcessInfo> { proc }, byPid));
        var rowB = Assert.Single(b.Items, i => i.SourceKey == "startupjunk");
        Assert.True(rowB.Allowed);
        Assert.Equal("", rowB.BlockId);
        Assert.True(rowB.Shadow);

        // 非影子 + 放开 Kill → 将执行
        var live = new AppConfig
        {
            StartupJunkPolicyEnabled = true, StartupJunkShadowMode = false,
            StartupJunkAllowKill = true, MinProcessAgeSeconds = 0,
        };
        var c = PolicyPreview.Build(Input(live, null, new List<ProcessInfo> { proc }, byPid));
        var rowC = Assert.Single(c.Items, i => i.SourceKey == "startupjunk");
        Assert.True(rowC.Allowed);
        Assert.False(rowC.Shadow);

        // 未启用 → 无行
        var off = new AppConfig { StartupJunkPolicyEnabled = false, MinProcessAgeSeconds = 0 };
        Assert.DoesNotContain(PolicyPreview.Build(Input(off, null, new List<ProcessInfo> { proc }, byPid)).Items,
            i => i.SourceKey == "startupjunk");
    }

    [Fact]
    public void UnusedCandidates_AlwaysListed_GuardVerdictAndWhitelistBlocked()
    {
        var cfg = new AppConfig { MinProcessAgeSeconds = 0 };
        var normal = P(30, "bgsvc", @"C:\apps\bgsvc\bgsvc.exe", cat: ProcessCategory.BackgroundService);
        var whitelisted = P(31, "keepbg", @"C:\apps\keepbg\keepbg.exe", cat: ProcessCategory.BackgroundService);
        whitelisted.PolicyMode = PolicyMode.Whitelist;
        var unused = new List<UnusedCandidate>
        {
            new() { Process = normal, SuggestedLevel = CleanupActionLevel.L1Trim },
            new() { Process = whitelisted, SuggestedLevel = CleanupActionLevel.L1Trim },
        };
        var r = PolicyPreview.Build(Input(cfg, null, new List<ProcessInfo> { normal, whitelisted }, unused: unused));
        var rows = r.Items.Where(i => i.SourceKey == "unused").ToList();
        Assert.Equal(2, rows.Count);
        var ok = rows.Single(i => i.Pid == 30);
        Assert.True(ok.Allowed);
        var blocked = rows.Single(i => i.Pid == 31);
        Assert.False(blocked.Allowed);
        Assert.Equal(DisposalReject.Policy, blocked.Reject);
    }

    [Fact]
    public void Autoclean_TruncatesAtPerSourceCap_AndReportsTotal()
    {
        var profile = new ModeProfile { CleanPatterns = new List<string> { "junkapp" } };
        var procs = Enumerable.Range(1, 5)
            .Select(i => P(i, $"junkapp{i}", $@"C:\apps\junkapp{i}\junkapp{i}.exe")).ToList();
        var cfg = new AppConfig
        {
            AutoCleanupEnabled = true,
            CurrentMode = AppMode.Development,
            MinProcessAgeSeconds = 0,
        };
        var r = PolicyPreview.Build(Input(cfg, profile, procs, cap: 2));
        Assert.Equal(2, r.Items.Count(i => i.SourceKey == "autoclean"));
        Assert.True(r.Truncated);
        Assert.True(r.Total >= 5);
    }
}
