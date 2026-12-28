using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.41.0（P1）：**挂起的生命周期完整性**。
///
/// ## 缺陷一：程序退出时不恢复自己挂起的进程
/// 2026-11-18 的审计证据链：
/// <code>
/// 13:43:24  L2Suspend  wetype_update(12924) / wps(12516)
///           审计写明「定时挂起 8 小时，到期自动恢复」
/// 14:53:34  ModeSwitch —— 最后一条审计记录
/// 14:57:32  决策日志中断（crash.log 最后写入是 11-15，所以是**正常退出**）
/// 21:43:24  本该恢复的时刻，一行记录都没有
/// </code>
/// 后果：两个进程永久挂起。
///
/// 退出的两条路径必须都覆盖：<c>MainWindow_Closing</c> 与**托盘退出**
/// （后者直接调 Shutdown() 并 Application.Shutdown()，不过 Closing）。
/// 所以修复只能落在 <c>MainViewModel.Shutdown()</c>——唯一公共收口。
///
/// ## 缺陷二：多进程应用被整族挂起
/// 审计里 msedge 一次挂 8 个、QQ 一次挂 4 个，全部同一秒。浏览器是主进程+渲染+GPU
/// 的多进程架构，整族挂起 = 应用死掉。逐进程判定看不出问题——每个单独看都「空闲」。
///
/// ## 决策（用户拍板）
/// 1. 退出时恢复**全部**自己挂起的进程（挂起是借，退出就该还）
/// 2. 多进程应用**默认拒绝 L2/L3/L4**，但 **L1 压缩仍然允许**
///
/// 注意 <c>[Collection("diag-global")]</c>：本文件断言 <see cref="Diag"/> 的输出，
/// 而 Diag 是全局静态状态，并行跑会被别的测试污染（已有守卫
/// <c>DiagCollectionGuardTests</c> 会强制这一步）。
/// </summary>
[Collection("diag-global")]
public class SuspendLifecycleTests : IDisposable
{
    private readonly string _dir;

    public SuspendLifecycleTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-susplife-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo P(string name, ProcessCategory cat = ProcessCategory.ThirdPartyApp)
        => new()
        {
            Pid = 5000,
            Name = name,
            ExecutablePath = $@"C:\Program Files\{name}\{name}.exe",
            Category = cat,
            HasVisibleWindow = false,
            StartTime = DateTime.Now.AddDays(-1),
            Memory = new MemoryMetrics { CpuPercent = 0 },
        };

    private static DisposalContext Ctx(bool manual = false)
        => new()
        {
            ForegroundPid = 1,
            AudioPids = new HashSet<int>(),
            MinAgeSeconds = 0,
            Now = DateTime.Now,
            ManualOverride = manual,
        };

    // ================= 缺陷二：多进程应用拒绝 L2/L3/L4 =================

    [Theory]
    [InlineData("msedge")]          // 审计里实测被挂起 8 个
    [InlineData("msedgewebview2")]
    [InlineData("chrome")]
    [InlineData("firefox")]
    [InlineData("QQ")]              // 审计里实测被挂起 4 个
    [InlineData("Weixin")]
    [InlineData("DingTalk")]
    [InlineData("ZCode")]
    [InlineData("Code")]
    public void MultiProcessApp_IsRejectedForSuspend(string name)
    {
        var v = DisposalGuard.Check(P(name), DisposalKind.L2Suspend, Ctx());

        Assert.False(v.Allowed, $"{name} 属于多进程应用，挂起会让整个应用无响应");
        Assert.Equal(DisposalReject.MultiProcessApp, v.Reason);
    }

    [Theory]
    [InlineData("msedge")]
    [InlineData("chrome")]
    [InlineData("QQ")]
    [InlineData("Weixin")]
    public void MultiProcessApp_IsRejectedForCloseAndKill(string name)
    {
        // 关闭/结束更糟——直接丢用户的标签页/聊天窗口
        Assert.Equal(DisposalReject.MultiProcessApp,
            DisposalGuard.Check(P(name), DisposalKind.L3Close, Ctx()).Reason);
        Assert.Equal(DisposalReject.MultiProcessApp,
            DisposalGuard.Check(P(name), DisposalKind.L4Kill, Ctx()).Reason);
    }

    [Theory]
    [InlineData("msedge")]
    [InlineData("chrome")]
    [InlineData("QQ")]
    [InlineData("Weixin")]
    [InlineData("ZCode")]
    public void MultiProcessApp_IsStillAllowedForL1Trim(string name)
    {
        // **关键的不误伤**：只禁 L2+。浏览器是大内存户，L1 压缩是可恢复的、
        // 不影响响应性的主要收益来源。禁了 L1 等于放弃大半功能。
        var v = DisposalGuard.Check(P(name), DisposalKind.L1Trim, Ctx());

        Assert.True(v.Allowed, $"{name} 的 L1 压缩必须仍然允许——它不影响进程响应性");
    }

    [Fact]
    public void MultiProcessApp_ManualOverride_CanStillSuspend()
    {
        // 偏好层：用户明确点「挂起」是人工判断，不该被工具否决
        var v = DisposalGuard.Check(P("msedge"), DisposalKind.L2Suspend, Ctx(manual: true));
        Assert.True(v.Allowed);
    }

    [Theory]
    [InlineData("notepad")]
    [InlineData("somebackgroundapp")]
    [InlineData("wetype_update")]
    [InlineData("llama-server")]
    public void OrdinaryProcess_IsStillSuspendable(string name)
    {
        // 修复不能过头：普通后台进程必须仍可挂起。
        // 注意 wetype_update / llama-server 这两个在审计里确实被挂起过且是合理的。
        var v = DisposalGuard.Check(P(name), DisposalKind.L2Suspend, Ctx());
        Assert.True(v.Allowed, $"{name} 不是多进程应用，应可挂起");
    }

    [Theory]
    [InlineData("myedge")]          // 含 edge 但不是 msedge
    [InlineData("chromedriver")]    // 是 chrome 的工具但不是应用本体
    [InlineData("qqmusic_driver")]  // v0.100.0：qqmusic 已是已知多进程应用族；此处用名字相近但不是成员的名字
    public void NameContainingButNotMatching_IsNotBlocked(string name)
    {
        // 精确匹配（去 .exe），不做子串——避免误挡无关进程。
        Assert.False(MultiProcessApps.IsMember(name));
        Assert.True(DisposalGuard.Check(P(name), DisposalKind.L2Suspend, Ctx()).Allowed);
    }

    // ================= MultiProcessApps 单元行为 =================

    [Fact]
    public void IsMember_IsCaseInsensitive_AndToleratesExeSuffix()
    {
        Assert.True(MultiProcessApps.IsMember("msedge"));
        Assert.True(MultiProcessApps.IsMember("MSEDGE"));
        Assert.True(MultiProcessApps.IsMember("msedge.exe"));
        Assert.True(MultiProcessApps.IsMember("MsEdge.EXE"));
        Assert.False(MultiProcessApps.IsMember(""));
        Assert.False(MultiProcessApps.IsMember(null));
    }

    [Fact]
    public void FamilyOf_ReturnsTheFamilyName()
    {
        Assert.Equal("msedge", MultiProcessApps.FamilyOf("msedge"));
        Assert.Equal("msedge", MultiProcessApps.FamilyOf("msedgewebview2"));
        Assert.Equal("weixin", MultiProcessApps.FamilyOf("WeChatAppEx"));
        Assert.Null(MultiProcessApps.FamilyOf("notepad"));
    }

    [Fact]
    public void KnownFamilies_CoversTheObservedOffenders()
    {
        // 审计里真实被整族挂起过的应用，一个都不能漏
        Assert.True(MultiProcessApps.IsMember("msedge"), "msedge 在审计里被挂起过 8 个");
        Assert.True(MultiProcessApps.IsMember("QQ"), "QQ 在审计里被挂起过 4 个");
        Assert.True(MultiProcessApps.IsMember("Weixin"), "Weixin 被挂起过");
        Assert.True(MultiProcessApps.IsMember("ZCode"), "ZCode 被挂起过 3 个");
    }

    // ================= 缺陷一：退出恢复 =================

    [Fact]
    public void LiveRecords_UsesStartTimeValidation_NotBarePid()
    {
        // 退出恢复必须走 (pid, startTime) 复检。用真实当前进程构造一条
        // **StartTime 不匹配**的记录：LiveRecords 应该把它过滤掉（视为 PID 复用）。
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var reg = new SuspendRegistry(_dir);

        reg.Add(self.Id, self.StartTime, "self", "test");
        Assert.Single(reg.LiveRecords());

        // 用错误的 StartTime 重写：模拟「PID 还在但已经是另一个进程」
        var bogus = new SuspendRegistry(_dir);
        bogus.Remove(self.Id);
        bogus.Add(self.Id, DateTime.UtcNow.AddDays(-30), "impostor", "test");

        // 重新加载会校验并丢弃
        var reloaded = new SuspendRegistry(_dir);
        Assert.Empty(reloaded.LiveRecords());
    }

    [Fact]
    public void GhostRecord_WithResumeDeadline_IsLoggedNotSilentlyDropped()
    {
        // v0.41.0：有到期承诺却恢复不了的记录必须留证据。
        // 构造一条「PID 存在但 StartTime 不匹配 + 有到期时间」的记录。
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var path = Path.Combine(_dir, "suspended.json");
        var records = new List<SuspendRecord>
        {
            new()
            {
                Pid = self.Id,
                StartTime = DateTime.UtcNow.AddDays(-30),   // 不匹配 → 视为已弃
                Name = "ghostapp",
                Reason = "定时挂起",
                ResumeAtUtc = DateTime.UtcNow.AddHours(-1),  // 已经过期了却没恢复
            }
        };
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(records));

        var before = Diag.Recent().Count;
        var reg = new SuspendRegistry(_dir);
        var after = Diag.Recent();

        Assert.Empty(reg.LiveRecords());
        // 留下了 suspend-ghost 证据
        Assert.Contains(after, line => line.Contains("suspend-ghost", StringComparison.Ordinal)
                                    && line.Contains("ghostapp", StringComparison.Ordinal));
        _ = before;
    }

    [Fact]
    public void ManualSuspend_WithoutDeadline_IsNotLoggedAsGhost()
    {
        // 手动挂起（无到期时间）被丢弃不需要告警——用户自己知道他挂过。
        // 只有「系统承诺过要恢复」的才值得留证据。
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var path = Path.Combine(_dir, "suspended.json");
        var records = new List<SuspendRecord>
        {
            new()
            {
                Pid = self.Id,
                StartTime = DateTime.UtcNow.AddDays(-30),
                Name = "manualghost",
                Reason = "手动挂起",
                ResumeAtUtc = null,          // 无到期承诺
            }
        };
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(records));

        var reg = new SuspendRegistry(_dir);
        var lines = Diag.Recent();

        Assert.Empty(reg.LiveRecords());
        Assert.DoesNotContain(lines, l => l.Contains("manualghost", StringComparison.Ordinal));
    }

    // ================= 源码守卫 =================

    private static string RepoRoot() => TestTmp.RepoRoot;

    /// <summary>
    /// 剥掉 <c>///</c> 行注释与 <c>//</c> 行尾注释，避免把文档里的提到当成真实调用。
    /// 源码守卫必须做这一步——否则「注释里写了一句 Engine.Stop()」就能让断言误判。
    /// </summary>
    private static string StripComments(string code)
    {
        var lines = code.Replace("\r\n", "\n").Split('\n');
        var sb = new System.Text.StringBuilder();
        foreach (var raw in lines)
        {
            var t = raw.TrimStart();
            if (t.StartsWith("///", StringComparison.Ordinal) || t.StartsWith("//", StringComparison.Ordinal))
                continue;   // 整行注释直接丢掉
            int slash = raw.IndexOf("//", StringComparison.Ordinal);
            sb.AppendLine(slash >= 0 ? raw[..slash] : raw);
        }
        return sb.ToString();
    }

    [Fact]
    public void Shutdown_RestoresSuspended_BeforeStoppingEngine()
    {
        // 结构性守卫：Shutdown() 里恢复操作必须**先于** Engine.Stop()。
        // 引擎停了之后再恢复，账本状态可能已经不完整。
        //
        // 两个坑（这条测试都踩过）：
        // ① 全文 IndexOf 会命中方法定义/文档注释里的同名标识符 → 必须限定方法体
        // ② 方法体里的 /// 注释也提到 Engine.Stop() → 必须先剥注释
        var root = RepoRoot();
        var src = StripComments(File.ReadAllText(
            Path.Combine(root, "src", "MemPilot.App", "ViewModels", "MainViewModel.cs")));

        int shutdownStart = src.IndexOf("public void Shutdown()", StringComparison.Ordinal);
        Assert.True(shutdownStart > 0, "找不到 Shutdown() 方法");

        int shutdownEnd = src.IndexOf("private void RestoreAllSuspendedOnExit()", shutdownStart, StringComparison.Ordinal);
        Assert.True(shutdownEnd > shutdownStart, "找不到 Shutdown 的方法边界");
        var body = src[shutdownStart..shutdownEnd];

        int restoreCall = body.IndexOf("RestoreAllSuspendedOnExit()", StringComparison.Ordinal);
        int engineStop = body.IndexOf("Engine.Stop()", StringComparison.Ordinal);

        Assert.True(restoreCall > 0, "Shutdown() 里没有调用 RestoreAllSuspendedOnExit —— 退出时不会恢复挂起进程");
        Assert.True(engineStop > 0, "Shutdown() 里找不到 Engine.Stop()");
        Assert.True(restoreCall < engineStop,
            $"RestoreAllSuspendedOnExit(offset {restoreCall}) 必须在 Engine.Stop(offset {engineStop}) 之前");
    }

    [Fact]
    public void RestoreAllSuspendedOnExit_UsesResumeRecord_NotBareResume()
    {
        // 退出恢复必须走 ResumeRecord（带 startTime 复检），不能裸 Resume(pid)。
        // 用户可能几小时后才关程序，PID 早被复用了。
        var root = RepoRoot();
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.App", "ViewModels", "MainViewModel.cs"));

        int methodStart = src.IndexOf("private void RestoreAllSuspendedOnExit()", StringComparison.Ordinal);
        Assert.True(methodStart > 0, "找不到 RestoreAllSuspendedOnExit()");

        // 取方法体（到下一个同级成员定义为止，粗略但足够）
        int methodEnd = src.IndexOf("\n    /// <summary>", methodStart + 1, StringComparison.Ordinal);
        if (methodEnd < 0) methodEnd = Math.Min(src.Length, methodStart + 2000);
        var body = src[methodStart..methodEnd];

        Assert.Contains("ResumeRecord", body);
        Assert.DoesNotContain("Cleanup.Resume(rec.Pid", body);   // 裸 PID 恢复
        Assert.DoesNotContain("ResumeProcess(", body);           // 绕过网关
    }

    [Fact]
    public void DisposalGuard_HasMultiProcessAppGuard()
    {
        // 结构性守卫：DisposalGuard 里必须有多进程应用判断，
        // 且必须区分动作级别（L1 放行、L2+ 拒绝）。
        var root = RepoRoot();
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Core", "Services", "DisposalGuard.cs"));

        Assert.Contains("MultiProcessApps.IsMember", src);
        // 必须显式列出被禁的动作级别——不能笼统禁全部（那样 L1 也没了）
        Assert.Contains("DisposalKind.L2Suspend", src);
        Assert.Contains("DisposalReject.MultiProcessApp", src);
    }

    [Fact]
    public void ResumeFailure_IsLoggedToAudit_NotOnlyDecisionLog()
    {
        // v0.41.0：恢复失败必须写 audit。
        // 决策日志有配额/去重，"某个进程恢复了没有"是关键事实，不能丢。
        //
        // v0.42.0：处理逻辑从 ResumeExpiredSuspends 拆到 ResumeExpiredOne
        // （为了让每条记录独立 try，一条异常不拖垮剩余的），所以搜索范围要覆盖两者。
        var root = RepoRoot();
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Core", "Services",
            "ResidentEngine.AutoActions.cs"));

        int one = src.IndexOf("private void ResumeExpiredOne(", StringComparison.Ordinal);
        Assert.True(one > 0, "找不到 ResumeExpiredOne()——恢复处理应已拆出");
        // v0.88.0：方法体随决策 Args 注释增长，固定 5000 字符窗口会把 L2ResumeGaveUp 切掉。
        // 改为截到方法结束（下一个方法声明/类结束）。
        var rest = src[(one + 10)..];
        int next = rest.IndexOf("    private void ", StringComparison.Ordinal);
        if (next < 0) next = rest.IndexOf("    internal ", StringComparison.Ordinal);
        var body = next > 0 ? rest[..next] : rest;

        Assert.Contains("_audit.Log", body);
        Assert.Contains("L2ResumeRetry", body);
        Assert.Contains("L2ResumeGaveUp", body);
        Assert.Contains("L2ResumeCancelled", body);
    }

    [Fact]
    public void Retry_DoesNotRewriteReason_AndUsesRetryCount()
    {
        // v0.42.0（P1）：重试分支曾把 Reason 改写成
        // `"租约挂起（恢复失败，5 分钟后重试）"`，导致孤儿恢复按 reason 匹配认不出来。
        // 现在必须保持 Reason 原值、用 RetryCount 记次数。
        //
        // 必须剥注释后断言——第一次写这条时，命中的是**我自己的说明注释**
        // （那段注释里引用了旧写法），假红。这正是项目已有的教训：
        // 全文 Contains 在多处出现时既会假绿也会假红。
        var root = RepoRoot();
        var src = StripComments(File.ReadAllText(Path.Combine(root, "src", "MemPilot.Core", "Services",
            "ResidentEngine.AutoActions.cs")));

        Assert.DoesNotContain(@"rec.Reason + ""（恢复失败", src);
        Assert.Contains("rec.RetryCount", src);
        Assert.Contains("MaxResumeRetry", src);
    }

    [Fact]
    public void ResumeExpiredSuspends_UsesPerItemTry_NotWholeLoop()
    {
        // v0.42.0（P2）：TakeExpired 先删记录再恢复，整个 foreach 包一个 try
        // 会让任何一条异常导致剩余记录永久丢失。
        var root = RepoRoot();
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Core", "Services",
            "ResidentEngine.AutoActions.cs"));

        int start = src.IndexOf("internal void ResumeExpiredSuspends()", StringComparison.Ordinal);
        Assert.True(start > 0);
        var body = src[start..src.IndexOf("private void ResumeExpiredOne(", start, StringComparison.Ordinal)];

        // 循环体里必须有 try，且调用的是拆出来的单条方法
        Assert.Contains("ResumeExpiredOne(rec", body);
        Assert.Contains("catch (Exception ex)", body);
    }
}
