namespace MemPilot.Services;

/// <summary>一条「项目持续超预算」事件（v0.73.0）。只用于提示与决策日志，不驱动任何处置。</summary>
public sealed record ProjectAlertEvent(
    string Id,
    string Name,
    double? MemoryRatio,
    double? GpuRatio,
    long? WorkingSetBytes,
    double? BudgetMb,
    DateTime SinceUtc);

/// <summary>
/// 项目超预算提示策略（v0.73.0；v0.74.0 收敛为每次超预算只提醒一次 + 静默时段）。
///
/// 规则：
/// - 只对评级 <see cref="ProjectRatingLevel.Over"/> 触发（High 不打扰，项目页已有徽章）；
/// - **确认防抖**：首次观测到 over 后，持续 ≥ <see cref="ConfirmDelay"/>（60 秒）才发送，
///   避免瞬时尖峰误报；
/// - **每次超预算只提醒一次**：触发后若仍持续 over 不再重复提醒，直到回到非 over
///   （含 idle / unknown）清除状态、重新武装；再次超预算重新计时 60 秒；
/// - **静默时段**：<c>quiet=true</c> 时不发事件、不标记已提醒，但继续跟踪 over 起始时间与清理状态；
///   静默结束后若仍满足条件，首次观测立即补发一次；
/// - 项目从清单消失时清理其状态，避免无界增长。
/// </summary>
public sealed class ProjectAlertPolicy
{
    public static readonly TimeSpan ConfirmDelay = TimeSpan.FromSeconds(60);

    private sealed class State
    {
        public DateTime? OverSinceUtc;
        public bool Alerted;
    }

    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前处于 over 持续中的项目数（测试/诊断用）。</summary>
    public int TrackedCount => _states.Count;

    /// <param name="enabled">
    /// 告警总开关（v0.86.0，R-15）。关闭时只维护「超预算从何时开始」，不消费事件、
    /// 不置 Alerted：重新打开后会按正常确认延迟补发，而不是被吞掉。
    /// </param>
    public IReadOnlyList<ProjectAlertEvent> Observe(
        IReadOnlyList<ExternalProjectObservation> observations, DateTime nowUtc, bool quiet = false,
        bool enabled = true)
    {
        var now = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime();
        var events = new List<ProjectAlertEvent>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var o in observations)
        {
            if (string.IsNullOrWhiteSpace(o.Id)) continue;
            seen.Add(o.Id);

            if (o.Rating.Level != ProjectRatingLevel.Over)
            {
                _states.Remove(o.Id);
                continue;
            }

            if (!_states.TryGetValue(o.Id, out var st))
                _states[o.Id] = st = new State();
            st.OverSinceUtc ??= now;

            if (st.Alerted) continue;                                  // 本次超预算已提醒过：等恢复后重新武装
            if (!enabled) continue;                                    // 告警关闭：不消费，重开后补发
            if (quiet) continue;                                       // 静默时段：不消费事件，静默结束后补发
            if (now - st.OverSinceUtc.Value < ConfirmDelay) continue;

            st.Alerted = true;
            events.Add(new ProjectAlertEvent(
                o.Id, o.Name, o.Rating.MemoryRatio, o.Rating.GpuRatio,
                o.WorkingSetBytes, o.MemoryBudgetMb, st.OverSinceUtc.Value));
        }

        if (_states.Count > seen.Count)
        {
            foreach (var key in _states.Keys.Where(k => !seen.Contains(k)).ToList())
                _states.Remove(key);
        }
        return events;
    }

    /// <summary>清空全部状态（用于测试或设置重置）。</summary>
    public void Reset() => _states.Clear();
}
