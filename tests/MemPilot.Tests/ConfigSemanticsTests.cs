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

    // ---------------- v0.31.0：配置项"真的被读"守卫 ----------------

    /// <summary>
    /// 反射遍历 AppConfig 的每个公开属性，断言它在 Models.cs 之外的源码里至少出现一次。
    ///
    /// 存在理由：v0.30.0 时有 7 个配置项只存在于模型里，代码从不读——其中
    /// <c>AutoOptimizeEnabled</c> 甚至已经以 <c>true</c> 写进了用户的 config.json，
    /// 用户以为开了，实际什么都没发生。这类缺陷编译不报错、测试不红、只有逐行看才发现。
    ///
    /// 例外必须显式列在 <see cref="AllowedUnused"/> 里并说明原因，不允许悄悄放过。
    /// </summary>
    [Fact]
    public void EveryConfigProperty_IsReadSomewhere()
    {
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var srcRoot = Path.Combine(root, "src");
        var sources = Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Replace('\\', '/').Contains("/obj/")
                        && !p.Replace('\\', '/').Contains("/bin/")
                        && !p.EndsWith("Models.cs", StringComparison.OrdinalIgnoreCase))
            .Select(File.ReadAllText)
            .ToList();
        var haystack = string.Join("\n", sources);

        var unused = typeof(AppConfig).GetProperties()
            .Where(p => p.CanRead && p.CanWrite)
            .Select(p => p.Name)
            .Where(name => !AllowedUnused.ContainsKey(name))
            .Where(name => !System.Text.RegularExpressions.Regex.IsMatch(haystack, @"\b" + name + @"\b"))
            .ToList();

        Assert.True(unused.Count == 0,
            "以下配置项在 Models.cs 之外从未被读取（定义了却不生效）：\n  "
            + string.Join("\n  ", unused));
    }

    /// <summary>
    /// 已知的"故意不读"配置项。新增项必须写清原因。
    /// 注意：v0.31.0 起 AutoOptimize* 五项与 AiModeMin* 两项已全部接线，不在此列。
    /// </summary>
    private static readonly Dictionary<string, string> AllowedUnused = new()
    {
        // 纯展示/兼容字段：由 XAML 直接绑定或在 UI 侧写入，Core 不读
        ["ProcessColumnWidths"] = "XAML 直接绑定的列宽",
        ["ProcessHiddenColumns"] = "XAML 直接绑定的隐藏列",
        ["CompactTop"] = "UI 紧凑模式排版",
        ["CompactLeft"] = "UI 紧凑模式排版",
        ["Language"] = "仅 UiStrings 在 App 层读，Core 不碰",
        ["FirstRunNoticeDismissed"] = "首启提示标记，只在 App 层读",
        ["OnlineLookupApiKey"] = "由 ConfigStore 加密读写，属性名不出现在 Core",
    };

    // ---------------- v0.31.0：AutoMemoryScheduler 行为 ----------------

    [Fact]
    public void AutoOptimize_Disabled_DoesNothing()
    {
        var cfg = new AppConfig { AutoOptimizeEnabled = false, AutoOptimizeOnLowMemory = true, AutoOptimizeThresholdPercent = 50 };
        var d = AutoMemoryScheduler.Decide(cfg, availablePercent: 5, DateTime.UtcNow, DateTime.MinValue);
        Assert.False(d.ShouldRun);
    }

    [Fact]
    public void AutoOptimize_LowMemory_RunsImmediately()
    {
        var cfg = new AppConfig { AutoOptimizeEnabled = true, AutoOptimizeOnLowMemory = true, AutoOptimizeThresholdPercent = 20 };
        var d = AutoMemoryScheduler.Decide(cfg, availablePercent: 12, DateTime.UtcNow, DateTime.MinValue);
        Assert.True(d.ShouldRun);
        Assert.Contains("阈值", d.Reason);
    }

    [Fact]
    public void AutoOptimize_LowMemory_RespectsCooldown()
    {
        var cfg = new AppConfig { AutoOptimizeEnabled = true, AutoOptimizeOnLowMemory = true, AutoOptimizeThresholdPercent = 20 };
        var now = DateTime.UtcNow;
        var d = AutoMemoryScheduler.Decide(cfg, availablePercent: 12, now, now.AddMinutes(-1));
        Assert.False(d.ShouldRun);   // 1 分钟前刚跑过，冷却 5 分钟
    }

    [Fact]
    public void AutoOptimize_Interval_RunsWhenDue()
    {
        var cfg = new AppConfig
        {
            AutoOptimizeEnabled = true,
            AutoOptimizeOnLowMemory = false,
            AutoOptimizeIntervalEnabled = true,
            AutoOptimizeIntervalMinutes = 30,
        };
        var now = DateTime.UtcNow;
        Assert.True(AutoMemoryScheduler.Decide(cfg, 80, now, now.AddMinutes(-31)).ShouldRun);
        Assert.False(AutoMemoryScheduler.Decide(cfg, 80, now, now.AddMinutes(-10)).ShouldRun);
        Assert.True(AutoMemoryScheduler.Decide(cfg, 80, now, DateTime.MinValue).ShouldRun);   // 从未跑过
    }

    [Fact]
    public void AutoOptimize_NoTriggerConfigured_DoesNothing()
    {
        var cfg = new AppConfig
        {
            AutoOptimizeEnabled = true,
            AutoOptimizeOnLowMemory = false,
            AutoOptimizeIntervalEnabled = false,
        };
        Assert.False(AutoMemoryScheduler.Decide(cfg, 5, DateTime.UtcNow, DateTime.MinValue).ShouldRun);
    }

    // ---------------- v0.31.0：UnusedNoIoSeconds 接线 ----------------

    [Fact]
    public void UnusedNoIoSeconds_ConvertsToObservationCount()
    {
        // 60 秒 / 10 秒刷新 = 6 次；与 RequiredIdleObservations 取 max。
        var detector = new UnusedDetector
        {
            Config = new AppConfig
            {
                RefreshIntervalSeconds = 10,
                UnusedNoIoSeconds = 60,
                RequiredIdleObservations = 3,
            }
        };
        Assert.Equal(6, detector.RequiredIdleObservations());
    }

    [Fact]
    public void UnusedNoIoSeconds_LargerThanDefaultObservations_Wins()
    {
        var detector = new UnusedDetector
        {
            Config = new AppConfig
            {
                RefreshIntervalSeconds = 5,
                UnusedNoIoSeconds = 120,       // 120/5 = 24 次
                RequiredIdleObservations = 6,
            }
        };
        Assert.Equal(24, detector.RequiredIdleObservations());
    }
}
