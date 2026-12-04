using System.Text.RegularExpressions;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 守卫（v0.36.0）：**禁止拿界面文案当逻辑键**。
///
/// 背景缺陷：`MainViewModel` 曾用
/// <c>title.Contains(UiStrings.Get("Habit_Period"))</c> 判断"这是不是时段提醒"。
/// 后果：
/// - 切到英文/日语后 Get 返回译文，比对永远失败 → 时段提醒**静默失效**
/// - 改一个字的文案就会破坏逻辑
///
/// 正确做法是走稳定的 code（<see cref="AlertNotice"/>）。本测试扫描源码，
/// 禁止把 UiStrings.Get 的返回值用于比较/包含判断。
/// </summary>
public class NoUiTextAsLogicKeyTests
{
    private static string RepoRoot() => Directory.GetParent(TestTmp.Dir)!.FullName;

    /// <summary>
    /// 危险模式：UiStrings.Get(...) 出现在 Contains / == / != / StartsWith / EndsWith / switch 里。
    /// 允许的场景：直接赋值给 Text、作为 MessageBox 标题、拼进日志——那些是纯展示。
    /// </summary>
    private static readonly Regex DangerousPattern = new(
        @"(?:Contains|StartsWith|EndsWith|Equals)\s*\(\s*UiStrings\.Get\s*\(" +
        @"|UiStrings\.Get\s*\([^)]*\)\s*(?:==|!=)" +
        @"|(?:==|!=)\s*UiStrings\.Get\s*\(",
        RegexOptions.Compiled);

    [Fact]
    public void NoSourceFile_UsesUiTextForLogic()
    {
        var offenders = new List<string>();

        foreach (var path in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;

            var lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("*")) continue;   // 注释

                // 显式豁免：行内或**紧邻上一行**标注 `no-ui-logic-key` 并说明理由。
                // 只允许"兼容老配置的兜底路径"使用，主路径必须是稳定 code。
                var prev = i > 0 ? lines[i - 1] : "";
                if (line.Contains("no-ui-logic-key", StringComparison.Ordinal) ||
                    prev.Contains("no-ui-logic-key", StringComparison.Ordinal)) continue;

                if (DangerousPattern.IsMatch(line))
                    offenders.Add($"{Path.GetFileName(path)}:{i + 1}: {trimmed}");
            }
        }

        Assert.True(offenders.Count == 0,
            "以下位置把界面文案当逻辑键用了——切语言后会静默失效。请改用稳定的 code：\n"
            + string.Join("\n", offenders));
    }

    [Fact]
    public void AlertNotice_CodesAreStableAndUnique()
    {
        // code 是跨版本契约（可能被日志/外部消费者引用），必须唯一且小写下划线
        var codes = typeof(AlertNotice)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(codes);
        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches("^[a-z][a-z0-9_]*$", c));
    }

    [Fact]
    public void AlertNotice_IsARecord_SoCodeAndTextTravelTogether()
    {
        // 结构化传参而不是三个 string——防止再次出现"只有标题没有 code"
        var notice = new AlertNotice(
            AlertNotice.CodeHabitHint, "时段提醒", "内容", false, new[] { "19" });

        Assert.Equal(AlertNotice.CodeHabitHint, notice.Code);
        Assert.Equal("时段提醒", notice.Title);
        Assert.False(notice.Warning);
        Assert.Single(notice.Args);
    }

    [Fact]
    public void BackgroundScan_WritesRefreshTrackNotActionTrack()
    {
        // 守卫（v0.36.0）：后台自动扫描不得写 Status（动作轨）。
        //
        // 背景缺陷：BuildProgramCatalogInBackground 由构造函数 Task.Run 自动发起，
        // 却通过 SetUi(() => Status = msg) 写文案。Status 是"用户操作反馈"轨，
        // 写入即占 60 秒优先窗口——于是启动时状态栏闪「程序清单：注册表 N 条」，
        // 用户真正该看到的反馈被压住；测试里还会盖掉双轨断言（CI 偶发红）。
        //
        // 规则：这条路径的进度只能走 RefreshStatus（刷新噪音轨）。
        var path = Path.Combine(RepoRoot(), "src", "MemPilot.App", "ViewModels", "MainViewModel.SettingsPage.cs");
        var body = File.ReadAllText(path);

        var start = body.IndexOf("BuildProgramCatalogInBackground()", StringComparison.Ordinal);
        Assert.True(start >= 0, "找不到 BuildProgramCatalogInBackground——本守卫需要跟着实现更新");

        // 只取该方法的实现体：从声明处到下一个 /// <summary>
        body = body[start..];
        var next = body.IndexOf("\n    /// <summary>", StringComparison.Ordinal);
        if (next > 0) body = body[..next];

        Assert.DoesNotContain("Status =", body);
        Assert.Contains("RefreshStatus", body);
    }
}
