using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>建议来源（v0.21.0）：决定卡片文案与可执行动作。</summary>
public enum JunkAdviceKind
{
    /// <summary>整天未使用的垃圾进程：可挂起或结束。</summary>
    Junk,
    /// <summary>长驻未用的高占用进程：**只建议挂起**（没有垃圾证据，结束不成立）。</summary>
    LongResident,
}

/// <summary>一次垃圾进程建议（v0.15.0，v0.17.0 补充来源信息，v0.21.0 增加来源类型）。</summary>
public class JunkAdvice
{
    public JunkAdviceKind Kind { get; init; } = JunkAdviceKind.Junk;
    public List<ProcessInfo> Candidates { get; init; } = new();
    public long TotalPrivateBytes { get; init; }
    public string Reason { get; init; } = "";
    public string NamesText { get; init; } = "";
    /// <summary>来自用户标记「可清理」的数量（v0.17.0：文案要能区分来源）。</summary>
    public int MarkedCount { get; init; }
    /// <summary>来自四轴证据判定（JunkEvidenceEngine 判红）的数量（v0.31.0）。</summary>
    public int EvidenceCount { get; init; }
}

/// <summary>
/// 垃圾进程建议（v0.15.0）：找出"整天没被用过"的垃圾进程，交给用户决定
/// 挂起 2h / 8h 还是结束。**只建议，绝不自动执行**。
///
/// 数据依据（第四轮复盘）：
/// - 安全过滤（受保护/系统/服务/前台/发声/白名单/最小存活期）必须整体继承——
///   v0.17.0 起与 JunkSweeper 共用 <see cref="JunkSafetyFilter"/> 单一实现。
/// - HabitHint 111 次零响应的教训：单向提示无效，所以配 JunkAdviceStore 做反馈学习。
/// - v0.17.0：**当前有可见窗口的进程一律不推荐**——实测教训是"整天空开的窗口
///   被判成今天未使用"，差一点建议关闭用户正在用的窗口。
/// </summary>
public static class JunkAdvisor
{
    /// <summary>已运行不足该时长的进程不提示（避免骚扰刚启动的更新器）。</summary>
    public static readonly TimeSpan MinResidentAge = TimeSpan.FromHours(2);

    /// <summary>一次建议最多列出的进程数。</summary>
    public const int MaxCandidates = 5;

    /// <summary>
    /// 计算一次建议。返回 null 表示没有值得提示的对象。
    /// </summary>
    public static JunkAdvice? Recommend(
        List<ProcessInfo> procs,
        IReadOnlyDictionary<string, ProcessBehavior> behaviors,
        int foregroundPid,
        HashSet<int> audioPids,
        IReadOnlyCollection<string> whitelist,
        int minAgeSeconds,
        JunkAdviceStore? adviceStore,
        DateTime nowUtc,
        IReadOnlyCollection<string>? markedCleanable = null,
        IReadOnlyList<JunkRule>? rules = null,
        // v0.38.0：语料收集钩子。判红时把"判决 + 信号快照"落盘，供将来标定阈值用。
        // 可选参数：null 表示不收集（测试与纯函数路径保持原样）。
        Action<ProcessInfo, JunkEvidenceResult>? onRedVerdict = null)
    {
        // ① 确定性通道：Bloatware 分类 + 孤儿残留（复用 JunkSweeper，它内部走 JunkSafetyFilter）
        var junk = JunkSweeper.BuildPlan(procs, foregroundPid, audioPids, whitelist, minAgeSeconds);
        // 注意：junk 为空不能提前返回——下面还有证据通道与「用户标记可清理」独立通道

        // ② 证据通道（v0.31.0）：JunkEvidenceEngine 判红才进建议。
        //
        // 为什么需要：v0.28 就写好了四轴证据引擎，但它只往进程页写两列，从未参与决策——
        // 实测 3886 条建议里被建议的对象 100% 来自内置 12 个名字，零个新发现。
        // 现在让它真正说话：判红（score≥60 且 ≥2 条独立轴）才进候选，
        // Unknown 一律不进（数据不足不猜——这是 download-guard 的核心纪律）。
        //
        // 与确定性通道的关系：两条通道并列、去重后合并。
        // 确定性通道保证"已知垃圾不会因为证据不足而漏掉"，
        // 证据通道负责"发现名单外的垃圾"。
        var evidenceHits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (rules is { Count: > 0 })
        {
            var dayStart = nowUtc.ToLocalTime().Date.ToUniversalTime();
            foreach (var p in procs)
            {
                var r = JunkEvidenceEngine.Evaluate(p, procs, behaviors, rules, foregroundPid, audioPids, nowUtc, dayStart);
                if (r.Grade == AxisVerdict.Fail)
                {
                    evidenceHits.Add(p.Name);
                    // v0.38.0：判红即落语料（标签为"未复核"，等用户纠正或处置来升级标签）。
                    try { onRedVerdict?.Invoke(p, r); } catch { /* 语料是辅助，失败不影响识别 */ }
                }
            }
        }

        var nowLocal = nowUtc.ToLocalTime();
        var dayStartUtc = nowLocal.Date.ToUniversalTime();   // 本地今天 00:00 对应的 UTC

        var picked = new List<ProcessInfo>();
        var pickedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in junk)
        {
            var p = item.Process;
            if (p.HasVisibleWindow) continue;                // v0.17.0：此刻有窗口 = 别推荐

            // 今天用过没有？（行为账本：LastActiveUtc 是否落在今天）
            if (behaviors.TryGetValue(p.Name, out var b) && b.LastActiveUtc >= dayStartUtc)
                continue;

            if (!OlderThanMinResident(p, nowUtc)) continue;  // 已运行 ≥2h
            if (adviceStore != null && !adviceStore.ShouldSuggest(p.Name, nowUtc)) continue;

            picked.Add(p);
            pickedNames.Add(p.Name);
        }

        // ③ 证据通道合并（v0.31.0）：JunkEvidenceEngine 判红的进程。
        // 与 ① 的确定性通道走同一套后置过滤（安全边界 + 今日未活跃 + 2h + 学习冷却），
        // 唯一的区别是"怎么进来的"——这里多一次 IsEligible 复检，因为证据引擎只判"是不是垃圾"，
        // 不判"能不能动"（安全边界是 DisposalGuard 的职责）。
        var evidencePicked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in procs)
        {
            if (!evidenceHits.Contains(p.Name)) continue;
            if (pickedNames.Contains(p.Name)) continue;      // 确定性通道已收
            if (!JunkSafetyFilter.IsEligible(p, foregroundPid, audioPids, whitelist, minAgeSeconds, nowLocal))
                continue;
            if (p.HasVisibleWindow) continue;
            if (behaviors.TryGetValue(p.Name, out var eb) && eb.LastActiveUtc >= dayStartUtc) continue;
            if (!OlderThanMinResident(p, nowUtc)) continue;
            if (adviceStore != null && !adviceStore.ShouldSuggest(p.Name, nowUtc)) continue;

            picked.Add(p);
            pickedNames.Add(p.Name);
            evidencePicked.Add(p.Name);
        }

        // ④ 用户右键标记「可清理」的进程独立纳入（不在内置垃圾名单里）。
        // v0.17.0：安全过滤与 JunkSweeper 共用 JunkSafetyFilter，不再"两处复制靠注释同步"。
        var markedPicked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var marked = markedCleanable ?? Array.Empty<string>();
        foreach (var p in procs)
        {
            if (!marked.Any(m => string.Equals(m, p.Name, StringComparison.OrdinalIgnoreCase))) continue;
            if (pickedNames.Contains(p.Name)) continue;      // 同名多 PID 只收一次
            if (!JunkSafetyFilter.IsEligible(p, foregroundPid, audioPids, whitelist, minAgeSeconds, nowLocal))
                continue;
            if (p.HasVisibleWindow) continue;
            if (behaviors.TryGetValue(p.Name, out var mb) && mb.LastActiveUtc >= dayStartUtc) continue;
            if (!OlderThanMinResident(p, nowUtc)) continue;
            if (adviceStore != null && !adviceStore.ShouldSuggest(p.Name, nowUtc)) continue;

            picked.Add(p);
            pickedNames.Add(p.Name);
            markedPicked.Add(p.Name);
        }
        if (picked.Count == 0) return null;

        var top = picked
            .OrderByDescending(p => p.Memory.PrivateBytes)
            .Take(MaxCandidates)
            .ToList();

        long total = top.Sum(p => p.Memory.PrivateBytes);
        string names = string.Join("、", top.Select(p =>
            markedPicked.Contains(p.Name) ? $"{p.Name}（你标记的）"
            : evidencePicked.Contains(p.Name) ? $"{p.Name}（证据判定）"
            : p.Name));
        if (picked.Count > top.Count) names += $" 等 {picked.Count} 个";

        int markedInTop = top.Count(p => markedPicked.Contains(p.Name));
        int evidenceInTop = top.Count(p => evidencePicked.Contains(p.Name));
        var sources = new List<string>();
        if (markedInTop > 0) sources.Add($"{markedInTop} 个来自你的「可清理」标记");
        if (evidenceInTop > 0) sources.Add($"{evidenceInTop} 个来自四轴证据判定");
        return new JunkAdvice
        {
            Candidates = top,
            TotalPrivateBytes = total,
            NamesText = names,
            MarkedCount = markedInTop,
            EvidenceCount = evidenceInTop,
            Reason = $"整天未使用的垃圾进程 {picked.Count} 个（今日无窗口/音频/CPU 活动"
                     + (sources.Count > 0 ? "，" + string.Join("，", sources) : "") + "）"
        };
    }

    /// <summary>已运行时长 ≥ MinResidentAge（启动时间不可读时按"够久"处理）。</summary>
    private static bool OlderThanMinResident(ProcessInfo p, DateTime nowUtc)
        => p.StartTime == DateTime.MinValue
           || nowUtc - p.StartTime.ToUniversalTime() >= MinResidentAge;
}
