using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.107.0：输入法组件内存优先级守护。
///
/// ## 缺陷现场（2027-01-02 真机）
/// 用户报告"微信输入法打字很慢"。实测 `wetype_server` 内存优先级 LOW(2)
/// （`wetype_renderer` / `wetype_service` 是 NORMAL(5)），私有内存 665 MB、
/// 工作集只有 36–120 MB——大部分被换出到页面文件，每次击键都要从页面文件读回。
///
/// 来源不是 MemPilot（v0.43.0 起输入法在 DisposalGuard 被拒，审计无相关记录）：
/// 开机时 `wetype_update` 被 `asus_framework`（Armoury Crate）拉起，继承了该链的
/// LOW(2)；`wetype_server` 继承自 `wetype_update`。内存优先级会被子进程继承
/// （2027-01-02 实测：父进程设 2，子进程读到 2）。
///
/// 守护职责：每次刷新检查输入法组件（含更新器——它是引擎的父进程，会把优先级
/// 通过继承传下去），发现低于 NORMAL(5) 就恢复为 5。
/// </summary>
public class InputMethodPriorityGuardTests
{
    private static ProcessInfo P(string name, int pid = 7000) => new()
    {
        Pid = pid,
        Name = name,
        ExecutablePath = $@"C:\Program Files\Tencent\WeType\{name}.exe",
    };

    // ================= 被降级的输入法组件 → 恢复 NORMAL(5) =================

    [Theory]
    [InlineData("wetype_server", 2)]   // 本次真机现场：引擎被降为 LOW(2)
    [InlineData("wetype_server", 1)]   // 更低：VERY_LOW(1)
    [InlineData("wetype_renderer", 2)]
    [InlineData("wetype_service", 3)]
    [InlineData("sogouimebs", 2)]
    public void LoweredInputMethod_IsRestoredToNormal(string name, uint current)
    {
        var calls = new List<(int Pid, uint Prio)>();
        var result = InputMethodPriorityGuard.Repair(
            new[] { P(name, 4242) },
            _ => current,
            (pid, prio) => { calls.Add((pid, prio)); return true; });

        Assert.Equal(1, result.Repaired);
        Assert.Equal(0, result.Failed);
        Assert.Single(calls);
        Assert.Equal((4242, InputMethodPriorityGuard.NormalPriority), calls[0]);
        Assert.Single(result.RepairedTargets);
        Assert.Contains(name, result.RepairedTargets[0]);
    }

    [Fact]
    public void NormalPriority_IsNotTouched()
    {
        int setCalls = 0;
        var result = InputMethodPriorityGuard.Repair(
            new[] { P("wetype_server") },
            _ => 5u,
            (_, _) => { setCalls++; return true; });

        Assert.Equal(0, result.Repaired);
        Assert.Equal(0, setCalls);
    }

    // ================= 不越权：普通进程即使被降级也不碰 =================

    [Theory]
    [InlineData("notepad")]
    [InlineData("chrome")]
    [InlineData("node")]
    public void OrdinaryProcess_Lowered_IsNotTouched(string name)
    {
        int setCalls = 0;
        var result = InputMethodPriorityGuard.Repair(
            new[] { P(name) },
            _ => 2u,
            (_, _) => { setCalls++; return true; });

        Assert.Equal(0, result.Repaired);
        Assert.Equal(0, setCalls);
    }

    // ================= 边界：读不到 / 设失败 =================

    [Fact]
    public void UnreadablePriority_IsSkipped()
    {
        int setCalls = 0;
        var result = InputMethodPriorityGuard.Repair(
            new[] { P("wetype_server") },
            _ => null,
            (_, _) => { setCalls++; return true; });

        Assert.Equal(0, result.Repaired);
        Assert.Equal(0, result.Failed);
        Assert.Equal(0, setCalls);
    }

    [Fact]
    public void SetFailure_IsCounted()
    {
        var result = InputMethodPriorityGuard.Repair(
            new[] { P("wetype_server") },
            _ => 2u,
            (_, _) => false);

        Assert.Equal(0, result.Repaired);
        Assert.Equal(1, result.Failed);
        Assert.Single(result.FailedTargets);
    }

    // ================= 更新器也纳入守护（继承链源头） =================

    [Fact]
    public void WetypeUpdate_IsAlsoGuarded()
    {
        // 更新器本身不影响打字（L1 压缩可清理，见 UpdaterIsNotProtected_OnlyEngine），
        // 但它是引擎的父进程：被降级后重新拉起的 wetype_server 会通过继承再次变 LOW(2)。
        var calls = new List<(int Pid, uint Prio)>();
        var result = InputMethodPriorityGuard.Repair(
            new[] { P("wetype_update", 19860) },
            _ => 2u,
            (pid, prio) => { calls.Add((pid, prio)); return true; });

        Assert.Equal(1, result.Repaired);
        Assert.Single(calls);
        Assert.Equal((19860, InputMethodPriorityGuard.NormalPriority), calls[0]);
    }

    // ================= 混合集合：只恢复被降级的输入法组件 =================

    [Fact]
    public void MixedSet_OnlyLoweredInputMethodsAreRestored()
    {
        var procs = new[]
        {
            P("wetype_server", 1),
            P("wetype_renderer", 2),
            P("wetype_service", 3),
            P("notepad", 4),
        };
        var priorities = new Dictionary<int, uint?> { [1] = 2, [2] = 5, [3] = 1, [4] = 2 };
        var setCalls = new List<int>();
        var result = InputMethodPriorityGuard.Repair(
            procs,
            pid => priorities.TryGetValue(pid, out var v) ? v : null,
            (pid, _) => { setCalls.Add(pid); return true; });

        Assert.Equal(2, result.Repaired);
        Assert.Equal(new[] { 1, 3 }, setCalls.OrderBy(x => x).ToArray());
    }
}
