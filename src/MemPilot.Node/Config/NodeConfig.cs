using System.Text;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;

namespace MemPilot.Node.Config;

/// <summary>
/// v0.95.0：<c>$DATA/node.json</c> 的运行配置（schemaVersion 1）。
/// 与 <c>policy.json</c> 分工：policy.json 管策略（autoFreeze/阈值/组），node.json 管运行参数
/// （daemon 采样间隔、保留期、日志轮转、web 默认监听）。坏文件回退默认值，绝不抛异常。
/// </summary>
internal sealed class NodeConfig
{
    public int SchemaVersion { get; set; } = 1;
    /// <summary>v0.97.0：节点身份展示名（&lt;data&gt;/node-id.txt 持有稳定 nodeId）。</summary>
    public NodeInfoConfig Node { get; set; } = new();
    public NodeDaemonConfig Daemon { get; set; } = new();
    public NodeRetentionConfig Retention { get; set; } = new();
    public NodeLoggingConfig Logging { get; set; } = new();
    public NodeWebConfig Web { get; set; } = new();
    /// <summary>v0.96.0：后台作业运行参数（保留期、超时、采样间隔、日志轮转、lost 宽限期）。</summary>
    public NodeJobsConfig Jobs { get; set; } = new();
}

/// <summary>v0.96.0：<c>node.json.jobs</c> 的默认值/边界与钳制。</summary>
internal sealed class NodeJobsConfig
{
    public int RetentionDays { get; set; } = NodeConfigFile.DefaultJobsRetentionDays;
    public int DefaultTimeoutSeconds { get; set; }
    public int MaxTimeoutSeconds { get; set; } = NodeConfigFile.DefaultMaxTimeoutSeconds;
    public int SampleIntervalMs { get; set; } = NodeConfigFile.DefaultJobSampleIntervalMs;
    public int LogMaxBytes { get; set; } = NodeConfigFile.DefaultJobLogMaxBytes;
    public int LogMaxFiles { get; set; } = FileRotation.DefaultLogMaxFiles;
    public int ReconcileGraceSeconds { get; set; } = NodeConfigFile.DefaultJobReconcileGraceSeconds;
}

/// <summary>v0.97.0：<c>node.json.node</c> 的节点展示名；空时回退主机名。</summary>
internal sealed class NodeInfoConfig
{
    public string Name { get; set; } = "";
}

internal sealed class NodeDaemonConfig
{
    public int IntervalSeconds { get; set; } = SystemdRunArgs.DefaultDaemonIntervalSeconds;
}

internal sealed class NodeRetentionConfig
{
    public int SessionsDays { get; set; } = SystemdRunArgs.SessionRetentionDays;
    public int HistoryDays { get; set; } = SystemdRunArgs.ScopeHistoryRetentionDays;
    public int MaxJsonlBytes { get; set; } = FileRotation.DefaultMaxJsonlBytes;
    public int MaxJsonlFiles { get; set; } = FileRotation.DefaultMaxJsonlFiles;
}

internal sealed class NodeLoggingConfig
{
    public int MaxBytes { get; set; } = FileRotation.DefaultLogMaxBytes;
    public int MaxFiles { get; set; } = FileRotation.DefaultLogMaxFiles;
}

internal sealed class NodeWebConfig
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = NodeConfigFile.DefaultWebPort;
    public bool ReadOnly { get; set; }
    /// <summary>v0.97.0：允许 POST /api/node/jobs/cancel 远程取消本工具提交的后台作业；默认关。</summary>
    public bool AllowRemoteCancel { get; set; }
}

/// <summary><c>node.json</c> 的读写、校验与来源判定。范围钳制集中在 <see cref="Normalize"/>。</summary>
internal static class NodeConfigFile
{
    public const string FileName = "node.json";
    public const int DefaultWebPort = 52718;
    public const int MaxRetentionDays = 3650;
    public const int DefaultJobsRetentionDays = 14;
    public const int MaxJobTimeoutSeconds = 2592000;
    public const int MinJobTimeoutSeconds = 0;
    public const int DefaultMaxTimeoutSeconds = 86400;
    public const int DefaultJobSampleIntervalMs = 1000;
    public const int DefaultJobLogMaxBytes = 4 * 1024 * 1024;
    public const int DefaultJobReconcileGraceSeconds = 15;
    public const int MaxJobReconcileGraceSeconds = 3600;
    public const int MaxNodeNameLength = 64;

    public static string PathFor(string dataDir) => Path.Combine(dataDir, FileName);

    public static NodeConfig Defaults()
    {
        var c = new NodeConfig();
        Normalize(c);
        return c;
    }

    /// <summary>读并规范化：返回 (配置, 来源) —— 来源为 default（文件不存在）、file、invalid（坏 JSON）。</summary>
    public static (NodeConfig Config, string Source) LoadWithStatus(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            if (!File.Exists(path)) return (Defaults(), "default");
            var raw = NodeJson.TryDeserialize<NodeConfig>(File.ReadAllText(path));
            if (raw == null) return (Defaults(), "invalid");
            Normalize(raw);
            return (raw, "file");
        }
        catch { return (Defaults(), "invalid"); }
    }

    public static NodeConfig Load(string dataDir) => LoadWithStatus(dataDir).Config;

    public static void Normalize(NodeConfig c)
    {
        c.SchemaVersion = 1;
        c.Node ??= new NodeInfoConfig();
        c.Node.Name = NormalizeNodeName(c.Node.Name);
        c.Daemon ??= new NodeDaemonConfig();
        c.Retention ??= new NodeRetentionConfig();
        c.Logging ??= new NodeLoggingConfig();
        c.Web ??= new NodeWebConfig();
        c.Jobs ??= new NodeJobsConfig();
        c.Daemon.IntervalSeconds = Math.Clamp(c.Daemon.IntervalSeconds,
            SystemdRunArgs.MinDaemonIntervalSeconds, SystemdRunArgs.MaxDaemonIntervalSeconds);
        c.Retention.SessionsDays = Math.Clamp(c.Retention.SessionsDays, 1, MaxRetentionDays);
        c.Retention.HistoryDays = Math.Clamp(c.Retention.HistoryDays, 1, MaxRetentionDays);
        c.Retention.MaxJsonlBytes = Math.Clamp(c.Retention.MaxJsonlBytes, FileRotation.MinBytes, FileRotation.MaxBytes);
        c.Retention.MaxJsonlFiles = Math.Clamp(c.Retention.MaxJsonlFiles, FileRotation.MinFiles, FileRotation.MaxFiles);
        c.Logging.MaxBytes = Math.Clamp(c.Logging.MaxBytes, FileRotation.MinBytes, FileRotation.MaxBytes);
        c.Logging.MaxFiles = Math.Clamp(c.Logging.MaxFiles, FileRotation.MinFiles, FileRotation.MaxFiles);
        c.Web.Host = string.IsNullOrWhiteSpace(c.Web.Host) ? "127.0.0.1" : c.Web.Host.Trim();
        c.Web.Port = Math.Clamp(c.Web.Port, 0, 65535);
        c.Jobs.RetentionDays = Math.Clamp(c.Jobs.RetentionDays, 1, MaxRetentionDays);
        c.Jobs.MaxTimeoutSeconds = Math.Clamp(c.Jobs.MaxTimeoutSeconds, 1, MaxJobTimeoutSeconds);
        c.Jobs.DefaultTimeoutSeconds = Math.Clamp(c.Jobs.DefaultTimeoutSeconds, 0, c.Jobs.MaxTimeoutSeconds);
        c.Jobs.SampleIntervalMs = Math.Clamp(c.Jobs.SampleIntervalMs,
            SystemdRunArgs.MinSampleMs, SystemdRunArgs.MaxSampleMs);
        c.Jobs.LogMaxBytes = Math.Clamp(c.Jobs.LogMaxBytes, FileRotation.MinBytes, FileRotation.MaxBytes);
        c.Jobs.LogMaxFiles = Math.Clamp(c.Jobs.LogMaxFiles, FileRotation.MinFiles, FileRotation.MaxFiles);
        c.Jobs.ReconcileGraceSeconds = Math.Clamp(c.Jobs.ReconcileGraceSeconds, 0, MaxJobReconcileGraceSeconds);
    }

    public static JsonlRotation ToJsonlRotation(NodeConfig c)
        => new(c.Retention.MaxJsonlBytes, c.Retention.MaxJsonlFiles);

    /// <summary>节点名钳制：去首尾空白、去控制字符、限长 <see cref="MaxNodeNameLength"/>；空保持空。</summary>
    public static string NormalizeNodeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var sb = new StringBuilder();
        foreach (var ch in name.Trim())
        {
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
            if (sb.Length >= MaxNodeNameLength) break;
        }
        return sb.ToString().Trim();
    }

    /// <summary>生效节点名：node.name → 主机名 → "node"。</summary>
    public static string EffectiveNodeName(NodeConfig c)
    {
        var name = NormalizeNodeName(c.Node?.Name);
        if (name.Length > 0) return name;
        try
        {
            var host = NormalizeNodeName(Environment.MachineName);
            if (host.Length > 0) return host;
        }
        catch { }
        return "node";
    }
}

/// <summary>
/// v0.95.0：<c>node.json</c> 热重载观察器。文件变化时重载；坏文件保留上一次有效配置并给出错误。
/// </summary>
internal sealed class NodeConfigWatcher
{
    private readonly string _dataDir;
    private FileStamp _stamp;

    public NodeConfig Config { get; private set; }
    public string Source { get; private set; }
    public string? Error { get; private set; }

    public NodeConfigWatcher(string dataDir)
    {
        _dataDir = dataDir;
        _stamp = FileStamp.Read(NodeConfigFile.PathFor(dataDir));
        var (config, source) = NodeConfigFile.LoadWithStatus(dataDir);
        Config = config;
        Source = source;
        Error = source == "invalid" ? "node.json invalid" : null;
    }

    /// <summary>文件有变化时尝试重载；成功返回 true，坏文件返回 false 且保留上次有效配置。</summary>
    public bool ReloadIfChanged()
    {
        var stamp = FileStamp.Read(NodeConfigFile.PathFor(_dataDir));
        if (stamp == _stamp) return false;
        _stamp = stamp;
        var (config, source) = NodeConfigFile.LoadWithStatus(_dataDir);
        Source = source;
        if (source == "invalid")
        {
            Error = "node.json invalid";
            return false;
        }
        Config = config;
        Error = null;
        return true;
    }
}
