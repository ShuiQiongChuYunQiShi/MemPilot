using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 定时系统内存整理（v0.31.0）——把 AutoOptimize* 五项配置真正接上。
///
/// ## 为什么现在才做
/// v0.10.0 把 `ResidentEngine.AutoOptimize` 从 `AfterRefresh` 摘掉（实测 215 次执行里
/// 198 次零收益），但**五个配置字段留在了 AppConfig 里，设置页也没摘**。
/// 结果是：用户看到「自动优化」复选框、config.json 里写着 `AutoOptimizeEnabled: true`，
/// 而代码一次都不读。这正是「看起来生效、实际没生效」的典型。
///
/// ## 与 CommitRelief 的分工
/// - CommitRelief：**压力触发**（提交余量告急 / 10 分钟暴涨），动作是 trim 工作集。
/// - 本调度器：**时间触发**（用户设的周期），动作只清**低优先级备用列表**
///   （`StandbyListLowPriority`）——不 trim 任何进程工作集，零软缺页代价。
///
/// 两者不重叠：清备用列表不改变任何进程的页面驻留，只是把"已释放但还没回收"的
/// 物理页交还给系统。这是唯一"没有副作用"的内存整理动作，适合按周期跑。
///
/// ## 纯函数边界
/// 是否该跑由 <see cref="ShouldRun"/> 决定（纯函数，可单测）；实际执行在引擎侧。
/// </summary>
public sealed class AutoMemoryScheduler
{
    private DateTime _lastRunUtc = DateTime.MinValue;

    /// <summary>最近一次实际执行的时间（诊断用）。</summary>
    public DateTime LastRunUtc => _lastRunUtc;

    /// <summary>标记已执行（引擎在真正清理后调用）。</summary>
    public void MarkRan(DateTime utcNow) => _lastRunUtc = utcNow;

    /// <summary>
    /// 是否应该执行一次定时整理。纯函数，便于覆盖全部组合。
    /// </summary>
    /// <param name="cfg">配置快照。</param>
    /// <param name="availablePercent">当前可用物理内存百分比（0–100）。</param>
    /// <param name="nowUtc">当前 UTC 时间。</param>
    /// <param name="lastRunUtc">上次执行时间（MinValue = 从未）。</param>
    public static AutoOptimizeDecision Decide(AppConfig cfg, double availablePercent,
        DateTime nowUtc, DateTime lastRunUtc)
    {
        if (cfg == null) return AutoOptimizeDecision.Skip("无配置");
        // 总开关：关掉就什么都不做（这是用户能真正关掉它的地方）
        if (!cfg.AutoOptimizeEnabled) return AutoOptimizeDecision.Skip("自动优化已关闭");

        // 低内存立即触发：不等周期，但受同一冷却约束（避免每 tick 都清）
        if (cfg.AutoOptimizeOnLowMemory && availablePercent < cfg.AutoOptimizeThresholdPercent)
        {
            if (CooldownElapsed(nowUtc, lastRunUtc, CooldownMinutes))
                return AutoOptimizeDecision.Run($"可用内存 {availablePercent:F0}% < 阈值 {cfg.AutoOptimizeThresholdPercent}%");
            return AutoOptimizeDecision.Skip("低内存触发冷却中");
        }

        // 周期触发：只有显式开启周期才按分钟数跑
        if (cfg.AutoOptimizeIntervalEnabled)
        {
            int minutes = Math.Max(1, cfg.AutoOptimizeIntervalMinutes);
            if (lastRunUtc == DateTime.MinValue || (nowUtc - lastRunUtc).TotalMinutes >= minutes)
                return AutoOptimizeDecision.Run($"周期 {minutes} 分钟到期");
            return AutoOptimizeDecision.Skip("周期未到");
        }

        return AutoOptimizeDecision.Skip("未满足任何触发条件");
    }

    /// <summary>任何触发的统一冷却：防止低内存持续期间每 tick 都清一遍。</summary>
    public const int CooldownMinutes = 5;

    private static bool CooldownElapsed(DateTime nowUtc, DateTime lastRunUtc, int cooldownMinutes)
        => lastRunUtc == DateTime.MinValue
           || (nowUtc - lastRunUtc).TotalMinutes >= cooldownMinutes;
}

/// <summary>一次自动优化的决策结果。</summary>
public readonly record struct AutoOptimizeDecision(bool ShouldRun, string Reason)
{
    public static AutoOptimizeDecision Run(string reason) => new(true, reason);
    public static AutoOptimizeDecision Skip(string reason) => new(false, reason);
}
