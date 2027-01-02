using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.43.0（P1）：**输入法组件不得被自动压缩**。
///
/// ## 缺陷现场（2026-12-07 真机实测）
/// 用户报告"用微信输入法有时候感觉它很卡"。查下来 MemPilot 当天零处置
/// （决策日志 10 条全是提示/跳过，审计只有 1 条会话基线），但暴露出一个真实缺口：
///
/// <code>
/// wetype_server    Private 632 MB / WorkingSet 183 MB   ← 449 MB 被换出到页面文件
/// wetype_service   内存优先级 NORMAL(5)
/// wetype_renderer  内存优先级 NORMAL(5)
/// wetype_server    内存优先级 LOW(2)                    ← 只有引擎被降级
/// </code>
///
/// wetype_server 的画像：`ThirdPartyApp` + **无窗口** + CPU 常低于 5% + 不在已有多进程清单里
/// → 完美符合"可以压缩"。而输入法引擎的工作集被换出后，**每一次击键**都要从页面文件
/// 把候选词模型读回来，表现为"打字卡"。
///
/// ## 与 v0.40.1 网络内核是同一个机理
/// 压缩 → 热路径读回 → 体感卡顿。差别只在热路径是什么：
/// 网络内核是"收发包"，输入法是"敲键盘"。
///
/// ## 根因
/// 输入法此前只有 <see cref="LongResidentAdvisor.IsSuspendUnsafe"/> 挡**挂起**，
/// 压缩路径（L1Trim，所有自动兜底的主力动作）**完全没有防护**。
/// 而 <see cref="CleanupEngine.IsEcoQosSafe"/> 只看"有没有可见窗口"——
/// 输入法后台服务天然没有窗口，会被打上 EcoQoS + MEMORY_PRIORITY_VERY_LOW
/// （持久状态改变，进程重启才复位）。
///
/// ## 收录边界
/// 保护**引擎/渲染器/管理服务/主程序**。**不保护更新器** `wetype_update`——
/// 它才是"为了自己活着而活着"的那个（实测空转 4.2 小时烧 105.8s CPU、70 线程），
/// 清理它不影响打字。
/// </summary>
public class InputMethodProtectionTests
{
    private static readonly DateTime Now = DateTime.Now;   // 本地时间：TrimSelection 的 MinAgeSeconds 用 DateTime.Now 比较

    private static ProcessInfo P(string name, double cpu = 0, long ioPerSec = 0,
        bool visible = false, ProcessCategory cat = ProcessCategory.ThirdPartyApp,
        WorkloadKind workload = WorkloadKind.Other)
        => new()
        {
            Pid = 7000,
            Name = name,
            ExecutablePath = $@"C:\Program Files\Tencent\WeType\{name}.exe",
            Category = cat,
            Workload = workload,
            HasVisibleWindow = visible,
            // 用**真实的当前时间**往回推一天。
            // 固定时刻（如 2026-12-07 12:00 本地）在 CI 的 UTC runner 上会算成"刚启动"
            // （MinAgeSeconds=300 门槛）→ 进程被排除 → Contains 断言在 CI 红、本地绿。
            // 这是"拿固定时刻当时间基准"的典型假绿/假红（v0.40.1 踩过）。
            StartTime = DateTime.Now.AddDays(-1),
            Memory = new MemoryMetrics
            {
                CpuPercent = cpu,
                IoReadRateBytesPerSec = ioPerSec / 2,
                IoWriteRateBytesPerSec = ioPerSec / 2,
            },
        };

    private static DisposalContext Ctx(bool manual = false)
        => new()
        {
            ForegroundPid = 1,
            AudioPids = new HashSet<int>(),
            MinAgeSeconds = 0,
            Now = Now,
            ManualOverride = manual,
        };

    // ================= 核心守卫：自动路径必须拒绝 =================

    [Theory]
    [InlineData("wetype_server")]      // 输入法引擎——打字路径的核心
    [InlineData("wetype_renderer")]    // 候选窗渲染器
    [InlineData("wetype_service")]     // 管理服务
    [InlineData("wetype")]             // 主程序
    [InlineData("sogouimebs")]         // 搜狗拼音引擎
    [InlineData("BaiduPinyinIME")]     // 百度输入法
    [InlineData("iFlyIME")]            // 讯飞输入法
    public void InputMethod_IsRejectedForAutoTrim(string name)
    {
        var v = DisposalGuard.Check(P(name), DisposalKind.L1Trim, Ctx());

        Assert.False(v.Allowed, $"{name} 不该被自动压缩——它被压过之后打字会卡");
        Assert.Equal(DisposalReject.InputMethod, v.Reason);
    }

    [Theory]
    [InlineData(DisposalKind.L2Suspend)]
    [InlineData(DisposalKind.L3Close)]
    [InlineData(DisposalKind.L4Kill)]
    public void InputMethod_IsRejectedForEveryAggressiveKind(DisposalKind kind)
    {
        var v = DisposalGuard.Check(P("wetype_server"), kind, Ctx());

        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.InputMethod, v.Reason);
    }

    [Fact]
    public void InputMethod_IsExcludedFromSafeTrimSet()
    {
        // 端到端：BuildSafeTrimSet 是「一键腾内存」「低可用兜底」「CommitRelief」
        // 「租约腾挪」共用的入口，输入法组件绝不能出现在结果里。
        var procs = new List<ProcessInfo>
        {
            P("wetype_server"),
            P("wetype_renderer"),
            P("wetype_service"),
            P("somebackgroundapp"),   // 普通后台，应该保留在候选里
        };

        var safe = TrimSelection.BuildSafeTrimSet(
            procs, foregroundPid: 1, audioPids: new HashSet<int>());

        Assert.DoesNotContain(safe, p => p.Name == "wetype_server");
        Assert.DoesNotContain(safe, p => p.Name == "wetype_renderer");
        Assert.DoesNotContain(safe, p => p.Name == "wetype_service");
        Assert.Contains(safe, p => p.Name == "somebackgroundapp");
    }

    // ================= 不误伤：普通进程照常 =================

    [Theory]
    [InlineData("somebackgroundapp")]
    [InlineData("notepad")]
    [InlineData("node")]
    public void OrdinaryBackground_IsStillTrimmable(string name)
    {
        // 修复不能过头：普通后台进程必须仍可被压缩，否则功能就废了。
        var v = DisposalGuard.Check(P(name), DisposalKind.L1Trim, Ctx());

        Assert.True(v.Allowed, $"{name} 是普通后台进程，应可压缩");
    }

    [Theory]
    [InlineData("myinput")]              // 名字含 input 但不是输入法
    [InlineData("wetype_updater")]        // 长得像但不是清单里的精确名
    [InlineData("inputmethodhelper")]     // 通用助手，不是输入法引擎
    [InlineData("ime")]                   // 只有缩写
    public void NameContainingButNotMatching_IsNotBlocked(string name)
    {
        // 精确匹配（去 .exe），不做子串——避免误挡无关进程。
        var v = DisposalGuard.Check(P(name), DisposalKind.L1Trim, Ctx());

        Assert.True(v.Allowed, $"{name} 不是输入法组件，不该被挡");
    }

    [Fact]
    public void MatchIsCaseInsensitive_AndToleratesExeSuffix()
    {
        Assert.True(DisposalGuard.IsInputMethod("wetype_server"));
        Assert.True(DisposalGuard.IsInputMethod("WETYPE_SERVER"));
        Assert.True(DisposalGuard.IsInputMethod("WeType_Server.exe"));
        Assert.True(DisposalGuard.IsInputMethod("wetype_server.EXE"));
        Assert.False(DisposalGuard.IsInputMethod(""));
        Assert.False(DisposalGuard.IsInputMethod(null));
        Assert.False(DisposalGuard.IsInputMethod("   "));
    }

    // ================= 手动操作可以越过（明确意图） =================

    [Fact]
    public void ManualOverride_CanStillAct()
    {
        // 用户明确点「结束」时不该被工具否决——那是人工判断。
        // 但自动路径（ManualOverride=false）必须拒绝，这是本文件的主题。
        var v = DisposalGuard.Check(P("wetype_server"), DisposalKind.L1Trim, Ctx(manual: true));

        Assert.True(v.Allowed);
    }

    // ================= 范围钉死：更新器不在保护范围内 =================

    [Theory]
    [InlineData("wetype_update")]
    [InlineData("lghub_updater")]
    public void UpdaterIsNotProtected_OnlyEngine(string name)
    {
        // **范围守卫**：更新器是为了自己活着而活着，清理它不影响打字。
        // 若将来有人把 wetype_update 加进 InputMethodNames，这条会红——
        // 那时必须同时评估 JunkSweeper/JunkAdvice/SuspendLifecycle 里
        // 约 20 处「update 可清理」的既有断言。
        var v = DisposalGuard.Check(P(name), DisposalKind.L1Trim, Ctx());

        Assert.True(v.Allowed, $"{name} 是更新器，不该进入输入法保护");
        Assert.False(DisposalGuard.IsInputMethod(name));
    }

    // ================= 两份清单不得重叠 =================

    [Fact]
    public void InputMethodList_DoesNotOverlapNetworkInfra()
    {
        // 两个拒绝原因语义不同（"断网" vs "打不出字"），日志要能区分。
        // 重叠说明有人往其中一份里塞了不属于它的名字。
        CollectionGuards.AssertDisjoint(DisposalGuard.InputMethodNames, DisposalGuard.IsNetworkInfra,
            "同时在输入法与网络基础设施名单里——两份清单已污染");
        CollectionGuards.AssertDisjoint(DisposalGuard.NetworkInfraNames, DisposalGuard.IsInputMethod,
            "同时在网络基础设施与输入法名单里——两份清单已污染");
    }

    // ================= v0.107.0：手动路径也不得降级输入法 =================

    [Theory]
    [InlineData("wetype_server")]
    [InlineData("wetype_renderer")]
    [InlineData("wetype_service")]
    public void InputMethod_LowerPriorityEcoAndThreadSuspend_RejectedEvenManual(string name)
    {
        // 与「手动结束输入法」（ManualOverride_CanStillAct）不同：
        // 降低内存优先级 / 开 EcoQoS / 挂起线程 看起来无害，但直接命中 v0.43.0 的机理
        // （热路径读回 → 打字卡）。这三个菜单项对输入法组件必须硬拒绝。
        foreach (var kind in new[]
                 {
                     DisposalKind.LowerMemoryPriority,
                     DisposalKind.EcoOn,
                     DisposalKind.ThreadSuspend,
                 })
        {
            var v = DisposalGuard.Check(P(name), kind, Ctx(manual: true));
            Assert.False(v.Allowed, $"{name} 不该被 {kind}（即使手动）");
            Assert.Equal(DisposalReject.InputMethod, v.Reason);
        }
    }

    [Fact]
    public void OrdinaryProcess_LowerPriority_AllowedWhenManual()
    {
        // 修复不能过头：普通后台进程仍可被用户手动降优先级。
        var v = DisposalGuard.Check(P("somebackgroundapp"), DisposalKind.LowerMemoryPriority, Ctx(manual: true));
        Assert.True(v.Allowed);
    }
}
