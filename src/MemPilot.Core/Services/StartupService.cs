using Microsoft.Win32;
using System.IO;
using MemPilot.Models;

namespace MemPilot.Services;

public class StartupItem
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Source { get; set; } = ""; // registry/folder
}

public class StartupService
{
    public List<StartupItem> Enumerate()
    {
        var list = new List<StartupItem>();
        // Registry Run keys
        var keys = new (RegistryKey root, string path, string source)[]
        {
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU Run"),
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "HKCU RunOnce"),
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKLM Run"),
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "HKLM RunOnce"),
            (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "HKLM WOW64 Run"),
        };
        foreach (var (root, path, source) in keys)
        {
            try
            {
                using var key = root.OpenSubKey(path);
                if (key == null) continue;
                foreach (var name in key.GetValueNames())
                {
                    var val = key.GetValue(name)?.ToString() ?? "";
                    list.Add(new StartupItem { Name = name, Path = val, Source = source });
                }
            }
            catch { }
        }
        // Startup folders
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
        };
        foreach (var folder in folders)
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.GetFiles(folder))
                {
                    list.Add(new StartupItem { Name = Path.GetFileNameWithoutExtension(file), Path = file, Source = "Startup Folder" });
                }
            }
            catch { }
        }
        return list;
    }

    // ================= v0.51.0：全景枚举 =================

    private static readonly (RegistryKey Root, string Hive, string KeyPath, bool IsRunOnce, string Label)[] RunLocations =
    {
        (Registry.CurrentUser, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", false, "HKCU Run"),
        (Registry.CurrentUser, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\RunOnce", true, "HKCU RunOnce"),
        (Registry.LocalMachine, "HKLM", @"Software\Microsoft\Windows\CurrentVersion\Run", false, "HKLM Run"),
        (Registry.LocalMachine, "HKLM", @"Software\Microsoft\Windows\CurrentVersion\RunOnce", true, "HKLM RunOnce"),
        (Registry.LocalMachine, "HKLM", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", false, "HKLM WOW64 Run"),
        (Registry.LocalMachine, "HKLM", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce", true, "HKLM WOW64 RunOnce"),
    };

    /// <summary>
    /// 该启动项对应的 StartupApproved 键（与 Run 键同 hive）。null = 该来源不可逆禁用。
    /// StartupApproved 正是任务管理器「禁用」开关写的那个键：禁用不删 Run 值。
    /// </summary>
    public static string? ApprovalPathFor(StartupEntry e)
    {
        const string basePath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        if (e.Source == StartupSource.RunKey)
            return basePath + (e.Hive == "HKLM"
                && e.KeyPath.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase) ? "Run32" : "Run");
        if (e.Source == StartupSource.StartupFolder)
            return basePath + "StartupFolder";
        return null;
    }

    /// <summary>从命令行解析可执行文件路径（引号优先，其次取到 .exe，最后取第一个空格前）。</summary>
    public static string ParseExecutable(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "";
        var c = command.Trim();
        if (c[0] == '"')
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : "";
        }
        int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe >= 0) return c[..(exe + 4)].Trim();
        int sp = c.IndexOf(' ');
        return sp > 0 ? c[..sp] : c;
    }

    /// <summary>
    /// 全部启动项（v0.51.0）：Run/RunOnce（含 WOW64）、启动文件夹、计划任务、自动启动服务。
    /// 计划任务与服务只读；可逆禁用只对 Run 类与启动文件夹开放（见 StartupActionLedger）。
    /// </summary>
    public List<StartupEntry> EnumerateDetailed(
        IReadOnlyList<ProcessInfo>? runningProcs = null,
        IReadOnlyList<ScheduledTaskInfo>? tasks = null,
        IReadOnlyList<ServiceInfo>? services = null)
    {
        var list = new List<StartupEntry>();

        foreach (var (root, hive, keyPath, isRunOnce, label) in RunLocations)
        {
            try
            {
                using var key = root.OpenSubKey(keyPath);
                if (key == null) continue;
                foreach (var valueName in key.GetValueNames())
                {
                    var command = key.GetValue(valueName)?.ToString() ?? "";
                    if (command.Length == 0) continue;
                    var entry = new StartupEntry
                    {
                        Name = valueName,
                        Command = command,
                        ExecutablePath = ParseExecutable(command),
                        Source = isRunOnce ? StartupSource.RunOnceKey : StartupSource.RunKey,
                        SourceLabel = label,
                        Hive = hive,
                        KeyPath = keyPath,
                        ValueName = valueName,
                    };
                    entry.Id = MakeId(entry);
                    ReadApproval(entry, root);
                    // RunOnce 是一次性的：禁用语义不明确，不提供。
                    entry.CanDisable = entry.Source == StartupSource.RunKey;
                    entry.RunningPid = MatchRunning(entry, runningProcs);
                    list.Add(entry);
                }
            }
            catch { }
        }

        foreach (var (folder, hive, label) in new[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.Startup), "HKCU", "Startup Folder"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "HKLM", "Common Startup Folder"),
        })
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                foreach (var file in Directory.GetFiles(folder))
                {
                    // v0.90.0：startup 文件夹里的 desktop.ini 是系统隐藏配置文件，不是启动项
                    // （旧实现在启动项列表里出现两条名为 desktop 的条目）。
                    if (Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        var attr = File.GetAttributes(file);
                        if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    }
                    catch { continue; }
                    var target = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                        ? ResolveShortcut(file) : null;
                    var entry = new StartupEntry
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        Command = target ?? file,
                        ExecutablePath = target ?? file,
                        Source = StartupSource.StartupFolder,
                        SourceLabel = label,
                        Hive = hive,
                        KeyPath = folder,
                        ValueName = Path.GetFileName(file),
                    };
                    entry.Id = MakeId(entry);
                    using var root = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                    ReadApproval(entry, root);
                    entry.CanDisable = true;
                    entry.RunningPid = MatchRunning(entry, runningProcs);
                    list.Add(entry);
                }
            }
            catch { }
        }

        foreach (var t in tasks ?? Array.Empty<ScheduledTaskInfo>())
        {
            // v0.90.0：OS 内置计划任务（\Microsoft\Windows\...，实测约 400+ 条）不作为「开机自启项」展示，
            // 否则用户软件的自启项会被系统维护任务淹没；第三方计划任务照常列出（只读）。
            if (IsBuiltinWindowsTask(t)) continue;
            list.Add(new StartupEntry
            {
                Id = $"task|{t.Name}".ToLowerInvariant(),
                Name = t.Name,
                Command = t.Path,
                ExecutablePath = ParseExecutable(t.Path),
                Source = StartupSource.ScheduledTask,
                SourceLabel = "Scheduled Task",
                Enabled = !t.Status.Contains("禁用", StringComparison.OrdinalIgnoreCase)
                          && !t.Status.Contains("disabled", StringComparison.OrdinalIgnoreCase),
                CanDisable = false,
            });
        }

        foreach (var s in services ?? Array.Empty<ServiceInfo>())
        {
            // 只列自动启动的服务；只读，永不在此禁用（服务不处置）。
            if (s.StartType != 2) continue;
            list.Add(new StartupEntry
            {
                Id = $"svc|{s.Name}".ToLowerInvariant(),
                Name = s.Name,
                Command = s.BinaryPath,
                ExecutablePath = ParseExecutable(s.BinaryPath),
                Source = StartupSource.Service,
                SourceLabel = "Service (auto)",
                RunningPid = s.Pid > 0 ? s.Pid : null,
                CanDisable = false,
            });
        }

        return list;
    }

    private static string MakeId(StartupEntry e) =>
        $"{e.Source}|{e.Hive}|{e.KeyPath}|{e.ValueName}".ToLowerInvariant();

    /// <summary>OS 内置计划任务（\Microsoft\Windows\...）：不列入启动项全景（v0.90.0）。</summary>
    public static bool IsBuiltinWindowsTask(ScheduledTaskInfo t)
        => t.Name.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase);

    private static void ReadApproval(StartupEntry e, RegistryKey root)
    {
        var path = ApprovalPathFor(e);
        if (path == null) return;
        try
        {
            using var key = root.OpenSubKey(path);
            var (enabled, at) = StartupApproval.Parse(key?.GetValue(e.ValueName) as byte[]);
            e.Enabled = enabled;
            e.DisabledAtUtc = at;
        }
        catch { }
    }

    private static int? MatchRunning(StartupEntry e, IReadOnlyList<ProcessInfo>? procs)
    {
        if (procs == null || e.ExecutablePath.Length == 0) return null;
        foreach (var p in procs)
            if (p.ExecutablePath.Length > 0
                && string.Equals(p.ExecutablePath, e.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                return p.Pid;
        var stem = Path.GetFileNameWithoutExtension(e.ExecutablePath);
        foreach (var p in procs)
            if (string.Equals(p.Name, stem, StringComparison.OrdinalIgnoreCase))
                return p.Pid;
        return null;
    }

    /// <summary>解析 .lnk 目标；COM 不可用或失败时返回 null（调用方回退到快捷方式本身）。</summary>
    private static string? ResolveShortcut(string lnk)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return null;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnk);
            string target = sc.TargetPath;
            return string.IsNullOrEmpty(target) ? null : target;
        }
        catch { return null; }
    }

    public static bool IsStartupPath(string exePath, List<StartupItem> items)
    {
        if (string.IsNullOrEmpty(exePath)) return false;
        var name = Path.GetFileName(exePath).ToLowerInvariant();
        foreach (var it in items)
        {
            var p = it.Path.ToLowerInvariant();
            if (p.Contains(exePath.ToLowerInvariant()) || p.Contains(name)) return true;
        }
        return false;
    }

    // ---- this tool's own auto-start ----

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "MemPilot";

    public static bool IsAutoStart()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) != null;
        }
        catch { return false; }
    }

    public static void SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, true)
                ?? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key == null) return;
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                key.SetValue(RunValueName, $"\"{exe}\"");
            }
            else if (key.GetValue(RunValueName) != null)
            {
                key.DeleteValue(RunValueName, false);
            }
        }
        catch { }
    }
}
