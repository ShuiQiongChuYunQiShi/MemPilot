using System.Diagnostics;
using MemPilot.Services;
using Xunit;
using Xunit.Abstractions;

namespace MemPilot.Tests;

/// <summary>
/// v0.40.2（P1）：**永不按位置解析外部命令输出**。
///
/// ## 已实测的缺陷
/// 旧实现：<c>schtasks /query /fo CSV /nh</c> + <c>parts[0..4]</c> 位置索引。
/// 真机实测该命令只输出 **3 列**：
/// <code>
/// "\AliProctectUpdate","2026/12/6 14:46:17","就绪"
/// </code>
/// 于是 <c>Path</c> = 「2026/12/6 14:46:17」（时间戳），
/// <c>IsScheduledTaskProcess</c> 的路径比较永远失败 → <c>IsScheduledTask</c> 恒为 false。
///
/// ## 为什么不能用"改成 5 列"敷衍修
/// 带「要运行的任务」列的是 <c>/v</c>，它输出 **28 列**，且表头随系统语言变化
/// （中文系统就是「任务名/要运行的任务」）。位置索引在任何一处发生变化时都会静默错位——
/// 而错位的后果不是崩溃，是"看起来在工作，实际全是垃圾数据"。
///
/// ## 本文件守什么
/// 1. 真实 3 列输出**不得**产生 Path=时间戳（历史缺陷回归）
/// 2. 真实 28 列中文/英文输出都能正确定位两列
/// 3. 无法识别列时**返回空**，不退回位置索引
/// 4. 源码里不得出现 `parts[N]` 式位置解析
/// </summary>
public class ExternalOutputParsingTests
{
    private readonly ITestOutputHelper _out;

    public ExternalOutputParsingTests(ITestOutputHelper output) => _out = output;

    // ================= 历史缺陷回归：3 列输出 =================

    [Fact]
    public void ThreeColumnOutput_NeverPutsTimestampInPath()
    {
        // 旧命令的真实输出形态。修复后我们不再用这个命令，但**如果有人把它改回去**，
        // 解析器必须拒绝而不是产出垃圾。
        const string output = """
        "HostName","TaskName","Next Run Time"
        "PC-01","\AliProctectUpdate","2026/12/6 14:46:17"
        """;

        var tasks = ScheduledTaskService.Parse(output, out var diag);
        _out.WriteLine($"diag={diag} count={tasks.Count}");

        // 表头是英文 TaskName 但没有 Task To Run 列 → 路径列定位不到 →
        // 按形态 fallback：3 列里没有一列全是可执行路径 → 返回空
        Assert.DoesNotContain(tasks, t => t.Path.Contains("2026"));
        Assert.DoesNotContain(tasks, t => t.Path.Contains(":"));
    }

    [Fact]
    public void ThreeColumnOutputWithoutHeader_ReturnsEmpty()
    {
        // `/nh` 的真实形态：没有表头，3 列，且无法从形态确定哪列是路径。
        const string output = """
        "\AliProctectUpdate","2026/12/6 14:46:17","就绪"
        "\iGameCenterAdminActiveTask","N/A","就绪"
        """;

        var tasks = ScheduledTaskService.Parse(output, out var diag);

        Assert.Empty(tasks);
        Assert.Equal("no_header", diag);
    }

    // ================= 真实 28 列输出（中文系统） =================

    [Fact]
    public void RealChineseVerboseOutput_ParsesNameAndTaskToRun()
    {
        // 从真机 `schtasks /query /fo CSV /v` 抓下来的真实表头与两行数据
        const string output = "\"主机名\",\"任务名\",\"下次运行时间\",\"模式\",\"登录状态\",\"上次运行时间\",\"上次结果\",\"创建者\",\"要运行的任务\",\"起始于\",\"注释\",\"计划任务状态\",\"空闲时间\",\"电源管理\",\"作为用户运行\",\"删除没有计划的任务\",\"如果运行了 X 小时 X 分钟，停止任务\",\"计划\",\"计划类型\",\"开始时间\",\"开始日期\",\"结束日期\",\"天\",\"月\",\"重复: 每\",\"重复: 截止: 时间\",\"重复: 截止: 持续时间\",\"重复: 如果还在运行，停止\"\n" +
            "\"PC-01\",\"\\AliProctectUpdate\",\"2026/12/6 14:46:17\",\"就绪\",\"交互方式/后台方式\",\"2026/12/6 13:46:18\",\"0\",\"AliBaba\",\"C:\\Program Files (x86)\\AlibabaProtect\\1.0.70.3194\\AliProtectUpdate.exe \",\"N/A\",\"N/A\",\"已启用\",\"已禁用\",\"在电池模式停止, 不用电池启动\",\"SYSTEM\",\"已禁用\",\"72:00:00\",\"计划数据在此格式中不可用。\",\"每天 \",\"1:46:17\",\"2022/1/1\",\"2099/1/1\",\"每 1 天\",\"N/A\",\"1 小时， 0 分钟\",\"无\",\"24 小时， 0 分钟\",\"已禁用\"\n";

        var tasks = ScheduledTaskService.Parse(output, out var diag);

        _out.WriteLine($"diag={diag} count={tasks.Count} first={tasks.FirstOrDefault()?.Name}|{tasks.FirstOrDefault()?.Path}");
        Assert.Equal("ok", diag);
        var t = Assert.Single(tasks);
        Assert.Equal(@"\AliProctectUpdate", t.Name);
        Assert.Equal(@"C:\Program Files (x86)\AlibabaProtect\1.0.70.3194\AliProtectUpdate.exe", t.Path);
        Assert.DoesNotContain("2026", t.Path);
        Assert.Equal("就绪", t.Status);
        Assert.Equal("2026/12/6 13:46:18", t.LastRun);
        Assert.Equal("2026/12/6 14:46:17", t.NextRun);
    }

    // ================= 英文表头 =================

    [Fact]
    public void EnglishHeader_ParsesByName()
    {
        const string output =
            "\"HostName\",\"TaskName\",\"Next Run Time\",\"Status\",\"Last Run Time\",\"Task To Run\",\"Run As User\"\n" +
            "\"PC-01\",\"\\MyUpdate\",\"2026/12/7 03:00:00\",\"Ready\",\"2026/12/6 03:00:00\",\"C:\\Program Files\\V\\updater.exe\",\"SYSTEM\"\n";

        var tasks = ScheduledTaskService.Parse(output, out var diag);

        Assert.Equal("ok", diag);
        var t = Assert.Single(tasks);
        Assert.Equal(@"\MyUpdate", t.Name);
        Assert.Equal(@"C:\Program Files\V\updater.exe", t.Path);
    }

    [Fact]
    public void RepeatedHeaderRows_AndDuplicateTaskRows_AreSkipped()
    {
        // v0.90.0：真机 schtasks /query /fo CSV /v 输出会周期性重复表头（534 行里 134 行表头），
        // 且同一任务多计划重复出现；旧解析产出「任务名」幽灵条目与重复行。
        const string header = "\"HostName\",\"TaskName\",\"Next Run Time\",\"Status\",\"Last Run Time\",\"Task To Run\",\"Run As User\"\n";
        var output = header +
            "\"PC-01\",\"\\MyUpdate\",\"2026/12/7 03:00:00\",\"Ready\",\"2026/12/6 03:00:00\",\"C:\\Program Files\\V\\updater.exe\",\"SYSTEM\"\n" +
            header +
            "\"PC-01\",\"\\MyUpdate\",\"2026/12/7 03:00:00\",\"Ready\",\"2026/12/6 03:00:00\",\"C:\\Program Files\\V\\updater.exe\",\"SYSTEM\"\n" +
            "\"PC-01\",\"\\Second\",\"2026/12/7 04:00:00\",\"Ready\",\"2026/12/6 04:00:00\",\"C:\\Second\\s.exe\",\"SYSTEM\"\n";

        var tasks = ScheduledTaskService.Parse(output, out var diag);

        Assert.Equal("ok", diag);
        Assert.Equal(2, tasks.Count);
        Assert.DoesNotContain(tasks, t => t.Name is "任务名" or "TaskName");
        Assert.Equal(new[] { @"\MyUpdate", @"\Second" }, tasks.Select(t => t.Name).ToArray());
    }

    [Fact]
    public void ColumnOrderDoesNotMatter()
    {
        // 位置索引的致命弱点：列序一变就全错。按列名解析必须免疫。
        const string output =
            "\"Task To Run\",\"Status\",\"TaskName\"\n" +
            "\"C:\\A\\a.exe\",\"Ready\",\"\\TaskA\"\n";

        var tasks = ScheduledTaskService.Parse(output, out var diag);

        Assert.Equal("ok", diag);
        var t = Assert.Single(tasks);
        Assert.Equal(@"\TaskA", t.Name);
        Assert.Equal(@"C:\A\a.exe", t.Path);
    }

    // ================= 未知语言 → 按形态兜底 =================

    [Fact]
    public void UnknownLanguage_FallsBackToShapeDetection()
    {
        // 假装是某个没有列入别名表的语言：表头完全认不出。
        // 形态判据：值以 `\` 开头 = 任务名；含 .exe = 任务路径。
        const string output =
            "\"ColA\",\"ColB\",\"ColC\"\n" +
            "\"PC-01\",\"\\MyTask\",\"C:\\Program Files\\X\\x.exe\"\n" +
            "\"PC-01\",\"\\AnotherTask\",\"C:\\Program Files\\Y\\y.exe\"\n";

        var tasks = ScheduledTaskService.Parse(output, out var diag);

        Assert.Equal("shape_fallback", diag);
        Assert.Equal(2, tasks.Count);
        Assert.All(tasks, t => Assert.Contains(@"\", t.Name));
        Assert.All(tasks, t => Assert.EndsWith(".exe", t.Path));
    }

    [Fact]
    public void UnknownLanguage_WithAmbiguousShape_ReturnsEmptyInsteadOfGuessing()
    {
        // 有表头（3 个自然语言词），但列名认不出、值也没有可判形态 → **返回空**。
        // 关键纪律：宁可这个字段不可用，也不要产出"看起来有值"的错数据。
        const string output =
            "\"A\",\"B\",\"C\"\n" +
            "\"x\",\"y\",\"z\"\n" +
            "\"p\",\"q\",\"r\"\n";

        var tasks = ScheduledTaskService.Parse(output, out var diag);

        Assert.Empty(tasks);
        Assert.Equal("columns_unknown", diag);
    }

    // ================= CSV 正确性 =================

    [Fact]
    public void ParseCsv_HandlesQuotedCommasAndEscapedQuotes()
    {
        var cells = ScheduledTaskService.ParseCsv("\"a,b\",\"say \"\"hi\"\"\",plain");

        Assert.Equal(3, cells.Count);
        Assert.Equal("a,b", cells[0]);
        Assert.Equal("say \"hi\"", cells[1]);
        Assert.Equal("plain", cells[2]);
    }

    [Fact]
    public void ParseCsv_HandlesPathsWithChineseAndSpaces()
    {
        var cells = ScheduledTaskService.ParseCsv("\"C:\\Program Files\\腾讯\\game.exe \",\"N/A\"");
        Assert.Equal(@"C:\Program Files\腾讯\game.exe ", cells[0]);
        Assert.Equal("N/A", cells[1]);
    }

    // ================= 识别逻辑 =================

    [Fact]
    public void IsScheduledTaskProcess_MatchesByPath()
    {
        var tasks = new List<ScheduledTaskInfo>
        {
            new() { Name = @"\SomeTask", Path = @"C:\Program Files\V\updater.exe" }
        };

        Assert.True(ScheduledTaskService.IsScheduledTaskProcess(
            @"C:\Program Files\V\updater.exe", tasks));
        // 大小写不敏感（Windows 路径）
        Assert.True(ScheduledTaskService.IsScheduledTaskProcess(
            @"c:\program files\v\UPDATER.EXE", tasks));
        Assert.False(ScheduledTaskService.IsScheduledTaskProcess(
            @"C:\Program Files\Other\other.exe", tasks));
    }

    [Fact]
    public void IsScheduledTaskProcess_IgnoresEmptyPathTasks()
    {
        // 解析失败时 Path 为空。此时**不得**走"任务名含 exe 名"的兜底——
        // 否则任何同名进程都会被误判成计划任务。
        var tasks = new List<ScheduledTaskInfo>
        {
            new() { Name = @"\notepad", Path = "" }
        };

        Assert.False(ScheduledTaskService.IsScheduledTaskProcess(@"C:\Windows\notepad.exe", tasks));
    }

    [Theory]
    [InlineData("a")]        // 旧代码先执行 exeName[..^4] 再判长度 → 越界
    [InlineData("ab.exe")]   // stem 只有 2 字符：不做子串匹配
    public void IsScheduledTaskProcess_ShortNames_DoNotThrow(string exeName)
    {
        var tasks = new List<ScheduledTaskInfo>
        {
            new() { Name = @"\x", Path = @"C:\x\y.exe" }
        };
        Assert.False(ScheduledTaskService.IsScheduledTaskProcess(exeName, tasks));
    }

    // ================= 源码守卫 =================

    [Fact]
    public void ScheduledTaskService_HasNoPositionalIndexing()
    {
        // 结构性守卫：不得再出现 parts[0] / parts[1] 这类位置解析。
        // 位置索引在列数变化时**静默错位**——不崩溃、不报错，只是数据全错，
        // 这正是本次缺陷能从上线活到现在的唯一原因。
        var root = TestTmp.RepoRoot;
        var path = Path.Combine(root, "src", "MemPilot.Core", "Services", "ScheduledTaskService.cs");
        var src = File.ReadAllText(path);

        Assert.DoesNotContain("parts[0]", src);
        Assert.DoesNotContain("parts[1]", src);
        Assert.DoesNotContain("parts[2]", src);
        Assert.DoesNotContain("parts[3]", src);
        Assert.DoesNotContain("parts[4]", src);
    }

    // ================= 真机端到端（跳过条件：CI 上 schtasks 可能不可用） =================

    [Fact]
    public void RealSchtasks_ProducesUsablePaths_WhenAvailable()
    {
        // 端到端：真的调一次 schtasks。CI runner 上可能没有输出或无权限，
        // 此时跳过断言（但绝不能静默通过——要打印诊断）。
        var tasks = new ScheduledTaskService().Enumerate();
        _out.WriteLine($"diag={ScheduledTaskService.LastDiag} count={tasks.Count}");

        if (tasks.Count == 0)
        {
            _out.WriteLine("本环境无计划任务或 schtasks 不可用，跳过内容断言");
            return;
        }

        Assert.Equal("ok", ScheduledTaskService.LastDiag);

        // 核心断言：**没有一条 Path 是纯时间戳或无意义串**
        var withExe = tasks.Count(t => t.Path.Length > 0);
        _out.WriteLine($"有路径的任务: {withExe}/{tasks.Count}");
        Assert.True(withExe > 0, "真实 schtasks 输出里至少要有一些任务带可执行路径");

        foreach (var t in tasks.Take(20))
            _out.WriteLine($"  {t.Name} -> {t.Path}");

        // 至少要有一条能对上 Windows 系统目录或 Program Files
        Assert.Contains(tasks, t =>
            t.Path.Contains(@"C:\Windows", StringComparison.OrdinalIgnoreCase) ||
            t.Path.Contains(@"C:\Program Files", StringComparison.OrdinalIgnoreCase) ||
            t.Path.Contains("%windir%", StringComparison.OrdinalIgnoreCase) ||
            t.Path.Contains("%systemroot%", StringComparison.OrdinalIgnoreCase));
    }
}
