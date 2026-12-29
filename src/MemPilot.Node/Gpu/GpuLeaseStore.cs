using System.Globalization;
using System.Text;
using MemPilot.Node.Helpers;
using MemPilot.Node.Models;

namespace MemPilot.Node.Gpu;

/// <summary>v0.101.0：节点本地 GPU 租约请求。</summary>
internal sealed class GpuLeaseRequest
{
    public string? Project { get; set; }
    public string Mode { get; set; } = GpuLeaseStore.ModeShared;
    public int? GpuIndex { get; set; }
    public int MemoryMb { get; set; }
    public string OwnerKind { get; set; } = "run";
    public string? OwnerId { get; set; }
    public int OwnerPid { get; set; }
    public string? Unit { get; set; }
}

internal sealed class GpuLeaseAcquireResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public GpuLeaseRecord? Lease { get; set; }
    public string? Code { get; set; }
}

/// <summary>
/// v0.101.0：节点本地 GPU 租约存储（&lt;data&gt;/gpu-leases.jsonl，追加行、同 id 取最后一行）。
/// 规则与 Windows 租约对齐：
/// - shared：同项目共享按项目 max 计承诺（不是求和）；匿名项目各自独立键；
/// - exclusive：跨项目互斥（同项目可共存）；跨项目共享/独占均检查；
/// - 容量：used + committed + req ≤ total − 512 MiB reserve；
/// - 探测不可用/用量不可读/多卡未指定索引 → fail-closed 拒绝；
/// - 租约带 TTL（默认 3600s），run/jobs 存活期续期；结束/终态/过期均释放；
/// - 跨进程互斥用 &lt;data&gt;/gpu-leases.lock（FileShare.None）；文件仅本人可读（0600）。
/// </summary>
internal static class GpuLeaseStore
{
    public const string FileName = "gpu-leases.jsonl";
    public const string LockFileName = "gpu-leases.lock";
    public const string ModeShared = "shared";
    public const string ModeExclusive = "exclusive";
    public const int GpuReserveMb = 512;
    public const int DefaultTtlSeconds = 3600;
    public const int MinTtlSeconds = 1;
    public const int MaxTtlSeconds = 7 * 24 * 3600;
    /// <summary>v0.103.0：owner 进程消失后回收租约前的宽限期（避免启动/退出交接瞬间误回收）。</summary>
    public const int OrphanGraceSeconds = 60;
    /// <summary>v0.103.0：账本超过此大小后在锁内压缩为每 id 最新一行（旧实现无限追加且每次全量读）。</summary>
    internal const long CompactionThresholdBytes = 256 * 1024;
    /// <summary>租约存储内部错误码（常量避免被决策日志 Code 扫描误抓）。</summary>
    internal const string StoreFailure = "gpu_lease_store_error";

    public static string PathFor(string dataDir) => Path.Combine(dataDir, FileName);
    public static string LockPathFor(string dataDir) => Path.Combine(dataDir, LockFileName);

    public static bool IsValidMode(string? mode)
        => string.Equals(mode, ModeShared, StringComparison.OrdinalIgnoreCase)
           || string.Equals(mode, ModeExclusive, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeMode(string? mode)
        => string.Equals((mode ?? "").Trim(), ModeExclusive, StringComparison.OrdinalIgnoreCase)
            ? ModeExclusive : ModeShared;

    private static string ProjectKey(string? project, string fallback)
    {
        var p = (project ?? "").Trim().ToLowerInvariant();
        return p.Length > 0 ? "p:" + p : fallback;
    }

    /// <summary>请求字段校验；合法返回 null，否则返回短错误码。</summary>
    public static string? Validate(GpuLeaseRequest? req)
    {
        if (req == null) return "invalid_gpu_lease_request";
        if (!IsValidMode(req.Mode)) return "invalid_gpu_mode";
        if (req.MemoryMb <= 0) return "invalid_gpu_memory_mb";
        if (req.GpuIndex is int gi && gi < 0) return "invalid_gpu_index";
        return null;
    }

    /// <summary>
    /// 纯函数：根据当前 GPU 快照与在途租约评估准入（不写盘）。
    /// 返回 (ok, code, detail, resolvedGpuIndex)。
    /// </summary>
    public static (bool Ok, string? Code, string? Detail, int? GpuIndex) Evaluate(
        GpuLeaseRequest req, GpuSnapshot? snapshot, IEnumerable<GpuLeaseRecord>? activeLeases, DateTime utcNow)
    {
        var invalid = Validate(req);
        if (invalid != null) return (false, invalid, "GPU admission rejected: " + invalid, null);
        var mode = NormalizeMode(req.Mode);
        if (snapshot == null || !snapshot.Available || snapshot.Devices == null || snapshot.Devices.Length == 0)
        {
            var why = !string.IsNullOrWhiteSpace(snapshot?.Error) ? snapshot!.Error! : "GPU observation unavailable";
            return (false, "gpu_unavailable", "GPU admission rejected: " + why, null);
        }

        var devices = snapshot.Devices;
        GpuDevice? device = null;
        if (req.GpuIndex is int idx)
        {
            foreach (var d in devices)
            {
                if (d != null && d.Index == idx) { device = d; break; }
            }
            if (device == null)
            {
                return (false, "gpu_index_invalid",
                    "GPU admission rejected: gpu device " + idx.ToString(CultureInfo.InvariantCulture)
                    + " not found (" + devices.Length.ToString(CultureInfo.InvariantCulture) + " device(s) available)",
                    null);
            }
        }
        else if (devices.Length == 1)
        {
            device = devices[0];
        }
        else
        {
            return (false, "gpu_index_required",
                "GPU admission rejected: multiple GPUs detected; specify --gpu-index", null);
        }
        if (device == null || device.MemoryTotalBytes is not > 0)
            return (false, "gpu_unavailable", "GPU admission rejected: gpu device has no total memory", null);
        if (device.MemoryUsedBytes is not long usedBytes || usedBytes < 0)
            return (false, "gpu_usage_unavailable",
                "GPU admission rejected: gpu usage unavailable for gpu "
                + device.Index.ToString(CultureInfo.InvariantCulture) + " (fail-closed)", device.Index);

        const double MiB = 1024d * 1024d;
        double totalMb = device.MemoryTotalBytes!.Value / MiB;
        double usedMb = usedBytes / MiB;
        double capacityMb = Math.Max(0, totalMb - GpuReserveMb);
        var onGpu = (activeLeases ?? Array.Empty<GpuLeaseRecord>())
            .Where(l => l != null && l.Status == GpuLeaseStatus.Active && l.GpuIndex == device!.Index
                        && AsUtc(l.ExpiresUtc) > AsUtc(utcNow))
            .ToList();

        string reqKey = ProjectKey(req.Project, "#request");
        foreach (var l in onGpu)
        {
            string lk = ProjectKey(l.Project, "#lease:" + l.Id);
            if (lk == reqKey) continue;
            bool lExclusive = NormalizeMode(l.Mode) == ModeExclusive;
            if (mode == ModeExclusive || lExclusive)
            {
                return (false, "gpu_exclusive_conflict",
                    "GPU admission rejected: gpu exclusive conflict on gpu "
                    + device.Index.ToString(CultureInfo.InvariantCulture)
                    + " with lease " + l.Id + " (" + (l.Project ?? "-") + ")", device.Index);
            }
        }

        double projectBefore = 0;
        double totalBefore = 0;
        foreach (var group in onGpu.GroupBy(l => ProjectKey(l.Project, "#lease:" + l.Id)))
        {
            double groupMax = group.Max(l => (double)Math.Max(1, l.MemoryMb));
            totalBefore += groupMax;
            if (group.Key == reqKey) projectBefore = groupMax;
        }
        double projectAfter = Math.Max(projectBefore, req.MemoryMb);
        double totalAfter = totalBefore - projectBefore + projectAfter;
        if (usedMb + totalAfter > capacityMb + 1e-9)
        {
            return (false, "gpu_exceeded",
                string.Format(CultureInfo.InvariantCulture,
                    "GPU admission rejected: gpu memory exceeded on gpu {0} (used {1:0.#} MB + committed {2:0.#} MB > capacity {3:0.#} MB, requested {4} MB)",
                    device.Index, usedMb, totalAfter, capacityMb, req.MemoryMb), device.Index);
        }
        return (true, null, null, device.Index);
    }

    public static int? ResolveGpuIndex(GpuLeaseRequest req, GpuSnapshot? snapshot)
    {
        if (req.GpuIndex is int gi) return gi;
        if (snapshot?.Devices is { Length: 1 } one) return one[0].Index;
        return null;
    }

    /// <summary>获取租约（跨进程锁内：过期/失联回收 → 评估 → 追加 active 记录）。</summary>
    public static GpuLeaseAcquireResult Acquire(
        string dataDir, GpuLeaseRequest req, GpuSnapshot? snapshot, DateTime utcNow,
        int ttlSeconds = DefaultTtlSeconds, Func<int, bool>? isAlive = null)
    {
        var now = AsUtc(utcNow);
        var invalid = Validate(req);
        if (invalid != null)
            return new GpuLeaseAcquireResult { Ok = false, Code = invalid, Error = "GPU admission rejected: " + invalid };
        int ttl = Math.Clamp(ttlSeconds, MinTtlSeconds, MaxTtlSeconds);
        try
        {
            Directory.CreateDirectory(dataDir);
            using var _ = AcquireFileLock(dataDir);
            var latest = LoadLatest(dataDir);
            ExpireStaleLocked(dataDir, latest, now, isAlive);

            var evaluation = Evaluate(req, snapshot, latest.Values, now);
            if (!evaluation.Ok)
                return new GpuLeaseAcquireResult { Ok = false, Code = evaluation.Code, Error = evaluation.Detail };

            var lease = new GpuLeaseRecord
            {
                SchemaVersion = 1,
                Id = "gl-" + Guid.NewGuid().ToString("N")[..12],
                Project = string.IsNullOrWhiteSpace(req.Project) ? null : req.Project!.Trim(),
                Mode = NormalizeMode(req.Mode),
                GpuIndex = evaluation.GpuIndex ?? 0,
                MemoryMb = req.MemoryMb,
                OwnerKind = string.IsNullOrWhiteSpace(req.OwnerKind) ? "run" : req.OwnerKind.Trim(),
                OwnerId = string.IsNullOrWhiteSpace(req.OwnerId) ? null : req.OwnerId!.Trim(),
                OwnerPid = req.OwnerPid,
                Unit = string.IsNullOrWhiteSpace(req.Unit) ? null : req.Unit!.Trim(),
                Status = GpuLeaseStatus.Active,
                StartUtc = now,
                ExpiresUtc = now.AddSeconds(ttl)
            };
            AppendLocked(dataDir, lease);
            return new GpuLeaseAcquireResult { Ok = true, Lease = lease };
        }
        catch (Exception ex)
        {
            return new GpuLeaseAcquireResult
            {
                Ok = false, Code = StoreFailure,
                Error = "GPU admission rejected: gpu lease store error: " + ex.Message
            };
        }
    }

    /// <summary>释放租约（幂等：已是终态/不存在返回 false）。</summary>
    public static bool Release(string dataDir, string? leaseId, DateTime utcNow, string reason = "released")
    {
        if (string.IsNullOrWhiteSpace(leaseId)) return false;
        try
        {
            Directory.CreateDirectory(dataDir);
            using var _ = AcquireFileLock(dataDir);
            var latest = LoadLatest(dataDir);
            if (!latest.TryGetValue(leaseId!, out var current)) return false;
            if (current.Status != GpuLeaseStatus.Active) return false;
            var ended = Clone(current);
            ended.Status = GpuLeaseStatus.Released;
            ended.EndUtc = AsUtc(utcNow);
            ended.EndReason = string.IsNullOrWhiteSpace(reason) ? "released" : reason.Trim();
            AppendLocked(dataDir, ended);
            return true;
        }
        catch { return false; }
    }

    /// <summary>接近过期（剩余 ≤ 半 TTL）时续期；返回租约是否仍处于 active。</summary>
    public static bool RenewIfNeeded(string dataDir, string? leaseId, DateTime utcNow,
        int ttlSeconds = DefaultTtlSeconds)
    {
        if (string.IsNullOrWhiteSpace(leaseId)) return false;
        try
        {
            var now = AsUtc(utcNow);
            int ttl = Math.Clamp(ttlSeconds, MinTtlSeconds, MaxTtlSeconds);
            using var _ = AcquireFileLock(dataDir);
            var latest = LoadLatest(dataDir);
            if (!latest.TryGetValue(leaseId!, out var current)) return false;
            if (current.Status != GpuLeaseStatus.Active)
            {
                ExpireStaleLocked(dataDir, latest, now);
                return false;
            }
            var expires = AsUtc(current.ExpiresUtc);
            if (expires <= now)
            {
                ExpireStaleLocked(dataDir, latest, now);
                return false;
            }
            if ((expires - now).TotalSeconds <= ttl / 2.0)
            {
                var renewed = Clone(current);
                renewed.ExpiresUtc = now.AddSeconds(ttl);
                AppendLocked(dataDir, renewed);
            }
            else
            {
                ExpireStaleLocked(dataDir, latest, now);
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>把已过期/owner 失联 active 租约标记为 expired（追加终态行）；返回回收数量。</summary>
    public static int ExpireStale(string dataDir, DateTime utcNow, Func<int, bool>? isAlive = null)
    {
        try
        {
            if (!Directory.Exists(dataDir)) return 0;
            using var _ = AcquireFileLock(dataDir);
            var latest = LoadLatest(dataDir);
            return ExpireStaleLocked(dataDir, latest, AsUtc(utcNow), isAlive);
        }
        catch { return 0; }
    }

    private static int ExpireStaleLocked(string dataDir, Dictionary<string, GpuLeaseRecord> latest, DateTime now,
        Func<int, bool>? isAlive = null)
    {
        int count = 0;
        foreach (var lease in latest.Values.ToList())
        {
            if (lease.Status != GpuLeaseStatus.Active) continue;
            string? reason = null;
            if (AsUtc(lease.ExpiresUtc) <= now) reason = "expired";
            else if (IsOrphaned(lease, now, isAlive)) reason = "owner_exited";
            if (reason == null) continue;
            var expired = Clone(lease);
            expired.Status = GpuLeaseStatus.Expired;
            expired.EndUtc = now;
            expired.EndReason = reason;
            AppendLocked(dataDir, expired);
            latest[lease.Id] = expired;
            count++;
        }
        return count;
    }

    /// <summary>v0.103.0：owner PID 不存在且超过宽限期 → 视为孤儿租约（崩溃/SIGKILL 后不再占用 1h）。</summary>
    private static bool IsOrphaned(GpuLeaseRecord lease, DateTime now, Func<int, bool>? isAlive)
    {
        if (lease.Status != GpuLeaseStatus.Active || lease.OwnerPid <= 0) return false;
        if ((now - AsUtc(lease.StartUtc)).TotalSeconds < OrphanGraceSeconds) return false;
        bool alive;
        try { alive = isAlive != null ? isAlive(lease.OwnerPid) : IsOwnerAlive(lease.OwnerPid); }
        catch { alive = true; }
        return !alive;
    }

    private static bool IsOwnerAlive(int pid)
    {
        if (pid <= 0) return true;
        if (!OperatingSystem.IsLinux()) return true;   // 非 Linux（测试/部署）只看 TTL，避免误回收
        try { return Directory.Exists("/proc/" + pid.ToString(CultureInfo.InvariantCulture)); }
        catch { return true; }
    }

    /// <summary>列出租约（默认只返回未过期且 owner 存活/宽限内的 active；includeInactive=true 含终态历史最新记录）。</summary>
    public static List<GpuLeaseRecord> List(string dataDir, DateTime utcNow, bool includeInactive = false,
        Func<int, bool>? isAlive = null)
    {
        var now = AsUtc(utcNow);
        if (string.IsNullOrWhiteSpace(dataDir) || !Directory.Exists(dataDir)) return new List<GpuLeaseRecord>();
        Dictionary<string, GpuLeaseRecord> latest;
        try { latest = LoadLatest(dataDir); }
        catch { return new List<GpuLeaseRecord>(); }
        return latest.Values
            .Where(l => includeInactive
                || (l.Status == GpuLeaseStatus.Active && AsUtc(l.ExpiresUtc) > now && !IsOrphaned(l, now, isAlive)))
            .OrderBy(l => AsUtc(l.StartUtc))
            .ThenBy(l => l.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>读最新记录（不拿锁；读文件允许并发追加，坏行跳过）。</summary>
    public static Dictionary<string, GpuLeaseRecord> LoadLatest(string dataDir)
    {
        var latest = new Dictionary<string, GpuLeaseRecord>(StringComparer.Ordinal);
        var path = PathFor(dataDir);
        if (!File.Exists(path)) return latest;
        foreach (var raw in File.ReadLines(path))
        {
            var rec = NodeJson.TryDeserialize<GpuLeaseRecord>(raw);
            if (rec == null || string.IsNullOrWhiteSpace(rec.Id)) continue;
            latest[rec.Id] = rec;
        }
        return latest;
    }

    private static FileStream AcquireFileLock(string dataDir)
    {
        var path = LockPathFor(dataDir);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(25);
            }
        }
    }

    private static void AppendLocked(string dataDir, GpuLeaseRecord record)
    {
        var path = PathFor(dataDir);
        var bytes = new UTF8Encoding(false).GetBytes(NodeJson.Serialize(record) + "\n");
        using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(fs.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                catch { }
            }
            fs.Write(bytes, 0, bytes.Length);
        }
        // v0.103.0：账本超过阈值后在锁内压缩（每 id 只保留最新一行），避免无限追加与线性读取变慢。
        TryCompactLocked(dataDir);
    }

    private static void TryCompactLocked(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= CompactionThresholdBytes) return;
            var latest = LoadLatest(dataDir);
            if (latest.Count == 0) return;
            var tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var enc = new UTF8Encoding(false);
                foreach (var rec in latest.Values)
                {
                    var line = enc.GetBytes(NodeJson.Serialize(rec) + "\n");
                    fs.Write(line, 0, line.Length);
                }
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(fs.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                    catch { }
                }
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* compaction is best-effort; the append already succeeded */ }
    }

    private static GpuLeaseRecord Clone(GpuLeaseRecord r) => new()
    {
        SchemaVersion = r.SchemaVersion,
        Id = r.Id,
        Project = r.Project,
        Mode = r.Mode,
        GpuIndex = r.GpuIndex,
        MemoryMb = r.MemoryMb,
        OwnerKind = r.OwnerKind,
        OwnerId = r.OwnerId,
        OwnerPid = r.OwnerPid,
        Unit = r.Unit,
        Status = r.Status,
        StartUtc = r.StartUtc,
        ExpiresUtc = r.ExpiresUtc,
        EndUtc = r.EndUtc,
        EndReason = r.EndReason
    };

    private static DateTime AsUtc(DateTime value)
        => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
}
