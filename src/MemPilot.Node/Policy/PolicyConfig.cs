using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;

namespace MemPilot.Node.Policy;

/// <summary>
/// <c>$DATA/policy.json</c> 的读写与校验。坏文件/缺字段回退默认值，绝不抛异常；
/// 范围钳制在 <see cref="Normalize"/> 里集中完成，便于单测。
/// </summary>
internal static class PolicyConfigFile
{
    public const string FileName = "policy.json";
    public const int MaxMinAvailableMb = 1048576;
    public const int MaxHysteresisMb = 1048576;
    public const int MaxFrozenMinutes = 1440;
    public const int MaxFreezePerTick = 32;

    public static string PathFor(string dataDir) => Path.Combine(dataDir, FileName);

    public static PolicyConfig Defaults() => new();

    /// <summary>解析并规范化一段 policy.json；空/坏 JSON 返回默认配置。</summary>
    public static PolicyConfig Parse(string? json)
    {
        var config = NodeJson.TryDeserialize<PolicyConfig>(json) ?? new PolicyConfig();
        Normalize(config);
        return config;
    }

    public static PolicyConfig Load(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : Defaults();
        }
        catch { return Defaults(); }
    }

    public static void Normalize(PolicyConfig c)
    {
        c.SchemaVersion = 1;
        c.MinAvailableMb = Math.Clamp(c.MinAvailableMb, 1, MaxMinAvailableMb);
        c.HysteresisMb = Math.Clamp(c.HysteresisMb, 0, MaxHysteresisMb);
        c.MaxFrozenMinutes = Math.Clamp(c.MaxFrozenMinutes, 1, MaxFrozenMinutes);
        c.MaxFreezePerTick = Math.Clamp(c.MaxFreezePerTick, 0, MaxFreezePerTick);

        var groups = new Dictionary<string, PolicyGroup>(StringComparer.OrdinalIgnoreCase);
        if (c.Groups != null)
        {
            foreach (var (rawName, g) in c.Groups)
            {
                var name = (rawName ?? "").Trim().ToLowerInvariant();
                if (g == null || !SystemdRunArgs.IsValidGroupName(name)) continue;
                g.Name = name;
                g.Priority = SystemdRunArgs.ClampPriority(g.Priority);
                if (g.MemoryMaxMb is int mm) g.MemoryMaxMb = Math.Clamp(mm, 1, SystemdRunArgs.MaxMemoryMb);
                if (g.MemoryHighMb is int mh) g.MemoryHighMb = Math.Clamp(mh, 1, SystemdRunArgs.MaxMemoryMb);
                if (g.SwapMaxMb is int sm) g.SwapMaxMb = Math.Clamp(sm, 0, SystemdRunArgs.MaxMemoryMb);
                groups[name] = g;
            }
        }
        c.Groups = groups;
    }
}
