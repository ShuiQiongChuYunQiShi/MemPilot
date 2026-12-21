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
/// 项目超预算提示策略（v0.73.0，纯状态机、只读观测、不驱动任何动作）。
///
/// 规则：
/// - 只对评级 <see cref="ProjectRatingLevel.Over"/> 触发（High 不打扰，项目页已有徽章）；
/// - **确认防抖**：首次观测到 over 后，持续 ≥ <see cref="ConfirmDelay"/>（60 秒）才发送，
///   避免瞬时尖峰误报；
/// - **重复冷却**：触发后若仍持续 over，每 <see cref="RepeatCooldown"/>（30 分钟）最多再提醒一次；
/// - 回到非 over（含 idle / unknown）即清除状态并重新武装；
/// - 项目从清单消失时清理其状态，避免无界增长。
/// </summary>
public sealed class ProjectAlertPolicy
{
    public static readonly TimeSpan ConfirmDelay = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan RepeatCooldown = TimeSpan.FromMinutes(30);

    private sealed class State
    {
        public DateTime? OverSinceUtc;
        public DateTime? LastAlertUtc;
    }

    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前处于 over 持续中的项目 id（测试/诊断用）。</summary>
    public int TrackedCount => _states.Count;

    public IReadOnlyList<ProjectAlertEvent> Observe(
        IReadOnlyList<ExternalProjectObservation> observations, DateTime nowUtc)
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

            if (now - st.OverSinceUtc.Value < ConfirmDelay) continue;
            if (st.LastAlertUtc is { } last && now - last < RepeatCooldown) continue;

            st.LastAlertUtc = now;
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
