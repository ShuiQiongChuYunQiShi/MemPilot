using MemPilot.Helpers;
using MemPilot.Localization;
using MemPilot.Services;   // PersistedIds（v0.10.0：持久化用稳定 id）

namespace MemPilot.Models;

public enum ProcessCategory
{
    Unknown,
    SystemCritical,
    SystemService,
    Driver,
    ThirdPartyApp,
    Game,
    GameLauncher,
    AntiCheat,
    DevTool,
    AiImageVideo,
    ContainerVm,
    BackgroundService,
    Bloatware,
    SecuritySoftware
}

/// <summary>用途维度（v0.3.1）：从"进程身份"派生"它在给你干什么"。
/// 与 Category 不同：Category 是身份（游戏/开发工具/容器…），Workload 是用途（娱乐/工作/AI/系统/其他）。
/// 歧义场景（浏览器、通用三方）保持 Unknown，不猜。</summary>
public enum WorkloadKind
{
    Unknown = 0,
    Work = 1,
    Entertainment = 2,
    Ai = 3,
    System = 4,
    Other = 5,
}

public enum ProcessRiskLevel { Low, Medium, High, Critical }

public enum CleanupActionLevel
{
    L0Monitor,
    L1Trim,
    L2Suspend,
    L3GracefulClose,
    L4ForceKill
}

public enum AppMode { Resident, Development, Game, AiGeneration, Balanced }

public class MemoryMetrics
{
    public long WorkingSetBytes { get; set; }
    public long PrivateBytes { get; set; }              // commit charge
    public long CommitBytes { get; set; }               // same as PrivateBytes (private commit)
    public long PeakWorkingSetBytes { get; set; }
    public long SharedCommitBytes { get; set; }
    public long PrivateWorkingSetBytes { get; set; }    // physical pages unique to this process
    public long PagedPoolBytes { get; set; }
    public long NonPagedPoolBytes { get; set; }
    public long VirtualBytes { get; set; }
    public long PeakVirtualBytes { get; set; }
    public long IoReadBytes { get; set; }
    public long IoWriteBytes { get; set; }
    public long IoReadOps { get; set; }
    public long IoWriteOps { get; set; }
    public double IoReadRateBytesPerSec { get; set; }
    public double IoWriteRateBytesPerSec { get; set; }
    public int NetworkConnections { get; set; }
    public double CpuPercent { get; set; }
    public TimeSpan TotalCpuTime { get; set; }
    public int ThreadCount { get; set; }
    public int HandleCount { get; set; }
}

public class ProcessInfo
{
    public int Pid { get; set; }
    public int ParentPid { get; set; }
    public string Name { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public string CommandLine { get; set; } = "";
    public string Company { get; set; } = "";
    /// <summary>程序清单命中：所属程序显示名与发布者（展示用，不构成处置依据）。</summary>
    public string ProgramDisplayName { get; set; } = "";
    public string ProgramPublisher { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string FileDescription { get; set; } = "";
    public string FileVersion { get; set; } = "";
    public string SignatureSubject { get; set; } = "";
    public bool IsSigned { get; set; }
    public bool SignatureVerified { get; set; }         // full WinVerifyTrust result
    public bool IsSystemProcess { get; set; }
    public bool IsService { get; set; }
    public bool IsStartupItem { get; set; }
    public bool IsScheduledTask { get; set; }
    public string ServiceName { get; set; } = "";
    public bool HasVisibleWindow { get; set; }
    public string MainWindowTitle { get; set; } = "";
    public DateTime StartTime { get; set; }
    public double IdleMinutes { get; set; }
    public MemoryMetrics Memory { get; set; } = new();
    public ProcessCategory Category { get; set; } = ProcessCategory.Unknown;
    public WorkloadKind Workload { get; set; } = WorkloadKind.Unknown;
    public string WorkloadReason { get; set; } = "";
    public string CategoryReason { get; set; } = "";
    public ProcessRiskLevel Risk { get; set; } = ProcessRiskLevel.Low;
    public bool IsProtected { get; set; }
    /// <summary>
    /// 授予保护的**依据**（v0.40.2）。所有设置 <see cref="IsProtected"/> 的路径都必须
    /// 经 <see cref="ProtectionEvidence.Grant"/> 填写本字段，禁止无依据地授予保护。
    /// 保留为 <see cref="ProtectionBasis.None"/> 而 IsProtected=true 是数据错误。
    /// </summary>
    public ProtectionBasis ProtectionBasis { get; set; }
    /// <summary>
    /// 用户保护名单命中（v0.29.0）。与 <see cref="IsProtected"/> 分开是为了让 UI 能区分
    /// "系统强制保护"与"用户手动保护"——前者不可改，后者可在设置里移除。
    /// 2026-11-30 之前，用户名单只对系统外壳进程生效，加了等于没加。
    /// </summary>
    public bool UserProtected { get; set; }
    public bool IsWhitelisted { get; set; }
    public bool IsBlacklisted { get; set; }
    public bool AccessDenied { get; set; }
    public string OnlineLookupStatus { get; set; } = "not_queried";
    /// <summary>
    /// 子进程 PID 列表。**惰性创建**（v0.39.0）：多数进程没有子进程，
    /// 预分配等于每个进程白送一个空 List 对象。写方用 `??= new()`，
    /// 读方用 <see cref="ChildCount"/> 或 `ChildPids?.Count ?? 0`。
    /// </summary>
    public List<int>? ChildPids { get; set; }

    /// <summary>子进程数量（NULL 安全，v0.39.0）。</summary>
    public int ChildCount => ChildPids?.Count ?? 0;

    // v0.39.0 删除：Threads（List<ThreadInfo>）—— 全项目从未填充过它。
    // 线程明细由 EnumerateAllThreads() 按需返回独立列表，这个字段是死字段且每个进程都预分配一个空 List。
    public long EstimatedReclaimableBytes { get; set; }
    public bool AudioActive { get; set; }
    public bool IsSuspended { get; set; }
    public bool ModeKeep { get; set; }  // current mode's KeepPattern match: excluded from auto-actions
    /// <summary>
    /// 自有项目（v0.89.0）：独立归属状态，不是垃圾也不是普通保留。
    /// 按可执行文件路径/目录登记（<see cref="Services.FeedbackStore.FindOwnProject"/>）。
    /// 不进入复核队列与可清理候选，不参与任何自动处置；手动显式处置仍可越过（偏好性排除）。
    /// </summary>
    public bool IsOwnProject { get; set; }
    /// <summary>
    /// 策略规则生效模式（v0.91.0）：由 <see cref="Services.PolicyStore"/> 的应用规则（ClassificationEngine 写入）
    /// 或项目规则（归属 PID 应用）决定；没有规则时为 <see cref="Services.PolicyMode.Inherit"/>。
    /// </summary>
    public PolicyMode PolicyMode { get; set; } = PolicyMode.Inherit;
    /// <summary>策略来源（v0.91.0）：规则目标（路径/目录/名称/项目 id），无规则为空串；仅供展示/说明。</summary>
    public string PolicySource { get; set; } = "";
    /// <summary>压力动作（v0.100.0）：inherit/none/trim/suspend/close；由应用/项目策略规则写入，供自动压力路径使用。</summary>
    public string PolicyPressureAction { get; set; } = PolicyPressureActions.Inherit;
    /// <summary>窗口枚举降级时置位（此时 HasVisibleWindow 是保守假设，不是实测）。</summary>
    public bool WindowEnumDegraded { get; set; }
    public long MemoryGrowthBytes { get; set; }  // WS growth over the tracked window (leak watch)
    // 显存（v0.3.4，PDH \GPU Process Memory）：不可用与 0 字节必须区分——
    // 采集失败时 GpuMemoryAvailable=false，UI 显示 "-" 而不是假 0（与 GpuAdapterInfo 同一红线）。
    public long GpuDedicatedMemoryBytes { get; set; }
    public long GpuSharedMemoryBytes { get; set; }
    public bool GpuMemoryAvailable { get; set; }
    /// <summary>
    /// v0.37.0：识别出的"用户在跑什么"（如 ComfyUI），而不是"运行的是哪个 exe"（python）。
    /// 为空时调用方应退回 <see cref="Name"/>。AI 会话日志与场景解释读它。
    /// </summary>
    public string AiIdentityName { get; set; } = "";
    public string GpuMemoryText => !GpuMemoryAvailable ? "-" : ByteFormat.Human(GpuDedicatedMemoryBytes);
    public int TreeDepth { get; set; }          // tree view: 0 = root (runtime-only)
    public bool HasChildren { get; set; }       // tree view: has in-set children
    public bool Collapsed { get; set; }         // tree view: node is collapsed in the UI

    /// <summary>Stable identity across refreshes: pid + start time defeats PID reuse.</summary>
    public (int pid, DateTime start) StateKey => (Pid, StartTime);

    // ---- 垃圾证据（v0.28.0）----
    /// <summary>证据分 0..100。只用于排序/建议/（高证据时）自动处置的输入，不单独决定处置。</summary>
    public int JunkEvidenceScore { get; set; }
    /// <summary>证据等级：Fail=证据充分指向垃圾，Unknown=不确定，Pass=明确不是（硬性反证）。</summary>
    public AxisVerdict JunkGrade { get; set; } = AxisVerdict.Unknown;
    /// <summary>最高证据强度（A 本机实测 / B 权威来源 / C 推断 / Stale 过期）。</summary>
    public EvidenceTier JunkTier { get; set; } = EvidenceTier.Stale;
    /// <summary>证据说明（"为什么这个分数"），供 UI 与决策日志解释。</summary>
    public string JunkBasis { get; set; } = "";
    // v0.39.0 删除 JunkSignals / JunkUnknownAxes 两个 List 字段：
    // 全项目只有一处**写入**（ProcessPage 把证据结果拆成 id 列表存进去），
    // 但从来没有任何**读取**——XAML 只绑定了 JunkBasis（那句人话解释）。
    // 也就是说它们是"写了没人看"的死数据，且每个进程都预分配两个空 List。
}

/// <summary>
/// 用途枚举的双向映射（单一来源：WorkloadClassifier.DisplayName 也走这里）。
/// v0.10.0：新增 <see cref="IdOf"/>——持久化只存稳定 id，显示文本可随语言变化。
/// </summary>
public static class WorkloadText
{
    /// <summary>显示名走 i18n 字典（v0.19.0）；未知枚举回退 key 而不是崩溃。</summary>
    public static string Of(WorkloadKind kind) => UiStrings.Get("Workload_" + kind);

    /// <summary>稳定 id（写进 config.json 的那个值，永不随语言变化）。</summary>
    public static string IdOf(WorkloadKind kind) => kind switch
    {
        WorkloadKind.Work => PersistedIds.Workload.Work,
        WorkloadKind.Entertainment => PersistedIds.Workload.Entertainment,
        WorkloadKind.Ai => PersistedIds.Workload.Ai,
        WorkloadKind.System => PersistedIds.Workload.System,
        WorkloadKind.Other => PersistedIds.Workload.Other,
        _ => PersistedIds.Workload.Unknown,
    };

    /// <summary>id → 枚举（无法识别返回 null）。</summary>
    public static WorkloadKind? FromId(string? id) => id switch
    {
        PersistedIds.Workload.Work => WorkloadKind.Work,
        PersistedIds.Workload.Entertainment => WorkloadKind.Entertainment,
        PersistedIds.Workload.Ai => WorkloadKind.Ai,
        PersistedIds.Workload.System => WorkloadKind.System,
        PersistedIds.Workload.Other => WorkloadKind.Other,
        PersistedIds.Workload.Unknown => WorkloadKind.Unknown,
        _ => null,
    };
}

public class ThreadInfo
{
    public int Tid { get; set; }
    public int OwnerPid { get; set; }
    public System.Diagnostics.ThreadState State { get; set; }
    public System.Diagnostics.ThreadWaitReason WaitReason { get; set; }
    public int Priority { get; set; }
    public TimeSpan TotalCpuTime { get; set; }
    public DateTime StartTime { get; set; }
    public string Note { get; set; } = "";
}

public class ProcessGroup
{
    public string Key { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public ProcessCategory Category { get; set; }
    public List<ProcessInfo> Processes { get; set; } = new();
    public long TotalWorkingSetBytes => Processes.Sum(p => p.Memory.WorkingSetBytes);
    public long TotalPrivateBytes => Processes.Sum(p => p.Memory.PrivateBytes);
    public long TotalCommitBytes => Processes.Sum(p => p.Memory.CommitBytes);
    public int Count => Processes.Count;
}

public class UnusedCandidate
{
    public ProcessInfo Process { get; set; } = new();
    public List<string> Reasons { get; set; } = new();
    public string ReasonsText => string.Join(", ", Reasons);
    public long EstimatedReclaimableBytes { get; set; }
    public long EstimatedCommitReclaimableBytes { get; set; }
    public ProcessRiskLevel Risk { get; set; }
    public CleanupActionLevel SuggestedLevel { get; set; }
    /// <summary>驻留分 0..10（行为台账）：解释排序用，不构成处置依据。</summary>
    public double JunkScore { get; set; }
}

public class AuditEntry
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    public string Level { get; set; } = "";
    public string Result { get; set; } = "";
    /// <summary>
    /// 稳定结果 code（v0.78.0，issue #9 第一切片）：如 `cleanup.l1_trim`。
    /// 有 code 时 UI/导出按当前语言渲染（模板键 `Audit_&lt;code 下划线化&gt;`）；
    /// 为空表示旧记录或未迁移的写入点，回退到 <see cref="Result"/> 原文。
    /// </summary>
    public string? Code { get; set; }
    /// <summary>模板参数（只放已格式化的字符串，模板里用 {0}/{1}）。</summary>
    public string[]? Args { get; set; }
    public long MemoryBeforeBytes { get; set; }
    public long MemoryAfterBytes { get; set; }
    public string Details { get; set; } = "";

    /// <summary>本地时间显示列（v0.11.0：审计页此前直接绑 TimestampUtc 显示 UTC，用户会以为时间不对）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string TimeText => TimestampUtc.ToLocalTime().ToString("MM-dd HH:mm:ss");
}

/// <summary>One line of "why did the engine do/skip that" — makes automatic behavior explainable.</summary>
public class DecisionEntry
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Kind { get; set; } = "";      // ModeSwitch / AutoCleanup / AutoOptimize / GrowthWatch
    public string Target { get; set; } = "";    // process "name (PID N)" or "-"
    public string Decision { get; set; } = "";  // 执行 / 跳过 / 切换 / 提示
    public string Reason { get; set; } = "";

    /// <summary>
    /// 稳定原因 code（v0.22.0）：`Kind.action` 形式，例如 `junk_advice.suggested`。
    /// 有 code 时 UI/导出按当前语言渲染（模板键 `Decision_&lt;code 下划线化&gt;`）；
    /// 为空表示旧记录或未迁移的写入点，回退到 <see cref="Reason"/> 的中文原文。
    /// </summary>
    public string? Code { get; set; }
    /// <summary>模板参数（只放已格式化的字符串，模板里用 {0}/{1}）。</summary>
    public string[]? Args { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string TimeText => TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
    [System.Text.Json.Serialization.JsonIgnore]
    public string LineText => $"{Decision} · {Target} · {Reason}";
}

/// <summary>A process this tool closed or killed — kept so the user can relaunch it (the L4 undo).</summary>
public class DisposalRecord
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string Action { get; set; } = "";
    public bool Exited { get; set; }
    public string Display => $"{Name} (PID {Pid})  {Action}  {TimestampUtc.ToLocalTime():HH:mm:ss}{(Exited ? "" : "  未确认退出")}";
    /// <summary>本地时间显示列（v0.11.0：挂起/处置页此前直接绑 TimestampUtc）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string TimeText => TimestampUtc.ToLocalTime().ToString("MM-dd HH:mm:ss");
}

public class FeedbackEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string ProcessName { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public string Publisher { get; set; } = "";
    /// <summary>
    /// 用户**显式指定**的分类修正（v0.40.2 起可空）。
    ///
    /// 为什么改成可空：旧模型是非空枚举，默认值 <see cref="ProcessCategory.Unknown"/>。
    /// 于是「标记用途」「标记保留/可清理」这些**不涉及分类**的操作写出来的条目也带着
    /// <c>ReportedCategory = Unknown</c>，而分类器一律 `p.Category = fb.ReportedCategory`——
    /// 实测后果：给 mytool 标了用途=工作，下一轮它被判成 <c>Unknown</c>（原因写着
    /// <c>user_feedback</c>），既失去识别能力也失去可处置性。
    ///
    /// null = 这条反馈**没有**指定分类，分类器不得覆盖。见 <see cref="FeedbackStore"/> 的迁移。
    /// </summary>
    public ProcessCategory? ReportedCategory { get; set; }
    public string UserNote { get; set; } = "";
    public string Status { get; set; } = "pending"; // pending/applied
    public string Scope { get; set; } = "process"; // process/software/directory
    public bool MarkCleanable { get; set; }
    public bool MarkKeep { get; set; }
    public bool MarkSystem { get; set; }
    /// <summary>
    /// 自有项目（v0.89.0）：独立归属状态（不是垃圾、不是保留）。
    /// process 级按 exe 路径精确匹配（无路径时退回名称），directory 级按目录前缀匹配。
    /// </summary>
    public bool MarkOwnProject { get; set; }
    /// <summary>用途标记（v0.4.0）：右键「标记用途」写入；null = 未标记，走规则判定。</summary>
    public WorkloadKind? ReportedWorkload { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string WorkloadMarkText => ReportedWorkload is { } w ? WorkloadText.Of(w) : "";

    // 展示用（v0.3.7）：表格里显示本地时间与中文范围/效果，而不是原始 UTC 与枚举名
    [System.Text.Json.Serialization.JsonIgnore]
    public string TimeText => TimestampUtc.ToLocalTime().ToString("MM-dd HH:mm");
    [System.Text.Json.Serialization.JsonIgnore]
    public string ScopeText => Scope == "software" ? "软件" : Scope == "directory" ? "目录" : "进程";
    /// <summary>
    /// 反馈表里「分类」列的展示文本（v0.40.2）。ReportedCategory 现在可能为 null
    /// （表示"这条反馈不改分类"），直接绑空会让表格看起来像数据丢了，
    /// 所以按标记类型给一句人话。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string CategoryMarkText => ReportedCategory is { } c
        ? Services.UiTerms.OfCategory(c, shortForm: true)
        : MarkOwnProject || MarkSystem || MarkKeep || MarkCleanable || ReportedWorkload != null ? "—" : "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectText => MarkOwnProject ? (Scope == "directory" ? "自有项目（目录归属）" : "自有项目（独立归属）")
                               : MarkSystem ? "标记为系统（受保护）"
                               : MarkKeep ? "需保留（不进清理）"
                               : MarkCleanable ? "可清理（优先候选）"
                               : "仅修正分类";
}

public class OnlineLookupResult
{
    public string Status { get; set; } = "unknown"; // found/uncertain/not_found/error/offline
    public string Summary { get; set; } = "";
    public ProcessCategory? SuggestedCategory { get; set; }
    public string SourceUrl { get; set; } = "";
    public Dictionary<string, string> Evidence { get; set; } = new();
}

public class SystemMemoryInfo
{
    public long TotalPhysicalBytes { get; set; }
    public long AvailablePhysicalBytes { get; set; }
    public long TotalCommitLimitBytes { get; set; }
    public long TotalCommittedBytes { get; set; }
    public double MemoryLoadPercent { get; set; }
}

/// <summary>已安装程序条目（程序清单 v0.3.0）：注册表 Uninstall / 开始菜单 / 安装根扫描三源合并。
/// v0.90.0：补展示字段（大小/安装日期/卸载命令/来源卸载键），供「程序总览」已安装软件清单使用。</summary>
public class InstalledProgram
{
    public string DisplayName { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Version { get; set; } = "";
    public string InstallLocation { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public string IconPath { get; set; } = "";
    public string Source { get; set; } = ""; // registry / startmenu / scan
    // v0.90.0：以下字段旧 programs.json（SchemaVersion 1）没有；升 SchemaVersion=2 触发重建。
    public long? EstimatedSizeBytes { get; set; }
    /// <summary>注册表原始 InstallDate（多为 yyyyMMdd）；UI 格式化展示。</summary>
    public string InstallDate { get; set; } = "";
    public string UninstallString { get; set; } = "";
    public string QuietUninstallString { get; set; } = "";
    /// <summary>来源卸载键（如 HKLM64\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{GUID}），仅展示/定位用。</summary>
    public string RegistryKey { get; set; } = "";
}

public class GpuAdapterInfo
{
    public string Name { get; set; } = "";
    public string Vendor { get; set; } = "";
    public long DedicatedVideoMemoryBytes { get; set; }
    public long UsedVideoMemoryBytes { get; set; }
    /// <summary>用量来源：pdh / ""（不可用）。DXGI 不再提供适配器用量（见 v0.10.0 修复）。</summary>
    public string UsageSource { get; set; } = "";
    /// <summary>DXGI LUID（可空）：多适配器时把 PDH 的 luid 实例映射回具体卡。</summary>
    public uint LuidLowPart { get; set; }
    public int LuidHighPart { get; set; }
    public double UsedPercent => DedicatedVideoMemoryBytes <= 0 ? 0 : (double)UsedVideoMemoryBytes / DedicatedVideoMemoryBytes * 100;
    public string Summary => DedicatedVideoMemoryBytes <= 0
        ? Name
        : UsedVideoMemoryBytes <= 0
            ? $"{Name}  {ByteFormat.Human(DedicatedVideoMemoryBytes)}（用量不可用）"
            : $"{Name}  {ByteFormat.Human(UsedVideoMemoryBytes)} / {ByteFormat.Human(DedicatedVideoMemoryBytes)} ({UsedPercent:F0}%)";

}

public class SuspendRecord
{
    public int Pid { get; set; }
    public DateTime StartTime { get; set; }
    public string Name { get; set; } = "";
    public DateTime SuspendedAtUtc { get; set; } = DateTime.UtcNow;
    /// <summary>定时挂起的到期恢复时刻（v0.15.0）。null = 手动挂起，需人工恢复。</summary>
    public DateTime? ResumeAtUtc { get; set; }
    public string Reason { get; set; } = "";
    /// <summary>
    /// 到期恢复的失败重试次数（v0.42.0）。
    ///
    /// 为什么加这个字段：旧实现把重试信息**追加进 Reason**
    /// （`rec.Reason + "（恢复失败，5 分钟后重试）"`），有两个后果：
    /// ① 字符串无界增长，每失败一次长一截；
    /// ② 更要命的是 **Reason 被改写后，孤儿恢复按 reason 匹配就认不出来了**——
    ///    租约挂起 → "租约挂起（恢复失败，5 分钟后重试）"，程序重启后不再匹配。
    ///    v0.17.0 加的重试逻辑，让记录变成 v0.24.0 的孤儿恢复识别不了的孤儿。
    ///
    /// 现在重试次数单独记，Reason 保持原值。旧 JSON 里没有这个字段 → 默认 0，向后兼容。
    /// </summary>
    public int RetryCount { get; set; }
    /// <summary>
    /// 挂起负责人（v0.45.0）。取值见 <see cref="MemPilot.Services.SuspendOwners"/>。
    ///
    /// 为什么单独一个字段：恢复逻辑曾经靠 <c>Reason</c> 文本匹配。v0.17 的重试逻辑往
    /// Reason 里追加说明后，v0.24 的孤儿恢复就认不出来了（8 个进程永久挂起，bf30cb6）。
    /// 负责人是**结构化事实**，展示文案可以随便改。
    ///
    /// 旧 JSON 没有这个字段 → 加载时由 <see cref="MemPilot.Services.SuspendOwners.Infer"/> 迁移。
    /// </summary>
    public string Owner { get; set; } = "";
    /// <summary>
    /// 来源租约 id（v0.60.0，可空）。多租约下同一批挂起进程属于哪个租约是可审计事实；
    /// 旧 JSON 没有这个字段 → null，恢复仍按 <see cref="Owner"/> 分流。
    /// </summary>
    public string? LeaseId { get; set; }
    /// <summary>
    /// 挂起生命周期状态（v0.68.0，取值见 <see cref="MemPilot.Services.SuspendStates"/>）。
    /// null = 旧记录（v0.68.0 之前写入），语义等同于 <see cref="MemPilot.Services.SuspendStates.Suspended"/>。
    ///
    /// 为什么需要：旧顺序是"先挂起、后记账"，保存失败只写诊断；到期恢复又先删记录再恢复。
    /// 两个窗口都会让恢复义务失联。状态字段把"意图已记录 / 已挂起 / 已领取恢复 /
    /// 待人工核对"变成可持久化的事实。
    /// </summary>
    public string? State { get; set; }
    /// <summary>到期领取次数（v0.68.0）：可重入领取的计数，配合 RetryCount 区分"领了几次"与"恢复失败几次"。</summary>
    public int Attempt { get; set; }
    /// <summary>
    /// 最初计划的到期恢复时刻（v0.69.0）。重试会改写 <see cref="ResumeAtUtc"/>，
    /// 待人工核对时也需要保留原计划时间给用户看——这里只在首次设置后不再变化。
    /// </summary>
    public DateTime? OriginalResumeAtUtc { get; set; }
    /// <summary>
    /// 待人工核对的原因码（v0.69.0，取值见 <see cref="MemPilot.Services.SuspendPendingReasons"/>）。
    /// null = 不在待核对状态。
    /// </summary>
    public string? PendingReason { get; set; }
    /// <summary>
    /// 恢复动作开始执行的时刻（v0.69.0）。null = 已领取但尚未开始动作（中断后可安全接管重试）；
    /// 非 null = 动作可能已经发生（中断后结果无法判断，转人工核对，绝不盲目重复恢复）。
    /// </summary>
    public DateTime? RestoreStartedUtc { get; set; }
    public string Display
    {
        get
        {
            var retry = RetryCount > 0 ? $"  重试 {RetryCount} 次" : "";
            var line = $"{Name} (PID {Pid})  挂起于 {SuspendedAtUtc.ToLocalTime():HH:mm:ss}  {Reason}{retry}";
            if (State == SuspendStates.PendingVerify)
            {
                var why = SuspendPendingReasons.Describe(PendingReason);
                var planned = (OriginalResumeAtUtc ?? ResumeAtUtc) is { } at
                    ? $"（原计划 {at.ToLocalTime():MM-dd HH:mm}）" : "";
                return $"{line}  · 待人工核对：{why}{planned}，请在「已挂起」页手动恢复";
            }
            if (State == SuspendStates.RestoreClaimed)
                return $"{line}  · 恢复处理中（终态未确认）";
            if (State == SuspendStates.Intent)
                return $"{line}  · 挂起动作未确认";
            return line;
        }
    }
}

// ---- 腾挪工作流 (make room for a big allocation, e.g. AI generation) ----

public class MakeRoomRequest
{
    public double TargetAvailableGB { get; set; } = 8;
    public bool EnsureCommitToo { get; set; } = true;
    public double TargetCommitFreeGB { get; set; } = 8;
    public bool AllowKill { get; set; } = false;   // L4 fallback for headless processes
    public bool IncludeTrim { get; set; } = true;  // append L1 trim for the remainder
}

public class MakeRoomPlanItem
{
    public ProcessInfo Process { get; set; } = new();
    public CleanupActionLevel Action { get; set; }
    public long EstimatedPhysicalReclaimBytes { get; set; }
    public long EstimatedCommitReclaimBytes { get; set; }
    public string Rationale { get; set; } = "";
    /// <summary>For L3 items: if the graceful close times out, escalate to L4.</summary>
    public bool KillIfCloseFails { get; set; }
    /// <summary>Processes this item's process is a parent of — closing it affects them too.</summary>
    public int ChildCount { get; set; }
    public string ActionText => Action switch
    {
        CleanupActionLevel.L1Trim => "L1 回收工作集",
        CleanupActionLevel.L2Suspend => "L2 挂起",
        CleanupActionLevel.L3GracefulClose => "L3 优雅关闭",
        CleanupActionLevel.L4ForceKill => "L4 强制结束",
        _ => Action.ToString()
    };

    /// <summary>
    /// 执行结果（v0.11.0）：腾内存执行后**不再清空计划表**——原来做完就把表清了，
    /// 做了什么只能去审计页考古。现在逐项回填「成功 / 跳过 / 失败：原因」，供复查。
    /// </summary>
    public string ResultText { get; set; } = "";
}

public class MakeRoomPlan
{
    public List<MakeRoomPlanItem> Items { get; set; } = new();
    public long AvailableBeforeBytes { get; set; }
    public long CommitFreeBeforeBytes { get; set; }
    public long PhysicalGapBytes { get; set; }
    public long CommitGapBytes { get; set; }
    public long EstimatedPhysicalTotalBytes => Items.Sum(i => i.EstimatedPhysicalReclaimBytes);
    public long EstimatedCommitTotalBytes => Items.Sum(i => i.EstimatedCommitReclaimBytes);
    public bool CoversPhysicalGap => EstimatedPhysicalTotalBytes >= PhysicalGapBytes;
    public bool CoversCommitGap => !Items.Select(_ => 0).Any() || EstimatedCommitTotalBytes >= CommitGapBytes;
    public string SummaryText =>
        $"可用内存 {AvailableBeforeBytes / 1073741824.0:F1} GB，提交空闲 {CommitFreeBeforeBytes / 1073741824.0:F1} GB；" +
        $"计划 {Items.Count} 项，预计释放物理 {EstimatedPhysicalTotalBytes / 1073741824.0:F1} GB / 提交 {EstimatedCommitTotalBytes / 1073741824.0:F1} GB";
}

public class MakeRoomResult
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public long AvailableBeforeBytes { get; set; }
    public long AvailableAfterBytes { get; set; }
    public long CommitFreeBeforeBytes { get; set; }
    public long CommitFreeAfterBytes { get; set; }
    public List<string> Lines { get; set; } = new();
    public string SummaryText =>
        $"物理可用 {AvailableBeforeBytes / 1073741824.0:F1} GB → {AvailableAfterBytes / 1073741824.0:F1} GB（{(AvailableAfterBytes - AvailableBeforeBytes) / 1073741824.0:+0.0;-0.0} GB），" +
        $"提交空闲 {CommitFreeBeforeBytes / 1073741824.0:F1} GB → {CommitFreeAfterBytes / 1073741824.0:F1} GB";
}

public class AppConfig
{
    public AppMode CurrentMode { get; set; } = AppMode.Resident;
    public int RefreshIntervalSeconds { get; set; } = 10;
    public int UnusedCpuThresholdPercent { get; set; } = 2;
    public int UnusedIdleMinutes { get; set; } = 10;
    public int UnusedNoIoSeconds { get; set; } = 60;
    public long AiModeMinAvailableBytes { get; set; } = 4L * 1024 * 1024 * 1024;
    public long AiModeMinCommitFreeBytes { get; set; } = 4L * 1024 * 1024 * 1024;
    public List<string> Whitelist { get; set; } = new();
    public List<string> Blacklist { get; set; } = new();
    public List<string> ProtectedNames { get; set; } = new();
    public string OnlineLookupEndpoint { get; set; } = "";
    public string OnlineLookupApiKey { get; set; } = "";
    public bool OnlineLookupEnabled { get; set; } = false;   // 默认关闭：未配置端点时本来也不发请求；默认不勾选避免静默启用
    public bool AutoModeSwitch { get; set; } = false;
    // 自动更新检查（v0.33.0；v0.55.0 起默认开启，用户 2026-12-11 决定）。
    // 它只做一件事：GET GitHub releases/latest，**不发任何本机标识、不带 token**。
    // 下载与替换仍必须由用户显式点击，见 UpdateService。
    public bool UpdateCheckEnabled { get; set; } = true;
    // 上次检查时间（UTC），用于 24h 节流；0 = 从未检查
    public DateTime UpdateLastCheckUtc { get; set; } = default;
    // Auto optimization (system-level memory lists)
    // v0.31.0 起真正生效：由 AutoMemoryScheduler 驱动，动作只清低优先级备用列表
    // （不 trim 工作集，零软缺页代价）。与 CommitRelief 分工：CommitRelief 压力触发，
    // 这里时间/低内存触发。
    public bool AutoOptimizeEnabled { get; set; } = false;
    // 垃圾驻守清扫：自动结束无窗口/无音频/低负载的 Bloatware 与孤儿残留（默认关闭）
    public bool AutoJunkSweepEnabled { get; set; } = false;
    // 开机垃圾清理（v0.52.0）：登录后扫描"有启动项来源且正在运行"的进程并分级处置。
    // **默认关闭**；开启后默认仍是影子模式（只记"会做什么"，不动进程）。
    // 这是唯一允许自动 L4 的策略（用户 2026-12-09 明确决定），且仍必须过 DisposalGuard。
    public bool StartupJunkPolicyEnabled { get; set; } = false;
    public bool StartupJunkShadowMode { get; set; } = true;
    // 非影子模式下是否也执行 Kill（v0.56.0）。默认 false：先放开 Trim/Close，
    // Kill 要等影子报告核对过名单再手动打开。
    public bool StartupJunkAllowKill { get; set; } = false;
    // 登录后延迟多少秒再扫（避开开机高峰）。
    public int StartupJunkDelaySeconds { get; set; } = 60;
    // 垃圾进程建议（v0.15.0）：整天未使用的垃圾进程在主页提示「挂起 2h/8h 或结束」。
    // 只建议不执行，动作必须用户点；默认开启（用户 2026-11-09 决策：启动即检测）。
    public bool JunkAdviceEnabled { get; set; } = true;
    // 长驻未用建议（v0.21.0）：跑满 8h、今天零活动、私有提交 ≥512MB 的非垃圾进程，
    // 只建议挂起 2h/8h（不提供结束）。**默认关闭**——这类进程通常是厂商服务/WSL，
    // 用户明确要求过"偶用服务只杀不卸"，需要他自己确认要不要被提醒。
    public bool LongResidentAdviceEnabled { get; set; } = false;
    // WSL 常驻提示（v0.22.0）：vmmemWSL 占用 ≥ MinMb 且今天零活动时，提示可 `wsl --shutdown`。
    // 只提示 + 复制命令，绝不自动执行；默认开启——被动提示，不改变任何进程状态。
    public bool WslShutdownHintEnabled { get; set; } = true;
    /// <summary>vmmemWSL 占用低于该值不提示（MB）。实测本机峰值 10.4 GB。</summary>
    public int WslShutdownHintMinMb { get; set; } = 2048;
    /// <summary>WSL 启动不足该分钟数不提示（避免刚开的发行版被劝退）。</summary>
    public int WslShutdownHintMinAgeMinutes { get; set; } = 60;
    // 低风险模式：自动清扫只处理"宿主已退出的孤儿残留"，不动常驻垃圾（更保守）
    public bool AutoJunkSweepOrphansOnly { get; set; } = false;
    // 提交内存兜底（v0.5.0）：提交余量 <5%（或 10 分钟涨 ≥8GB 且余量 <25%）时，
    // 先清低优先级备用列表；2 分钟后仍告急才压缩"安全子集"（绝不碰工作/游戏/前台/忙碌进程）。
    // v0.10.0：默认改为 **false**。理由：这是唯一会"不打招呼就压缩别人工作集"的自动行为
    // （压缩会让下次访问重新读盘、卡顿一秒）。开源后陌生人装上就该什么都不做，
    // 让他看完说明再自己打开。已有的 config.json 里这个键已存在，改默认值不会影响老用户。
    public bool AutoCommitReliefEnabled { get; set; } = false;
    // 为 AI 任务自动预留内存（v0.25.0，默认关）。
    // 开启后检测到 AI 会话开始就申请一个 **soft** 租约（12h），会话结束归还。
    // 只做 soft：hard 会挂起进程，而"自动挂起"离"只观察不处置"太远。
    // 检测有 2–2.5 分钟延迟（5 个 30 秒样本里 ≥3 个），所以只对长任务有效——
    // 短脚本请用 `mempilot lease run`。
    public bool AutoLeaseForAiEnabled { get; set; } = false;
    /// <summary>自动预留的目标可用内存（GB）。clamp 到 1–64。</summary>
    public double AutoLeaseForAiGb { get; set; } = 16;
    // 提交告急时是否允许「征得同意后优雅关闭闲置后台」来真正释放提交内存。
    // 默认关：L3 会关掉程序，必须由用户逐次确认（压缩/清缓存已被实测证明降不了提交）。
    public bool CommitReliefL3Enabled { get; set; } = false;
    // 租约 API（v0.7.0）：本地 HTTP + Bearer 令牌，AI 任务开跑前申请内存、结束归还。
    // 只绑 127.0.0.1；令牌落盘 lease-token.txt，设置页可见/可重新生成。
    // v0.10.0：默认改为 **false**。理由：一个陌生人装上就监听端口、而且还能被本地任意进程
    // （读到令牌文件即可）要求挂起进程，这是"能力默认关闭"的基本原则。要用的人在设置页打开。
    public bool LeaseApiEnabled { get; set; } = false;
    public int LeaseApiPort { get; set; } = 52717;
    /// <summary>外部项目清单 JSON 路径（v0.71.0）；空 = 数据目录下 external-projects.json。
    /// 只读观测，不参与处置/保护/租约；格式见 docs/PROJECT-SOURCE.md。</summary>
    public string ExternalProjectsPath { get; set; } = "";
    /// <summary>算力节点（v0.81.0）：Linux 节点 `mempilot web` 的地址，如 http://192.168.3.160:52718。
    /// 空 = 未配置，节点页只显示提示、不产生任何出站请求。明文 http 仅允许回环/私有地址。</summary>
    public string NodeApiEndpoint { get; set; } = "";
    /// <summary>算力节点 Bearer token（v0.81.0）；与 OnlineLookupApiKey 一样经 DPAPI 加密存储。</summary>
    public string NodeApiToken { get; set; } = "";
    /// <summary>算力节点清单（v0.97.0）：多节点注册；每项独立 endpoint/token（DPAPI）/写开关/期望 nodeId。
    /// 旧单节点字段（NodeApiEndpoint/NodeApiToken）保留做兼容回退：列表为空时 NodeRegistry 迁移为 default 节点。</summary>
    public List<NodeApiNode> NodeApiNodes { get; set; } = new();
    /// <summary>项目占用历史（v0.73.0）：每 5 分钟记录一条运行中项目样本到 history/projects-*.jsonl，
    /// 用于项目页趋势与详情；保留期跟 UsageRetentionDays。默认开启，可关。</summary>
    public bool ProjectHistoryEnabled { get; set; } = true;
    /// <summary>项目持续超预算提示（v0.73.0）：仅托盘气泡 + 决策日志（不占主页横幅）；
    /// 仍受总开关 ShowAlerts 约束。默认开启，可关。</summary>
    public bool ProjectAlertsEnabled { get; set; } = true;
    /// <summary>项目超预算静默时段（v0.74.0）：开启后时段内不弹托盘气泡（事件延后到静默结束后首次观测）；
    /// 默认关。起止格式 HH:mm（24 小时制，可跨午夜，如 22:00–08:00）。</summary>
    public bool ProjectAlertsQuietHoursEnabled { get; set; } = false;
    public string ProjectAlertsQuietStart { get; set; } = "22:00";
    public string ProjectAlertsQuietEnd { get; set; } = "08:00";
    // 项目级优先级让出建议（v0.62.0）：高优先级项目缺口时，通知用户可让出哪些低优先级项目。
    // 默认开，但**只通知**；挂起/结束必须由用户确认。
    public bool PriorityReliefEnabled { get; set; } = true;
    // 重要提示触达（托盘气泡 + 主页横幅）；false = 仅写决策日志
    public bool ShowAlerts { get; set; } = true;
    // 场景识别影子模式：只记录"如果自动切换会切到哪"，不动作（默认开，校准期用）
    public bool SceneShadowEnabled { get; set; } = true;
    // 进程页列设置：用户隐藏的列（**稳定 id**，见 `PersistedIds.Column`；v0.10.0 起不再存中文表头，
    // 否则加语言会让设置静默重置）。默认收起 9 个低频/证据列——19 列合计约 1.7k px，
    // 1280 宽窗口下会把「签名/分类依据」挤到视口外，等于把判断依据藏起来（棱镜 ui/table-density）。
    // PID 与名称固定可见（DataGrid FrozenColumnCount=2），不在此列表中生效。
    public List<string> ProcessHiddenColumns { get; set; } = DefaultHiddenColumns();

    /// <summary>默认隐藏列（v0.22.0：列设置菜单的「恢复默认列」与首次启动共用一份定义）。</summary>
    public static List<string> DefaultHiddenColumns() => new()
    {
        PersistedIds.Column.MemoryGrowth, PersistedIds.Column.ChildCount,
        PersistedIds.Column.Threads, PersistedIds.Column.WindowTitle,
        PersistedIds.Column.Vendor, PersistedIds.Column.Audio,
        PersistedIds.Column.ModeKeep, PersistedIds.Column.Signature,
        PersistedIds.Column.CategoryReason
    };

    /// <summary>列宽持久化（v0.22.0）：key = 列稳定 id，value = 像素宽。空 = 用 XAML 默认。</summary>
    public Dictionary<string, double> ProcessColumnWidths { get; set; } = new();
    // 进程页用途筛选："" = 全部；否则为 **稳定 id**（work/entertainment/ai/system/other/unknown，
    // 见 `PersistedIds.Workload`）。v0.10.0 起不再存中文用途名。
    public string WorkloadFilter { get; set; } = "";
    // 显存采样（v0.3.4）：独立 30 秒节奏，与内存采样分开落盘（gpu-*.jsonl）。
    // 为什么单独高频：AI 生成视频时显存尖峰只有 1–2 分钟，5 分钟采样会漏掉。
    public bool GpuSamplingEnabled { get; set; } = true;
    public int GpuSampleIntervalSeconds { get; set; } = 30;   // 允许 15–300；0 视为关闭
    // 网络健康采样（v0.44.0）：默认开启，15 秒一帧。
    // 为什么默认开：2026-12-07/08 两次排查游戏断连，都因为"断连那一刻没有现场记录"
    // 只能事后推断，而且推断错过一次。采样成本极低（一次连接表读取 + 一次 ping），
    // 收益是下次断连时有硬数据。
    // 异常时自动切到 1 秒粒度并保留前后窗口，见 NetworkHealthRecorder。
    public bool NetworkSamplingEnabled { get; set; } = true;
    public int NetworkSampleIntervalSeconds { get; set; } = 15;   // 允许 5–300
    // 定时整理的周期与触发门槛（v0.31.0 起真正生效，见 AutoMemoryScheduler）。
    public bool AutoOptimizeIntervalEnabled { get; set; } = false;
    public int AutoOptimizeIntervalMinutes { get; set; } = 30;
    public int AutoOptimizeThresholdPercent { get; set; } = 15;
    public bool AutoOptimizeOnLowMemory { get; set; } = true;
    // Auto per-process cleanup driven by the active mode profile
    public bool AutoCleanupEnabled { get; set; } = false;
    public bool AutoCloseCleanMatches { get; set; } = false; // graceful-close clean-pattern matches automatically
    // Safety guards for unused detection / auto actions
    public int MinProcessAgeSeconds { get; set; } = 120;      // never act on very young processes
    public int RequiredIdleObservations { get; set; } = 6;    // consecutive idle refreshes before candidacy
    public int GracefulCloseTimeoutSeconds { get; set; } = 8;
    // Tray / misc
    public bool ShowMemoryInTray { get; set; } = true;
    public bool GlobalHotkeyEnabled { get; set; } = true;
    public string GlobalHotkey { get; set; } = "CTRL+SHIFT+M";
    public bool StartMinimizedToTray { get; set; } = false;
    /// <summary>显示高级页面（操作审计 / 反馈记录 / 模式，v0.78.0 #11）：默认隐藏，仅保留能力不丢入口。</summary>
    public bool ShowHiddenPages { get; set; } = false;
    /// <summary>首次运行说明横幅是否已被用户关闭（v0.10.0）。</summary>
    public bool FirstRunNoticeDismissed { get; set; } = false;
    public bool WriteEventLogAudit { get; set; } = false;
    public int UsageRetentionDays { get; set; } = 30;
    /// <summary>决策/审计日志的归档保留月数（v0.18.0）：热窗口按条数淘汰，淘汰的条目进 archive/。</summary>
    public int ArchiveRetentionMonths { get; set; } = 12;
    /// <summary>界面语言（v0.19.0）：auto 跟随系统，zh-CN / en 由用户指定。</summary>
    public string Language { get; set; } = "auto";
    public double CompactLeft { get; set; } = -1;
    public double CompactTop { get; set; } = -1;
    public bool ResumeSuspendedOnModeChange { get; set; } = false;
    public Dictionary<AppMode, ModeProfile> ModeProfiles { get; set; } = new();
}

/// <summary>v0.97.0：一个注册的算力节点（Windows 客户端配置；Token 落盘前经 DPAPI 加密）。</summary>
public class NodeApiNode
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string Token { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>客户端写开关：false 时该节点不发任何 POST（冻结/解冻/取消作业）。</summary>
    public bool AllowWrites { get; set; } = true;
    /// <summary>首次连接自动绑定的节点身份（/api/node/meta 的 nodeId）；不一致时禁写并要求重新确认。</summary>
    public string ExpectedNodeId { get; set; } = "";
}

public class ModeProfile
{
    public AppMode Mode { get; set; }
    public string Name { get; set; } = "";
    public List<string> KeepPatterns { get; set; } = new();
    public List<string> CleanPatterns { get; set; } = new();
    public Dictionary<ProcessCategory, int> Priority { get; set; } = new();
    public List<CleanupActionLevel> AllowedActions { get; set; } = new();
}
