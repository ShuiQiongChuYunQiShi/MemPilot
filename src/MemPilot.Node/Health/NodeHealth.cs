using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;

namespace MemPilot.Node.Health;

/// <summary>
/// v0.95.0：daemon 每 tick 原子写入 <c>&lt;data&gt;/health.json</c> 的心跳快照（schemaVersion 1）。
/// </summary>
internal sealed class HealthSnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public int Pid { get; set; }
    public string Version { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateTime LastTickUtc { get; set; }
    public bool Running { get; set; }
    public long Ticks { get; set; }
    public int IntervalSeconds { get; set; } = SystemdRunArgs.DefaultDaemonIntervalSeconds;
    public long? LastTickDurationMs { get; set; }
    public int ConsecutiveErrors { get; set; }
    public string? LastError { get; set; }
    public string? ConfigError { get; set; }
    public string? ManagerCgroup { get; set; }
    public string PolicyMode { get; set; } = "observe-only";
    public int UncleanRestarts { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>health.json 的读写（原子替换、0600、全部 fail-soft）。</summary>
internal static class HealthHeartbeatFile
{
    public const string FileName = "health.json";

    public static string PathFor(string dataDir) => Path.Combine(dataDir, FileName);

    public static HealthSnapshot? Read(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            if (!File.Exists(path)) return null;
            return NodeJson.TryDeserialize<HealthSnapshot>(File.ReadAllText(path));
        }
        catch { return null; }
    }

    /// <summary>写临时文件再改名替换（避免读到半截 JSON）；失败返回 false，不抛异常。</summary>
    public static bool Write(string dataDir, HealthSnapshot snapshot)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            var path = PathFor(dataDir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, NodeJson.Serialize(snapshot), new System.Text.UTF8Encoding(false));
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                catch { }
            }
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch { return false; }
    }
}

/// <summary>健康评估结果（/api/node/health 的 daemon 字段与 CLI health 共用）。</summary>
internal sealed class DaemonHealthView
{
    public bool Present { get; init; }
    public bool Running { get; init; }
    public bool Stale { get; init; }
    public bool Degraded { get; init; }
    public bool ProcessAlive { get; init; }
    public int? Pid { get; init; }
    public string? Version { get; init; }
    public DateTime? StartedUtc { get; init; }
    public DateTime? LastTickUtc { get; init; }
    public long? Ticks { get; init; }
    public int? IntervalSeconds { get; init; }
    public long? LastTickDurationMs { get; init; }
    public int? ConsecutiveErrors { get; init; }
    public string? LastError { get; init; }
    public string? ConfigError { get; init; }
    public string? ManagerCgroup { get; init; }
    public string? PolicyMode { get; init; }
    public int? UncleanRestarts { get; init; }
    public long? AgeSeconds { get; init; }
    public int? StaleThresholdSeconds { get; init; }
}

internal static class NodeHealthEvaluator
{
    /// <summary>连续错误达到该值即视为降级。</summary>
    public const int ErrorDegradedThreshold = 3;
    public const int MinStaleThresholdSeconds = 30;

    /// <summary>心跳过期阈值：max(3 × 采样间隔, 30 秒)。</summary>
    public static int StaleThresholdSeconds(int intervalSeconds)
        => Math.Max(intervalSeconds * 3, MinStaleThresholdSeconds);

    /// <summary>检查 PID 是否存活（Linux 读 /proc/&lt;pid&gt;）；非 Linux 且未注入 procRoot 时按存活处理。</summary>
    public static bool ProcessAlive(int pid, string? procRoot = null)
    {
        if (pid <= 0) return false;
        if (procRoot == null && !OperatingSystem.IsLinux()) return true;
        var root = procRoot ?? CgroupV2.DefaultProcRoot;
        try { return Directory.Exists(Path.Combine(root, pid.ToString(CultureInfo.InvariantCulture))); }
        catch { return false; }
    }

    public static DaemonHealthView Evaluate(HealthSnapshot? snapshot, DateTime nowUtc,
        bool? processAlive = null, string? procRoot = null)
    {
        if (snapshot == null)
        {
            return new DaemonHealthView
            {
                Present = false, Running = false, Stale = true, Degraded = true,
                StaleThresholdSeconds = MinStaleThresholdSeconds
            };
        }
        var interval = snapshot.IntervalSeconds > 0 ? snapshot.IntervalSeconds : SystemdRunArgs.DefaultDaemonIntervalSeconds;
        var threshold = StaleThresholdSeconds(interval);
        var alive = processAlive ?? ProcessAlive(snapshot.Pid, procRoot);
        var age = (nowUtc.ToUniversalTime() - snapshot.LastTickUtc.ToUniversalTime()).TotalSeconds;
        if (age < 0) age = 0;
        var stale = snapshot.Running && (age > threshold || !alive);
        var running = snapshot.Running && alive && !stale;
        var errors = Math.Max(0, snapshot.ConsecutiveErrors);
        var degraded = errors >= ErrorDegradedThreshold || !string.IsNullOrEmpty(snapshot.ConfigError);
        return new DaemonHealthView
        {
            Present = true,
            Running = running,
            Stale = stale,
            Degraded = degraded,
            ProcessAlive = alive,
            Pid = snapshot.Pid,
            Version = snapshot.Version,
            StartedUtc = snapshot.StartedUtc,
            LastTickUtc = snapshot.LastTickUtc,
            Ticks = snapshot.Ticks,
            IntervalSeconds = interval,
            LastTickDurationMs = snapshot.LastTickDurationMs,
            ConsecutiveErrors = errors,
            LastError = snapshot.LastError,
            ConfigError = snapshot.ConfigError,
            ManagerCgroup = snapshot.ManagerCgroup,
            PolicyMode = snapshot.PolicyMode,
            UncleanRestarts = Math.Max(0, snapshot.UncleanRestarts),
            AgeSeconds = (long)age,
            StaleThresholdSeconds = threshold
        };
    }

    /// <summary>Web 侧节点健康状态：守护未运行/心跳过期=down，连续错误=degraded，否则 ok。</summary>
    public static string StatusFromDaemon(DaemonHealthView view)
    {
        if (!view.Running || view.Stale) return "down";
        if (view.Degraded) return "degraded";
        return "ok";
    }
}

internal sealed class HealthReport
{
    public int SchemaVersion { get; set; } = 1;
    public bool Ok { get; set; }
    public string Status { get; set; } = "down";
    public DateTime GeneratedUtc { get; set; }
    public string DataDir { get; set; } = "";
    public DaemonHealthView Daemon { get; set; } = new();
    public DoctorCheck[] Checks { get; set; } = Array.Empty<DoctorCheck>();
}

internal static class NodeHealthReport
{
    public static HealthReport Build(string dataDir, DoctorReport doctor, DateTime nowUtc,
        bool? processAlive = null, string? procRoot = null)
    {
        var snapshot = HealthHeartbeatFile.Read(dataDir);
        var daemon = NodeHealthEvaluator.Evaluate(snapshot, nowUtc, processAlive, procRoot);
        var criticalFailed = doctor.Checks.Any(c => c.Critical && !c.Ok);
        var anyFailed = doctor.Checks.Any(c => !c.Ok);
        string status;
        if (criticalFailed) status = "down";
        else if (!daemon.Running || daemon.Stale || daemon.Degraded || anyFailed) status = "degraded";
        else status = "ok";
        return new HealthReport
        {
            Ok = status == "ok",
            Status = status,
            GeneratedUtc = nowUtc.ToUniversalTime(),
            DataDir = dataDir,
            Daemon = daemon,
            Checks = doctor.Checks
        };
    }
}

/// <summary>
/// v0.95.0：daemon 心跳状态机（独立于 cgroup/时钟，便于单测）。
/// 记录启动/每 tick/停止、连续错误与上次异常退出次数。
/// </summary>
internal sealed class DaemonHeartbeat
{
    private readonly string _dataDir;
    private readonly HealthSnapshot _snapshot;

    public HealthSnapshot Snapshot => _snapshot;

    public DaemonHeartbeat(string dataDir, string version, int pid, DateTime startedUtc,
        int intervalSeconds, string policyMode, string? managerCgroup, Func<int, bool>? aliveChecker = null)
    {
        _dataDir = dataDir;
        var previous = HealthHeartbeatFile.Read(dataDir);
        var unclean = previous?.UncleanRestarts ?? 0;
        var alive = aliveChecker ?? (p => NodeHealthEvaluator.ProcessAlive(p));
        if (previous != null && previous.Running && previous.Pid != pid && !alive(previous.Pid))
            unclean++;
        _snapshot = new HealthSnapshot
        {
            SchemaVersion = 1,
            Pid = pid,
            Version = version,
            StartedUtc = startedUtc.ToUniversalTime(),
            LastTickUtc = startedUtc.ToUniversalTime(),
            Running = true,
            Ticks = 0,
            IntervalSeconds = intervalSeconds,
            PolicyMode = policyMode,
            ManagerCgroup = managerCgroup,
            UncleanRestarts = unclean,
            UpdatedUtc = startedUtc.ToUniversalTime()
        };
    }

    public bool Write() => HealthHeartbeatFile.Write(_dataDir, _snapshot);

    public void Configure(int intervalSeconds, string policyMode, string? managerCgroup)
    {
        _snapshot.IntervalSeconds = intervalSeconds;
        _snapshot.PolicyMode = policyMode;
        _snapshot.ManagerCgroup = managerCgroup;
    }

    public void SetConfigError(string? error) => _snapshot.ConfigError = error;

    public void UpdateManager(string? managerCgroup) => _snapshot.ManagerCgroup = managerCgroup;

    /// <summary>记录一个 tick 的结果并落盘。error 为 null 表示本 tick 采样与策略均无异常。</summary>
    public void Tick(DateTime utcNow, long durationMs, string? error)
    {
        var now = utcNow.ToUniversalTime();
        _snapshot.LastTickUtc = now;
        _snapshot.UpdatedUtc = now;
        _snapshot.Ticks++;
        _snapshot.LastTickDurationMs = durationMs;
        if (error == null)
        {
            _snapshot.ConsecutiveErrors = 0;
            _snapshot.LastError = null;
        }
        else
        {
            _snapshot.ConsecutiveErrors++;
            _snapshot.LastError = error;
        }
        Write();
    }

    public void Stop(DateTime utcNow)
    {
        var now = utcNow.ToUniversalTime();
        _snapshot.Running = false;
        _snapshot.UpdatedUtc = now;
        Write();
    }
}
