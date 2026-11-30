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

    [Fact]
    public void Replay_RealBehaviorLedger()
    {
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MemPilot");
        var behaviorPath = Path.Combine(dataDir, "behavior.json");
        if (!File.Exists(behaviorPath))
        {
            _out.WriteLine($"跳过：找不到 {behaviorPath}");
            return;
        }

        var ledger = BehaviorLedger.Load(behaviorPath);
        var rules = JunkRuleSet.BuiltinRules;
        var now = DateTime.UtcNow;

        // 构造最小 ProcessInfo：只有名字/路径/签名未知（真实刷新里会有更多）
        var procs = ledger.Entries.Values
            .OrderByDescending(e => e.PeakPrivateWsBytes)
            .Take(40)
            .Select(e => new ProcessInfo
            {
                Pid = 1,
                Name = e.Name,
                ExecutablePath = @"C:\Program Files\Unknown\app.exe",
                IsSigned = false,
                SignatureVerified = false,
                StartTime = now.AddHours(-12).ToLocalTime(),
                Memory = new MemoryMetrics { TotalCpuTime = TimeSpan.FromMinutes(1) },
            })
            .ToList();

        var audio = new HashSet<int>();
        _out.WriteLine($"{"name",-30} {"score",5} {"grade",-8} {"tier",-6} axes");
        _out.WriteLine(new string('-', 100));

        int red = 0;
        foreach (var p in procs)
        {
            var r = JunkEvidenceEngine.Evaluate(p, procs, ledger.Entries, rules, 0, audio, now);
            if (r.Grade == AxisVerdict.Fail) red++;
            var axesText = string.Join(" ", r.Axes.Select(a =>
                $"{a.Axis[..Math.Min(4, a.Axis.Length)]}={a.Verdict.ToString()[..4]}{(a.IsComplete ? "" : "*")}"));
            _out.WriteLine($"{p.Name,-30} {r.Score,5} {r.Grade,-8} {r.BestTier,-6} {axesText}");
        }
        _out.WriteLine(new string('-', 100));
        _out.WriteLine($"共 {procs.Count} 个进程，判红 {red} 个（* = 该轴数据不完备）");
    }
}
