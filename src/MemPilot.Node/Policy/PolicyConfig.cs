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

    /// <summary>
    /// v0.106.0（D32）：autoFreeze 开启但没有任何可冻结候选（例如只配置了一个组——它同时是最高优先级组，
    /// 而最高优先级组永不自动冻结）时返回明确告警；doctor/daemon 据此提示，避免"开了 autoFreeze 但永不生效"。
    /// </summary>
    public static string[] AutoFreezeWarnings(PolicyConfig config)
    {
        if (config == null || !config.AutoFreeze) return Array.Empty<string>();
        var maxPriority = config.Groups.Count > 0
            ? config.Groups.Values.Max(g => g.Priority)
            : SystemdRunArgs.DefaultPriority;
        bool anyEligible = config.Groups.Values.Any(g => g.Freezable && g.Priority < maxPriority);
        if (anyEligible) return Array.Empty<string>();
        return new[]
        {
            "autoFreeze is enabled but no freezable group has priority below the highest priority group; no group can be frozen (single-group configs cannot auto-freeze the highest group)"
        };
    }

    /// <summary>v0.95.0：严格解析——坏 JSON/空串返回 Ok=false（现有 <see cref="Parse"/> 仍回退默认值）。</summary>
    public static (PolicyConfig Config, bool Ok) ParseChecked(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (Defaults(), false);
        var raw = NodeJson.TryDeserialize<PolicyConfig>(json);
        if (raw == null) return (Defaults(), false);
        Normalize(raw);
        return (raw, true);
    }

    /// <summary>v0.95.0：返回 (配置, 来源) —— default（文件不存在）、file、invalid（坏 JSON）。</summary>
    public static (PolicyConfig Config, string Source) LoadWithStatus(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            if (!File.Exists(path)) return (Defaults(), "default");
            var (config, ok) = ParseChecked(File.ReadAllText(path));
            return (config, ok ? "file" : "invalid");
        }
        catch { return (Defaults(), "invalid"); }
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
                // v0.96.0：组默认 CPU/pids 限额（与 memory 组默认同一优先级：CLI > 组 > 默认）。
                if (g.CpuQuotaPercent is int cq)
                    g.CpuQuotaPercent = Math.Clamp(cq, SystemdRunArgs.MinCpuQuotaPercent, SystemdRunArgs.MaxCpuQuotaPercent);
                if (g.PidsMax is int pm)
                    g.PidsMax = Math.Clamp(pm, SystemdRunArgs.MinPidsMax, SystemdRunArgs.MaxPidsMax);
                // v0.98.0：组默认深层隔离/GPU 限额；非法列表忽略为 null，不阻断整份策略。
                if (g.MemoryMinMb is int mmMin)
                    g.MemoryMinMb = Math.Clamp(mmMin, 1, SystemdRunArgs.MaxMemoryMb);
                if (!ResourceLimits.TryNormalizeCpus(g.Cpus, out var cpusNorm)) g.Cpus = null;
                else g.Cpus = cpusNorm;
                if (g.IoWeight is int iow)
                    g.IoWeight = Math.Clamp(iow, ResourceLimits.MinIoWeight, ResourceLimits.MaxIoWeight);
                if (!ResourceLimits.TryNormalizeGpuDevices(g.GpuDevices, out var gpuNorm)) g.GpuDevices = null;
                else g.GpuDevices = gpuNorm;
                if (g.GpuMemoryMb is int gpuMem)
                    g.GpuMemoryMb = Math.Clamp(gpuMem, 1, SystemdRunArgs.MaxMemoryMb);
                groups[name] = g;
            }
        }
        c.Groups = groups;
    }
}

/// <summary>
/// v0.95.0：<c>policy.json</c> 热重载观察器。文件变化时重载；坏文件保留上一次有效配置并给出错误，
/// 避免运行中一次坏编辑把 autoFreeze 等策略静默重置为默认值。
/// </summary>
internal sealed class PolicyConfigWatcher
{
    private readonly string _dataDir;
    private FileStamp _stamp;

    public PolicyConfig Config { get; private set; }
    public string Source { get; private set; }
    public string? Error { get; private set; }

    public PolicyConfigWatcher(string dataDir)
    {
        _dataDir = dataDir;
        _stamp = FileStamp.Read(PolicyConfigFile.PathFor(dataDir));
        var (config, source) = PolicyConfigFile.LoadWithStatus(dataDir);
        Config = config;
        Source = source;
        Error = source == "invalid" ? "policy.json invalid" : null;
    }

    /// <summary>文件有变化时尝试重载；成功返回 true，坏文件返回 false 且保留上次有效配置。</summary>
    public bool ReloadIfChanged()
    {
        var stamp = FileStamp.Read(PolicyConfigFile.PathFor(_dataDir));
        if (stamp == _stamp) return false;
        _stamp = stamp;
        var (config, source) = PolicyConfigFile.LoadWithStatus(_dataDir);
        Source = source;
        if (source == "invalid")
        {
            Error = "policy.json invalid";
            return false;
        }
        Config = config;
        Error = null;
        return true;
    }
}
