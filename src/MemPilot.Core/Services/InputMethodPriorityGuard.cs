using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 输入法组件内存优先级守护（v0.107.0）。
///
/// ## 缺陷现场（2027-01-02 真机）
/// 用户报告"微信输入法打字很慢"。实测：
/// <code>
/// wetype_server    Private 665 MB / WorkingSet 36–120 MB / 内存优先级 LOW(2)
/// wetype_renderer  内存优先级 NORMAL(5)
/// wetype_service   内存优先级 NORMAL(5)
/// wetype_update    内存优先级 LOW(2)
/// </code>
/// 引擎私有内存 665 MB 而工作集只剩 36–120 MB——大部分被换出到页面文件，
/// 每次击键都要从页面文件读回候选词模型，表现为"打字卡"。
///
/// ## 来源不是 MemPilot
/// v0.43.0 起输入法组件在 <see cref="DisposalGuard"/> 里被拒绝（连 L1 压缩也拒），
/// v0.69.0 移除了批量隐式优先级写入，当日审计无相关记录。
/// 真机证据链：开机时 <c>wetype_update</c> 由 <c>asus_framework</c>（Armoury Crate）
/// 进程拉起 → 继承了该链的 LOW(2)；<c>wetype_server</c> 继承自 <c>wetype_update</c>。
/// 内存优先级会被子进程继承（2027-01-02 实测：父进程设 2，子进程读到 2）。
///
/// ## 为什么需要守护
/// MemPilot 现有保护只防"自己误伤"（DisposalGuard / IsEcoQosSafe），不防"外部/继承降级"。
/// 本守护在每次刷新时检查输入法组件的内存优先级，低于 NORMAL(5) 就恢复为 NORMAL(5)，
/// 让这类外部降级在 MemPilot 运行后自动修复（并写审计）。
///
/// ## 收录范围
/// 输入法组件（<see cref="DisposalGuard.InputMethodNames"/>）+ <c>wetype_update</c>：
/// 更新器本身不影响打字（L1 压缩可清理，见 InputMethodProtectionTests.UpdaterIsNotProtected_OnlyEngine），
/// 但它是引擎的父进程——被降级后重新拉起的引擎会通过继承再次变 LOW(2)，所以优先级守护把它一并纳入。
/// </summary>
public static class InputMethodPriorityGuard
{
    /// <summary>MEMORY_PRIORITY_NORMAL（Windows 枚举值 5）。</summary>
    public const uint NormalPriority = 5;

    /// <summary>守护覆盖的进程名（去扩展名、小写精确匹配）。</summary>
    public static readonly IReadOnlyList<string> GuardedNames =
        DisposalGuard.InputMethodNames.Concat(new[] { "wetype_update" }).ToArray();

    private static readonly HashSet<string> GuardedSet =
        new(GuardedNames, StringComparer.OrdinalIgnoreCase);

    /// <summary>一次守护修复的结果。Targets 形如 "wetype_server (PID 20216)"。</summary>
    public sealed record RepairResult(
        int Repaired,
        int Failed,
        IReadOnlyList<string> RepairedTargets,
        IReadOnlyList<string> FailedTargets);

    /// <summary>该进程名是否属于守护范围（去扩展名、大小写不敏感、精确匹配）。</summary>
    public static bool IsGuarded(string? processName)
    {
        var n = ProcessFamilyMap.Normalize(processName);
        return n.Length > 0 && GuardedSet.Contains(n);
    }

    /// <summary>
    /// 检查输入法组件进程的内存优先级；低于 NORMAL(5) 的恢复为 NORMAL(5)。
    /// 只动守护名单内的进程，不碰其他进程（不越权）。
    /// 读不到优先级的进程跳过（可能刚退出/权限不足）；设置失败计入 Failed。
    /// </summary>
    public static RepairResult Repair(
        IEnumerable<ProcessInfo> procs,
        Func<int, uint?> readPriority,
        Func<int, uint, bool> setPriority)
    {
        int repaired = 0, failed = 0;
        var repairedTargets = new List<string>();
        var failedTargets = new List<string>();
        foreach (var p in procs)
        {
            if (!IsGuarded(p.Name)) continue;
            uint? prio;
            try { prio = readPriority(p.Pid); } catch { continue; }
            if (prio is null || prio >= NormalPriority) continue;
            bool ok;
            try { ok = setPriority(p.Pid, NormalPriority); } catch { ok = false; }
            if (ok)
            {
                repaired++;
                repairedTargets.Add($"{p.Name} (PID {p.Pid})");
            }
            else
            {
                failed++;
                failedTargets.Add($"{p.Name} (PID {p.Pid})");
            }
        }
        return new RepairResult(repaired, failed, repairedTargets, failedTargets);
    }
}
