using System.Text.RegularExpressions;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.43.0：**EcoQoS 判定的第一份测试覆盖** + **拒绝原因映射的完备性守卫**。
///
/// ## 为什么需要 IsEcoQosSafe 的测试
/// 它从 v0.31.0 上线起就是 <c>private</c>，**零测试覆盖**——这个"够不够闲"的判定
/// 从来没被单独验证过。而它决定的是**持久状态改变**：给它判"够闲"的进程会被打上
/// EcoQoS + MEMORY_PRIORITY_VERY_LOW，只有进程重启才复位。
///
/// 缺陷现场（2026-12-07 真机）：`wetype_server` 的 Private 632 MB / WorkingSet 183 MB。
/// 输入法引擎天然没有窗口、CPU 极低——正好通过原有全部判据。
///
/// ## 为什么需要 DisposalReject 映射守卫
/// `TrimSelection.ExplainUnsafe` 的 switch 有 `_ => TrimReject.InUse` 兜底，
/// 所以**新增一个 DisposalReject 值却忘了补映射，编译不会报错**——
/// `/api/plan` 的 <c>excluded.byReason</c> 会把它静默报成 "inUse"（正在忙），
/// 诊断信息失真。这是"兜底分支吃掉新枚举值"的典型。
///
/// 反例就在本仓库：v0.40.1 加 NetworkInfra 时补了映射；v0.41.0 加 MultiProcessApp 时也补了。
/// 两次都是人工记得。这条守卫把"记得"变成"编译器之外的机械检查"。
/// </summary>
public class EcoQosAndRejectMappingTests
{
    private static string RepoRoot() => Directory.GetParent(TestTmp.Dir)!.FullName;

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    /// <summary>构造一个"最像可以降优先级"的后台进程：无窗口、零 CPU、零 IO、非工作用途。</summary>
    private static ProcessInfo Idle(string name, WorkloadKind workload = WorkloadKind.Other,
        bool visible = false, double cpu = 0, long io = 0)
        => new()
        {
            Pid = 8000,
            Name = name,
            ExecutablePath = $@"C:\Program Files\Vendor\{name}.exe",
            Category = ProcessCategory.ThirdPartyApp,
            Workload = workload,
            HasVisibleWindow = visible,
            StartTime = DateTime.Now.AddDays(-1),
            Memory = new MemoryMetrics
            {
                CpuPercent = cpu,
                IoReadRateBytesPerSec = io / 2,
                IoWriteRateBytesPerSec = io / 2,
            },
        };

    // ================= IsEcoQosSafe：输入法必须被排除 =================

    [Theory]
    [InlineData("wetype_server")]
    [InlineData("wetype_renderer")]
    [InlineData("wetype_service")]
    public void InputMethod_NeverGetsEcoQos(string name)
    {
        // 这是独立于 DisposalGuard 的最后防线：即使有调用点绕过 guard
        // 直接把进程塞进 TrimWorkingSets，这里也不会给它降优先级。
        Assert.False(CleanupEngine.IsEcoQosSafe(Idle(name)),
            $"{name} 是输入法组件，EcoQoS 会让它长期被调度器排到最后");
    }

    [Fact]
    public void OrdinaryIdleBackground_CanGetEcoQos()
    {
        // 修复不能过头：真正闲置的普通后台仍应被允许降优先级——
        // 这是减少"压了又长回来"循环的主要手段。
        Assert.True(CleanupEngine.IsEcoQosSafe(Idle("somebackgroundapp")));
    }

    [Fact]
    public void VisibleProcess_StillBlocked()
    {
        // 既有判据不能被新加的检查挤掉
        Assert.False(CleanupEngine.IsEcoQosSafe(Idle("somebackgroundapp", visible: true)));
    }

    [Fact]
    public void BusyProcess_StillBlocked()
    {
        // CPU 1% 门槛（复用游戏态收紧档）
        Assert.False(CleanupEngine.IsEcoQosSafe(Idle("somebackgroundapp", cpu: 1.0)));
    }

    [Fact]
    public void IoBusyProcess_StillBlocked()
    {
        // IO 256KB/s 门槛
        Assert.False(CleanupEngine.IsEcoQosSafe(
            Idle("somebackgroundapp", io: DisposalContext.GameActiveMaxIoBytesPerSec)));
    }

    [Theory]
    [InlineData(WorkloadKind.Work)]
    [InlineData(WorkloadKind.Ai)]
    [InlineData(WorkloadKind.Entertainment)]
    public void UsedWorkloads_StillBlocked(WorkloadKind workload)
    {
        // 用途是工作/娱乐/AI 的进程哪怕暂时闲着也别降优先级——用户随时会切回去
        Assert.False(CleanupEngine.IsEcoQosSafe(Idle("someapp", workload)));
    }

    [Fact]
    public void NetworkInfra_CanStillGetEcoQos_NoDoubleProtectionNeeded()
    {
        // 记录一个**已知边界**：IsEcoQosSafe 不检查网络基础设施，
        // 因为正常路径上它们已被 DisposalGuard 挡住，进不了候选集。
        // 这条断言的价值是：如果将来有人把这两层搞混（以为 IsEcoQosSafe 也挡网络，
        // 于是放松了 guard），这条会提醒他"不，EcoQoS 层本来就没这道检查"。
        Assert.True(CleanupEngine.IsEcoQosSafe(Idle("FlClashCore")));
    }

    // ================= 映射完备性：每个 DisposalReject 都要有显式 arm =================

    [Fact]
    public void EveryDisposalReject_HasExplicitTrimMapping()
    {
        // 读源码而不是反射调用：ExplainUnsafe 需要构造具体的违规场景才能覆盖每个值，
        // 而"有没有写这个 arm"是个静态事实，读源码最直接、也最不容易假绿。
        var src = Read("src", "MemPilot.Core", "Services", "TrimSelection.cs");

        // 只看 switch 表达式内部，避免把注释里的枚举名也算进去
        int start = src.IndexOf("return v.Reason switch", StringComparison.Ordinal);
        Assert.True(start > 0, "TrimSelection.ExplainUnsafe 里的 switch 表达式不见了——守卫需要更新");

        int end = src.IndexOf("};", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var switchBody = src[start..end];

        var missing = new List<string>();
        foreach (var value in Enum.GetValues<DisposalReject>())
        {
            // None 是"放行"，不会出现在拒绝 switch 里
            if (value == DisposalReject.None) continue;
            if (!switchBody.Contains($"DisposalReject.{value}", StringComparison.Ordinal))
                missing.Add(value.ToString());
        }

        Assert.True(missing.Count == 0,
            "下列 DisposalReject 值没有在 TrimSelection 里显式映射，会被 `_ =>` 兜底静默吞掉"
            + "（/api/plan 的 byReason 会报成 inUse）：\n  " + string.Join("\n  ", missing));
    }

    [Fact]
    public void InputMethod_MapsToCategory_NotInUse()
    {
        // 语义守卫：输入法不是"正在忙"（暂缓），是"根本不该动"（分类保护）。
        // 报成 inUse 会让人以为"等它闲下来就能压"——那是错的。
        var src = Read("src", "MemPilot.Core", "Services", "TrimSelection.cs");
        int start = src.IndexOf("return v.Reason switch", StringComparison.Ordinal);
        int end = src.IndexOf("};", start, StringComparison.Ordinal);
        var switchBody = src[start..end];

        var m = Regex.Match(switchBody, @"DisposalReject\.InputMethod\s*=>\s*TrimReject\.(\w+)");
        Assert.True(m.Success, "找不到 DisposalReject.InputMethod 的映射 arm");
        Assert.Equal("Category", m.Groups[1].Value);
    }

    // ================= 保护链路完整性：guard 与 EcoQoS 两层都在 =================

    [Fact]
    public void InputMethodProtection_ExistsInBothLayers()
    {
        // 单层保护不够：guard 挡候选集，EcoQoS 挡"已进候选"的情况。
        // 两层都要有，任何一层缺失都能被单独绕过。
        var guard = Read("src", "MemPilot.Core", "Services", "DisposalGuard.cs");
        Assert.Contains("IsInputMethod(p.Name)", guard);
        Assert.Contains("DisposalReject.InputMethod", guard);

        var cleanup = Read("src", "MemPilot.Core", "Services", "CleanupEngine.cs");
        Assert.Contains("DisposalGuard.IsInputMethod", cleanup);
    }

    // ================= CLI 入口必须零副作用 =================

    [Fact]
    public void AppXaml_HasNoStartupUri()
    {
        // 缺陷现场（2026-12-07，真机复现）：
        // `MemPilot.exe --version` 会**改写用户的 junk-rules.json**。
        //
        // 根因：App.xaml 有 StartupUri="MainWindow.xaml"。WPF 在 OnStartup 返回后
        // **无条件**实例化窗口。CLI 分支虽然都 `Shutdown(0); return;`，但 Shutdown
        // 只把关闭排进 Dispatcher 队列，窗口创建先于它执行：
        //   MainWindow → MainViewModel → JunkRuleSet.LoadOrCreate(生产目录) → 写盘
        //
        // v0.43.0 给 LoadOrCreate 加了规则迁移（旧 schema 会写回文件），
        // 于是"只读"的 --version 变成了"改用户规则"。副作用从一开始就存在，
        // 只是以前 LoadOrCreate 最多写一份默认文件，没人注意到。
        //
        // 守卫方式：App.xaml 里不允许出现 StartupUri 属性（注释里提到是允许的——
        // 那是给未来读者的解释，不产生行为）。
        var xaml = Read("src", "MemPilot.App", "App.xaml");
        // 只检查实际标记，不检查注释——否则解释性注释里提到 StartupUri 会造成假红
        //（这正是本项目反复踩的"文本 Contains 守卫误命中注释"的坑）。
        var withoutComments = Regex.Replace(xaml, @"<!--.*?-->", "", RegexOptions.Singleline);
        Assert.DoesNotContain("StartupUri=", withoutComments);
    }

    [Fact]
    public void OnStartup_CreatesWindowExplicitly()
    {
        // 移除 StartupUri 后必须有人创建窗口，否则 GUI 启动是一片空白。
        var app = Read("src", "MemPilot.App", "App.xaml.cs");
        Assert.Contains("new MainWindow()", app);
        Assert.Contains("window.Show()", app);

        // 而且必须在 CLI 分支之后（那些分支都 return 了，走不到这里）。
        int lastCliReturn = app.LastIndexOf("RunConsoleMode(args2);", StringComparison.Ordinal);
        int show = app.IndexOf("window.Show()", StringComparison.Ordinal);
        Assert.True(lastCliReturn > 0 && show > lastCliReturn,
            "窗口创建必须在所有 CLI 分支之后——否则 CLI 入口又会构造 MainViewModel");
    }
}
