using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>程序总览 · 已安装软件的一行（v0.90.0；不可变快照，集合整体替换）。</summary>
public sealed class ProgramOverviewRow
{
    public string Key { get; init; } = "";
    public string DisplayName { get; init; } = "";
    /// <summary>可执行文件名（无扩展名），与反馈库 ProcessName 同口径。</summary>
    public string ProcessName { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public string InstallDateText { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string SourceText { get; init; } = "";
    public string InstallLocation { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    public string UninstallCommand { get; init; } = "";
    public string RegistryKey { get; init; } = "";
    public int RunningCount { get; init; }
    public string RunningCountText { get; init; } = "—";
    public string RunningWorkingSetText { get; init; } = "—";
    public string ProcessesText { get; init; } = "";
    public ProgramOwnership Ownership { get; init; } = ProgramOwnership.None;
    public string OwnershipText { get; init; } = "";
    public bool IsOwnProject => Ownership == ProgramOwnership.OwnProject;
    public bool IsRunning => RunningCount > 0;
    public bool HasUninstallCommand => !string.IsNullOrWhiteSpace(UninstallCommand);
    public bool CanMarkOwn => ProgramInventory.CanMarkOwn(ExecutablePath);
    public string SearchText { get; init; } = "";
}

/// <summary>程序总览 · 服务（只读盘点）的一行（v0.90.0）。</summary>
public sealed class ServiceOverviewRow
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string StateText { get; init; } = "";
    public string StartTypeText { get; init; } = "";
    public string PidText { get; init; } = "—";
    public string ProcessName { get; init; } = "";
    public bool IsDriver { get; init; }
    public string DriverText { get; init; } = "";
    public string BinaryPath { get; init; } = "";
    public string ProgramName { get; init; } = "—";
    public ProgramOwnership Ownership { get; init; } = ProgramOwnership.None;
    public string OwnershipText { get; init; } = "";
    public bool IsRunning { get; init; }
    public bool IsAuto { get; init; }
    public bool IsManual { get; init; }
    public bool IsDisabled { get; init; }
}

/// <summary>程序总览 · 启动项的一行（v0.90.0：来源 / 影响 / 启用状态 / 所属程序 / 归属）。</summary>
public sealed class StartupOverviewRow
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string SourceLabel { get; init; } = "";
    public string ImpactText { get; init; } = "";
    /// <summary>影响分类（排序：可逆 → RunOnce → 计划任务 → 自动服务）。</summary>
    public StartupImpactLevel ImpactLevel { get; init; } = StartupImpactLevel.Reversible;
    public bool Enabled { get; init; }
    public string EnabledText { get; init; } = "";
    public string PidText { get; init; } = "—";
    public string Command { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    public string ProgramName { get; init; } = "—";
    public ProgramOwnership Ownership { get; init; } = ProgramOwnership.None;
    public string OwnershipText { get; init; } = "";
    public bool CanDisable { get; init; }
    public bool IsReversible { get; init; }
    public bool IsReadOnly { get; init; }
    /// <summary>来源细节（Hive\KeyPath\ValueName 或命令行），仅展示/Tooltip。</summary>
    public string DetailText { get; init; } = "";
    public string SearchText { get; init; } = "";
}

/// <summary>程序总览 · 启动项恢复账本的一行（v0.90.0：startup-actions.json 的只读视图）。</summary>
public sealed class StartupLedgerRow
{
    public string Id { get; init; } = "";
    public string EntryName { get; init; } = "";
    public string SourceLabel { get; init; } = "";
    public string ActedAtText { get; init; } = "";
}
