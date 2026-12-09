using System.IO;
using MemPilot.Helpers;
using Microsoft.Win32;

namespace MemPilot.Services;

/// <summary>启动项来源（v0.51.0）。用户看到的"开机启动了什么"必须能追到出处。</summary>
public enum StartupSource
{
    RunKey,
    RunOnceKey,
    StartupFolder,
    ScheduledTask,
    Service,
    UwpStartupTask,
}

/// <summary>
/// 一个启动项（v0.51.0）。此前 StartupItem 只有 Name/Path/Source，
/// 无法表达"它现在是启用还是禁用、能不能安全地可逆禁用"。
/// </summary>
public class StartupEntry
{
    /// <summary>稳定 id：source|hive|key|value 的归一化组合，用于恢复账本配对。</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>原始命令行或文件路径（可能是 "C:\x\a.exe" /F 这种带参数形式）。</summary>
    public string Command { get; set; } = "";
    /// <summary>从命令行里解析出的可执行文件路径（解析不出为空）。</summary>
    public string ExecutablePath { get; set; } = "";
    public StartupSource Source { get; set; }
    /// <summary>给用户看的来源标签，如 "HKCU Run"。</summary>
    public string SourceLabel { get; set; } = "";
    /// <summary>HKCU / HKLM / ""（文件夹/任务/服务时为空）。</summary>
    public string Hive { get; set; } = "";
    public string KeyPath { get; set; } = "";
    public string ValueName { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTime? DisabledAtUtc { get; set; }
    /// <summary>
    /// 是否支持可逆禁用。只有 Run 类注册表项为 true；
    /// 服务永远 false（沿用"服务不处置"的纪律），启动文件夹通过重命名另行实现。
    /// </summary>
    public bool CanDisable { get; set; }
    /// <summary>已在运行的进程 PID（按可执行路径关联，可能为空）。</summary>
    public int? RunningPid { get; set; }
}

/// <summary>
/// `StartupApproved` 的值语义（v0.51.0，据实际格式核实）：
/// 12 字节 REG_BINARY。首字节低位表示状态（0x02/0x06=启用，0x03/0x01=禁用），
/// 第 4–11 字节是禁用时的 FILETIME（启用时全零）。
///
/// 判定以 FILETIME 是否为零为准，而不是只认某个魔法首字节：
/// 不同 Windows 版本写过 0x01/0x02/0x03/0x06 几种值。
/// </summary>
public static class StartupApproval
{
    public const int ValueLength = 12;

    public static (bool Enabled, DateTime? DisabledAtUtc) Parse(byte[]? data)
    {
        if (data == null || data.Length < ValueLength) return (true, null);
        long fileTime = BitConverter.ToInt64(data, 4);
        if (fileTime == 0) return (true, null);
        try { return (false, DateTime.FromFileTimeUtc(fileTime)); }
        catch { return (false, null); }
    }

    /// <summary>任务管理器禁用时写的值形态（0x03 + FILETIME）。</summary>
    public static byte[] DisabledValue(DateTime utcNow)
    {
        var b = new byte[ValueLength];
        b[0] = 0x03;
        BitConverter.GetBytes(utcNow.ToFileTimeUtc()).CopyTo(b, 4);
        return b;
    }

    /// <summary>启用时的规范值（0x02 + 全零）。</summary>
    public static byte[] EnabledValue()
    {
        var b = new byte[ValueLength];
        b[0] = 0x02;
        return b;
    }
}

/// <summary>一次"可逆禁用"的原始现场，恢复时原样写回（v0.51.0）。</summary>
public class StartupActionRecord
{
    public string Id { get; set; } = "";
    public string EntryName { get; set; } = "";
    public string SourceLabel { get; set; } = "";
    public string Hive { get; set; } = "";
    public string KeyPath { get; set; } = "";
    public string ValueName { get; set; } = "";
    /// <summary>禁用前的原始字节（hex）。null = 当时没有 StartupApproved 值。</summary>
    public string? OriginalHex { get; set; }
    public DateTime ActedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// 启动项可逆禁用/恢复 + 账本（v0.51.0）。
///
/// ## 为什么必须可逆
/// 单一的"禁用"按钮不可接受：判断错一个启动项就是把用户的软件悄悄弄坏。
/// 禁用前先把原始 StartupApproved 值存进账本，恢复时原样写回。
///
/// ## 为什么不删 Run 值
/// 任务管理器的"禁用"也只是写 StartupApproved 标志，并不删 Run 值。
/// 删值是不可逆的，而且安装器更新会写回。
///
/// ## 纪律
/// - 服务永不在此处理（CanDisable=false，且这里再拒一次）。
/// - 默认只建议：禁用必须由用户确认后调用。
/// - 账本是恢复的唯一兜底，写失败则不执行禁用（宁可不做，不可不可逆）。
/// </summary>
public class StartupActionLedger
{
    private readonly string _path;

    public StartupActionLedger(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        _path = Path.Combine(dataDir, "startup-actions.json");
    }

    public List<StartupActionRecord> List() => JsonFileStore.Load<List<StartupActionRecord>>(_path) ?? new();

    /// <summary>
    /// 可逆禁用：备份原值 → 写 0x03+FILETIME → 记账。
    /// 任一步失败都返回 false 且不改动系统。
    /// </summary>
    public bool Disable(StartupEntry entry, DateTime utcNow)
    {
        if (!entry.CanDisable || entry.Source is StartupSource.Service or StartupSource.ScheduledTask)
            return false;

        try
        {
            using var hive = OpenHive(entry.Hive);
            if (hive == null) return false;

            var approvalPath = StartupService.ApprovalPathFor(entry);
            if (approvalPath == null) return false;

            byte[]? original = null;
            using (var approval = hive.OpenSubKey(approvalPath, writable: true)
                                  ?? hive.CreateSubKey(approvalPath))
            {
                if (approval == null) return false;
                original = approval.GetValue(entry.ValueName) as byte[];
            }

            // 先记账，再改系统：账本写不成功就不动手。
            var records = List();
            records.RemoveAll(r => r.Id == entry.Id);
            records.Add(new StartupActionRecord
            {
                Id = entry.Id,
                EntryName = entry.Name,
                SourceLabel = entry.SourceLabel,
                Hive = entry.Hive,
                KeyPath = approvalPath,
                ValueName = entry.ValueName,
                OriginalHex = original == null ? null : Convert.ToHexString(original),
                ActedAtUtc = utcNow,
            });
            if (!JsonFileStore.Save(_path, records)) return false;

            using var write = hive.OpenSubKey(approvalPath, writable: true);
            if (write == null) return false;
            write.SetValue(entry.ValueName, StartupApproval.DisabledValue(utcNow), RegistryValueKind.Binary);
            return true;
        }
        catch { return false; }
    }

    /// <summary>按账本恢复：有原值写原值，没有则删除 StartupApproved 值。</summary>
    public bool Restore(string id)
    {
        var records = List();
        var rec = records.FirstOrDefault(r => r.Id == id);
        if (rec == null) return false;

        try
        {
            using var hive = OpenHive(rec.Hive);
            if (hive == null) return false;
            using var approval = hive.OpenSubKey(rec.KeyPath, writable: true);
            if (approval == null) return false;

            if (rec.OriginalHex != null)
                approval.SetValue(rec.ValueName, Convert.FromHexString(rec.OriginalHex), RegistryValueKind.Binary);
            else
                approval.DeleteValue(rec.ValueName, throwOnMissingValue: false);

            records.Remove(rec);
            JsonFileStore.Save(_path, records);
            return true;
        }
        catch { return false; }
    }

    private static RegistryKey? OpenHive(string hive) => hive switch
    {
        "HKCU" => Registry.CurrentUser,
        "HKLM" => Registry.LocalMachine,
        _ => null,
    };
}
