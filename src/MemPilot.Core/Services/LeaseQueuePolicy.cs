using System.Globalization;
using System.Text;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 租约队列与幂等的纯规则（v0.92.0，便于单测）。
///
/// 这里只放不依赖锁/时钟的计算：等待时长钳制、队列排序、请求指纹、幂等键规范化。
/// 状态迁移与账本由 <see cref="LeaseManager"/> 负责。
/// </summary>
public static class LeaseQueuePolicy
{
    /// <summary>服务端排队单次最长等待（秒）；与 CLI --wait 上限一致。</summary>
    public const int MaxWaitSeconds = 600;
    /// <summary>队列长度上限（同时在排队的请求数）。排队的长连接占用连接槽，所以上限低于连接上限。</summary>
    public const int MaxQueueLength = 32;
    /// <summary>幂等记录上限（内存，超出淘汰最旧）。</summary>
    public const int MaxIdempotencyEntries = 1024;
    /// <summary>幂等记录保留小时数（成功/活跃租约；失败/超时/取消不占 key）。</summary>
    public const int IdempotencyRetentionHours = 24;
    /// <summary>幂等键最大长度（trim 后）。</summary>
    public const int MaxIdempotencyKeyLength = 128;
    /// <summary>应用内/API 展示的最近排队记录容量。</summary>
    public const int RecentQueueCapacity = 20;

    public static int NormalizeWaitSeconds(int waitSeconds)
        => Math.Clamp(waitSeconds, 0, MaxWaitSeconds);

    /// <summary>规范化幂等键：空白 → null（未提供）；超长 → 返回 false（400）。</summary>
    public static bool TryNormalizeIdempotencyKey(string? raw, out string? key)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var trimmed = raw.Trim();
        if (trimmed.Length > MaxIdempotencyKeyLength) return false;
        key = trimmed;
        return true;
    }

    /// <summary>
    /// 队列排序（v0.92.0）：优先级降序 → 同优先级不可让位优先（Preemptible=false 先）→ 入队时间升序（FIFO）→ id。
    /// 可让位只在「同等优先级」时让不可让位先走；高优先级永远越过低优先级。
    /// </summary>
    public static int CompareQueueEntries(LeaseInfo? a, LeaseInfo? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a == null) return 1;
        if (b == null) return -1;
        int p = b.Priority.CompareTo(a.Priority);
        if (p != 0) return p;
        int pre = (a.Preemptible ? 1 : 0).CompareTo(b.Preemptible ? 1 : 0);
        if (pre != 0) return pre;
        int t = DateTime.Compare(a.EnqueuedUtc ?? DateTime.MaxValue, b.EnqueuedUtc ?? DateTime.MaxValue);
        if (t != 0) return t;
        return string.CompareOrdinal(a.Id, b.Id);
    }

    /// <summary>
    /// 请求指纹（幂等键冲突检测）：只包含影响授予结果的请求意图字段，
    /// **排除 WaitSeconds**（等待时长是传输偏好，重试可以等更久），排除服务端解析的 RequesterStartTime。
    /// 使用生效值（与 NewLease 同一套钳制），denyNames 去重/排序/忽略大小写。
    /// </summary>
    public static string Fingerprint(LeaseRequest req)
    {
        if (req == null) return "";
        double target = Math.Max(0.5, req.TargetAvailableGb);
        int ttl = Math.Clamp(req.TtlSeconds <= 0 ? LeaseManager.DefaultTtlSeconds : req.TtlSeconds,
            LeaseManager.MinTtlSeconds, LeaseManager.MaxTtlSeconds);
        string policy = string.Equals(req.Policy, "hard", StringComparison.OrdinalIgnoreCase) ? "hard" : "soft";
        string requester = (req.Requester ?? "").Trim().ToLowerInvariant();
        string project = (req.Project ?? "").Trim().ToLowerInvariant();
        var deny = (req.DenyNames ?? new List<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim().ToLowerInvariant())
            .Distinct()
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var sb = new StringBuilder();
        void Add(string k, string v) => sb.Append(k).Append('=').Append(v).Append(';');
        Add("target", target.ToString("R", CultureInfo.InvariantCulture));
        Add("ttl", ttl.ToString(CultureInfo.InvariantCulture));
        Add("policy", policy);
        Add("requester", requester);
        Add("pid", req.RequesterPid.ToString(CultureInfo.InvariantCulture));
        Add("priority", LeaseManager.ClampPriority(req.Priority).ToString(CultureInfo.InvariantCulture));
        Add("project", project);
        Add("preemptible", req.Preemptible ? "1" : "0");
        Add("deny", string.Join(",", deny));
        // v0.99.0：多维资源/三域/服务租约字段同样影响授予结果，进入幂等指纹。
        Add("domain", ResourceDomain.Normalize(req.Domain) ?? ResourceDomain.Project);
        Add("cpu", req.CpuPercent?.ToString(CultureInfo.InvariantCulture) ?? "");
        Add("gpuVramMb", req.GpuVramMb?.ToString(CultureInfo.InvariantCulture) ?? "");
        Add("gpuMode", req.GpuVramMb is > 0 ? LeaseResourceAdmission.NormalizeGpuMode(req.GpuMode) : "");
        Add("gpuIndex", req.GpuIndex?.ToString(CultureInfo.InvariantCulture) ?? "");
        Add("maxMemoryMb", req.MaxMemoryMb?.ToString(CultureInfo.InvariantCulture) ?? "");
        Add("autoRenew", req.AutoRenew ? "1" : "0");
        Add("service", req.Service ? "1" : "0");
        return sb.ToString();
    }
}
