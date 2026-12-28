using System.Globalization;
using MemPilot.Node.Cgroup;
using MemPilot.Node.Cli;
using MemPilot.Node.Gpu;
using MemPilot.Node.Health;
using MemPilot.Node.Helpers;
using MemPilot.Node.Logging;
using MemPilot.Node.Models;
using MemPilot.Node.Policy;
using MemPilot.Node.Recording;

namespace MemPilot.Node.Web;

/// <summary>Web 服务的运行上下文；全部可注入，便于 Windows 单测用假 cgroup 树。</summary>
internal sealed class NodeWebContext
{
    public CgroupV2? Cgroup { get; init; }
    public SessionStore Store { get; init; } = new("");
    public string DataDir { get; init; } = "";
    public bool ReadOnly { get; init; }
    public string? Token { get; init; }
    /// <summary>v0.88.0（R23-04）：非回环监听必须要求非空 token；token 为空时一律 401。</summary>
    public bool RequireToken { get; init; }
    public bool IsLinux { get; init; }
    public string Version { get; init; } = "";
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
    public Func<DateTime> LocalNow { get; init; } = () => DateTime.Now;
    public string DashboardHtml { get; init; } = "";
    /// <summary>v0.95.0：Web 进程启动时间（用于 /api/node/health 的 uptimeSeconds）；未设置时按 0。</summary>
    public DateTime? StartedUtc { get; init; }
    /// <summary>v0.95.0：/proc 根（单测注入假树以验证守护 PID 存活判断）。</summary>
    public string? ProcRoot { get; init; }
    /// <summary>v0.97.0：节点展示名（node.json.node.name → 主机名 → node）。</summary>
    public string? NodeName { get; init; }
    /// <summary>v0.97.0：稳定节点身份（node-id.txt），供客户端防错连。</summary>
    public string? NodeId { get; init; }
    /// <summary>v0.97.0：是否允许远程取消本工具提交的后台作业（node.json.web.allowRemoteCancel，默认关）。</summary>
    public bool AllowRemoteCancel { get; init; }
    /// <summary>v0.97.0：取消作业用的 systemctl runner（单测注入；默认 SystemdCli.Run）。</summary>
    public Func<string, IReadOnlyList<string>, (int ExitCode, string StdOut, string StdErr)>? SystemctlRunner { get; init; }
    /// <summary>v0.98.0：GPU 快照 provider（单测注入；默认 GpuProbe.Collect）。</summary>
    public Func<GpuSnapshot>? GpuSnapshotProvider { get; init; }
    /// <summary>v0.98.0：cgroup controllers provider（单测注入；默认读 cgroup.controllers）。</summary>
    public Func<string[]>? CgroupControllersProvider { get; init; }
}

internal sealed class JobCancelRequest
{
    public string? Id { get; set; }
}

internal sealed class FreezeRequest
{
    public string? Group { get; set; }
    public string? Reason { get; set; }
}

internal sealed class UnfreezeRequest
{
    public string? Group { get; set; }
    public bool All { get; set; }
    /// <summary>v0.88.0（R23-05）：仅 all=true 时生效；显式要求连账本外的冻结 scope 一起解冻。</summary>
    public bool IncludeOrphans { get; set; }
}

/// <summary>
/// 纯路由：把 (method, path, query, body, authorization) 映射为 (status, contentType, body)。
/// HTTP 传输在 <see cref="NodeWebServer"/>，这里不碰 socket，因此可以全量单测。
/// </summary>
internal static class NodeWebRoutes
{
    public const string JsonContentType = "application/json; charset=utf-8";
    public const string HtmlContentType = "text/html; charset=utf-8";

    public static (int Status, string ContentType, string Body) Handle(
        NodeWebContext ctx, string method, string path, string query, string? body, string? authorization)
    {
        method = (method ?? "GET").ToUpperInvariant();
        path = path ?? "/";

        if (method == "GET" && (path == "/" || path == "/index.html"))
            return (200, HtmlContentType, ctx.DashboardHtml);

        if (!path.StartsWith("/api/node/", StringComparison.Ordinal))
            return Error(404, "not_found");

        if (!IsAuthorized(ctx.Token, authorization, ctx.RequireToken))
            return Error(401, "unauthorized");

        var q = ParseQuery(query);
        switch (path)
        {
            case "/api/node/health":
                return method == "GET" ? Health(ctx) : MethodNotAllowed();
            case "/api/node/status":
                return method == "GET" ? Status(ctx) : MethodNotAllowed();
            case "/api/node/sessions":
                return method == "GET" ? Sessions(ctx, q) : MethodNotAllowed();
            case "/api/node/meta":
                return method == "GET" ? Meta(ctx) : MethodNotAllowed();
            case "/api/node/gpu":
                return method == "GET" ? Gpu(ctx) : MethodNotAllowed();
            case "/api/node/gpu/leases":
                return method == "GET" ? GpuLeases(ctx) : MethodNotAllowed();
            case "/api/node/jobs":
                return method == "GET" ? Jobs(ctx, q) : MethodNotAllowed();
            case "/api/node/jobs/logs":
                return method == "GET" ? JobLogs(ctx, q) : MethodNotAllowed();
            case "/api/node/jobs/cancel":
                return method == "POST" ? JobCancel(ctx, body) : MethodNotAllowed();
            case "/api/node/history":
                return method == "GET" ? History(ctx, q) : MethodNotAllowed();
            case "/api/node/policy":
                return method == "GET" ? Policy(ctx) : MethodNotAllowed();
            case "/api/node/policy/events":
                return method == "GET" ? PolicyEvents(ctx, q) : MethodNotAllowed();
            case "/api/node/freeze":
                return method == "POST" ? Freeze(ctx, body) : MethodNotAllowed();
            case "/api/node/unfreeze":
                return method == "POST" ? Unfreeze(ctx, body) : MethodNotAllowed();
            default:
                return Error(404, "not_found");
        }
    }

    /// <summary>token 为空时按 <paramref name="requireToken"/> 决定：回环默认不鉴权，非回环强制拒绝；
    /// 否则要求精确的 <c>Bearer &lt;token&gt;</c>（常量时间比较，v0.84.0）。</summary>
    public static bool IsAuthorized(string? expectedToken, string? authorization, bool requireToken = false)
    {
        if (string.IsNullOrEmpty(expectedToken)) return !requireToken;
        var expected = System.Text.Encoding.UTF8.GetBytes("Bearer " + expectedToken);
        var actual = System.Text.Encoding.UTF8.GetBytes(authorization ?? "");
        return actual.Length == expected.Length
            && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public static Dictionary<string, string> ParseQuery(string? query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in (query ?? "").Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            var key = idx < 0 ? pair : pair[..idx];
            var value = idx < 0 ? "" : pair[(idx + 1)..];
            try { d[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value); }
            catch { d[key] = value; }
        }
        return d;
    }

    /// <summary>
    /// v0.95.0：健康检查。保留 <c>ok</c>（API 可达）旧语义，新增 <c>nodeStatus</c>（ok/degraded/down）
    /// 与 <c>daemon</c> 心跳摘要——旧 Windows 页/看板忽略新字段即可。
    /// </summary>
    private static (int, string, string) Health(NodeWebContext ctx)
    {
        var now = ctx.UtcNow().ToUniversalTime();
        var snapshot = HealthHeartbeatFile.Read(ctx.DataDir);
        var view = NodeHealthEvaluator.Evaluate(snapshot, now, procRoot: ctx.ProcRoot);
        var nodeStatus = NodeHealthEvaluator.StatusFromDaemon(view);
        var uptimeSeconds = ctx.StartedUtc is DateTime started && now > started.ToUniversalTime()
            ? (long)(now - started.ToUniversalTime()).TotalSeconds
            : 0L;
        return Json(new
        {
            schemaVersion = 1,
            ok = true,
            version = ctx.Version,
            readOnly = ctx.ReadOnly,
            nodeStatus,
            nowUtc = now.ToString("o", CultureInfo.InvariantCulture),
            uptimeSeconds,
            daemon = view
        });
    }

    private static (int, string, string) Status(NodeWebContext ctx)
    {
        var config = PolicyConfigFile.Load(ctx.DataDir);
        var status = StatusCommand.BuildReport(
            cgroupRoot: ctx.Cgroup?.Root, procRoot: null,
            managerResolver: _ => ctx.Cgroup?.ManagerCgroup,
            isLinux: ctx.IsLinux);
        // 客户端不再各自解析 unit 名：组与优先级由服务端统一给出。
        foreach (var scope in status.Scopes)
        {
            scope.Group = SystemdRunArgs.ParseGroupFromUnit(scope.Unit);
            scope.Priority = config.FindGroup(scope.Group)?.Priority;
        }
        return Json(new
        {
            schemaVersion = 1,
            version = ctx.Version,
            readOnly = ctx.ReadOnly,
            timeUtc = ctx.UtcNow().ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            status,
            policy = config
        });
    }

    private static (int, string, string) Sessions(NodeWebContext ctx, Dictionary<string, string> q)
    {
        if (HasInvalidInt(q, "days", "limit")) return Error(400, "invalid_query");
        var days = ClampInt(q, "days", 7, 1, 3650);
        var limit = ClampInt(q, "limit", 50, 1, 1000);
        var list = ctx.Store.ReadSessions(days, limit, ctx.LocalNow());
        return Json(new SessionsReport { SchemaVersion = 1, Count = list.Count, Sessions = list });
    }

    /// <summary>v0.96.0：只读后台作业列表（按 id 去重后的最新状态，创建时间倒序）。</summary>
    private static (int, string, string) Jobs(NodeWebContext ctx, Dictionary<string, string> q)
    {
        if (HasInvalidInt(q, "days", "limit")) return Error(400, "invalid_query");
        var days = ClampInt(q, "days", 7, 1, 3650);
        var limit = ClampInt(q, "limit", 50, 1, 1000);
        string? status = null;
        if (q.TryGetValue("status", out var rawStatus))
        {
            status = (rawStatus ?? "").Trim().ToLowerInvariant();
            if (!JobStatus.IsKnown(status)) return Error(400, "invalid_status");
        }
        var jobs = ctx.Store.ReadJobs(days, limit, ctx.LocalNow(), status);
        return Json(new { schemaVersion = 1, count = jobs.Count, jobs });
    }

    /// <summary>v0.97.0：统一节点元数据与能力声明（旧 Windows 不会调用，新客户端据此启用功能）。</summary>
    internal static readonly string[] ReadCapabilities =
    {
        "health", "status", "sessions", "jobs", "job-logs", "history", "policy", "policy-events",
        "gpu", "gpu-leases"
    };

    private static (int, string, string) Meta(NodeWebContext ctx)
    {
        var writes = new List<string>();
        if (!ctx.ReadOnly)
        {
            writes.Add("freeze");
            writes.Add("unfreeze");
            if (ctx.AllowRemoteCancel) writes.Add("job-cancel");
        }
        var name = string.IsNullOrWhiteSpace(ctx.NodeName) ? "node" : ctx.NodeName!.Trim();
        // v0.98.0：为控制面预留稳定契约——节点可用的 cgroup controllers（排序去重）。
        var rawControllers = ctx.CgroupControllersProvider != null
            ? ctx.CgroupControllersProvider()
            : CgroupV2.ReadControllers(ctx.Cgroup?.Root);
        var controllers = (rawControllers ?? Array.Empty<string>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
        return Json(new
        {
            schemaVersion = 1,
            protocolVersion = 2,
            nodeId = string.IsNullOrWhiteSpace(ctx.NodeId) ? null : ctx.NodeId,
            name,
            version = ctx.Version,
            readOnly = ctx.ReadOnly,
            capabilities = ReadCapabilities,
            writeCapabilities = writes,
            controllers,
            startedUtc = ctx.StartedUtc?.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            nowUtc = ctx.UtcNow().ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)
        });
    }

    /// <summary>v0.101.0：只读节点本地 GPU 租约（active + 未过期）；不写盘、不回收。</summary>
    private static (int, string, string) GpuLeases(NodeWebContext ctx)
    {
        var leases = GpuLeaseStore.List(ctx.DataDir, ctx.UtcNow());
        return Json(new { schemaVersion = 1, count = leases.Count, leases });
    }

    /// <summary>v0.98.0：只读 GPU 快照（设备 + 进程归属）；探测不可用返回 200 + available=false。</summary>
    private static (int, string, string) Gpu(NodeWebContext ctx)
    {
        GpuSnapshot snapshot;
        try
        {
            snapshot = (ctx.GpuSnapshotProvider ?? (() => GpuProbe.Collect(null, ctx.Cgroup, ctx.UtcNow)))();
            if (snapshot == null)
                snapshot = UnavailableGpu(ctx.UtcNow(), "gpu probe returned no snapshot");
        }
        catch (Exception ex)
        {
            snapshot = UnavailableGpu(ctx.UtcNow(), "gpu probe failed: " + ex.Message);
        }
        return Json(snapshot);
    }

    private static GpuSnapshot UnavailableGpu(DateTime now, string error) => new()
    {
        SchemaVersion = 1,
        Available = false,
        Tool = GpuProbe.Tool,
        Vendor = GpuProbe.Vendor,
        T = now.ToUniversalTime(),
        Devices = Array.Empty<GpuDevice>(),
        Processes = Array.Empty<GpuProcess>(),
        Error = error
    };

    /// <summary>v0.97.0：只读查看某作业的合并日志尾部（同 CLI logs 形状；id 白名单防路径遍历）。</summary>
    private static (int, string, string) JobLogs(NodeWebContext ctx, Dictionary<string, string> q)
    {
        if (HasInvalidInt(q, "tail")) return Error(400, "invalid_query");
        var tail = ClampInt(q, "tail", 200, 1, 2000);
        var id = q.TryGetValue("id", out var raw) ? (raw ?? "").Trim() : "";
        if (id.Length == 0) return Error(400, "id_required");
        if (!SessionStore.IsValidJobId(id)) return Error(400, "invalid_id");
        var job = ctx.Store.FindJob(id);
        if (job == null) return Error(404, "job_not_found");
        var lines = NodeLog.ReadTail(SessionStore.JobLogPathFor(ctx.DataDir, job.Id), tail);
        return Json(new { schemaVersion = 1, id = job.Id, count = lines.Count, lines });
    }

    /// <summary>v0.97.0：手动远程取消本工具提交的后台作业（需非只读 + web.allowRemoteCancel）。</summary>
    private static (int, string, string) JobCancel(NodeWebContext ctx, string? body)
    {
        if (ctx.ReadOnly) return Error(403, "read_only");
        if (!ctx.AllowRemoteCancel) return Error(403, "remote_cancel_disabled");
        var req = NodeJson.TryDeserialize<JobCancelRequest>(body);
        if (req == null) return Error(400, "bad_json");
        var id = (req.Id ?? "").Trim();
        if (id.Length == 0) return Error(400, "id_required");
        if (!SessionStore.IsValidJobId(id)) return Error(400, "invalid_id");
        var job = ctx.Store.FindJob(id);
        if (job == null) return Error(404, "job_not_found");
        if (JobStatus.IsTerminal(job.Status))
            return (409, JsonContentType, NodeJson.Serialize(new { error = "already_terminal", status = job.Status }));
        var runner = ctx.SystemctlRunner ?? ((f, a) => SystemdCli.Run(f, a, 15000));
        var result = JobCommands.CancelCore(ctx.Store, id, runner, ctx.UtcNow());
        if (!result.Ok)
        {
            var latest = ctx.Store.FindJob(id) ?? result.Job;
            if (latest == null) return Error(404, "job_not_found");
            if (JobStatus.IsTerminal(latest.Status))
                return (409, JsonContentType, NodeJson.Serialize(new { error = "already_terminal", status = latest.Status }));
            return (409, JsonContentType, NodeJson.Serialize(new { error = "cancel_failed", detail = result.Error }));
        }
        var final = result.Job ?? ctx.Store.FindJob(id);
        return Json(new { schemaVersion = 1, id = final?.Id ?? id, status = final?.Status ?? JobStatus.Canceled, job = final });
    }

    private static (int, string, string) History(NodeWebContext ctx, Dictionary<string, string> q)
    {
        if (HasInvalidInt(q, "hours", "limit")) return Error(400, "invalid_query");
        var hours = ClampInt(q, "hours", 1, 1, 720);
        var limit = ClampInt(q, "limit", 240, 1, 5000);
        var snapshots = ctx.Store.ReadRecentSnapshots(hours, limit, ctx.LocalNow());
        return Json(new { schemaVersion = 1, count = snapshots.Count, snapshots });
    }

    private static (int, string, string) Policy(NodeWebContext ctx)
    {
        var config = PolicyConfigFile.Load(ctx.DataDir);
        var report = PolicyActions.BuildReport(ctx.DataDir, ctx.Cgroup, config,
            ctx.Cgroup == null ? "cgroup access unavailable" : null);
        return Json(report);
    }

    private static (int, string, string) PolicyEvents(NodeWebContext ctx, Dictionary<string, string> q)
    {
        if (HasInvalidInt(q, "days", "limit")) return Error(400, "invalid_query");
        var days = ClampInt(q, "days", 7, 1, 3650);
        var limit = ClampInt(q, "limit", 100, 1, 5000);
        var events = ctx.Store.ReadPolicyEvents(days, ctx.LocalNow());
        if (events.Count > limit) events = events.Skip(events.Count - limit).ToList();
        return Json(new { schemaVersion = 1, count = events.Count, events });
    }

    /// <summary>整数 query 参数「给了但不是整数」时应回 400，而不是静默回退默认值（v0.86.0）。</summary>
    private static bool HasInvalidInt(Dictionary<string, string> q, params string[] keys)
        => keys.Any(k => q.TryGetValue(k, out var raw)
            && !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _));

    private static (int, string, string) Freeze(NodeWebContext ctx, string? body)
    {
        if (ctx.ReadOnly) return Error(403, "read_only");
        if (ctx.Cgroup == null) return Error(503, "cgroup_unavailable");
        var req = NodeJson.TryDeserialize<FreezeRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.Group)) return Error(400, "group_required");
        var group = req.Group.Trim().ToLowerInvariant();
        if (!SystemdRunArgs.IsValidGroupName(group)) return Error(400, "invalid_group");
        var report = PolicyActions.Apply(ctx.Cgroup, ctx.Store, freeze: true, group, all: false,
            req.Reason, dryRun: false, ctx.UtcNow(), ctx.LocalNow());
        // v0.84.0（R-06）：写失败不能返回 200 让调用方以为成功。
        if (PolicyActions.HasErrors(report)) return ApplyFailed(report);
        return Json(report);
    }

    private static (int, string, string) Unfreeze(NodeWebContext ctx, string? body)
    {
        if (ctx.ReadOnly) return Error(403, "read_only");
        if (ctx.Cgroup == null) return Error(503, "cgroup_unavailable");
        var req = NodeJson.TryDeserialize<UnfreezeRequest>(body);
        if (req == null) return Error(400, "bad_json");
        var group = string.IsNullOrWhiteSpace(req.Group) ? null : req.Group.Trim().ToLowerInvariant();
        if (!req.All && group == null) return Error(400, "group_required");
        if (group != null && !SystemdRunArgs.IsValidGroupName(group)) return Error(400, "invalid_group");
        var report = PolicyActions.Apply(ctx.Cgroup, ctx.Store, freeze: false, group, req.All,
            reason: "manual", dryRun: false, ctx.UtcNow(), ctx.LocalNow(),
            includeOrphans: req.IncludeOrphans);
        if (PolicyActions.HasErrors(report)) return ApplyFailed(report);
        return Json(report);
    }

    /// <summary>写操作部分失败：409 + 完整报告，客户端据此显示具体失败项（v0.84.0）。</summary>
    private static (int, string, string) ApplyFailed(PolicyActionReport report)
        => (409, JsonContentType, NodeJson.Serialize(new { error = "apply_failed", report }));

    private static int ClampInt(Dictionary<string, string> q, string key, int fallback, int min, int max)
        => q.TryGetValue(key, out var raw) &&
           int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, min, max)
            : fallback;

    private static (int, string, string) Json<T>(T value)
        => (200, JsonContentType, NodeJson.Serialize(value));

    private static (int, string, string) Error(int status, string code)
        => (status, JsonContentType, NodeJson.Serialize(new { error = code }));

    private static (int, string, string) MethodNotAllowed() => Error(405, "method_not_allowed");
}
