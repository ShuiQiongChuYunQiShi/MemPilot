using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>自动预留的一次操作结果。</summary>
public enum AutoLeaseOutcomeKind
{
    /// <summary>申请成功，租约已 active。</summary>
    Acquired,
    /// <summary>已有租约在占用（手动优先）或上一次申请仍在进行。</summary>
    Skipped,
    /// <summary>占位后回填失败（极少数：占位被外部释放）。</summary>
    Failed,
    /// <summary>申请期间会话已经结束，已放弃占位。</summary>
    Cancelled,
    /// <summary>会话结束时归还了自动租约。</summary>
    Released,
    /// <summary>会话结束但没有自动租约（从未申请成功或已被挤掉）。</summary>
    Nothing
}

public sealed record AutoLeaseOutcome(AutoLeaseOutcomeKind Kind, string? LeaseId, string Detail);

/// <summary>
/// 自动预留在**进程内**的协调器（v0.27.0）。
///
/// 为什么不再走本机 HTTP：v0.25.0 的实现要求「租约 API + 自动预留」两个开关同时打开，
/// 且依赖 lease-token.txt 与本机端口；只开自动预留会静默无效（死开关）。而 ViewModel
/// 本来就持有同一个 <see cref="LeaseManager"/> 和腾挪执行器，进程内调用没有网络、令牌
/// 和端口依赖，也不需要第二个账本（第二个账本正是"进程挂起后没人恢复"的来源）。
///
/// 解决的两个竞态（v0.25.0 旧实现的真实缺陷）：
/// 1. 会话在 HTTP 返回前结束 → Release 看到 id 为 null 直接返回，随后申请完成并设置 id，
///    这个 soft 租约一直挂到 12 小时 TTL。这里用 generation 标记：申请期间会话结束就
///    AbortReservation，不留下游离账本；若结束发生在完成之后，SessionEnded 会正常归还。
/// 2. 重复申请 → _acquiring 串行化；已有自动租约时直接返回，不重复腾挪。
///
/// 线程模型：Acquire 可能耗时（压缩安全子集），调用方必须在后台线程调用；
/// 所有状态在 _lock 下变更，EndSession 可以在 Acquire 执行期间被调用。
/// </summary>
public sealed class AutoLeaseCoordinator
{
    private readonly LeaseManager _manager;
    private readonly Func<LeaseRequest, LeasePolicy, (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended)> _relief;
    private readonly Func<DateTime> _now;

    private readonly object _lock = new();
    private bool _sessionActive;
    private bool _acquiring;
    private int _generation;
    private string? _autoLeaseId;

    public AutoLeaseCoordinator(
        LeaseManager manager,
        Func<LeaseRequest, LeasePolicy, (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended)> relief,
        Func<DateTime>? now = null)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _relief = relief ?? throw new ArgumentNullException(nameof(relief));
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>当前自动租约 id（无则 null）。供会话结束摘要读取。</summary>
    public string? CurrentLeaseId { get { lock (_lock) return _autoLeaseId; } }

    /// <summary>标记 AI 会话开始（新会话开启新的 generation）。</summary>
    public void SessionStarted()
    {
        lock (_lock)
        {
            _sessionActive = true;
            _generation++;
        }
    }

    /// <summary>
    /// 申请 soft 租约。返回结果而不抛异常：自动预留是尽力而为，失败只该记一条日志。
    /// 必须在后台线程调用（relief 执行会压缩进程工作集）。
    /// </summary>
    public AutoLeaseOutcome Acquire(LeaseRequest req)
    {
        // v0.57.0：先与真实账本对账。手动申请会让位并**直接释放**自动租约
        // （LeaseApiService 的"手动优先"逻辑），而 _autoLeaseId 不会自动失效。
        // 不对账就会谎报"已有自动租约"，后续会话结束也只会得到 Nothing。
        var live = _manager.Current(_now());

        int gen;
        lock (_lock)
        {
            if (!_sessionActive) return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Cancelled, null, "会话已结束");
            if (_autoLeaseId != null)
            {
                if (live != null
                    && string.Equals(live.Id, _autoLeaseId, StringComparison.Ordinal)
                    && (live.Requester ?? "").StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
                    return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Acquired, _autoLeaseId, "已有自动租约");
                _autoLeaseId = null;   // 已被挤掉：清空并重新申请
            }
            if (_acquiring)
                return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Skipped, null, "上一次自动申请仍在进行");
            _acquiring = true;
            gen = _generation;
        }

        try
        {
            // 手动优先：任何活跃租约（包括 agent 通过 API 申请的）都不抢。
            // 复用上面同一次读取，避免两段之间状态变化导致口径不同。
            var holder = live;
            if (holder != null)
                return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Skipped, null,
                    $"已有租约在占用（{holder.Requester}），自动预留跳过");

            var lease = _manager.TryReserve(req, _now());
            if (lease == null)
                return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Skipped, null, "单活跃模型拒绝（并发占位）");

            var (relief, suspended) = _relief(req, LeasePolicy.Soft);

            lock (_lock)
            {
                if (!_sessionActive || gen != _generation)
                {
                    _manager.AbortReservation(lease.Id);
                    return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Cancelled, lease.Id, "会话在申请期间结束，已放弃");
                }

                var done = _manager.CompleteReservation(lease.Id, relief, _now(), LeasePolicy.Soft, suspended);
                if (done == null)
                    return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Failed, lease.Id, "占位已被释放，回填失败");

                _autoLeaseId = done.Id;
                return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Acquired, done.Id,
                    $"达成 {done.AchievedAvailableGb:F1}/{done.TargetAvailableGb:F1} GB（{done.Policy}）");
            }
        }
        catch (Exception ex)
        {
            // 自动预留的任何异常都不该冒到会话处理链上。
            return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Failed, null, ex.Message);
        }
        finally
        {
            lock (_lock) { _acquiring = false; }
        }
    }

    /// <summary>会话结束：归还自动租约。返回结果供摘要/日志使用。</summary>
    public AutoLeaseOutcome SessionEnded(string reason)
    {
        string? id;
        lock (_lock)
        {
            _sessionActive = false;
            _generation++;
            id = _autoLeaseId;
            _autoLeaseId = null;
        }

        if (id == null)
            return new AutoLeaseOutcome(AutoLeaseOutcomeKind.Nothing, null, "没有自动租约");

        var done = _manager.Release(id, _now(), reason);
        return done == null
            ? new AutoLeaseOutcome(AutoLeaseOutcomeKind.Nothing, id, "租约已不存在（可能被手动申请挤掉）")
            : new AutoLeaseOutcome(AutoLeaseOutcomeKind.Released, id,
                $"自动预留归还（{done.Policy}，占用 {(done.EndUtc - done.StartUtc)?.TotalMinutes:F0} 分钟）");
    }

    /// <summary>该租约是否由自动预留持有（LeaseEvent 去重用）。</summary>
    public static bool IsAutoLease(LeaseInfo lease)
        => lease.Requester?.StartsWith("auto:", StringComparison.OrdinalIgnoreCase) == true;

}
