using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 一条"遗留守护进程"规则（v0.53.0）。
///
/// <paramref name="OrphanOnly"/>：只有宿主已退出才算（语言服务器、Jupyter kernel）；
/// daemon 类（Gradle/MSBuild/VBCS）不需要，它们本来就可能脱离宿主长期存在。
/// <paramref name="AutoSafe"/>：是否允许无人值守时处理。false 的只进建议。
/// </summary>
public sealed record OrphanDaemonRule(
    string Id,
    string DisplayName,
    Func<ProcessInfo, bool> Match,
    string? GracefulCommand,
    bool AutoSafe,
    bool OrphanOnly);

/// <summary>
/// 遗留守护进程的规则表与判定（v0.53.0）。
///
/// ## 为什么需要
/// 用户报告"开机一堆垃圾在跑、很多没识别出来"。真正长期占内存的不是"垃圾软件"，
/// 而是**工作已结束却仍活着的进程**：构建 daemon、编译器服务器、孤儿语言服务器、
/// Jupyter kernel、无窗口的 javaw。它们通常有合法签名、没有窗口、名字也不在垃圾名单里，
/// 所以现有的身份判据抓不到。
///
/// ## 判据（全部满足才命中，宁可漏杀）
/// - 命中规则；
/// - 无可见窗口；
/// - 自身 CPU 低于 <see cref="MaxCpuPercent"/>；
/// - 寿命超过 <see cref="MinAgeMinutes"/>；
/// - 没有正在干活的子进程；
/// - OrphanOnly 规则还要求父进程已退出或 PID 被复用。
///
/// 该判定只用于**建议/显示**，处置仍走 DisposalGuard。
/// </summary>
public static class OrphanDaemonPolicy
{
    public const double MaxCpuPercent = 1.0;
    public const int MinAgeMinutes = 15;

    /// <summary>命中的规则；没有则 null。</summary>
    public static OrphanDaemonRule? Match(ProcessInfo p, IReadOnlyList<ProcessInfo> snapshot, DateTime nowUtc)
    {
        if (p == null || snapshot == null) return null;
        if (p.HasVisibleWindow) return null;
        if (p.Memory.CpuPercent > MaxCpuPercent) return null;
        if (p.StartTime == default || (nowUtc - p.StartTime.ToUniversalTime()).TotalMinutes < MinAgeMinutes)
            return null;
        if (HasActiveChild(p, snapshot)) return null;

        foreach (var rule in OrphanDaemonRules.All)
        {
            if (!SafeMatch(rule, p)) continue;
            if (rule.OrphanOnly && !IsOrphan(p, snapshot)) continue;
            return rule;
        }
        return null;
    }

    /// <summary>
    /// 父进程已不存在，或现在占着父 PID 的进程比子进程更晚启动（PID 复用）。
    /// 后者是 denfry/WinSenior 与 ghost 都强调的判据：只看"父 PID 是否存在"会误判。
    /// </summary>
    public static bool IsOrphan(ProcessInfo p, IReadOnlyList<ProcessInfo> snapshot)
    {
        if (p.ParentPid <= 0) return true;
        var parent = snapshot.FirstOrDefault(x => x.Pid == p.ParentPid);
        if (parent == null) return true;
        return parent.StartTime > p.StartTime;
    }

    private static bool HasActiveChild(ProcessInfo p, IReadOnlyList<ProcessInfo> snapshot)
        => snapshot.Any(c => c.ParentPid == p.Pid && c.Memory.CpuPercent >= MaxCpuPercent);

    private static bool SafeMatch(OrphanDaemonRule rule, ProcessInfo p)
    {
        try { return rule.Match(p); } catch { return false; }
    }
}

/// <summary>
/// 已知遗留守护进程（v0.53.0）。数据驱动：新增一类 = 加一条。
/// 规则来自实测常见形态（Gradle/Kotlin/MSBuild/VBCS/语言服务器/Jupyter），
/// 并刻意只覆盖"确定是工具链后台"的进程名 + 命令行组合，不用宽泛的名字前缀。
/// </summary>
public static class OrphanDaemonRules
{
    private static bool Cmd(ProcessInfo p, string needle)
        => p.CommandLine.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static bool Exe(ProcessInfo p, params string[] names)
        => names.Any(n => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<OrphanDaemonRule> All { get; } = new[]
    {
        new OrphanDaemonRule("gradle-daemon", "Gradle daemon",
            p => Exe(p, "javaw", "java") && (Cmd(p, "GradleDaemon") || Cmd(p, "org.gradle.launcher.daemon")),
            "gradle --stop", AutoSafe: true, OrphanOnly: false),

        new OrphanDaemonRule("kotlin-daemon", "Kotlin compile daemon",
            p => Exe(p, "javaw", "java") && (Cmd(p, "KotlinCompileDaemon") || Cmd(p, "org.jetbrains.kotlin.daemon")),
            null, AutoSafe: true, OrphanOnly: false),

        new OrphanDaemonRule("msbuild-node", "MSBuild worker node",
            p => (Exe(p, "MSBuild") || (Exe(p, "dotnet") && Cmd(p, "MSBuild.dll"))) && Cmd(p, "/nodemode:"),
            "dotnet build-server shutdown --msbuild", AutoSafe: true, OrphanOnly: false),

        new OrphanDaemonRule("vbcscompiler", "C#/VB compiler server",
            p => Exe(p, "VBCSCompiler") || (Exe(p, "dotnet") && Cmd(p, "VBCSCompiler.dll")),
            "dotnet build-server shutdown --vbcscompiler", AutoSafe: true, OrphanOnly: false),

        new OrphanDaemonRule("node-lang-server", "Orphaned language server",
            p => Exe(p, "node")
                 && (Cmd(p, "tsserver") || Cmd(p, "eslintServer") || Cmd(p, "language-server") || Cmd(p, "languageServer")),
            null, AutoSafe: true, OrphanOnly: true),

        new OrphanDaemonRule("jupyter-kernel", "Orphaned Jupyter kernel",
            p => Exe(p, "python", "pythonw") && Cmd(p, "ipykernel"),
            null, AutoSafe: true, OrphanOnly: true),

        new OrphanDaemonRule("java-windowless",
            "Windowless Java app (may be a game server - never auto)",
            p => Exe(p, "javaw") && !Cmd(p, "nogui") && !Cmd(p, "server.jar") && !Cmd(p, "dedicated"),
            null, AutoSafe: false, OrphanOnly: true),
    };
}
