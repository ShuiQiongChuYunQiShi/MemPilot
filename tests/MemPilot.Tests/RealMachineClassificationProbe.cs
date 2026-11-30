using MemPilot.Models;
using MemPilot.Services;
using Xunit;
using Xunit.Abstractions;

namespace MemPilot.Tests;

/// <summary>
/// 真机分类探针（v0.29.0）：对本机真实运行的进程跑一遍分类，
/// 输出游戏/反作弊相关进程的 Category 与保护状态，供人工核对。
///
/// 这是诊断型测试：不满足条件时只在输出里标注，不阻塞 CI
/// （不同机器上不一定有游戏进程在跑）。
/// </summary>
public class RealMachineClassificationProbe
{
    private readonly ITestOutputHelper _out;
    public RealMachineClassificationProbe(ITestOutputHelper output) => _out = output;

    [Fact]
    public void ClassifyRunningGameProcesses()
    {
        List<ProcessInfo> procs;
        try { procs = new ProcessService().EnumerateProcesses(); }
        catch (Exception ex) { _out.WriteLine($"跳过：枚举失败 {ex.Message}"); return; }

        var engine = new ClassificationEngine(new FeedbackStore(TestTmp.Dir));
        var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "deltaforceclient-win64-shipping", "sguard64", "sguard", "anticheatexpert",
            "wegame", "rail", "tcls_core", "df_helper_main"
        };
        var svc = new ServiceService();
        var services = svc.MapByPid(svc.EnumerateServices());

        foreach (var p in procs) engine.Classify(p, services, protectedNames);

        // 游戏/反作弊相关的进程（按名字匹配）
        var interesting = procs.Where(p =>
            p.Name.Contains("delta", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("sguard", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("wegame", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("rail", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("tcls", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("shipping", StringComparison.OrdinalIgnoreCase)
            || p.Category is ProcessCategory.Game or ProcessCategory.AntiCheat)
            .OrderBy(p => p.Name)
            .ToList();

        _out.WriteLine($"枚举 {procs.Count} 个进程，其中游戏/反作弊相关 {interesting.Count} 个：");
        _out.WriteLine($"{"name",-34} {"category",-16} {"protected",-10} {"userProt",-9} trim?");
        _out.WriteLine(new string('-', 88));

        int violations = 0;
        foreach (var p in interesting)
        {
            bool safe = TrimSelection.IsSafe(p, foregroundPid: 0, new HashSet<int>(), DateTime.Now);
            bool isGameOrAc = p.Category is ProcessCategory.Game
                or ProcessCategory.GameLauncher or ProcessCategory.AntiCheat;
            if (isGameOrAc && safe) violations++;
            _out.WriteLine($"{Trunc(p.Name, 34),-34} {p.Category,-16} {p.IsProtected,-10} {p.UserProtected,-9} " +
                           $"{(safe ? "YES" : "no")}");
        }

        _out.WriteLine(new string('-', 88));
        _out.WriteLine(violations == 0
            ? "OK：所有游戏/反作弊进程均被排除，不可 trim"
            : $"警告：{violations} 个游戏/反作弊进程仍可被 trim");
        Assert.Equal(0, violations);
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
