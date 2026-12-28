namespace MemPilot.Services;

/// <summary>
/// 资源三域（v0.99.0）：system（系统进程/驱动/安全）、third_party（第三方应用族）、
/// project（外部/自建项目）。租约与影子租约都带域；默认 project（旧客户端无此字段时保持兼容）。
/// </summary>
public static class ResourceDomain
{
    public const string System = "system";
    public const string ThirdParty = "third_party";
    public const string Project = "project";

    public static readonly string[] All = { System, ThirdParty, Project };

    public static bool IsValid(string? domain)
        => !string.IsNullOrEmpty(domain) && Array.IndexOf(All, domain) >= 0;

    /// <summary>归一化：空 → project（旧客户端默认）；非法原样返回给校验层报错。</summary>
    public static string? Normalize(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain)) return Project;
        var d = domain.Trim().ToLowerInvariant();
        return IsValid(d) ? d : null;
    }
}

/// <summary>
/// 宿主提供的单张 GPU 快照（v0.99.0，准入纯函数输入）。
/// <paramref name="UsedBytes"/> 为 null 表示用量不可读——绝不用 0 冒充，GPU 准入 fail-closed。
/// </summary>
public sealed record LeaseGpuDevice(int Index, string Name, long TotalBytes, long? UsedBytes);

/// <summary>CPU 承诺评估（v0.99.0）。承诺和 = 全部在途租约的 cpuPercent 之和，上限 100。</summary>
public sealed class LeaseCpuAdmission
{
    public int? RequestedPercent { get; set; }
    public int CommittedBeforePercent { get; set; }
    public int CommittedAfterPercent { get; set; }
    public int LimitPercent { get; set; } = LeaseResourceAdmission.CpuLimitPercent;
    public bool Exceeded { get; set; }
}

/// <summary>GPU 准入评估（v0.99.0；MB 口径 1 MB = 1024×1024 bytes）。</summary>
public sealed class LeaseGpuAdmission
{
    public int RequestedMb { get; set; }
    public string Mode { get; set; } = LeaseResourceAdmission.GpuModeShared;
    /// <summary>解析后的目标 GPU 索引（唯一 GPU 时自动定位；多 GPU 未指定则拒绝）。</summary>
    public int? GpuIndex { get; set; }
    public string GpuName { get; set; } = "";
    public double TotalMb { get; set; }
    public double? UsedMb { get; set; }
    public double ReserveMb { get; set; } = LeaseResourceAdmission.GpuReserveMb;
    public double CapacityMb { get; set; }
    public double FreeMb { get; set; }
    /// <summary>同项目共享：按项目 max 计承诺（项目内多个租约取最大值，不是求和）。</summary>
    public double ProjectCommittedBeforeMb { get; set; }
    public double ProjectCommittedAfterMb { get; set; }
    public double CommittedBeforeMb { get; set; }
    public double CommittedAfterMb { get; set; }
    public bool Exceeded { get; set; }
    public string? Reason { get; set; }
}

/// <summary>一次租约资源准入评估（v0.99.0；/api/plan、/api/lease、lease check 共用）。</summary>
public sealed class LeaseAdmissionEvaluation
{
    public bool Ok { get; set; } = true;
    /// <summary>稳定错误码：cpu_exceeded / gpu_unavailable / gpu_usage_unavailable / gpu_index_invalid /
    /// gpu_index_required / gpu_exclusive_conflict / gpu_exceeded / invalid_*。</summary>
    public string? Code { get; set; }
    public string? Detail { get; set; }
    public LeaseCpuAdmission? Cpu { get; set; }
    public LeaseGpuAdmission? Gpu { get; set; }
}

public static class LeaseAdmissionCodes
{
    public const string CpuExceeded = "cpu_exceeded";
    public const string GpuRejected = "gpu_rejected";
    public const string GpuUnavailable = "gpu_unavailable";
    public const string GpuUsageUnavailable = "gpu_usage_unavailable";
    public const string GpuIndexInvalid = "gpu_index_invalid";
    public const string GpuIndexRequired = "gpu_index_required";
    public const string GpuExclusiveConflict = "gpu_exclusive_conflict";
    public const string GpuExceeded = "gpu_exceeded";
    public const string ServiceRequiresPid = "service_requires_pid";
}

/// <summary>
/// 租约多维准入（v0.99.0，纯函数）：请求校验 + CPU/GPU 原子评估。
/// 规则：
/// - CPU：全部在途租约（active/reserving/未超时 queued）CPU 承诺之和 ≤ 100；
/// - GPU exclusive：跨项目互斥（同项目可与同项目共存）；
/// - GPU shared：同项目共享按项目 max 计承诺，used + committed + req ≤ total - reserve512MB；
/// - 探测不可用/用量不可读/索引非法 → fail-closed 拒绝。
/// </summary>
public static class LeaseResourceAdmission
{
    public const int CpuLimitPercent = 100;
    public const long MiB = 1024L * 1024L;
    public const int GpuReserveMb = 512;
    public const string GpuModeShared = "shared";
    public const string GpuModeExclusive = "exclusive";

    /// <summary>请求字段校验（API 400 与内部防御共用）；合法返回 null，否则返回稳定错误码。</summary>
    public static string? Validate(LeaseRequest? req)
    {
        if (req == null) return "invalid_request";
        if (req.Domain != null && !string.IsNullOrWhiteSpace(req.Domain) && ResourceDomain.Normalize(req.Domain) == null)
            return "invalid_domain";
        if (req.CpuPercent is { } cpu && (cpu < 1 || cpu > CpuLimitPercent))
            return "invalid_cpu_percent";
        if (req.GpuVramMb is { } vram && vram <= 0)
            return "invalid_gpu_vram_mb";
        if (!string.IsNullOrWhiteSpace(req.GpuMode)
            && !string.Equals(req.GpuMode.Trim(), GpuModeShared, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(req.GpuMode.Trim(), GpuModeExclusive, StringComparison.OrdinalIgnoreCase))
            return "invalid_gpu_mode";
        if (req.GpuIndex is { } gi && gi < 0)
            return "invalid_gpu_index";
        if (req.GpuVramMb == null && (req.GpuMode != null || req.GpuIndex != null))
            return "gpu_vram_mb_required";
        if (req.MaxMemoryMb is { } max && max <= 0)
            return "invalid_max_memory_mb";
        return null;
    }

    /// <summary>规范化 GPU 模式：空 → shared（仅当需要 GPU 时有意义）。</summary>
    public static string NormalizeGpuMode(string? mode)
        => string.Equals((mode ?? "").Trim(), GpuModeExclusive, StringComparison.OrdinalIgnoreCase)
            ? GpuModeExclusive : GpuModeShared;

    /// <summary>项目键：去空白忽略大小写；空项目使用租约各自独立键（不与其他匿名租约共享 max）。</summary>
    private static string ProjectKey(string? project, string fallback)
    {
        var p = (project ?? "").Trim().ToLowerInvariant();
        return p.Length > 0 ? "p:" + p : fallback;
    }

    /// <summary>
    /// 评估一次请求的 GPU/CPU 准入。liveLeases 由调用方在锁内提供（active/reserving/未超时 queued）；
    /// 对「晋升中的排队项」调用方必须排除它自身（否则会被自己占用承诺）。
    /// </summary>
    public static LeaseAdmissionEvaluation Evaluate(LeaseRequest req,
        IEnumerable<LeaseInfo>? liveLeases, IReadOnlyList<LeaseGpuDevice>? gpuDevices)
    {
        var eval = new LeaseAdmissionEvaluation();
        var invalid = Validate(req);
        if (invalid != null)
        {
            eval.Ok = false;
            eval.Code = invalid;
            eval.Detail = "invalid lease resource request: " + invalid;
            return eval;
        }
        var live = (liveLeases ?? Array.Empty<LeaseInfo>())
            .Where(l => l != null && l.State is "active" or "reserving" or "queued")
            .ToList();

        if (req!.CpuPercent is { } requestedCpu)
        {
            int before = live.Sum(l => Math.Max(0, l.CpuPercent ?? 0));
            int after = before + requestedCpu;
            bool exceeded = after > CpuLimitPercent;
            eval.Cpu = new LeaseCpuAdmission
            {
                RequestedPercent = requestedCpu,
                CommittedBeforePercent = before,
                CommittedAfterPercent = after,
                Exceeded = exceeded
            };
            if (exceeded)
            {
                eval.Ok = false;
                eval.Code = LeaseAdmissionCodes.CpuExceeded;
                eval.Detail = $"CPU commitment {after}% exceeds limit {CpuLimitPercent}% (committed {before}%, requested {requestedCpu}%)";
            }
        }

        if (req.GpuVramMb is { } requestedMb)
        {
            var gpu = EvaluateGpu(req, requestedMb, live, gpuDevices);
            eval.Gpu = gpu;
            if (gpu.Exceeded)
            {
                eval.Ok = false;
                if (eval.Code == null)
                {
                    eval.Code = gpu.Reason ?? LeaseAdmissionCodes.GpuRejected;
                    eval.Detail = gpu.Reason switch
                    {
                        "gpu_unavailable" => "GPU probe unavailable (fail-closed)",
                        "gpu_usage_unavailable" => "GPU usage unavailable (fail-closed)",
                        "gpu_index_invalid" => $"GPU index {req.GpuIndex} not found",
                        "gpu_index_required" => "multiple GPUs detected; gpuIndex is required",
                        "gpu_exclusive_conflict" => "exclusive GPU lease conflicts with another project on the same GPU",
                        _ => $"GPU admission failed: {gpu.Reason}"
                    };
                }
            }
        }
        return eval;
    }

    private static LeaseGpuAdmission EvaluateGpu(LeaseRequest req, int requestedMb,
        List<LeaseInfo> live, IReadOnlyList<LeaseGpuDevice>? devices)
    {
        var mode = NormalizeGpuMode(req.GpuMode);
        var gpu = new LeaseGpuAdmission
        {
            RequestedMb = requestedMb,
            Mode = mode,
            GpuIndex = req.GpuIndex
        };
        if (devices == null || devices.Count == 0)
        {
            gpu.Exceeded = true;
            gpu.Reason = "gpu_unavailable";
            return gpu;
        }

        LeaseGpuDevice? device = null;
        if (req.GpuIndex is { } idx)
        {
            device = devices.FirstOrDefault(d => d != null && d.Index == idx);
            if (device == null)
            {
                gpu.Exceeded = true;
                gpu.Reason = "gpu_index_invalid";
                return gpu;
            }
        }
        else if (devices.Count == 1)
        {
            device = devices[0];
        }
        else
        {
            gpu.Exceeded = true;
            gpu.Reason = "gpu_index_required";
            return gpu;
        }

        gpu.GpuIndex = device.Index;
        gpu.GpuName = device.Name ?? "";
        if (device.TotalBytes <= 0)
        {
            gpu.Exceeded = true;
            gpu.Reason = "gpu_unavailable";
            return gpu;
        }
        double totalMb = device.TotalBytes / (double)MiB;
        gpu.TotalMb = Math.Round(totalMb, 1);
        if (device.UsedBytes is not { } usedBytes)
        {
            gpu.Exceeded = true;
            gpu.Reason = "gpu_usage_unavailable";
            return gpu;
        }
        double usedMb = Math.Max(0, usedBytes / (double)MiB);
        gpu.UsedMb = Math.Round(usedMb, 1);
        double capacityMb = Math.Max(0, totalMb - GpuReserveMb);
        gpu.CapacityMb = Math.Round(capacityMb, 1);
        gpu.FreeMb = Math.Round(Math.Max(0, capacityMb - usedMb), 1);

        string reqProject = ProjectKey(req.Project, "#request");
        var onGpu = live.Where(l => l.GpuVramMb is > 0 && (l.GpuIndex ?? 0) == device.Index).ToList();

        // 跨项目互斥：任一 exclusive 租约（不论新旧）与不同项目冲突。
        foreach (var l in onGpu)
        {
            string lk = ProjectKey(l.Project, "#lease:" + l.Id);
            if (lk == reqProject) continue;
            bool lExclusive = string.Equals(NormalizeGpuMode(l.GpuMode), GpuModeExclusive, StringComparison.Ordinal);
            if (mode == GpuModeExclusive || lExclusive)
            {
                gpu.Exceeded = true;
                gpu.Reason = "gpu_exclusive_conflict";
                return gpu;
            }
        }

        // 同项目共享按项目 max 计承诺；跨项目求和。
        double projectBefore = 0;
        double totalBefore = 0;
        foreach (var group in onGpu.GroupBy(l => ProjectKey(l.Project, "#lease:" + l.Id)))
        {
            double groupMax = group.Max(l => (double)(l.GpuVramMb ?? 0));
            totalBefore += groupMax;
            if (group.Key == reqProject) projectBefore = groupMax;
        }
        double projectAfter = Math.Max(projectBefore, requestedMb);
        double totalAfter = totalBefore - projectBefore + projectAfter;
        gpu.ProjectCommittedBeforeMb = Math.Round(projectBefore, 1);
        gpu.ProjectCommittedAfterMb = Math.Round(projectAfter, 1);
        gpu.CommittedBeforeMb = Math.Round(totalBefore, 1);
        gpu.CommittedAfterMb = Math.Round(totalAfter, 1);

        if (usedMb + totalAfter > capacityMb + 1e-9)
        {
            gpu.Exceeded = true;
            gpu.Reason = "gpu_exceeded";
        }
        return gpu;
    }

    public static LeaseAdmissionEvaluation Clone(LeaseAdmissionEvaluation src) => new()
    {
        Ok = src.Ok, Code = src.Code, Detail = src.Detail,
        Cpu = src.Cpu == null ? null : new LeaseCpuAdmission
        {
            RequestedPercent = src.Cpu.RequestedPercent,
            CommittedBeforePercent = src.Cpu.CommittedBeforePercent,
            CommittedAfterPercent = src.Cpu.CommittedAfterPercent,
            LimitPercent = src.Cpu.LimitPercent,
            Exceeded = src.Cpu.Exceeded
        },
        Gpu = src.Gpu == null ? null : new LeaseGpuAdmission
        {
            RequestedMb = src.Gpu.RequestedMb, Mode = src.Gpu.Mode, GpuIndex = src.Gpu.GpuIndex,
            GpuName = src.Gpu.GpuName, TotalMb = src.Gpu.TotalMb, UsedMb = src.Gpu.UsedMb,
            ReserveMb = src.Gpu.ReserveMb, CapacityMb = src.Gpu.CapacityMb, FreeMb = src.Gpu.FreeMb,
            ProjectCommittedBeforeMb = src.Gpu.ProjectCommittedBeforeMb,
            ProjectCommittedAfterMb = src.Gpu.ProjectCommittedAfterMb,
            CommittedBeforeMb = src.Gpu.CommittedBeforeMb, CommittedAfterMb = src.Gpu.CommittedAfterMb,
            Exceeded = src.Gpu.Exceeded, Reason = src.Gpu.Reason
        }
    };
}
