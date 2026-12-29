using MemPilot.Models;
using MemPilot.Services;
using Xunit;
using Xunit.Abstractions;

namespace MemPilot.Tests;

/// <summary>
/// 用本机真实 behavior.json 回放，验证证据引擎在真实数据上的判定分布。
/// 这不是断言型测试，是**诊断型**测试：输出每个进程的分数与轴结论，
/// 供人工核对"识别是否合理"。不满足条件时只在输出里标注，不让 CI 变红。
/// </summary>
public class JunkEvidenceRealDataProbe
{
    private readonly ITestOutputHelper _out;
    public JunkEvidenceRealDataProbe(ITestOutputHelper output) => _out = output;

    [EnvironmentFact("real-behavior-ledger")]
    public void Replay_RealBehaviorLedger()
    {
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MemPilot");
        var behaviorPath = Path.Combine(dataDir, "behavior.json");
        if (!File.Exists(behaviorPath))
            TestSkip.Because("behavior.json not found at " + behaviorPath);

        var ledger = BehaviorLedger.Load(behaviorPath);
        var rules = JunkRuleSet.BuiltinRules;
        var now = DateTime.UtcNow;
        var dayStart = now.ToLocalTime().Date.ToUniversalTime();

        // v0.31.0：用**真实进程枚举**而不是伪造路径。
        // 旧版本给每个进程塞 `C:\Program Files\Unknown\app.exe` + IsSigned=false，
        // 于是 identity 轴 100% Unknown——回放看不出识别能力，等于白跑。
        // 现在拿真实路径与签名，identity 轴才真正参与判定。
        List<ProcessInfo> procs;
        try
        {
            var service = new ProcessService();
            // v0.31.0：按**进程名去重**再回放。
            // 旧版本直接把枚举结果喂进去，40 条里 38 条是 ZCode/python 的不同 PID——
            // 同一份证据被算 38 遍，回放结论毫无信息量。
            // 这同时印证了 ProcessFamilyMap 的必要性：行为账本本就按名字聚合，
            // 判定也应该按名字/家族维度做，而不是按 PID。
            procs = service.EnumerateProcesses()
                .Where(p => ledger.Entries.ContainsKey(p.Name))
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(p => p.Memory.PrivateBytes).First())
                .OrderByDescending(p => ledger.Entries[p.Name].PeakPrivateWsBytes)
                .Take(40)
                .ToList();
        }
        catch (Exception ex)
        {
            TestSkip.Because($"process enumeration failed {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        if (procs.Count == 0)
            TestSkip.Because("no overlap between enumerated processes and the behavior ledger");
        _out.WriteLine($"真实枚举：{procs.Count} 个进程（与行为账本交集）");

        var audio = new HashSet<int>(procs.Where(p => p.AudioActive).Select(p => p.Pid));
        _out.WriteLine($"{"name",-30} {"score",5} {"grade",-8} {"tier",-6} axes");
        _out.WriteLine(new string('-', 100));

        int red = 0, pass = 0;
        foreach (var p in procs)
        {
            var r = JunkEvidenceEngine.Evaluate(p, procs, ledger.Entries, rules, 0, audio, now, dayStart);
            if (r.Grade == AxisVerdict.Fail) red++;
            if (r.Grade == AxisVerdict.Pass) pass++;
            var axesText = string.Join(" ", r.Axes.Select(a =>
                $"{a.Axis[..Math.Min(4, a.Axis.Length)]}={a.Verdict.ToString()[..4]}{(a.IsComplete ? "" : "*")}"));
            _out.WriteLine($"{p.Name,-30} {r.Score,5} {r.Grade,-8} {r.BestTier,-6} {axesText}");
        }
        _out.WriteLine(new string('-', 100));
        _out.WriteLine($"共 {procs.Count} 个进程，判红 {red} 个，判绿 {pass} 个（* = 该轴数据不完备）");
    }
}
