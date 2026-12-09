using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.40.1（P0）：**代理 / VPN 内核不得被自动压缩**。
///
/// ## 事故（2026-12-06）
/// 用户玩微信麻将中途断连。审计日志证明这不是巧合：
/// <code>
/// 2026-12-02 04:07  L1TrimAll  压缩: ..., FlClashCore×2, FlClash, ..., tailscaled, ...
/// 2026-12-02 12:16  L1TrimAll  压缩: ..., FlClashCore×2, tailscaled×2, ...
/// 2026-12-03 01:44 / 02:01 / 02:28 / 04:30  同上
/// </code>
///
/// ## 机理
/// L1 压缩把代理内核的工作集换出到页面文件 → 它处理网络包时要读回 →
/// 期间请求堆积 → 表现为"网络卡了一会"。
/// 浏览器有重试机制能掩盖；实时对战游戏丢几个包就掉线重连。
///
/// ## 根因
/// 排除名单只存在于 `LeaseHardPlanner.DefaultDenyNames`（硬租约路径）。
/// 而 L1/L2/L3/L4 的全部处置入口都走 `DisposalGuard.Check`——
/// 那里**没有任何网络基础设施判断**，于是 `FlClashCore`（ThirdPartyApp + 无窗口 + 空闲）
/// 完美符合"可以压缩"的画像，每次都被选中。
/// </summary>
public class NetworkInfraProtectionTests
{
    private static readonly DateTime Now = DateTime.Now;   // 本地时间：TrimSelection 的 MinAgeSeconds 用 DateTime.Now 比较

    private static ProcessInfo P(string name, double cpu = 0, long ioPerSec = 0,
        bool visible = false, ProcessCategory cat = ProcessCategory.ThirdPartyApp,
        WorkloadKind workload = WorkloadKind.Other)
        => new()
        {
            Pid = 6000,
            Name = name,
            ExecutablePath = $@"C:\Program Files\{name}\{name}.exe",
            Category = cat,
            Workload = workload,
            HasVisibleWindow = visible,
            // v0.40.1：用**真实的当前时间**往回推一天。
            // 旧写法用固定时刻（2026-12-06 12:00 本地），在 CI 的 UTC runner 上
            // 会算成"刚启动"（MinAgeSeconds=300 门槛）→ 普通后台进程被排除 →
            // NetworkInfra_IsExcludedFromSafeTrimSet 的 Contains 断言在 CI 红、本地绿。
            // 这是"拿固定时刻当时间基准"的典型假绿/假红。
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
    [InlineData("FlClashCore")]     // 用户实际在用的代理内核
    [InlineData("FlClash")]
    [InlineData("tailscaled")]
    [InlineData("tailscale")]
    [InlineData("mihomo")]
    [InlineData("clash")]
    [InlineData("clash-verge")]
    [InlineData("sing-box")]
    [InlineData("v2ray")]
    [InlineData("xray")]
    [InlineData("wireguard")]
    [InlineData("openvpn")]
    [InlineData("zerotier-one")]
    [InlineData("cloudflared")]
    [InlineData("wintun")]
    [InlineData("proxifier")]
    public void NetworkInfra_IsRejectedForAutoTrim(string name)
    {
        var v = DisposalGuard.Check(P(name), DisposalKind.L1Trim, Ctx());

        Assert.False(v.Allowed, $"{name} 不该被自动压缩——它被压过之后网络会卡");
        Assert.Equal(DisposalReject.NetworkInfra, v.Reason);
    }

    [Theory]
    [InlineData(DisposalKind.L2Suspend)]
    [InlineData(DisposalKind.L3Close)]
    [InlineData(DisposalKind.L4Kill)]
    public void NetworkInfra_IsRejectedForEveryAggressiveKind(DisposalKind kind)
    {
        var v = DisposalGuard.Check(P("FlClashCore"), kind, Ctx());

        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.NetworkInfra, v.Reason);
    }

    [Fact]
    public void NetworkInfra_IsExcludedFromSafeTrimSet()
    {
        // 端到端：BatchSafeTrimSet 是「一键腾内存」「低可用兜底」「CommitRelief」共用的入口，
        // 代理内核绝不能出现在结果里。
        var procs = new List<ProcessInfo>
        {
            P("FlClashCore"),
            P("FlClash"),
            P("tailscaled"),
            P("somebackgroundapp"),   // 普通后台，应该保留在候选里
        };

        var safe = TrimSelection.BuildSafeTrimSet(
            procs, foregroundPid: 1, audioPids: new HashSet<int>());

        Assert.DoesNotContain(safe, p => p.Name == "FlClashCore");
        Assert.DoesNotContain(safe, p => p.Name == "FlClash");
        Assert.DoesNotContain(safe, p => p.Name == "tailscaled");
        Assert.Contains(safe, p => p.Name == "somebackgroundapp");
    }

    // ================= 不误伤：普通进程照常 =================

    [Theory]
    [InlineData("somebackgroundapp")]
    [InlineData("notepad")]
    [InlineData("node")]
    [InlineData("python")]
    public void OrdinaryBackground_IsStillTrimmable(string name)
    {
        // 修复不能过头：普通后台进程必须仍可被压缩，否则功能就废了。
        var v = DisposalGuard.Check(P(name), DisposalKind.L1Trim, Ctx());

        Assert.True(v.Allowed, $"{name} 是普通后台进程，应可压缩");
    }

    [Theory]
    [InlineData("clashy")]          // 名字含 clash 但不是它
    [InlineData("my-tailscale-fork")]
    [InlineData("v2ray-helper")]
    public void NameContainingButNotMatching_IsNotBlocked(string name)
    {
        // 精确匹配（去 .exe），不做子串——避免误挡无关进程。
        var v = DisposalGuard.Check(P(name), DisposalKind.L1Trim, Ctx());

        Assert.True(v.Allowed, $"{name} 不是网络基础设施，不该被挡");
    }

    [Fact]
    public void MatchIsCaseInsensitive_AndToleratesExeSuffix()
    {
        Assert.True(DisposalGuard.IsNetworkInfra("FlClashCore"));
        Assert.True(DisposalGuard.IsNetworkInfra("flclashcore"));
        Assert.True(DisposalGuard.IsNetworkInfra("FLCLASHCORE.EXE"));
        Assert.True(DisposalGuard.IsNetworkInfra("FlClashCore.exe"));
        Assert.False(DisposalGuard.IsNetworkInfra(""));
        Assert.False(DisposalGuard.IsNetworkInfra(null));
    }

    // ================= 手动操作可以越过（明确意图） =================

    [Fact]
    public void ManualOverride_CanStillAct()
    {
        // 用户明确点「结束」时不该被工具否决——那是人工判断。
        // 但自动路径（ManualOverride=false）必须拒绝，这是本文件的主题。
        var v = DisposalGuard.Check(P("FlClashCore"), DisposalKind.L1Trim, Ctx(manual: true));

        Assert.True(v.Allowed);
    }

    // ================= 时钟可注入（不依赖 runner 时区） =================

    [Fact]
    public void BuildSafeTrimSet_ClockIsInjectable_IndependentOfRunnerTimezone()
    {
        // v0.47.0：显式传入"现在"，进程启动时间相对它计算。
        // 84a54f4 的根因是固定本地时刻与 DateTime.Now 混用，在 UTC runner 上必红。
        var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Local);
        var p = new ProcessInfo
        {
            Pid = 6500,
            Name = "ordinary-background",
            Category = ProcessCategory.ThirdPartyApp,
            StartTime = now.AddMinutes(-10),
            Memory = new MemoryMetrics(),
        };

        var old = TrimSelection.BuildSafeTrimSet(new[] { p }, foregroundPid: -1,
            audioPids: new HashSet<int>(), nowOverride: now);
        Assert.Contains(p, old);

        // 时钟只往前挪 9 分钟 → 启动不足 MinAgeSeconds(300) → 必须排除
        var young = TrimSelection.BuildSafeTrimSet(new[] { p }, foregroundPid: -1,
            audioPids: new HashSet<int>(), nowOverride: now.AddMinutes(-9));
        Assert.DoesNotContain(p, young);
    }

    // ================= 与硬租约名单保持一致 =================

    [Fact]
    public void GuardList_CoversLeasePlannerBaseline()
    {
        // 两份名单不该再漂移：LeaseHardPlanner 的每条默认排除，
        // DisposalGuard 也必须认。否则又会出现"某条路径认得、另一条不认"。
        CollectionGuards.AssertAllAccepted(LeaseHardPlanner.DefaultDenyNames,
            DisposalGuard.IsNetworkInfra,
            "LeaseHardPlanner 排除了它，但 DisposalGuard 不认——两份名单已漂移");
    }
}
