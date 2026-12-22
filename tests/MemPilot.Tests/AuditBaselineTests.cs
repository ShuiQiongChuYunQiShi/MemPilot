using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.42.0（P1）：**审计日志必须在"什么都没做"的日子里也能自证**。
///
/// ## 缺陷现场（2026-12-07）
/// 用户报告玩游戏时网络卡顿，要查"MemPilot 当时有没有动进程"。
/// `audit.json` 整个不见了——前一天 18:29 还有 333KB。
/// 没有它，我无法证明 MemPilot 当天零动作，用户也无法自证。排查直接卡死。
///
/// ## 事后查清的机制
/// <see cref="AuditLogger"/> 只在 `Log()` 被调用时才落盘，而 `Log()` 只在
/// 真正处置/拒绝处置时触发。一个整天零动作的运行**不产生任何文件**。
///
/// 关键认识：**「零动作」和「账本被删」在外部看起来完全一样。**
/// 这不是"文件丢了"的问题，是"账本无法证明自己没被动过"的问题。
///
/// ## 两个修复
/// 1. **每日基线**：每天第一次运行时写一条 <c>SessionBaseline</c>，
///    证明"我在场、我干净"。同一天只写一条，不刷屏。
/// 2. **侧车标记**：第一次成功落盘时写 <c>audit.json.seen</c>。
///    下次启动若发现"侧车在、账本不在"，就是被删了 → 记 diag。
///    这样"从未创建"与"被删"终于可以区分。
/// </summary>
[Collection("diag-global")]
public class AuditBaselineTests : IDisposable
{
    private readonly string _dir;

    public AuditBaselineTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        Diag.Reset();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string AuditPath => Path.Combine(_dir, "audit.json");
    private string SeenPath => AuditPath + ".seen";

    // ================= 基线条目 =================

    [Fact]
    public void ZeroActionRun_StillProducesAuditFile()
    {
        // 核心：什么都没做的一天，也必须留下一条基线。
        // 旧行为：零动作 → 没有任何 Log() 调用 → audit.json 从不被创建 → 无法自证。
        var log = new AuditLogger(_dir);
        Assert.False(File.Exists(AuditPath), "前置：还没有任何条目时不该有文件");

        log.LogDailyBaseline("0.42.0", 412);
        log.Flush();

        Assert.True(File.Exists(AuditPath), "基线落盘后必须有 audit.json —— 否则无法证明零动作");
        var entries = JsonFileStore.Load<List<AuditEntry>>(AuditPath);
        Assert.NotNull(entries);
        var baseline = Assert.Single(entries!);
        Assert.Equal(AuditLogger.BaselineAction, baseline.Action);
        Assert.Contains("0.42.0", baseline.Target);
        Assert.Contains("412", baseline.Target);
        // 基线不是处置动作，措辞必须让人一眼看出
        Assert.Contains("不代表任何处置动作", baseline.Result);
        // v0.78.0（#9）：基线条目带稳定 code，英文界面按模板渲染
        Assert.Equal("session.baseline", baseline.Code);
        Assert.Equal("Session baseline: this run started (no cleanup action performed)",
            AuditText.Render(baseline, k => k == "Audit_session_baseline" ? "Session baseline: this run started (no cleanup action performed)" : null));
    }

    [Fact]
    public void DailyBaseline_IsWrittenAtMostOncePerDay()
    {
        // 不刷屏：同一天重启多次也只留一条
        var log = new AuditLogger(_dir);
        log.LogDailyBaseline("0.42.0", 400);
        log.LogDailyBaseline("0.42.0", 401);
        log.LogDailyBaseline("0.42.0", 402);
        log.Flush();

        var entries = JsonFileStore.Load<List<AuditEntry>>(AuditPath)!;
        Assert.Single(entries.Where(e => e.Action == AuditLogger.BaselineAction));
    }

    [Fact]
    public void Baseline_DoesNotSwallowRealActions()
    {
        // 基线不能干扰真实处置记录
        var log = new AuditLogger(_dir);
        log.LogDailyBaseline("0.42.0", 400);
        log.Log(new AuditEntry
        {
            Action = "L1Trim",
            Target = "notepad (PID 1234)",
            Level = "L1Trim",
            Result = "工作集已回收"
        });
        log.Flush();

        var entries = JsonFileStore.Load<List<AuditEntry>>(AuditPath)!;
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Action == AuditLogger.BaselineAction);
        Assert.Contains(entries, e => e.Action == "L1Trim");
    }

    // ================= 侧车标记：区分「没创建」与「被删」 =================

    [Fact]
    public void FirstFlush_CreatesSeenMarker()
    {
        var log = new AuditLogger(_dir);
        Assert.False(File.Exists(SeenPath));

        log.LogDailyBaseline("0.42.0", 400);
        log.Flush();

        Assert.True(File.Exists(SeenPath), "首次落盘必须留下侧车标记 —— 它是「曾经存在过」的唯一证据");
        Assert.True(File.Exists(AuditPath));
    }

    [Fact]
    public void VanishedLedger_IsDetectedViaMarker()
    {
        // 模拟真实场景：先有过账本（侧车已写），后来 audit.json 被删。
        var first = new AuditLogger(_dir);
        first.LogDailyBaseline("0.42.0", 400);
        first.Flush();
        Assert.True(File.Exists(AuditPath));
        Assert.True(File.Exists(SeenPath));

        // 外部删除（不是 /reset，不是任何 MemPilot 代码路径——就是文件没了）
        File.Delete(AuditPath);
        Diag.Reset();

        // 下次启动
        var second = new AuditLogger(_dir);

        // 必须留下证据，而不是静默当作首次运行
        Assert.Contains(Diag.Recent(),
            l => l.Contains("audit:vanished", StringComparison.Ordinal));
    }

    [Fact]
    public void FirstEverRun_IsNotReportedAsVanished()
    {
        // 全新安装：没有账本也没有侧车 → 正常，不该报"被删"
        var log = new AuditLogger(_dir);

        Assert.DoesNotContain(Diag.Recent(),
            l => l.Contains("audit:vanished", StringComparison.Ordinal));
        _ = log;
    }

    [Fact]
    public void MarkerSurvivesWhenLedgerIsRewritten()
    {
        // 正常滚动/重写不该被误判成"消失"
        var a = new AuditLogger(_dir);
        a.LogDailyBaseline("0.42.0", 400);
        a.Flush();

        var b = new AuditLogger(_dir);
        b.Log(new AuditEntry { Action = "Resume", Target = "x (PID 1)", Level = "Resume", Result = "ok" });
        b.Flush();

        Diag.Reset();
        var c = new AuditLogger(_dir);
        Assert.DoesNotContain(Diag.Recent(), l => l.Contains("audit:vanished", StringComparison.Ordinal));
        _ = c;
    }

    // ================= 侧车升级：截断/改写也可检测（v0.48.0） =================

    [Fact]
    public void TruncatedLedger_IsDetectedViaMarker()
    {
        // 旧版侧车只知道"曾经存在"，文件被截断（仍存在）就完全看不出。
        var first = new AuditLogger(_dir);
        first.LogDailyBaseline("0.42.0", 400);
        first.Flush();
        Assert.True(new FileInfo(AuditPath).Length > 0);

        File.WriteAllText(AuditPath, "[]");   // 外部截断：合法 JSON，但历史条目没了
        Diag.Reset();

        _ = new AuditLogger(_dir);

        Assert.Contains(Diag.Recent(), l => l.Contains("audit:tampered", StringComparison.Ordinal));
    }

    [Fact]
    public void IntactLedger_IsNotReportedAsTampered()
    {
        var first = new AuditLogger(_dir);
        first.LogDailyBaseline("0.42.0", 400);
        first.Flush();

        Diag.Reset();
        _ = new AuditLogger(_dir);

        Assert.DoesNotContain(Diag.Recent(), l => l.Contains("audit:tampered", StringComparison.Ordinal));
    }

    // ================= 源码守卫 =================

    [Fact]
    public void MainViewModel_WritesBaselineOnFirstEnumeration()
    {
        // 基线必须真的接线，不能只是 AuditLogger 上有个没人调的方法
        //（这正是 CleanupBackup 的教训：写好了但零调用）
        var root = TestTmp.RepoRoot;
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.App", "ViewModels", "MainViewModel.cs"));

        Assert.Contains("Audit.LogDailyBaseline(", src);
        // 必须在第一次枚举时触发
        int baseline = src.IndexOf("Audit.LogDailyBaseline(", StringComparison.Ordinal);
        int firstEnum = src.IndexOf("_enumerationCount == 1", StringComparison.Ordinal);
        Assert.True(firstEnum > 0, "基线应绑定到第一次枚举（此时才知道进程数）");
        Assert.True(Math.Abs(baseline - firstEnum) < 500,
            "LogDailyBaseline 调用应紧邻 _enumerationCount == 1 判断");
    }
}
