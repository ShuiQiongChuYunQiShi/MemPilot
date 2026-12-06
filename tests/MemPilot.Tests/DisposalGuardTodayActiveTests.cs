using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.40.2（机制 2）：**不可逆动作的反向检验**——第 ⑤ 问「用户今天还打算用它吗」。
///
/// ## 缺口现场
/// 微信 / ZCode / Chrome 这类应用关掉主窗口后仍然常驻、无窗口、CPU 近 0、IO 近 0——
/// 完美落进"可以压缩"的画像。L1 压完之后用户切回窗口，页面要从页面文件重新读回，
/// 表现为"卡一下"。这不是 bug，是判定链缺了一问。
///
/// 前四问（① 是不是自己/租约/身份/分类 ② 是不是前台/发声 ③ 是不是在干活
/// ④ 有没有刚压过没涨回）全部答"可以"，但没有一问关心**用户今天还打算用它**。
///
/// ## 为什么是偏好层而不是安全不变式
/// 用户明确点「压缩」时不该被否决——那是人工判断。但**任何自动路径**都不能碰。
///
/// ## 数据来源的坑（本测试文件重点守这个）
/// 直觉做法是读 <see cref="ProcessInfo.IdleMinutes"/>，但那个字段只在
/// <see cref="UnusedDetector.Detect"/> 里填，而 <see cref="ResidentEngine"/> 的自动处置
/// 路径从不调用它 → 自动路径上 IdleMinutes 恒为 0 → 守卫看起来加了，一次都不会触发。
/// 所以改用 <see cref="BehaviorLedger.TodayActiveNames"/>，并用源码守卫强制
/// 每个 <c>BuildSafeTrimSet</c> 调用点都真的把它传进去。
/// </summary>
public class DisposalGuardTodayActiveTests
{
    private static ProcessInfo P(string name = "wechat", double cpu = 0, long io = 0)
        => new()
        {
            Pid = 8000,
            Name = name,
            ExecutablePath = $@"C:\Program Files\{name}\{name}.exe",
            Category = ProcessCategory.ThirdPartyApp,
            HasVisibleWindow = false,
            StartTime = DateTime.Now.AddDays(-1),
            Memory = new MemoryMetrics
            {
                CpuPercent = cpu,
                IoReadRateBytesPerSec = io / 2,
                IoWriteRateBytesPerSec = io / 2,
            },
        };

    private static DisposalContext Ctx(IReadOnlySet<string>? todayActive, bool manual = false)
        => new()
        {
            ForegroundPid = 1,
            AudioPids = new HashSet<int>(),
            MinAgeSeconds = 0,
            Now = DateTime.Now,
            ManualOverride = manual,
            TodayActiveNames = todayActive,
        };

    // ================= 核心守卫 =================

    [Fact]
    public void TodayActiveProcess_IsRejectedForAutoTrim()
    {
        var v = DisposalGuard.Check(P("wechat"), DisposalKind.L1Trim,
            Ctx(new HashSet<string> { "wechat" }));

        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.RecentlyActive, v.Reason);
    }

    [Theory]
    [InlineData(DisposalKind.L2Suspend)]
    [InlineData(DisposalKind.L3Close)]
    [InlineData(DisposalKind.L4Kill)]
    public void TodayActiveProcess_IsRejectedForEveryKind(DisposalKind kind)
    {
        // 不只是压缩：挂起/关闭/结束都会让"切回去"变慢或丢失。
        var v = DisposalGuard.Check(P(), kind, Ctx(new HashSet<string> { "wechat" }));
        Assert.False(v.Allowed);
        Assert.Equal(DisposalReject.RecentlyActive, v.Reason);
    }

    [Fact]
    public void MatchIsCaseInsensitive()
    {
        // 行为账本按 ProcessName 记录，大小写不敏感（DLL 约定）
        var v = DisposalGuard.Check(P("WeChat"), DisposalKind.L1Trim,
            Ctx(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "wechat" }));
        Assert.Equal(DisposalReject.RecentlyActive, v.Reason);
    }

    // ================= 不误伤 =================

    [Fact]
    public void ProcessNotUsedToday_IsStillTrimmable()
    {
        // 修复不能过头：今天没用过的后台进程必须仍可压缩，否则功能就废了。
        var v = DisposalGuard.Check(P("somebackgroundapp"), DisposalKind.L1Trim,
            Ctx(new HashSet<string> { "wechat", "chrome" }));
        Assert.True(v.Allowed);
    }

    [Fact]
    public void NullTodayActiveNames_DoesNotBlockAnything()
    {
        // 兼容：不传=不知道（不是"都没用过"）。没有信息时不得凭空拒绝。
        var v = DisposalGuard.Check(P(), DisposalKind.L1Trim, Ctx(null));
        Assert.True(v.Allowed);
    }

    [Fact]
    public void EmptyTodayActiveNames_DoesNotBlockAnything()
    {
        var v = DisposalGuard.Check(P(), DisposalKind.L1Trim, Ctx(new HashSet<string>()));
        Assert.True(v.Allowed);
    }

    // ================= 手动可以越过（明确意图） =================

    [Fact]
    public void ManualOverride_CanStillTrimTodayActiveProcess()
    {
        // 用户明确点「压缩」时不该被否决——这是偏好层，不是安全不变式。
        var v = DisposalGuard.Check(P("wechat"), DisposalKind.L1Trim,
            Ctx(new HashSet<string> { "wechat" }, manual: true));
        Assert.True(v.Allowed);
    }

    // ================= 安全不变式仍然优先于偏好层 =================

    [Fact]
    public void SafetyInvariants_StillWinOverRecentlyActive()
    {
        // 一个"今天用过"的受保护进程，拒绝理由必须是 Protected 而不是 RecentlyActive——
        // 否则日志会把"系统保护"说成"今天用过"，掩盖真正的原因。
        var p = P("lsass");
        p.IsProtected = true;
        var v = DisposalGuard.Check(p, DisposalKind.L1Trim, Ctx(new HashSet<string> { "lsass" }));
        Assert.Equal(DisposalReject.Protected, v.Reason);
    }

    [Fact]
    public void ForegroundStillWinsOverRecentlyActive()
    {
        var p = P("wechat");
        var ctx = new DisposalContext
        {
            ForegroundPid = p.Pid,
            AudioPids = new HashSet<int>(),
            MinAgeSeconds = 0,
            Now = DateTime.Now,
            TodayActiveNames = new HashSet<string> { "wechat" },
        };
        var v = DisposalGuard.Check(p, DisposalKind.L1Trim, ctx);
        Assert.Equal(DisposalReject.InUse, v.Reason);
    }

    // ================= 批量入口（BuildSafeTrimSet） =================

    [Fact]
    public void BuildSafeTrimSet_ExcludesTodayActive()
    {
        var procs = new List<ProcessInfo> { P("wechat"), P("chrome"), P("somebackgroundapp") };
        var today = new HashSet<string> { "wechat", "chrome" };

        var safe = TrimSelection.BuildSafeTrimSet(procs, foregroundPid: 1, audioPids: new HashSet<int>(),
            todayActiveNames: today);

        Assert.DoesNotContain(safe, p => p.Name == "wechat");
        Assert.DoesNotContain(safe, p => p.Name == "chrome");
        Assert.Contains(safe, p => p.Name == "somebackgroundapp");
    }

    [Fact]
    public void BuildSafeTrimSet_WithoutTodayActive_KeepsOldBehavior()
    {
        // 不传时行为与 v0.40.1 完全一致（向后兼容，避免误伤既有路径）
        var procs = new List<ProcessInfo> { P("wechat") };
        var safe = TrimSelection.BuildSafeTrimSet(procs, 1, new HashSet<int>());
        Assert.Single(safe);
    }

    // ================= 行为账本：TodayActiveNames 的日界 =================

    private static ProcessInfo Active(string name, double cpu = 0, bool audio = false)
        => new()
        {
            Pid = 9000,
            Name = name,
            ExecutablePath = $@"C:\Program Files\{name}\{name}.exe",
            AudioActive = audio,
            HasVisibleWindow = false,
            Memory = new MemoryMetrics { CpuPercent = cpu },
        };

    [Fact]
    public void BehaviorLedger_TodayActiveNames_UsesLocalDayBoundary()
    {
        var dir = Path.Combine(TestTmp.Dir, "mt-tests-today-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ledger = BehaviorLedger.Load(dir);

            // 今天用过（音频 → 立即算真实使用）
            ledger.Observe(new List<ProcessInfo> { Active("wechat", audio: true) }, DateTime.UtcNow);
            // 昨天用过（用 30 小时前，跨过本地日界；用 -1 天会在凌晨时段仍落进今天）
            ledger.Observe(new List<ProcessInfo> { Active("oldapp", audio: true) }, DateTime.UtcNow.AddHours(-30));

            var today = ledger.TodayActiveNames();

            Assert.Contains("wechat", today);
            Assert.DoesNotContain("oldapp", today);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void BehaviorLedger_TodayActiveNames_IsCaseInsensitive()
    {
        var dir = Path.Combine(TestTmp.Dir, "mt-tests-today2-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ledger = BehaviorLedger.Load(dir);
            ledger.Observe(new List<ProcessInfo> { Active("WeChat", audio: true) }, DateTime.UtcNow);

            Assert.Contains("wechat", ledger.TodayActiveNames());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void BehaviorLedger_IdleProcess_IsNotInTodayActive()
    {
        // 在场但没干活（无音频、CPU 0、无窗口）→ 不算"用过"。
        // 否则所有常驻进程都会被算成用过，"今天用过不压"就退化成"什么都不压"。
        var dir = Path.Combine(TestTmp.Dir, "mt-tests-today3-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ledger = BehaviorLedger.Load(dir);
            ledger.Observe(new List<ProcessInfo> { Active("silentapp") }, DateTime.UtcNow);

            Assert.DoesNotContain("silentapp", ledger.TodayActiveNames());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ================= 源码守卫：所有自动批量入口必须传 =================

    [Fact]
    public void EveryBuildSafeTrimSetCall_PassesTodayActiveNames()
    {
        // 这是最关键的一条。参数加了但调用点没接上，是 v0.30/0.31 已经踩过两次的坑
        // （gameActive、aiActive 都是"加了参数、自动路径没传"）。
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var src = File.ReadAllText(file);
            int idx = 0;
            while ((idx = src.IndexOf("BuildSafeTrimSet(", idx, StringComparison.Ordinal)) >= 0)
            {
                // 跳过方法定义本身
                var before = src[..idx];
                if (before.TrimEnd().EndsWith("List<ProcessInfo>", StringComparison.Ordinal)
                    || before.TrimEnd().EndsWith("static", StringComparison.Ordinal))
                {
                    idx += 17;
                    continue;
                }

                // 取到匹配的右括号
                int open = src.IndexOf('(', idx);
                int depth = 0, end = open;
                for (int i = open; i < src.Length; i++)
                {
                    if (src[i] == '(') depth++;
                    else if (src[i] == ')') { depth--; if (depth == 0) { end = i; break; } }
                }
                var args = src[(open + 1)..end];
                if (!args.Contains("todayActiveNames"))
                    offenders.Add($"{Path.GetFileName(file)}: ({args.Replace("\r", "").Replace("\n", " ")})");
                idx = end;
            }
        }

        Assert.True(offenders.Count == 0,
            "以下 BuildSafeTrimSet 调用没传 todayActiveNames（自动路径会静默失去「今天用过不压」守卫）：\n  "
            + string.Join("\n  ", offenders));
    }

    [Fact]
    public void TrimSelection_ForwardsTodayActiveNamesToContext()
    {
        // ExplainUnsafe 构造 ctx 时必须真的把它传进去——否则参数在上面一层被丢掉了。
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Core", "Services", "TrimSelection.cs"));
        Assert.Contains("TodayActiveNames = todayActiveNames", src);
    }
}
