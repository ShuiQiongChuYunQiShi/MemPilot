using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// P1 缺陷回归（v0.30.0）：配置与匹配语义的"看起来生效实际没生效"。
/// </summary>
public class ConfigSemanticsTests
{
    // ---------------- Blacklist 空串 ----------------

    [Fact]
    public void EmptyBlacklistEntry_DoesNotMatchEverything()
    {
        // 旧实现 `p.Name.Contains("")` 恒为 true——配置里一个空项就让全部进程被标黑，
        // 进而让无窗口进程被建议 L4 强杀。
        var detector = new UnusedDetector
        {
            Config = new AppConfig { Blacklist = new List<string> { "", "   ", "realdirty" } }
        };

        var p = new ProcessInfo
        {
            Pid = 999,
            Name = "innocent",
            ExecutablePath = @"C:\apps\innocent.exe",
            StartTime = DateTime.Now.AddHours(-2),
            Category = ProcessCategory.ThirdPartyApp,
        };
        detector.Detect(new List<ProcessInfo> { p }, LowMem(), 0, new HashSet<int>(), new HashSet<int>());

        Assert.False(p.IsBlacklisted, "空串不应把所有进程标黑");
    }

    [Fact]
    public void RealBlacklistEntry_StillMatches()
    {
        var detector = new UnusedDetector
        {
            Config = new AppConfig { Blacklist = new List<string> { "dirtyapp" } }
        };

        var p = new ProcessInfo
        {
            Pid = 998,
            Name = "dirtyapp",
            ExecutablePath = @"C:\apps\dirtyapp.exe",
            StartTime = DateTime.Now.AddHours(-2),
            Category = ProcessCategory.ThirdPartyApp,
        };
        detector.Detect(new List<ProcessInfo> { p }, LowMem(), 0, new HashSet<int>(), new HashSet<int>());

        Assert.True(p.IsBlacklisted);
    }

    private static SystemMemoryInfo LowMem() => new()
    {
        TotalPhysicalBytes = 32L * 1024 * 1024 * 1024,
        AvailablePhysicalBytes = 2L * 1024 * 1024 * 1024,
        TotalCommitLimitBytes = 48L * 1024 * 1024 * 1024,
        TotalCommittedBytes = 40L * 1024 * 1024 * 1024,
    };

    // ---------------- ProtectedNames 匹配语义 ----------------

    [Theory]
    [InlineData("deltaforceclient-win64-shipping")]           // 精确名
    [InlineData("DeltaForceClient-Win64-Shipping")]           // 大小写不同
    [InlineData("DeltaForceClient-Win64-Shipping.exe")]       // 带 .exe
    public void ProtectedName_MatchesAllCommonSpellings(string entry)
    {
        var engine = new ClassificationEngine(new FeedbackStore(TestTmp.Dir));
        var p = new ProcessInfo
        {
            Pid = 4242,
            Name = "DeltaForceClient-Win64-Shipping",
            ExecutablePath = @"F:\WeGameApps\DeltaForce\game.exe",
        };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { entry };

        engine.Classify(p, new Dictionary<int, List<ServiceInfo>>(), names);

        Assert.True(p.IsProtected, $"用户写 {entry} 应当生效");
        Assert.True(p.UserProtected);
    }

    [Fact]
    public void ProtectedPathFragment_Matches()
    {
        var engine = new ClassificationEngine(new FeedbackStore(TestTmp.Dir));
        var p = new ProcessInfo
        {
            Pid = 4243,
            Name = "somegame",
            ExecutablePath = @"F:\WeGameApps\SomeGame\game.exe",
        };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"\WeGameApps\" };

        engine.Classify(p, new Dictionary<int, List<ServiceInfo>>(), names);

        Assert.True(p.IsProtected, "路径片段应当生效");
    }

    [Fact]
    public void UnrelatedProtectedEntry_DoesNotProtect()
    {
        var engine = new ClassificationEngine(new FeedbackStore(TestTmp.Dir));
        var p = new ProcessInfo
        {
            Pid = 4244,
            Name = "innocent",
            ExecutablePath = @"C:\apps\innocent.exe",
        };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "otherthing" };

        engine.Classify(p, new Dictionary<int, List<ServiceInfo>>(), names);

        Assert.False(p.UserProtected);
    }

    // ---------------- RefreshIntervalSeconds 重读 ----------------

    [Fact]
    public void EngineStart_RereadsRefreshInterval()
    {
        // 源码守卫：Start 内必须有重读，否则设置页保存后不生效。
        var src = File.ReadAllText(Path.Combine(
            Directory.GetParent(TestTmp.Dir)!.FullName,
            "src", "MemPilot.Core", "Services", "ResidentEngine.cs"));
        var startIdx = src.IndexOf("public void Start(Func<CancellationToken, Task> refreshAsync)", StringComparison.Ordinal);
        Assert.True(startIdx > 0);
        var body = src[startIdx..Math.Min(src.Length, startIdx + 900)];
        Assert.Contains("_intervalSeconds = Math.Max(3, _config.Config.RefreshIntervalSeconds)", body);
    }
}
