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
        // v0.68.0：容忍 Unspecified（JSON 往返后 Kind 丢失）。按 UTC 解释 ticks——
        // 否则 ToFileTimeUtc 会把它当本地时间，恢复时认不出"这是本工具写的值"而误报冲突。
        var utc = utcNow.Kind == DateTimeKind.Utc
            ? utcNow
            : DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        BitConverter.GetBytes(utc.ToFileTimeUtc()).CopyTo(b, 4);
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

/// <summary>启动项动作的结果（v0.68.0）：UI 按它分别报告成功/失败/冲突/待同步。</summary>
public enum StartupActionOutcome
{
    Disabled,
    AlreadyDisabled,
    RestoreSucceeded,
    /// <summary>系统已恢复、账本未清（"系统已恢复，记录待同步"）。</summary>
    RestorePendingSync,
    /// <summary>StartupApproved 值被外部修改：拒绝覆盖，保留记录等人工核对。</summary>
    Conflict,
    /// <summary>服务/计划任务/不可禁用来源。</summary>
    Rejected,
    /// <summary>账本或系统写入失败（账本记录保留，供对账）。</summary>
    Failed,
}

/// <summary>StartupApproved 值的读写抽象（v0.68.0，测试注入内存替身，不碰真实注册表）。</summary>
internal interface IStartupApprovalStore
{
    byte[]? Read(string hive, string keyPath, string valueName);
    bool Write(string hive, string keyPath, string valueName, byte[] value);
    bool Delete(string hive, string keyPath, string valueName);
}

internal sealed class RegistryApprovalStore : IStartupApprovalStore
{
    public byte[]? Read(string hive, string keyPath, string valueName)
    {
        try
        {
            using var root = OpenHive(hive);
            using var key = root?.OpenSubKey(keyPath);
            return key?.GetValue(valueName) as byte[];
        }
        catch { return null; }
    }

    public bool Write(string hive, string keyPath, string valueName, byte[] value)
    {
        try
        {
            using var root = OpenHive(hive);
            if (root == null) return false;
            using var key = root.OpenSubKey(keyPath, writable: true) ?? root.CreateSubKey(keyPath);
            if (key == null) return false;
            key.SetValue(valueName, value, RegistryValueKind.Binary);
            return true;
        }
        catch { return false; }
    }

    public bool Delete(string hive, string keyPath, string valueName)
    {
        try
        {
            using var root = OpenHive(hive);
            using var key = root?.OpenSubKey(keyPath, writable: true);
            if (key == null) return true;   // 键不存在 = 目标状态已满足
            key.DeleteValue(valueName, throwOnMissingValue: false);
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
/// ## 纪律（v0.68.0 加固）
/// - 服务永不在此处理（CanDisable=false，且这里再拒一次）。
/// - 默认只建议：禁用必须由用户确认后调用。
/// - 账本是恢复的唯一兜底，写失败则不执行禁用（宁可不做，不可不可逆）。
/// - **首次原值只记一次**：重复禁用不覆盖第一份快照（旧实现 RemoveAll 后把"禁用值"当原值）。
/// - **恢复前回读**：外部已修改 → Conflict，不覆盖；清账失败 → RestorePendingSync。
/// </summary>
public class StartupActionLedger
{
    private readonly string _path;
    private readonly IStartupApprovalStore _store;
    private readonly Func<string, List<StartupActionRecord>, bool> _save;

    public StartupActionLedger(string dataDir)
        : this(dataDir, new RegistryApprovalStore(),
            (path, records) => JsonFileStore.Save(path, records))
    {
    }

    internal StartupActionLedger(string dataDir, IStartupApprovalStore store,
        Func<string, List<StartupActionRecord>, bool>? save = null)
    {
        Directory.CreateDirectory(dataDir);
        _path = Path.Combine(dataDir, "startup-actions.json");
        _store = store;
        _save = save ?? ((path, records) => JsonFileStore.Save(path, records));
    }

    public List<StartupActionRecord> List() => JsonFileStore.Load<List<StartupActionRecord>>(_path) ?? new();

    /// <summary>
    /// 可逆禁用：备份原值 → 记账 → 写 0x03+FILETIME。
    /// v0.68.0：同一 Id 重入时**直接返回 AlreadyDisabled**，绝不覆盖第一份原值
    /// （旧实现 RemoveAll 后把当前值——已经是禁用值——当成"原值"存进账本）。
    /// </summary>
    public StartupActionOutcome Disable(StartupEntry entry, DateTime utcNow)
    {
        if (!entry.CanDisable || entry.Source is StartupSource.Service or StartupSource.ScheduledTask)
            return StartupActionOutcome.Rejected;

        var approvalPath = StartupService.ApprovalPathFor(entry);
        if (approvalPath == null) return StartupActionOutcome.Rejected;

        var records = List();
        if (records.Any(r => r.Id == entry.Id)) return StartupActionOutcome.AlreadyDisabled;

        // 先记账，再改系统：账本写不成功就不动手。
        var original = _store.Read(entry.Hive, approvalPath, entry.ValueName);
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
        if (!_save(_path, records)) return StartupActionOutcome.Failed;

        if (!_store.Write(entry.Hive, approvalPath, entry.ValueName,
                StartupApproval.DisabledValue(utcNow)))
        {
            // 系统写失败：账本记录保留（恢复时回读会发现值仍是原值 → 只清账），不报成功。
            return StartupActionOutcome.Failed;
        }
        return StartupActionOutcome.Disabled;
    }

    /// <summary>
    /// 按账本恢复（v0.68.0）：先回读当前值——本工具写的值才回写原值，外部修改返回 Conflict
    /// 不覆盖；写后回读校验；清账失败返回 RestorePendingSync（"系统已恢复，记录待同步"）。
    /// </summary>
    public StartupActionOutcome Restore(string id)
    {
        var records = List();
        var rec = records.FirstOrDefault(r => r.Id == id);
        if (rec == null) return StartupActionOutcome.Rejected;

        var original = rec.OriginalHex == null ? null : Convert.FromHexString(rec.OriginalHex);
        var current = _store.Read(rec.Hive, rec.KeyPath, rec.ValueName);

        bool CurrentIs(byte[]? expected) =>
            current == null && expected == null
            || (current != null && expected != null && current.SequenceEqual(expected));

        if (!CurrentIs(original))
        {
            // 只有"本工具写入的禁用值"才允许改写；其他值 = 外部已修改，交给用户核对。
            var disabled = StartupApproval.DisabledValue(rec.ActedAtUtc);
            if (!CurrentIs(disabled)) return StartupActionOutcome.Conflict;

            bool ok = original == null
                ? _store.Delete(rec.Hive, rec.KeyPath, rec.ValueName)
                : _store.Write(rec.Hive, rec.KeyPath, rec.ValueName, original);
            if (!ok) return StartupActionOutcome.Failed;

            // 写后**重新读取**再比较（写前的快照不能用来验证自己的写入）。
            current = _store.Read(rec.Hive, rec.KeyPath, rec.ValueName);
            if (!CurrentIs(original)) return StartupActionOutcome.Failed;
        }

        records.Remove(rec);
        if (!_save(_path, records)) return StartupActionOutcome.RestorePendingSync;
        return StartupActionOutcome.RestoreSucceeded;
    }
}

/// <summary>启动项影响的分类（v0.90.0，启动项增强）。</summary>
public enum StartupImpactLevel
{
    /// <summary>Run 键 / 启动文件夹：可逆禁用（写 StartupApproved + 账本，可逐条恢复）。</summary>
    Reversible,
    /// <summary>RunOnce：一次性条目，不提供禁用（只读）。</summary>
    RunOnce,
    /// <summary>计划任务：只读（本工具不禁用计划任务）。</summary>
    ReadOnlyTask,
    /// <summary>自动启动服务：只读（服务永不在此禁用）。</summary>
    ReadOnlyService,
}

/// <summary>
/// 启动项「影响」纯函数（v0.90.0）：只读分类，不写注册表/账本。
/// 语义沿用 v0.51.0/v0.68.0 的纪律：服务与计划任务只读；Run/启动文件夹可逆；RunOnce 一次性。
/// </summary>
public static class StartupImpact
{
    public static StartupImpactLevel LevelOf(StartupEntry? e)
    {
        if (e == null) return StartupImpactLevel.Reversible;
        if (e.Source == StartupSource.Service) return StartupImpactLevel.ReadOnlyService;
        if (e.Source == StartupSource.ScheduledTask) return StartupImpactLevel.ReadOnlyTask;
        if (e.Source == StartupSource.RunOnceKey) return StartupImpactLevel.RunOnce;
        return e.CanDisable ? StartupImpactLevel.Reversible : StartupImpactLevel.RunOnce;
    }

    /// <summary>只读类别（不可由本工具禁用/恢复）。</summary>
    public static bool IsReadOnly(StartupEntry? e)
        => LevelOf(e) is StartupImpactLevel.ReadOnlyTask or StartupImpactLevel.ReadOnlyService or StartupImpactLevel.RunOnce;

    /// <summary>系统项（自动服务 / 计划任务 / 可执行路径位于 Windows 目录）。</summary>
    public static bool IsSystemEntry(StartupEntry? e)
        => e != null && (e.Source is StartupSource.Service or StartupSource.ScheduledTask
                         || ProgramInventory.IsSystemPath(e.ExecutablePath));

    /// <summary>影响的本地化资源键。</summary>
    public static string LevelTextKey(StartupImpactLevel level) => level switch
    {
        StartupImpactLevel.RunOnce => "Startup_Impact_RunOnce",
        StartupImpactLevel.ReadOnlyTask => "Startup_Impact_ReadOnlyTask",
        StartupImpactLevel.ReadOnlyService => "Startup_Impact_ReadOnlyService",
        _ => "Startup_Impact_Reversible",
    };
}
