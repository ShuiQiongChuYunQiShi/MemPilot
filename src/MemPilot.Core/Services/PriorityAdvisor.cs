using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>一个可被处置的候选进程（快照里的身份 + 资源）。</summary>
public sealed class PriorityCandidate
{
    public int Pid { get; set; }
    public DateTime StartTime { get; set; }
    public string Name { get; set; } = "";
    public long PrivateBytes { get; set; }
    public long GpuBytes { get; set; }
}

/// <summary>对某个低优先级项目的让出建议。</summary>
public sealed class PrioritySuggestion
{
    public string ProjectId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public int Priority { get; set; }
    public long ReclaimableBytes { get; set; }
    public long ReclaimableGpuBytes { get; set; }
    public List<PriorityCandidate> Candidates { get; set; } = new();
    /// <summary>suspend（内存，可恢复）/ kill-only（显存只能结束，需确认）/ notify（只提醒）。</summary>
    public string RecommendedAction { get; set; } = "suspend";
    public int ExcludedCount { get; set; }
}

/// <summary>
/// 优先级建议（v0.62.0）。纯函数，只读快照与 <see cref="DisposalGuard"/>，**绝不处置**。
///
/// 语义边界：
/// - 只建议优先级**严格低于**申请方的项目；
/// - 候选进程必须能通过 L2 挂起网关（前台/发声/受保护/游戏/租约调用方等一律不进）；
/// - 游戏或 AI 活跃时只提醒（Mode=notify-only），不给处置建议；
/// - GPU 显存不可压缩：有显存缺口时只能建议结束（kill-only，仍需用户确认）；
/// - CPU 不可预留：CPU 缺口只提醒。
/// </summary>
public sealed class PriorityAdvice
{
    public string RequestingProject { get; set; } = "";
    public int RequestingPriority { get; set; }
    public double ShortfallGb { get; set; }
    public double? GpuShortfallGb { get; set; }
    public double? CpuShortfallPct { get; set; }
    public bool GameActive { get; set; }
    public bool AiActive { get; set; }
    /// <summary>relief = 有可执行建议；notify-only = 只提醒。</summary>
    public string Mode { get; set; } = "relief";
    public List<PrioritySuggestion> Suggestions { get; set; } = new();
    public Dictionary<string, int> ExcludedByReason { get; set; } = new();

    public bool HasActionable => Mode == "relief" && Suggestions.Any(s => s.Candidates.Count > 0);
}

public static class PriorityAdvisor
{
    public const double MinShortfallGb = 0.5;
    public const double MinCpuShortfallPct = 10;

    /// <summary>
    /// 计算一次建议。返回 null 表示"没有值得打扰用户的缺口"。
    /// <paramref name="gpuFreeGb"/> 不可用传 null（不计算显存缺口，绝不拿 0 冒充）。
    /// </summary>
    public static PriorityAdvice? Build(
        ProjectAccount requesting,
        IReadOnlyList<ProjectAccount> projects,
        IReadOnlyList<ProcessInfo> procs,
        DisposalContext ctx,
        double currentAvailableGb,
        double? gpuFreeGb = null)
    {
        double shortfall = requesting.DeclaredMemoryGb is { } mem
            ? Math.Max(0, mem - currentAvailableGb) : 0;
        double? gpuShort = requesting.DeclaredGpuGb is { } dg && gpuFreeGb is { } gf
            ? Math.Max(0, dg - gf) : null;
        double? cpuShort = requesting.DeclaredCpuPct is { } dc && requesting.ObservedCpuPct is { } oc
            ? Math.Max(0, dc - oc) : null;

        bool memWanted = shortfall >= MinShortfallGb;
        bool gpuWanted = gpuShort is { } g && g >= MinShortfallGb;
        bool cpuWanted = cpuShort is { } c && c >= MinCpuShortfallPct;
        if (!memWanted && !gpuWanted && !cpuWanted) return null;

        var advice = new PriorityAdvice
        {
            RequestingProject = requesting.Name,
            RequestingPriority = requesting.Priority,
            ShortfallGb = Math.Round(shortfall, 2),
            GpuShortfallGb = gpuShort is { } gs ? Math.Round(gs, 2) : null,
            CpuShortfallPct = cpuShort is { } cs ? Math.Round(cs, 1) : null,
            GameActive = ctx.GameActive,
            AiActive = ctx.AiActive,
        };

        if (ctx.GameActive || ctx.AiActive)
        {
            advice.Mode = "notify-only";     // 不打断游戏/AI 生成
            return advice;
        }
        if (!memWanted && !gpuWanted)
        {
            advice.Mode = "notify-only";     // CPU 不可预留：只提醒，不给处置建议
            return advice;
        }

        var byPid = new Dictionary<int, ProcessInfo>();
        foreach (var p in procs)
            if (p.Pid > 0) byPid.TryAdd(p.Pid, p);

        var excluded = new Dictionary<string, int>();
        foreach (var project in projects)
        {
            if (project.Id == requesting.Id) continue;
            // 同名项目就是申请方自己（账本与租约临时条目可能 id 不同）：
            // 不能让用户"让出自己"。
            if (string.Equals(project.Name, requesting.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (project.Priority >= requesting.Priority) continue;   // 只建议更低优先级

            var s = new PrioritySuggestion
            {
                ProjectId = project.Id,
                ProjectName = project.Name,
                Priority = project.Priority,
            };
            foreach (var key in project.Processes)
            {
                if (!byPid.TryGetValue(key.Pid, out var p)) continue;
                if (p.StartTime != key.StartTime) continue;          // PID 复用防护

                var verdict = DisposalGuard.Check(p, DisposalKind.L2Suspend, ctx);
                if (!verdict.Allowed)
                {
                    var reason = verdict.Reason.ToString();
                    excluded[reason] = excluded.TryGetValue(reason, out var n) ? n + 1 : 1;
                    s.ExcludedCount++;
                    continue;
                }
                s.Candidates.Add(new PriorityCandidate
                {
                    Pid = p.Pid, StartTime = p.StartTime, Name = p.Name,
                    PrivateBytes = Math.Max(0, p.Memory.PrivateBytes),
                    GpuBytes = Math.Max(0, p.GpuDedicatedMemoryBytes),
                });
            }
            if (s.Candidates.Count == 0) continue;

            s.ReclaimableBytes = s.Candidates.Sum(c => c.PrivateBytes);
            s.ReclaimableGpuBytes = s.Candidates.Sum(c => c.GpuBytes);
            // 显存缺口且没有内存缺口时，挂起没有意义（显存只有结束才释放）。
            s.RecommendedAction = gpuWanted && !memWanted ? "kill-only" : "suspend";
            advice.Suggestions.Add(s);
        }

        advice.ExcludedByReason = excluded;
        advice.Suggestions = advice.Suggestions
            .OrderBy(s => s.Priority)                       // 最低优先级先让出
            .ThenByDescending(s => s.ReclaimableBytes)
            .ToList();
        return advice;
    }
}
