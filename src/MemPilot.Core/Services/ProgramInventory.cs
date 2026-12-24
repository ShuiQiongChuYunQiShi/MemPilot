using System.IO;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>程序总览里的统一归属（v0.90.0）：自有项目是独立归属状态，优先级最高。</summary>
public enum ProgramOwnership
{
    None,
    OwnProject,
    Keep,
    Cleanable,
    System,
}

/// <summary>
/// 程序总览（v0.90.0）的跨页归属统一纯函数：已安装程序 / 服务 / 启动项都用同一口径，
/// 复用 <see cref="FeedbackStore"/>（自有项目 / 保留 / 可清理）与系统路径判断。
/// 不读盘、不写盘、不执行任何动作；结果只用于展示与筛选，不构成处置依据。
/// </summary>
public static class ProgramInventory
{
    /// <summary>程序行的稳定键（与 <see cref="ProgramCatalogService"/> 的去重口径一致）。</summary>
    public static string KeyOf(InstalledProgram p)
    {
        if (p == null) return "";
        var exe = (p.ExecutablePath ?? "").Trim();
        if (exe.Length > 0) return "exe|" + exe.ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(p.InstallLocation))
            return "loc|" + p.InstallLocation.TrimEnd('\\').ToLowerInvariant() + "|" + (p.DisplayName ?? "").Trim().ToLowerInvariant();
        return "name|" + (p.DisplayName ?? "").Trim().ToLowerInvariant() + "|" + (p.Publisher ?? "").Trim().ToLowerInvariant();
    }

    /// <summary>可执行文件名（无扩展名），即 <see cref="FeedbackEntry.ProcessName"/> 的口径。</summary>
    public static string StemOf(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return "";
        try { return Path.GetFileNameWithoutExtension(exePath.Trim().Trim('"')) ?? ""; }
        catch { return ""; }
    }

    /// <summary>
    /// Windows 目录（%SystemRoot%）或商店应用目录下的程序视为系统程序（只读展示用，不构成处置依据）。
    /// </summary>
    public static bool IsSystemPath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var path = exePath.Trim().Trim('"').Replace('/', '\\');
        var winDir = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? "").TrimEnd('\\');
        if (winDir.Length > 0 && path.StartsWith(winDir + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        return path.Contains(@"\Program Files\WindowsApps\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 共享根目录（v0.90.0）：不能用来做「这个 exe 属于哪个程序」的目录前缀匹配，也不能拿它
    /// 判断程序是否在运行——System32 会匹配上百个系统进程（实测 LiveCaptions 开始菜单条目把
    /// 所有 svchost.exe 都认成自己的进程/把 166 个进程算成 Application Verifier 正在运行）。
    /// 判定：盘符根、Windows 及其直接子目录（System32/SysWOW64/WinSxS…）、Program Files 根、
    /// LocalAppData 根与 Programs 根、Program Files\WindowsApps 根。
    /// </summary>
    public static bool IsSharedDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return true;
        var d = dir.Trim().TrimEnd('\\').Replace('/', '\\');
        if (d.Length <= 3) return true;
        var win = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? "").TrimEnd('\\');
        if (win.Length > 0)
        {
            if (d.Equals(win, StringComparison.OrdinalIgnoreCase)) return true;
            if (d.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase))
            {
                var rest = d[(win.Length + 1)..];
                if (!rest.Contains('\\')) return true;
            }
        }
        var pf = (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) ?? "").TrimEnd('\\');
        var pf86 = (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) ?? "").TrimEnd('\\');
        if (pf.Length > 0 && d.Equals(pf, StringComparison.OrdinalIgnoreCase)) return true;
        if (pf86.Length > 0 && d.Equals(pf86, StringComparison.OrdinalIgnoreCase)) return true;
        if (pf.Length > 0 && d.Equals(Path.Combine(pf, "WindowsApps"), StringComparison.OrdinalIgnoreCase)) return true;
        var local = (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) ?? "").TrimEnd('\\');
        if (local.Length > 0 &&
            (d.Equals(local, StringComparison.OrdinalIgnoreCase) ||
             d.Equals(Path.Combine(local, "Programs"), StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    /// <summary>
    /// 匹配已安装程序正在运行的进程：先按 exe 路径精确匹配；无精确命中时再按安装目录前缀（带分隔符边界）。
    /// 不按进程名猜。
    /// </summary>
    public static List<ProcessInfo> MatchRunning(IEnumerable<ProcessInfo>? procs, string? exePath, string? installLocation)
    {
        var list = new List<ProcessInfo>();
        if (procs == null) return list;
        var exe = (exePath ?? "").Trim();
        if (exe.Length > 0)
        {
            foreach (var p in procs)
            {
                if (p != null && p.ExecutablePath.Length > 0 &&
                    string.Equals(p.ExecutablePath, exe, StringComparison.OrdinalIgnoreCase))
                    list.Add(p);
            }
            if (list.Count > 0) return list;
        }
        var dir = (installLocation ?? "").Trim().TrimEnd('\\');
        if (dir.Length == 0) return list;
        if (IsSharedDirectory(dir)) return list;   // v0.90.0：共享目录不猜进程（System32 会误配上百个系统进程）
        foreach (var p in procs)
        {
            if (p == null || p.ExecutablePath.Length == 0) continue;
            var path = p.ExecutablePath;
            if (path.Length > dir.Length &&
                path.StartsWith(dir, StringComparison.OrdinalIgnoreCase) &&
                path[dir.Length] == '\\')
                list.Add(p);
        }
        return list;
    }

    /// <summary>
    /// 统一归属：自有项目（独立归属状态）优先，其次保留 / 可清理（反馈库），最后是系统路径 / 未分类。
    /// </summary>
    public static ProgramOwnership ResolveOwnership(string name, string exePath, FeedbackStore? feedback, string? publisher = "")
    {
        if (feedback != null)
        {
            if (feedback.FindOwnProject(name, exePath) != null) return ProgramOwnership.OwnProject;
            var fb = feedback.Find(name, exePath, publisher ?? "");
            if (fb != null && fb.MarkKeep) return ProgramOwnership.Keep;
            if (fb != null && fb.MarkCleanable) return ProgramOwnership.Cleanable;
        }
        if (IsSystemPath(exePath)) return ProgramOwnership.System;
        return ProgramOwnership.None;
    }

    /// <summary>归属的本地化资源键（en/zh 键集必须一致，LocalizationParityTests 守着）。</summary>
    public static string OwnershipTextKey(ProgramOwnership o) => o switch
    {
        ProgramOwnership.OwnProject => "Programs_Own_OwnProject",
        ProgramOwnership.Keep => "Programs_Own_Keep",
        ProgramOwnership.Cleanable => "Programs_Own_Cleanable",
        ProgramOwnership.System => "Programs_Own_System",
        _ => "Programs_Own_None",
    };

    /// <summary>有可执行路径才可登记自有项目（空路径无法按 exe 覆盖）。</summary>
    public static bool CanMarkOwn(string? exePath) => !string.IsNullOrWhiteSpace(exePath);
}
