using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 游戏保护回归测试（v0.29.0）。
///
/// 事故背景（2026-11-30）：用户选了「娱乐模式」打三角洲行动，MemPilot 仍在
/// 16:57 压缩了 91 个进程（含游戏本体），导致 4 分钟断网。
/// 根因是四个独立缺陷叠加，本文件逐条钉住，防止任何一条回退。
/// </summary>
public class GameProtectionTests
{
    private static ProcessInfo Proc(
        string name, string path = @"C:\Program Files\Vendor\app.exe",
        ProcessCategory category = ProcessCategory.ThirdPartyApp,
        bool hasWindow = false, double cpu = 0, bool audio = false,
        int pid = 1000, double ageHours = 5)
        => new()
        {
            Pid = pid,
            Name = name,
            ExecutablePath = path,
            Category = category,
            HasVisibleWindow = hasWindow,
            AudioActive = audio,
            StartTime = DateTime.Now.AddHours(-ageHours),
            Memory = new MemoryMetrics { CpuPercent = cpu, PrivateWorkingSetBytes = 200L * 1024 * 1024 },
        };

    // ================= 缺陷 1：ProtectedNames 全局生效 =================

    [Fact]
    public void UserProtectedName_IsProtected_RegardlessOfCategory()
    {
        // 事故根因：ProtectedNames 只在 SystemShellNames 分支里检查，
        // 用户加的游戏进程名完全无效。
        var engine = new ClassificationEngine(new FeedbackStore(TestTmp.Dir));
        var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "deltaforceclient-win64-shipping"
        };
        var p = Proc("DeltaForceClient-Win64-Shipping",
            @"C:\Program Files\SomeVendor\df.exe",
            ProcessCategory.ThirdPartyApp);

        engine.Classify(p, new Dictionary<int, List<ServiceInfo>>(), protectedNames);

        Assert.True(p.IsProtected, "用户保护名单必须对所有进程生效，不只是系统外壳");
        Assert.True(p.UserProtected, "应标记为用户保护，与系统强制保护区分");
    }

    [Fact]
    public void UserProtectedName_BlocksTrim()
    {
        var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "wegame" };
        var engine = new ClassificationEngine(new FeedbackStore(TestTmp.Dir));
        var p = Proc("wegame", @"C:\Program Files\WeGame\wegame.exe");
        engine.Classify(p, new Dictionary<int, List<ServiceInfo>>(), protectedNames);

        bool safe = TrimSelection.IsSafe(p, foregroundPid: 0, new HashSet<int>(), DateTime.Now);
        Assert.False(safe, "被用户保护的进程绝不能被 trim");
    }

    // ================= 缺陷 2：游戏分类 =================

    [Theory]
    [InlineData("DeltaForceClient-Win64-Shipping", @"F:\WeGameApps\DeltaForce\game.exe")]
    [InlineData("SomeGame-Win64-Shipping", @"C:\Games\SomeGame\game.exe")]
    [InlineData("game", @"D:\SteamLibrary\steamapps\common\X\game.exe")]
    [InlineData("AnyApp", @"C:\WeGameApps\Anything\app.exe")]
    public void GameProcess_IsClassifiedAsGame(string name, string path)
    {
        var engine = new ClassificationEngine(new FeedbackStore(TestTmp.Dir));
        var p = Proc(name, path);
        engine.Classify(p, new Dictionary<int, List<ServiceInfo>>(), new HashSet<string>());

        Assert.Equal(ProcessCategory.Game, p.Category);
    }

    [Fact]
    public void GameWithTencentSignature_IsGameNotLauncher()
    {
        // 事故根因：publisher:tencent → GameLauncher 在游戏判定之前命中，
        // 游戏本体永远拿不到 Game 分类。
        var engine = new ClassificationEngine(new FeedbackStore(TestTmp.Dir));
        var p = Proc("DeltaForceClient-Win64-Shipping", @"F:\WeGameApps\DeltaForce\game.exe");
        p.IsSigned = true;
        p.SignatureVerified = true;
        p.SignatureSubject = "Tencent Technology (Shenzhen) Company Limited";

        engine.Classify(p, new Dictionary<int, List<ServiceInfo>>(), new HashSet<string>());

        Assert.Equal(ProcessCategory.Game, p.Category);
    }

    [Fact]
    public void GameProcess_IsNeverTrimmed()
    {
        var p = Proc("SomeGame-Win64-Shipping", @"C:\Games\X\game.exe", ProcessCategory.Game);
        Assert.False(TrimSelection.IsSafe(p, 0, new HashSet<int>(), DateTime.Now));
    }

    // ================= 缺陷 3：反作弊通用模式 =================

    [Theory]
    [InlineData("SGuardSvc64")]
    [InlineData("SGuardUpdate")]
    [InlineData("AnyAntiCheatSvc")]
    [InlineData("Vanguard")]
    [InlineData("BattlEyeSvc")]
    [InlineData("EasyAntiCheat_EOS")]
    [InlineData("mhyprot2")]
    public void AntiCheatNamePatterns_AreProtected(string name)
    {
        // 事故根因：硬编码名单只有 8 个名字，同族/新版本反作弊全部漏掉。
        var engine = new ClassificationEngine(new FeedbackStore(TestTmp.Dir));
        var p = Proc(name, @"C:\Program Files\Game\ac.exe");
        engine.Classify(p, new Dictionary<int, List<ServiceInfo>>(), new HashSet<string>());

        Assert.Equal(ProcessCategory.AntiCheat, p.Category);
        Assert.True(p.IsProtected);
        Assert.False(TrimSelection.IsSafe(p, 0, new HashSet<int>(), DateTime.Now));
    }

    // ================= 缺陷 4：游戏态判定（不依赖全屏） =================

    [Fact]
    public void GameActive_ForegroundGame_EvenWindowed()
    {
        // 事故根因：FloorTrim 只看 ForegroundFullscreen。窗口化/无边框全屏时为 false，
        // 于是游戏运行中照样压缩。
        var procs = new List<ProcessInfo>
        {
            Proc("SomeGame-Win64-Shipping", @"C:\Games\X\game.exe",
                ProcessCategory.Game, hasWindow: true, cpu: 2, pid: 42),
        };
        Assert.True(TrimSelection.IsGameActive(procs, foregroundPid: 42),
            "前台是游戏时必须判定为游戏活跃，哪怕不是独占全屏");
    }

    [Fact]
    public void GameActive_BackgroundGameWithHighCpu()
    {
        var procs = new List<ProcessInfo>
        {
            Proc("SomeGame-Win64-Shipping", @"C:\Games\X\game.exe",
                ProcessCategory.Game, cpu: 30, pid: 42),
            Proc("explorer", @"C:\Windows\explorer.exe", ProcessCategory.SystemService, pid: 1),
        };
        Assert.True(TrimSelection.IsGameActive(procs, foregroundPid: 1));
    }

    [Fact]
    public void GameActive_AntiCheatBusy_Counts()
    {
        var procs = new List<ProcessInfo>
        {
            Proc("SGuard64", @"C:\Program Files\ACE\SGuard64.exe", ProcessCategory.AntiCheat, cpu: 8),
        };
        Assert.True(TrimSelection.IsGameActive(procs, foregroundPid: 0));
    }

    [Fact]
    public void GameActive_NoGame_IsFalse()
    {
        var procs = new List<ProcessInfo>
        {
            Proc("chrome", @"C:\Program Files\Chrome\chrome.exe", ProcessCategory.ThirdPartyApp, cpu: 20),
            Proc("explorer", @"C:\Windows\explorer.exe", ProcessCategory.SystemService, pid: 1),
        };
        Assert.False(TrimSelection.IsGameActive(procs, foregroundPid: 1),
            "没有游戏时不应误判，否则正常压缩会被永久跳过");
    }

    [Fact]
    public void GameActive_GpuSignal_Counts()
    {
        var procs = new List<ProcessInfo>
        {
            Proc("SomeGame-Win64-Shipping", @"C:\Games\X\game.exe", ProcessCategory.Game, cpu: 1, pid: 42),
        };
        var gpu = new Dictionary<int, double> { [42] = 45.0 };
        Assert.True(TrimSelection.IsGameActive(procs, 0, gpu));
    }

    // ================= v0.29.1：游戏态收紧而非一刀切 =================

    [Fact]
    public void GameRunning_SafeSetStillExcludesGameAndSystem()
    {
        // 用户想法：游戏模式下仍可压"非系统非游戏"的后台。
        // 前提是安全子集本身就把游戏/反作弊/系统排除干净——这里钉住这个前提。
        var procs = new List<ProcessInfo>
        {
            Proc("SomeGame-Win64-Shipping", @"C:\Games\X\game.exe", ProcessCategory.Game, cpu: 30, pid: 42),
            Proc("SGuard64", @"C:\Program Files\ACE\SGuard64.exe", ProcessCategory.AntiCheat, cpu: 5, pid: 43),
            Proc("svchost", @"C:\Windows\System32\svchost.exe", ProcessCategory.SystemService, pid: 44),
            Proc("wpsupdate", @"C:\Program Files\WPS\wpsupdate.exe", ProcessCategory.Bloatware, pid: 45),
        };

        var safe = TrimSelection.BuildSafeTrimSet(procs, foregroundPid: 42, new HashSet<int>());

        Assert.DoesNotContain(safe, p => p.Category == ProcessCategory.Game);
        Assert.DoesNotContain(safe, p => p.Category == ProcessCategory.AntiCheat);
        Assert.DoesNotContain(safe, p => p.Category == ProcessCategory.SystemService);
        // 纯后台垃圾仍可被压——这正是"游戏模式下也能回收"的依据
        Assert.Contains(safe, p => p.Name == "wpsupdate");
    }

    [Fact]
    public void GameGuard_ThresholdsAreStricterThanNormal()
    {
        // 游戏态额外收紧：无窗口 + CPU<1% + IO<256KB/s，数量上限 5
        Assert.Equal(5, ResidentEngine.FloorGameTake);
        Assert.True(ResidentEngine.FloorGameTake < ResidentEngine.FloorMildTake,
            "游戏态上限必须比平时更保守");

        // v0.30.0：收紧逻辑收敛到 TightenForGame，阈值来自 DisposalContext（单一来源）
        var src = Read("MemPilot.Core", "Services", "ResidentEngine.Pressure.cs");
        Assert.Contains("FloorGameTake", src);
        Assert.Contains("TightenForGame", src);
        Assert.Equal(1.0, DisposalContext.GameActiveMaxCpuPercent);
        Assert.Equal(256 * 1024, DisposalContext.GameActiveMaxIoBytesPerSec);
    }

    [Fact]
    public void GameGuard_CriticalTierStillForcesTrim()
    {
        // 危急档（<1.5GB）不能因为游戏在跑就跳过——不压会 OOM
        var src = Read("MemPilot.Core", "Services", "ResidentEngine.Pressure.cs");
        Assert.Contains("floor_trim.critical_during_game", src);
        Assert.Contains("tier == FloorTier.Critical", src);
    }

    // ================= 缺陷 5：审计可追溯 =================
    [Fact]
    public void TrimWorkingSets_AuditIncludesProcessNames()
    {
        // 事故根因：L1TrimAll 审计 Details 为空，线上无法判断压了谁。
        // 这里只断言 CleanupEngine 的源码包含名单写入（执行需要真实进程）。
        var src = Read("MemPilot.Core", "Services", "CleanupEngine.cs");
        Assert.Contains("trimmedNames.Add", src);
        Assert.Contains("Details = BuildTrimDetails", src);
        Assert.Contains("BuildTrimDetails", src);
    }

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(
            new[] { Directory.GetParent(TestTmp.Dir)!.FullName, "src" }.Concat(parts).ToArray()));
}
