using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>会打扰用户的通知类别（v0.27.0 起统一收口到 NotificationPolicy）。</summary>
public enum NotifyKind
{
    CommitWatch,
    HabitHint,
    AiSession,
    FloorTrim,
    // v0.59.0：把实际已在打扰用户、却绕过本策略的事件登记进来。
    // 目前它们仍走各自的发送路径；登记是为了让排序/未来统一有据可依，并有守卫兜住新增。
    UpdateAvailable,
    NetworkIncident,
    StartupJunk,
    Lease,
    /// <summary>项目优先级缺口：提示可让出的低优先级项目（v0.62.0）。</summary>
    PriorityRelief,
    ModeSwitch,
    WslHint,
    /// <summary>项目持续超预算（v0.73.0）：仅托盘气泡，不占主页横幅。</summary>
    ProjectBudget,
}

/// <summary>通知紧急度。Critical 允许抢占正在显示的横幅（队列在 App 层，v0.28.0）。</summary>
public enum NotifyUrgency { Info, Normal, High, Critical }

/// <summary>通知渠道。</summary>
public enum NotifyChannel
{
    /// <summary>只写决策日志，不打扰。</summary>
    LogOnly,
    /// <summary>仅主页横幅。</summary>
    Banner,
    /// <summary>仅托盘气球（跨页面可见）。</summary>
    Balloon,
    /// <summary>横幅 + 气球。</summary>
    BannerAndBalloon
}

/// <summary>一条通知的裁决结果。UsesBanner/UsesBalloon 是给 App 层的投影，避免调用方再写 switch。</summary>
public sealed record NotifyDecision(bool Notify, NotifyChannel Channel, NotifyUrgency Urgency)
{
    public bool UsesBanner => Channel is NotifyChannel.Banner or NotifyChannel.BannerAndBalloon;
    public bool UsesBalloon => Channel is NotifyChannel.Balloon or NotifyChannel.BannerAndBalloon;
}

/// <summary>
/// 通知裁决（v0.27.0）。为什么要有这个类：v0.11 起规则散落在引擎的三处 ShowAlerts 检查、
/// 各 RaiseAlert/RaiseNotice 调用点和托盘冷却里，三份实现已经开始漂移——AI 会话/租约/垃圾建议
/// 不读 ShowAlerts，"关闭重要提示"其实关不干净（<see cref="docs/NOTIFICATION-POLICY.md"/> 的已知不一致）。
///
/// 这里只做**纯函数裁决**，通道执行与冷却仍在 App 层：
/// - 可单测：不需要 UI、不需要引擎；
/// - 单一事实来源：以后加"按类静音"只改这一个函数。
/// </summary>
public static class NotificationPolicy
{
    /// <summary>
    /// 裁决一条通知。总开关（ShowAlerts）优先于一切：关闭后只写决策日志。
    ///
    /// uiActive=false（托盘模式）时不再占用只在主页可见的横幅，改走跨页的托盘气球——
    /// v0.24.0 已经为低可用兜底证明过这条：横幅会被 RaiseAlert 覆盖且只在主页可见。
    ///
    /// 注意 FloorTrim 的「继续压缩」确认卡**不走这里**：那是需要用户决策的卡片，
    /// 由引擎直接弹（ShowAlerts 关掉也会弹），这里裁决的是它的解释性通知。
    /// </summary>
    public static NotifyDecision Decide(NotifyKind kind, NotifyUrgency urgency, bool uiActive, AppConfig cfg)
    {
        if (!cfg.ShowAlerts) return new NotifyDecision(false, NotifyChannel.LogOnly, urgency);

        // 解释型通知（低可用兜底）不占横幅：它要说的是"刚才发生了什么"，而 RaiseAlert 会覆盖
        // 仍在告急的内存横幅（NOTIFICATION-POLICY 的既有结论）。
        // v0.73.0：项目持续超预算同属提示型，只走托盘气泡（不占主页横幅）。
        if (kind is NotifyKind.FloorTrim or NotifyKind.ProjectBudget)
            return new NotifyDecision(true, NotifyChannel.Balloon, urgency);

        return new NotifyDecision(true,
            uiActive ? NotifyChannel.BannerAndBalloon : NotifyChannel.Balloon, urgency);
    }

    /// <summary>
    /// 按类开关（v0.28.0 的扩展点）。当前只有总开关，保留方法让调用点从第一天起就走这里，
    /// 以后加 NotifyCommitWatch 等字段时不需要再改所有调用点。
    /// </summary>
    public static bool IsEnabled(AppConfig cfg, NotifyKind kind) => cfg.ShowAlerts;

    /// <summary>
    /// 各类别的基础优先级（v0.59.0：从 switch 的 `_ =>` 兜底改为显式表）。
    /// 显式表的意义：新增 <see cref="NotifyKind"/> 而忘了登记时，守卫测试会红，
    /// 而不是悄悄拿到 0 分。
    /// </summary>
    private static readonly Dictionary<NotifyKind, int> BasePriority = new()
    {
        [NotifyKind.CommitWatch] = 300,
        [NotifyKind.FloorTrim] = 200,
        [NotifyKind.PriorityRelief] = 180,
        [NotifyKind.Lease] = 150,
        [NotifyKind.ProjectBudget] = 120,
        [NotifyKind.AiSession] = 100,
        [NotifyKind.UpdateAvailable] = 90,
        [NotifyKind.NetworkIncident] = 80,
        [NotifyKind.StartupJunk] = 70,
        [NotifyKind.ModeSwitch] = 60,
        [NotifyKind.WslHint] = 50,
        [NotifyKind.HabitHint] = 0,
    };

    /// <summary>已登记优先级的类别（守卫测试用）。</summary>
    public static IReadOnlyCollection<NotifyKind> RankedKinds => BasePriority.Keys;

    /// <summary>横幅抢占排序（v0.28.0 队列用）：数值越大越优先，同类按紧急度。</summary>
    public static int Rank(NotifyKind kind, NotifyUrgency urgency)
        => (BasePriority.TryGetValue(kind, out var b) ? b : 0) + (int)urgency;
}

/// <summary>
/// 通知冷却（v0.59.0）：同一 key 在窗口内只放行一次。
///
/// 此前 30 分钟冷却只存在于 <c>AlertRaised</c> 的订阅里，而直接调 ShowBalloon 的
/// 路径（模式切换、更新提示、腾内存完成、Tab 重启失败）完全绕过它。
/// 抽成纯类后可以单测，也可以被所有发送路径共用。
/// </summary>
public sealed class NotificationCooldown
{
    private readonly Dictionary<string, DateTime> _last = new(StringComparer.Ordinal);
    private readonly TimeSpan _window;

    public NotificationCooldown(TimeSpan window) => _window = window;

    /// <summary>冷却 key：标题里「（…」之前、第一个 '-' 之前的部分（沿用 v0.11.0 的既有口径）。</summary>
    public static string KeyOf(string title)
        => (title ?? "").Split('（')[0].Split('-')[0].Trim();

    /// <summary>本窗口内第一次放行；否则返回 false（调用方只写日志）。</summary>
    public bool TryPass(string title, DateTime nowUtc)
    {
        var key = KeyOf(title);
        if (_last.TryGetValue(key, out var last) && nowUtc - last < _window) return false;
        _last[key] = nowUtc;
        return true;
    }
}
