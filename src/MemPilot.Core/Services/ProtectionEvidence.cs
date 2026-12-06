using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 授予 <see cref="ProcessInfo.IsProtected"/> 的**依据**（v0.40.2）。
///
/// 存在的意义：让「为什么它受保护」成为可审计的数据，而不是散落在 8 个分支里的
/// 隐式约定。UI/日志可以据此区分「系统强制」与「用户手动」，测试可以断言
/// 「这个依据下不得授予保护」。
///
/// 需要额外验证的依据（见 <see cref="ProtectionEvidence.IsSufficient"/>）：
/// - <see cref="SecuritySoftwareVerified"/>：厂商签名必须链路验证通过；
/// - <see cref="SystemPathMicrosoftSigned"/>：必须是微软签名。
/// </summary>
public enum ProtectionBasis
{
    /// <summary>未授予保护。</summary>
    None = 0,
    /// <summary>用户保护名单（人工意图，最高优先，永远成立）。</summary>
    UserProtectedName,
    /// <summary>SCM 报告该 PID 是服务/驱动（系统自己说的，硬证据）。</summary>
    ServiceDriver,
    /// <summary>系统关键进程名（csrss/lsass 等）。</summary>
    SystemCriticalName,
    /// <summary>系统外壳进程 + 系统目录 + 微软签名。</summary>
    SystemShellSigned,
    /// <summary>系统目录 + 微软签名。</summary>
    SystemPathMicrosoftSigned,
    /// <summary>杀软厂商签名**已验证**（v0.40.2：未验证不得授予）。</summary>
    SecuritySoftwareVerified,
    /// <summary>反作弊（名单/路径/命名模式）。</summary>
    AntiCheat,
    /// <summary>驱动路径（\drivers\ 或 .sys）。</summary>
    DriverPath,
    /// <summary>用户在反馈里显式标了「这是系统进程」。</summary>
    UserMarkedSystem,
}

/// <summary>
/// **保护是特权，必须有证据**（v0.40.2）。
///
/// ## 为什么需要这个类
/// 2026-12 的深度复盘发现：同一个 <see cref="ProcessInfo.SignatureSubject"/> 字段，
/// **保护侧**（杀软判定）只做字符串包含，**处置侧**（发布者规则）却要求
/// <see cref="ProcessInfo.SignatureVerified"/>。两套标准的结果是——
///
/// 往 PE 里塞一张自签名证书、Subject 写 <c>CN=Norton</c>，把它放在临时目录，
/// 就能让任意 exe 拿到 <c>Category=SecuritySoftware</c> + <c>IsProtected=true</c>，
/// 从而**永久免疫** L1/L2/L3/L4 全部处置路径，并在 UI 上显示为「受保护（系统强制）」，
/// 用户连移除按钮都没有。
///
/// 这不是"少写了一个 if"——而是 8 处 <c>IsProtected = true</c> 各写各的，没有统一的
/// 「依据够不够硬」校验。所以这里把授予动作收敛成一个入口：
///
/// <code>
/// // 唯一允许设置 IsProtected 的方式
/// if (!ProtectionEvidence.Grant(p, ProtectionBasis.XxxVendor)) { /* 依据不足，不保护 */ }
/// </code>
///
/// ## 设计原则
/// **宁可不保护，也不要错误保护。** 错误保护的后果是不可逆的（用户拿不回控制权），
/// 而不保护的后果只是"少了一条保护"——它仍然可能被分类/Unknown 规则挡住。
/// </summary>
public static class ProtectionEvidence
{
    /// <summary>
    /// 该依据在当前进程数据下是否成立。返回 false 表示**不得**授予保护。
    ///
    /// 只有两类依据需要额外证据，其余本身就是硬证据（SCM 驱动报告、用户明确意图、
    /// 不可写的系统目录路径、反作弊名单）：
    /// - <see cref="ProtectionBasis.SecuritySoftwareVerified"/>：厂商签名必须**链路验证通过**；
    /// - <see cref="ProtectionBasis.SystemPathMicrosoftSigned"/>：必须是微软签名。
    /// </summary>
    public static bool IsSufficient(ProcessInfo p, ProtectionBasis basis)
    {
        if (p == null) return false;
        return basis switch
        {
            ProtectionBasis.None => false,

            // 杀软身份完全依赖厂商签名。`SignatureSubject` 只是一个可以随便写的字符串：
            // TrustVerifier 在链验证失败时也会把它填上（为了让身份轴能工作），
            // 所以"Subject 含 Norton" 与 "它真的是 Norton" 是两件事。
            ProtectionBasis.SecuritySoftwareVerified => p.SignatureVerified,

            // 与 ClassificationEngine 里 isMsSigned 的判据保持同源
            ProtectionBasis.SystemPathMicrosoftSigned => p.SignatureVerified
                && p.SignatureSubject.Contains("Microsoft", StringComparison.OrdinalIgnoreCase),

            _ => true,
        };
    }

    /// <summary>
    /// 授予保护。返回 false 表示依据不足、**没有**设置 <see cref="ProcessInfo.IsProtected"/>。
    ///
    /// 调用方必须检查返回值：不能先无条件写 IsProtected 再补依据。
    /// </summary>
    public static bool Grant(ProcessInfo p, ProtectionBasis basis)
    {
        if (!IsSufficient(p, basis)) return false;
        p.IsProtected = true;
        p.ProtectionBasis = basis;
        return true;
    }

    /// <summary>依据的稳定英文 key（日志/导出用，不随界面语言变）。</summary>
    public static string Key(ProtectionBasis basis) => basis switch
    {
        ProtectionBasis.UserProtectedName => "user_protected_name",
        ProtectionBasis.ServiceDriver => "service_driver",
        ProtectionBasis.SystemCriticalName => "system_critical_name",
        ProtectionBasis.SystemShellSigned => "system_shell_signed",
        ProtectionBasis.SystemPathMicrosoftSigned => "system_path_ms_signed",
        ProtectionBasis.SecuritySoftwareVerified => "security_software_verified",
        ProtectionBasis.AntiCheat => "anticheat",
        ProtectionBasis.DriverPath => "driver_path",
        ProtectionBasis.UserMarkedSystem => "user_marked_system",
        _ => "none",
    };
}
