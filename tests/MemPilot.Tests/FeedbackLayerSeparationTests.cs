using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.40.2（P1）：**用户输入只追加，不覆盖**。
///
/// ## 已实测的缺陷
/// <code>
/// fb.SetWorkload("mytool", ..., WorkloadKind.Work);
/// // 下一轮分类：
/// Category = Unknown      ← 分类被清掉了
/// CategoryReason = "user_feedback"
/// </code>
///
/// ## 根因
/// <see cref="FeedbackEntry.ReportedCategory"/> 旧模型是**非空枚举**，默认值
/// <see cref="ProcessCategory.Unknown"/>。三种"不涉及分类"的写入都留下了这个默认值：
/// <list type="number">
/// <item><c>SetWorkload</c>（标记用途）</item>
/// <item>右键「需保留 / 可清理 / 标记为系统」（SubmitFeedback）</item>
/// <item>历史数据里的 MarkKeep/MarkCleanable 条目</item>
/// </list>
/// 而分类器一律 <c>p.Category = fb.ReportedCategory</c> 并无条件 return——
/// 一条标签就静默冻结/清空了整条分类链。
///
/// ## 修复
/// ReportedCategory 改可空。null = 未指定分类 → 只应用标签，**继续走规则链**。
/// </summary>
public class FeedbackLayerSeparationTests : IDisposable
{
    private readonly string _dir;
    private readonly FeedbackStore _feedback;
    private readonly ClassificationEngine _engine;

    public FeedbackLayerSeparationTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-fblayer-" + Guid.NewGuid().ToString("N"));
        _feedback = new FeedbackStore(_dir);
        _engine = new ClassificationEngine(_feedback);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessInfo P(string name, string path)
        => new() { Pid = 7000, Name = name, ExecutablePath = path };

    private void Classify(ProcessInfo p) => _engine.Classify(p, new(), new HashSet<string>());

    // ================= 核心：标记用途不得影响分类 =================

    [Fact]
    public void SetWorkload_DoesNotClobberCategory()
    {
        // 实测缺陷的直接复现。用 Program Files 下的进程：规则链能给出 ThirdPartyApp，
        // 如果反馈层覆盖了分类，就会变成 Unknown。
        //
        // 注意：这个差异**必须用"规则链本会给出非 Unknown"的进程才看得出来**。
        // 早先想用 mytool.exe 在 D:\tools\ 下，那条路径走完规则链也是 Unknown，
        // 于是"被覆盖"与"没覆盖"结果相同，测试会假绿。
        const string name = "someapp";
        const string path = @"C:\Program Files\SomeVendor\someapp.exe";
        _feedback.SetWorkload(name, path, WorkloadKind.Work);

        var p = P(name, path);
        Classify(p);

        Assert.NotEqual(ProcessCategory.Unknown, p.Category);
        Assert.Equal("third_party_path", p.CategoryReason);
    }

    [Fact]
    public void SetWorkload_StoresNullReportedCategory()
    {
        // 数据层断言：写入的条目本身就不该带分类。
        _feedback.SetWorkload("mytool", @"D:\tools\mytool.exe", WorkloadKind.Work);

        var entry = _feedback.Find("mytool", @"D:\tools\mytool.exe", "");
        Assert.NotNull(entry);
        Assert.Null(entry!.ReportedCategory);
        Assert.Equal(WorkloadKind.Work, entry.ReportedWorkload);
    }

    [Fact]
    public void SetWorkload_StillAppliesTheWorkloadMark()
    {
        // 修复不能过头：用途标记本身必须还在（它走 FindWorkload，不经分类器）。
        _feedback.SetWorkload("someapp", @"C:\Program Files\X\someapp.exe", WorkloadKind.Entertainment);

        Assert.Equal(WorkloadKind.Entertainment,
            _feedback.FindWorkload("someapp", @"C:\Program Files\X\someapp.exe"));
    }

    // ================= 标记保留/可清理：标签生效，分类不动 =================

    [Fact]
    public void MarkKeep_AppliesLabelButKeepsRuleClassification()
    {
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "someapp",
            ExecutablePath = @"C:\Program Files\X\someapp.exe",
            MarkKeep = true,
            ReportedCategory = null,   // v0.40.2 之后 UI 就这么写
        });

        var p = P("someapp", @"C:\Program Files\X\someapp.exe");
        Classify(p);

        Assert.True(p.IsWhitelisted, "保留标记必须生效");
        Assert.Equal(ProcessCategory.ThirdPartyApp, p.Category);
        Assert.Equal("third_party_path", p.CategoryReason);
    }

    [Fact]
    public void MarkCleanable_AppliesLabelButKeepsRuleClassification()
    {
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "junkapp",
            ExecutablePath = @"C:\Program Files\JunkVendor\junkapp.exe",
            MarkCleanable = true,
            ReportedCategory = null,
        });

        var p = P("junkapp", @"C:\Program Files\JunkVendor\junkapp.exe");
        Classify(p);

        Assert.True(p.IsBlacklisted);
        Assert.Equal(ProcessCategory.ThirdPartyApp, p.Category);
    }

    // ================= 显式修正分类仍然生效 =================

    [Fact]
    public void ExplicitCategoryCorrection_StillWins()
    {
        // 反馈的**正当用途**不能被削弱：用户明确说"这是游戏"，就必须是游戏。
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "mytool",
            ExecutablePath = @"D:\tools\mytool.exe",
            ReportedCategory = ProcessCategory.Game,
        });

        var p = P("mytool", @"D:\tools\mytool.exe");
        Classify(p);

        Assert.Equal(ProcessCategory.Game, p.Category);
        Assert.Equal("user_feedback", p.CategoryReason);
    }

    [Fact]
    public void ExplicitCorrection_SkipsLaterRules()
    {
        // 明确修正必须 return，不能继续被后面的 publisher/path 规则覆盖回去。
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "someapp",
            ExecutablePath = @"C:\Program Files\X\someapp.exe",
            ReportedCategory = ProcessCategory.DevTool,
        });

        var p = P("someapp", @"C:\Program Files\X\someapp.exe");
        Classify(p);

        Assert.Equal(ProcessCategory.DevTool, p.Category);
    }

    [Fact]
    public void MarkSystem_StillGrantsProtection_WithBasis()
    {
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "mycritical",
            ExecutablePath = @"C:\Tools\mycritical.exe",
            MarkSystem = true,
        });

        var p = P("mycritical", @"C:\Tools\mycritical.exe");
        Classify(p);

        Assert.True(p.IsSystemProcess);
        Assert.True(p.IsProtected);
        Assert.Equal(ProtectionBasis.UserMarkedSystem, p.ProtectionBasis);
    }

    // ================= 硬安全不变式仍然优先 =================

    [Fact]
    public void SafetyInvariants_StillBeatFeedback()
    {
        // 把 svchost 标成"可清理"+"分类=ThirdPartyApp"，它仍必须是受保护的系统关键进程。
        _feedback.Add(new FeedbackEntry
        {
            ProcessName = "svchost",
            ExecutablePath = @"C:\Windows\System32\svchost.exe",
            MarkCleanable = true,
            ReportedCategory = ProcessCategory.ThirdPartyApp,
        });

        var p = P("svchost", @"C:\Windows\System32\svchost.exe");
        Classify(p);

        Assert.Equal(ProcessCategory.SystemCritical, p.Category);
        Assert.True(p.IsProtected);
        // 标签仍要能显示出来（用户确实点过），但不构成处置依据
        Assert.True(p.IsBlacklisted);
    }

    // ================= 旧数据迁移 =================

    [Fact]
    public void LegacyUnknownCategory_WithWorkloadMark_IsMigratedToNull()
    {
        // 模拟 v0.40.1 写出的文件：SetWorkload 留下了 "ReportedCategory": 0
        var path = Path.Combine(_dir, "feedback.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, """
        [
          {
            "ProcessName": "legacytool",
            "ExecutablePath": "C:\\Program Files\\L\\legacytool.exe",
            "ReportedCategory": 0,
            "ReportedWorkload": 0,
            "MarkKeep": false
          }
        ]
        """);

        var store = new FeedbackStore(_dir);
        var entry = store.Find("legacytool", @"C:\Program Files\L\legacytool.exe", "");

        Assert.NotNull(entry);
        Assert.Null(entry!.ReportedCategory);
        Assert.Equal(WorkloadKind.Unknown, entry.ReportedWorkload);   // 0 = Unknown，标记本身保留
    }

    [Fact]
    public void LegacyUnknownCategory_WithKeepMark_IsMigratedToNull()
    {
        var path = Path.Combine(_dir, "feedback.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, """
        [ { "ProcessName": "keepme", "ExecutablePath": "C:\\keepme.exe", "ReportedCategory": 0, "MarkKeep": true } ]
        """);

        var store = new FeedbackStore(_dir);
        var entry = store.Find("keepme", @"C:\keepme.exe", "");

        Assert.NotNull(entry);
        Assert.Null(entry!.ReportedCategory);
        Assert.True(entry.MarkKeep);
    }

    [Fact]
    public void LegacyExplicitCategory_IsNotMigrated()
    {
        // 迁移必须只清"其实没指定"的。用户真的点过"这是游戏"的不许动。
        var path = Path.Combine(_dir, "feedback.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, """
        [ { "ProcessName": "realtool", "ExecutablePath": "C:\\realtool.exe", "ReportedCategory": 1 } ]
        """);

        var store = new FeedbackStore(_dir);
        var entry = store.Find("realtool", @"C:\realtool.exe", "");

        Assert.NotNull(entry);
        Assert.Equal(ProcessCategory.SystemCritical, entry!.ReportedCategory);   // 1 = SystemCritical
    }

    [Fact]
    public void LegacyUnknownCategory_Alone_IsNotMigrated()
    {
        // 保守边界：孤立的一条 Unknown 且无任何其他标记，不改。
        // 那种条目本身没意义（也匹配不到处置意图），但迁移只该动"确定是默认值遗留"的。
        var path = Path.Combine(_dir, "feedback.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, """
        [ { "ProcessName": "lonely", "ExecutablePath": "C:\\lonely.exe", "ReportedCategory": 0 } ]
        """);

        var store = new FeedbackStore(_dir);
        var entry = store.Find("lonely", @"C:\lonely.exe", "");

        Assert.NotNull(entry);
        Assert.Equal(ProcessCategory.Unknown, entry!.ReportedCategory);
    }
}
