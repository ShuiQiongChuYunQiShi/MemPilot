namespace MemPilot.Services;

/// <summary>
/// <see cref="MemoryArea"/> 与命令行开关之间的**唯一**映射。
///
/// 为什么需要它（v0.33.0）：提权重启时 <c>MainWindow.SettingsPage</c> 用
/// <c>areas.Select(a => "/" + a)</c> 拼参数，而 <c>App.RunConsoleMode</c> 用一张手写
/// switch 解析——两张表各自维护，只要 enum 新增一项就必然漂移：用户勾选的新区域在
/// 提权后**静默消失**（不报错、不提示，只是没清）。<c>CombinedMemory</c> 就漏了整整
/// 十几个版本。
///
/// 现在只保留这一张表，并由 <c>MemoryAreaCliTests</c> 断言「每个 enum 值都能往返」，
/// 新增枚举项却忘了映射会直接测试失败，而不是让用户在提权后吃哑巴亏。
/// </summary>
public static class MemoryAreaCli
{
    /// <summary>按 enum 声明顺序排列；供 UI 与测试枚举。</summary>
    public static readonly IReadOnlyList<MemoryArea> All = new[]
    {
        MemoryArea.ModifiedFileCache,
        MemoryArea.ModifiedPageList,
        MemoryArea.RegistryCache,
        MemoryArea.StandbyList,
        MemoryArea.StandbyListLowPriority,
        MemoryArea.SystemFileCache,
        MemoryArea.CombinedMemory,
        MemoryArea.WorkingSet,
    };

    private static readonly Dictionary<MemoryArea, string> ToSwitchMap = new()
    {
        [MemoryArea.ModifiedFileCache] = "/modifiedfilecache",
        [MemoryArea.ModifiedPageList] = "/modifiedpagelist",
        [MemoryArea.RegistryCache] = "/registrycache",
        [MemoryArea.StandbyList] = "/standbylist",
        [MemoryArea.StandbyListLowPriority] = "/standbylistlowpriority",
        [MemoryArea.SystemFileCache] = "/systemfilecache",
        [MemoryArea.CombinedMemory] = "/combinedmemory",
        [MemoryArea.WorkingSet] = "/workingset",
    };

    private static readonly Dictionary<string, MemoryArea> FromSwitchMap = ToSwitchMap
        .ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>枚举 → 命令行开关（小写、带前导斜杠）。未映射即抛，绝不让它静默漏项。</summary>
    public static string ToSwitch(MemoryArea area) =>
        ToSwitchMap.TryGetValue(area, out var s)
            ? s
            : throw new ArgumentOutOfRangeException(nameof(area), area,
                "该 MemoryArea 没有命令行映射——请同时更新 MemoryAreaCli");

    /// <summary>命令行开关 → 枚举。大小写不敏感；非内存区域开关返回 false（交给调用方处理）。</summary>
    public static bool TryParse(string arg, out MemoryArea area) =>
        FromSwitchMap.TryGetValue(arg, out area);
}
