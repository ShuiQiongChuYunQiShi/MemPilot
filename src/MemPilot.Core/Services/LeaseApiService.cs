using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 租约 API（v0.7.0 M1）：本地 HTTP 服务，AI 任务在开跑前申请内存、结束后归还。
///
/// 安全边界：只绑 127.0.0.1 + Bearer 令牌（令牌落盘 lease-token.txt，设置页可见/可重新生成）。
/// 不用 HttpListener（要 URLACL）也不上 ASP.NET——TcpListener 手写最小 HTTP，
/// 应答一律 Connection: close，四个端点够用且零依赖。
///
/// 端点（全部要求 Authorization: Bearer &lt;token&gt;）：
///   GET    /api/status      → 版本/内存/提交/是否有活跃租约
///   POST   /api/lease       → 申请 {targetAvailableGb, ttlSeconds, requester}；单活跃，冲突 409
///   GET    /api/lease       → 当前租约状态
///   DELETE /api/lease/{id}  → 归还
///
/// 软策略只做：清低优先级备用列表 + 压缩"安全子集"（绝不碰工作/游戏/前台/忙碌进程），
/// 返回**实测达成量**而非承诺量；显存无法凭空释放，/api/status 如实报告当前显存。
/// </summary>
public sealed class LeaseApiService : IDisposable
{
    private readonly Func<SystemMemoryInfo> _mem;
    private readonly Func<LeaseRequest, LeasePolicy, (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended)> _reliefExecutor;
    private readonly LeaseManager _manager;
    private readonly Func<string> _token;
    private readonly Func<int> _port;
    /// <summary>零动作预演（v0.23.0）。null = App 层没接，`POST /api/plan` 返回 503 而不是假装成功。</summary>
    private readonly Func<LeaseRequest, LeasePolicy, LeasePlan>? _planExecutor;
    /// <summary>根进程身份解析（v0.69.0）：由宿主从进程快照读取 startTime，不接受客户端自报。</summary>
    private readonly Func<int, DateTime?>? _resolveRequesterStartTime;
    /// <summary>
    /// 项目身份规范化（v0.72.0）：由宿主注入（例如外部项目清单的 CanonicalizeProject）。
    /// 命中外部项目 id → 规范 id；未命中 → 原样自由字符串（向后兼容）。null = 仅做 NormalizeProject。
    /// </summary>
    private readonly Func<string?, string?>? _canonicalizeProject;
    /// <summary>
    /// 预算作用域解析（v0.93.0）：由宿主注入（PolicyStore 项目规则 > 外部清单 memoryBudgetMb；
    /// 应用规则按 requesterPid 映像匹配）。null = 不评估预算（旧行为）。
    /// </summary>
    private readonly Func<LeaseRequest, IReadOnlyList<LeaseBudgetScope>>? _budgetResolver;
    /// <summary>v0.99.0：优先级解析（未显式传 priority 时按项目/应用规则补齐；null = 不解析）。</summary>
    private readonly Func<LeaseRequest, int?>? _priorityResolver;
    /// <summary>v0.99.0：影子租约提供者（null = /api/shadows 503）。</summary>
    private readonly Func<IReadOnlyList<ShadowLease>>? _shadowProvider;
    /// <summary>v0.100.0：三域资源治理快照提供者（null = /api/resources 503）。</summary>
    private readonly Func<ResourceGovernanceSnapshot?>? _resourceProvider;
    private DateTime _lastServiceMaintainUtc;
    /// <summary>最近预演注册表（v0.93.0）：planId → 预演摘要 + 请求指纹；有界内存，30 分钟过期。</summary>
    private readonly Dictionary<string, RecentPlan> _recentPlans = new(StringComparer.Ordinal);
    private readonly object _plansLock = new();
    private const int MaxRecentPlans = 256;
    private static readonly TimeSpan PlanRetention = TimeSpan.FromMinutes(30);

    private sealed record RecentPlan(
        string PlanId, string Fingerprint, bool Feasible, double ProjectedAvailableGb,
        double ShortfallGb, string ProjectionBasis, int WouldSuspendCount, int ExcludedTotal,
        DateTime GeneratedUtc, DateTime CreatedUtc);

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    /// <summary>v0.94.0：SSE 独立并发上限（不占 64 普通连接槽，避免长连接饿死普通请求）。</summary>
    public const int MaxSseConnections = 8;
    /// <summary>v0.94.0：事件长轮询并发等待上限（超出立即返回，不占住连接槽）。</summary>
    public const int MaxEventWaiters = 16;
    public const int MaxEventWaitSeconds = 30;
    public const int MaxEventLimit = 500;
    public const int DefaultEventLimit = 100;
    private static readonly TimeSpan SseMaxDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SseHeartbeat = TimeSpan.FromSeconds(15);
    private readonly SemaphoreSlim _sseSlots = new(MaxSseConnections, MaxSseConnections);
    private readonly SemaphoreSlim _eventWaitSlots = new(MaxEventWaiters, MaxEventWaiters);
    private int _sseConnections;

    /// <summary>节点标识（默认 machineName；事件存储配置了 NodeId 时以存储为准）。</summary>
    public string NodeId { get; set; } = Environment.MachineName;
    private string EffectiveNodeId => _manager.Events?.NodeId ?? NodeId;

    /// <summary>
    /// 对外 JSON 一律 camelCase（调用方是 AI 脚本，习惯 JS 风格）。
    /// PropertyNameCaseInsensitive 必须开：否则请求里的 "policy"/"targetAvailableGb" 匹配不到属性，
    /// 会静默回落成默认值（v0.8.0 实测踩到：hard 策略被解析成 soft）。
    /// </summary>
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public LeaseManager Manager => _manager;
    public bool Running => _listener != null;
    /// <summary>
    /// 上次启动失败的原因（空 = 正常）。v0.10.0 新增：
    /// 旧实现 `_listener.Start()` 不捕获异常，端口被占时异常会一路抛到 `async void Loaded`，
    /// 给第一次启动的陌生用户弹一个"未处理异常"模态框——而他根本不知道租约 API 是什么。
    /// </summary>
    public string LastError { get; private set; } = "";
    /// <summary>实际监听端口（测试用 port=0 时由它回读）。</summary>
    public int BoundPort { get; private set; }

    public LeaseApiService(
        Func<SystemMemoryInfo> mem,
        Func<LeaseRequest, LeasePolicy, (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended)> reliefExecutor,
        LeaseManager manager,
        Func<string> token,
        Func<int> port,
        Func<LeaseRequest, LeasePolicy, LeasePlan>? planExecutor = null,
        Func<int, DateTime?>? resolveRequesterStartTime = null,
        Func<string?, string?>? canonicalizeProject = null,
        Func<LeaseRequest, IReadOnlyList<LeaseBudgetScope>>? budgetResolver = null,
        Func<LeaseRequest, int?>? priorityResolver = null,
        Func<IReadOnlyList<ShadowLease>>? shadowProvider = null,
        Func<ResourceGovernanceSnapshot?>? resourceProvider = null)
    {
        _mem = mem;
        _reliefExecutor = reliefExecutor;
        _manager = manager; _token = token; _port = port;
        _planExecutor = planExecutor;
        _resolveRequesterStartTime = resolveRequesterStartTime;
        _canonicalizeProject = canonicalizeProject;
        _budgetResolver = budgetResolver;
        _priorityResolver = priorityResolver;
        _shadowProvider = shadowProvider;
        _resourceProvider = resourceProvider;
    }

    /// <summary>由宿主从快照解析申请方根启动时间；不可得时返回 null（不信任客户端字段）。</summary>
    private void EnrichRequesterIdentity(LeaseRequest req)
    {
        if (req.RequesterPid <= 0 || _resolveRequesterStartTime == null)
        {
            req.RequesterStartTime = null;
            return;
        }
        try { req.RequesterStartTime = _resolveRequesterStartTime(req.RequesterPid)?.ToUniversalTime(); }
        catch { req.RequesterStartTime = null; }
    }

    /// <summary>项目身份规范化（v0.72.0）：命中外部项目 id（忽略大小写）→ 规范 id；未命中保留自由字符串。</summary>
    private void CanonicalizeProject(LeaseRequest req)
    {
        try
        {
            req.Project = _canonicalizeProject != null
                ? _canonicalizeProject(req.Project)
                : LeaseManager.NormalizeProject(req.Project);
        }
        catch
        {
            req.Project = LeaseManager.NormalizeProject(req.Project);   // 解析器故障不阻断租约
        }
    }

    /// <summary>预算作用域解析（v0.93.0）：宿主注入；解析器故障不阻断租约（视为无预算）。</summary>
    private void ResolveBudgets(LeaseRequest req)
    {
        try { req.BudgetScopes = _budgetResolver?.Invoke(req) ?? Array.Empty<LeaseBudgetScope>(); }
        catch { req.BudgetScopes = Array.Empty<LeaseBudgetScope>(); }
    }

    /// <summary>v0.99.0：优先级解析（仅当请求未显式带 priority 时生效；故障不阻断租约）。</summary>
    private void ResolvePriority(LeaseRequest req)
    {
        if (req.PrioritySpecified || _priorityResolver == null) return;
        try
        {
            var resolved = _priorityResolver(req);
            if (resolved is { } p) req.Priority = LeaseManager.ClampPriority(p);
        }
        catch { /* 解析器故障不阻断租约 */ }
    }

    private static (int status, string json) AdmissionRejectedResponse(LeaseAdmissionEvaluation eval)
        => (409, JsonSerializer.Serialize(new
        {
            error = eval.Code ?? "lease_admission_rejected",
            detail = eval.Detail ?? "",
            admission = eval,
            retryAfterSeconds = 5
        }, Json));

    /// <summary>注册一次预演（v0.93.0）：供后续 planId 关联验证链；有界内存，30 分钟过期。</summary>
    private void RegisterPlan(LeaseRequest req, LeasePlan plan, DateTime nowUtc)
    {
        lock (_plansLock)
        {
            foreach (var kv in _recentPlans.ToList())
                if (nowUtc - kv.Value.CreatedUtc > PlanRetention) _recentPlans.Remove(kv.Key);
            _recentPlans[plan.PlanId] = new RecentPlan(
                plan.PlanId, LeaseQueuePolicy.Fingerprint(req), plan.Feasible,
                plan.ProjectedAvailableGb, plan.ShortfallGb, plan.ProjectionBasis ?? "",
                plan.WouldSuspend?.Count ?? 0, plan.Excluded?.Total ?? 0,
                plan.GeneratedUtc, nowUtc);
            while (_recentPlans.Count > MaxRecentPlans)
            {
                var oldest = _recentPlans.Values.OrderBy(p => p.CreatedUtc).First();
                _recentPlans.Remove(oldest.PlanId);
            }
        }
    }

    /// <summary>解析可选 planId：空 = 不关联；未知/过期 → plan_not_found；指纹不一致 → plan_mismatch。</summary>
    private (LeasePlanLink? link, string? error) ResolvePlanLink(LeaseRequest req, DateTime nowUtc)
    {
        var raw = (req.PlanId ?? "").Trim();
        if (raw.Length == 0) return (null, null);
        RecentPlan? found = null;
        lock (_plansLock)
        {
            foreach (var kv in _recentPlans.ToList())
                if (nowUtc - kv.Value.CreatedUtc > PlanRetention) _recentPlans.Remove(kv.Key);
            _recentPlans.TryGetValue(raw, out found);
        }
        if (found == null) return (null, "plan_not_found");
        if (!string.Equals(found.Fingerprint, LeaseQueuePolicy.Fingerprint(req), StringComparison.Ordinal))
            return (null, "plan_mismatch");
        return (new LeasePlanLink
        {
            PlanId = found.PlanId, Status = "matched", Feasible = found.Feasible,
            ProjectedAvailableGb = found.ProjectedAvailableGb, ShortfallGb = found.ShortfallGb,
            ProjectionBasis = found.ProjectionBasis, WouldSuspendCount = found.WouldSuspendCount,
            ExcludedTotal = found.ExcludedTotal, GeneratedUtc = found.GeneratedUtc
        }, null);
    }

    private static (int status, string json) BudgetRejectedResponse(LeaseBudgetEvaluation eval)
        => (409, JsonSerializer.Serialize(new
        {
            error = "lease_budget_exceeded",
            detail = "lease target exceeds configured project/app budget",
            scopes = eval.Scopes,
            retryAfterSeconds = 5
        }, Json));

    private static bool IsFailedRelief(LeaseReliefResult? relief)
        => relief != null && (string.Equals(relief.Action, "failed", StringComparison.OrdinalIgnoreCase)
                              || !string.IsNullOrEmpty(relief.Error));

    /// <summary>
    /// 启动监听。返回 false 表示没起来（端口占用等），原因见 <see cref="LastError"/>。
    /// **绝不抛异常**——调用方在 UI 加载路径上，异常会变成模态崩溃框。
    /// </summary>
    public bool Start()
    {
        Stop();
        LastError = "";
        int port = 0;
        try
        {
            port = _port();
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
            var ct = _cts.Token;
            Task.Run(() => AcceptLoopAsync(ct), ct);
            // v0.92.0：队列泵——串行派发排队请求（queued → reserving → active）。
            Task.Run(() => QueueLoopAsync(ct), ct);
            return true;
        }
        catch (SocketException ex)
        {
            LastError = $"端口 {port} 无法监听（{(ex.SocketErrorCode == SocketError.AddressAlreadyInUse ? "已被其他程序占用" : ex.SocketErrorCode.ToString())}）";
            break_down();
            return false;
        }
        catch (Exception ex)
        {
            LastError = $"租约 API 启动失败：{ex.Message}";
            break_down();
            return false;
        }

        void break_down()
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }
    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch { continue; }
            // v0.57.0：连接数上限。旧实现每个连接一个无限任务，同用户进程可耗尽线程/句柄。
            if (!_slots.Wait(0)) { try { client.Close(); } catch { } continue; }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    /// <summary>
    /// 同时在处理的连接上限（v0.57.0；v0.92.0 32 → 64）。
    /// 排队长轮询会占住连接槽，必须给 GET /api/queue、取消、status 等普通请求留余量
    /// （队列长度上限 32 < 64，至少一半槽位永远空给非排队请求）。
    /// </summary>
    private const int MaxConcurrentConnections = 64;
    /// <summary>单个请求的读取时限（v0.57.0）：stream.ReadTimeout 只对同步读生效，ReadAsync 靠这个。</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    /// <summary>响应写入时限（与长轮询等待解耦：等待可以很久，写响应仍必须快）。</summary>
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(15);
    private readonly SemaphoreSlim _slots = new(MaxConcurrentConnections, MaxConcurrentConnections);

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        bool slotHeld = true;
        try
        {
            using var stream = client.GetStream();
            stream.ReadTimeout = 5000;
            // 读请求时限：慢速发送 header 的客户端不能长期占住一个任务（等待/腾挪不受此限）。
            string method, path, body, auth, idemHeader, lastEventId;
            using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                readCts.CancelAfter(RequestTimeout);
                (method, path, body, auth, idemHeader, lastEventId) = await ReadRequestAsync(stream, readCts.Token);
            }
            // v0.94.0：SSE 事件流是长连接（独立并发上限/心跳/最长 10 分钟），不走"一请求一响应"。
            if (method == "GET" && IsEventStreamPath(path))
            {
                // v0.103.0：SSE 不再占普通连接槽（独立上限 8）；否则 8 条长连接会永久吞掉 64 槽中的 8 个。
                slotHeld = false;
                try { _slots.Release(); } catch { }
                await HandleEventStreamAsync(client, stream, path, auth, lastEventId, ct).ConfigureAwait(false);
                return;
            }
            // v0.92.0：长轮询等待在 RouteAsync 内完成；等待期间用非阻塞 Poll 探测断连，
            // 客户端断开则取消排队项（不留"授予了但没人要"的幽灵租约）。
            var (status, payload) = await RouteAsync(method, path, body, auth, idemHeader, ct,
                () => IsClientGone(client)).ConfigureAwait(false);
            if (status == 0) return;   // 客户端已断开/服务停止：不写响应
            using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            writeCts.CancelAfter(WriteTimeout);
            await WriteResponseAsync(stream, status, payload, writeCts.Token);
        }
        catch { /* 断连/超时：下一个请求继续 */ }
        finally
        {
            if (slotHeld) { try { _slots.Release(); } catch { } }
        }
    }

    /// <summary>v0.103.0：常量时间比较 Bearer token（与 Node Web 侧一致，避免时序侧信道）。</summary>
    private bool IsAuthorized(string? authHeader)
    {
        var expected = Encoding.UTF8.GetBytes("Bearer " + _token());
        var actual = Encoding.UTF8.GetBytes(authHeader ?? "");
        return actual.Length == expected.Length
            && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>非阻塞探测客户端是否已断开（等待排队期间调用；已断开 → 取消排队项）。</summary>
    private static bool IsClientGone(TcpClient client)
    {
        try
        {
            var s = client.Client;
            if (s == null) return true;
            return s.Poll(0, SelectMode.SelectRead) && s.Available == 0;
        }
        catch { return true; }
    }

    /// <summary>请求体上限：超过按 400 处理，避免恶意客户端把内存吃满。</summary>
    private const int MaxRequestBytes = 1024 * 1024;

    private static async Task<(string method, string path, string body, string auth, string idempotencyKey, string lastEventId)> ReadRequestAsync(
        NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        int headEnd = -1;
        int contentLength = 0;

        // v0.23.0 修偶发 400：旧实现只 ReadAsync 一次，假设 header 与 body 在同一个
        // TCP 段里到达。实测约 1/3 的请求 body 落在第二次读（lease-demo.py 连跑 3 次复现
        // 1 次），于是 Deserialize("") 抛异常 → 400 bad_json——调用方会误判成"参数错"
        // 并放弃重试。改为按 Content-Length 读满；header 用 ASCII 解、body 用 UTF-8 解，
        // 避免分段解码切断中文 requester 的多字节字符。
        while (ms.Length < MaxRequestBytes)
        {
            int read = await stream.ReadAsync(buffer, ct);
            if (read <= 0) break;
            ms.Write(buffer, 0, read);

            if (headEnd < 0)
            {
                headEnd = IndexOfHeaderEnd(ms.GetBuffer(), (int)ms.Length);
                if (headEnd >= 0)
                    contentLength = ParseContentLength(ms.GetBuffer(), headEnd);
            }
            if (headEnd >= 0 && ms.Length >= headEnd + 4 + contentLength) break;
        }

        var all = ms.GetBuffer();
        int total = (int)ms.Length;
        var head = headEnd < 0
            ? Encoding.ASCII.GetString(all, 0, total)
            : Encoding.ASCII.GetString(all, 0, headEnd);

        var lines = head.Split("\r\n");
        var first = lines.FirstOrDefault() ?? "";
        var parts = first.Split(' ');
        var method = parts.Length > 0 ? parts[0] : "";
        var rawPath = parts.Length > 1 ? parts[1] : "/";
        var path = rawPath.TrimEnd('/');
        if (path.Length == 0) path = "/";
        string auth = "";
        string idemKey = "";
        string lastEventId = "";
        foreach (var line in lines.Skip(1))
        {
            if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                auth = line["Authorization:".Length..].Trim();
            else if (line.StartsWith("Idempotency-Key:", StringComparison.OrdinalIgnoreCase))
                idemKey = line["Idempotency-Key:".Length..].Trim();
            else if (line.StartsWith("Last-Event-ID:", StringComparison.OrdinalIgnoreCase))
                lastEventId = line["Last-Event-ID:".Length..].Trim();
        }

        // v0.57.0：明确拒绝 chunked，而不是把它当成空 body 再报 bad_json。
        var headText = Encoding.ASCII.GetString(all, 0, headEnd < 0 ? total : headEnd);
        if (headText.Contains("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase)
            && headText.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            return ("__CHUNKED__", "/", "", auth, idemKey, lastEventId);

        int bodyStart = headEnd < 0 ? total : Math.Min(total, headEnd + 4);
        int bodyLen = Math.Max(0, total - bodyStart);
        var body = bodyLen > 0 ? Encoding.UTF8.GetString(all, bodyStart, bodyLen) : "";
        return (method, path, body, auth, idemKey, lastEventId);
    }

    /// <summary>找 header 结束的 \r\n\r\n，返回其起始下标（找不到 -1）。</summary>
    private static int IndexOfHeaderEnd(byte[] buf, int length)
    {
        for (int i = 0; i + 3 < length; i++)
            if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                return i;
        return -1;
    }

    /// <summary>从 header 文本里取 Content-Length（缺失/非法视为 0，钳到上限）。</summary>
    private static int ParseContentLength(byte[] buf, int headEnd)
    {
        var head = Encoding.ASCII.GetString(buf, 0, headEnd);
        foreach (var line in head.Split("\r\n"))
        {
            if (!line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) continue;
            if (int.TryParse(line["Content-Length:".Length..].Trim(), out var n) && n > 0)
                return Math.Min(n, MaxRequestBytes);
        }
        return 0;
    }

    private async Task<(int status, string json)> RouteAsync(string method, string path, string body,
        string authHeader, string idempotencyHeader, CancellationToken ct, Func<bool>? clientGone)
    {
        // v0.57.0：chunked 请求体不被支持——明确说清，而不是解析成空 body。
        if (method == "__CHUNKED__")
            return (411, """{"error":"length_required","detail":"chunked request bodies are not supported; send Content-Length"}""");
        if (!path.StartsWith("/api", StringComparison.Ordinal))
            return (404, """{"error":"not_found"}""");
        if (!IsAuthorized(authHeader))
        {
            // v0.57.0：文档承诺过 401 会留诊断，旧实现没有任何 Diag 调用。
            Helpers.Diag.Record("lease:auth", "401：Bearer 令牌不匹配");
            return (401, """{"error":"unauthorized"}""");
        }

        var now = DateTime.UtcNow;

        if (method == "GET" && path == "/api/status")
        {
            var mem = _mem();
            // v0.60.0：多租约。`leases` 是完整列表；`lease`/`leaseActive` 保留给旧客户端，
            // 其中 `lease` 是最高优先级那个（文档明确：不保证是你自己的）。
            var leases = _manager.List(now);
            var lease = leases.FirstOrDefault();
            var queue = _manager.QueueSnapshot(now);
            double? cf = mem.TotalCommitLimitBytes > 0
                ? (mem.TotalCommitLimitBytes - mem.TotalCommittedBytes) * 100.0 / mem.TotalCommitLimitBytes : null;
            var caps = new List<string>
            {
                "lease", "lease.renew", "lease.multi", "lease.priority", "lease.project",
                "lease.queue", "lease.idempotency",   // v0.92.0
                "lease.budget", "lease.evidence", "lease.ledger",   // v0.93.0
                "lease.events", "lease.sse", "lease.schema", "lease.task-schema",   // v0.94.0
                "lease.domains", "lease.resources", "lease.service"   // v0.99.0
            };
            // v0.72.0：project 命中外部项目清单 id 时会被规范化为清单里的规范 Id（未知字符串保留）。
            if (_canonicalizeProject != null) caps.Add("lease.project-canonical");
            if (_planExecutor != null)
            {
                caps.Add("lease.plan");
                caps.Add("lease.plan-link");   // v0.93.0：planId 关联只在预演能力可用时存在
            }
            if (_shadowProvider != null) caps.Add("lease.shadows");   // v0.99.0
            if (_resourceProvider != null) caps.Add("resources");   // v0.100.0：三域资源治理
            return (200, JsonSerializer.Serialize(new
            {
                version = UpdateService.CurrentVersion,
                availableGb = Math.Round(mem.AvailablePhysicalBytes / 1073741824.0, 2),
                totalGb = Math.Round(mem.TotalPhysicalBytes / 1073741824.0, 2),
                commitFreePct = cf is { } v ? Math.Round(v, 1) : (double?)null,
                leaseActive = leases.Count > 0,
                // v0.23.0：能力发现。agent 先看这个再决定调什么，避免"试了才知道不支持"。
                capabilities = caps,
                limits = new
                {
                    minTargetGb = 0.5,
                    maxTtlSeconds = LeaseManager.MaxTtlSeconds,
                    maxSuspendCount = LeaseHardPlanner.MaxSuspendCount,
                    maxQueueWaitSeconds = LeaseManager.MaxQueueWaitSeconds,
                    maxQueueLength = LeaseManager.MaxQueueLength,
                    ledgerMaxEntries = LeaseLedgerStore.MaxEntries,
                    ledgerRetentionDays = LeaseLedgerStore.RetentionDays,
                    eventsMaxEntries = LeaseEventStore.MaxEntries,
                    eventsRetentionDays = LeaseEventStore.RetentionDays,
                    maxEventWaitSeconds = MaxEventWaitSeconds,
                    maxEventLimit = MaxEventLimit,
                    maxSseConnections = MaxSseConnections,
                    maxEventWaiters = MaxEventWaiters
                },
                schemaVersion = UnifiedSchema.Version,
                nodeId = EffectiveNodeId,
                eventsLatestCursor = _manager.Events?.LatestCursor ?? LeaseEvents.CursorOf(0),
                sseConnections = Volatile.Read(ref _sseConnections),
                queueLength = queue.Count,
                ledgerEntries = _manager.Ledger?.Count ?? 0,
                leases,
                lease
            }, Json));
        }

        if (method == "POST" && path == "/api/plan")
        {
            LeaseRequest? planReq;
            try { planReq = JsonSerializer.Deserialize<LeaseRequest>(body, Json); }
            catch { return (400, """{"error":"bad_json"}"""); }
            if (planReq == null || planReq.TargetAvailableGb <= 0)
                return (400, """{"error":"targetAvailableGb must be > 0"}""");
            if (planReq.RequesterPid < 0)
                return (400, """{"error":"requesterPid must be >= 0"}""");
            var planResourceError = LeaseResourceAdmission.Validate(planReq);
            if (planResourceError != null)
                return (400, JsonSerializer.Serialize(new { error = planResourceError }, Json));
            if (_planExecutor == null)
                return (503, """{"error":"plan_unavailable"}""");   // 不假装成功

            EnrichRequesterIdentity(planReq);
            CanonicalizeProject(planReq);
            ResolvePriority(planReq);
            planReq.TaskId = LeaseManager.NormalizeTaskId(planReq.TaskId);
            ResolveBudgets(planReq);
            var planPolicy = string.Equals(planReq.Policy, "hard", StringComparison.OrdinalIgnoreCase)
                ? LeasePolicy.Hard : LeasePolicy.Soft;
            var plan = _planExecutor(planReq, planPolicy);
            // v0.99.0：资源准入评估（CPU/GPU）；不满足时整体 feasible=false（memoryFeasible 保留内存原判）。
            var memoryFeasible = plan.Feasible;
            plan.MemoryFeasible = memoryFeasible;
            plan.Admission = _manager.EvaluateAdmission(planReq, now);
            plan.Feasible = memoryFeasible && (plan.Admission?.Ok ?? true);
            // v0.93.0：预演 id + 预算评估 + 注册表（供 POST /api/lease 的 planId 关联验证链）
            plan.PlanId = Guid.NewGuid().ToString("N")[..12];
            plan.GeneratedUtc = now;
            plan.Budget = _manager.EvaluateBudget(planReq, now);
            RegisterPlan(planReq, plan, now);
            return (200, JsonSerializer.Serialize(plan, Json));
        }

        // v0.92.0：POST /api/lease 支持服务端排队（waitSeconds 长轮询）与幂等键；逻辑见 HandleLeasePostAsync。
        if (method == "POST" && path == "/api/lease")
            return await HandleLeasePostAsync(body, idempotencyHeader, ct, clientGone).ConfigureAwait(false);

        // v0.94.0：游标事件流（after 缺省 → 最近 limit 条；waitSeconds>0 长轮询）。
        if (method == "GET" && (path == "/api/events"
            || path.StartsWith("/api/events?", StringComparison.OrdinalIgnoreCase)))
            return await HandleEventsGetAsync(path, ct, clientGone).ConfigureAwait(false);

        // v0.99.0：影子租约只读视图（provider 未注入 503；含 yieldSuggestions）。
        if (method == "GET" && path == "/api/shadows")
        {
            if (_shadowProvider == null) return (503, """{"error":"shadows_unavailable"}""");
            IReadOnlyList<ShadowLease> shadows;
            try { shadows = _shadowProvider() ?? Array.Empty<ShadowLease>(); }
            catch { shadows = Array.Empty<ShadowLease>(); }
            var yield = _manager.YieldSuggestions(now);
            return (200, JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                generatedUtc = now,
                count = shadows.Count,
                shadows,
                yieldSuggestions = yield.Select(YieldSuggestionDto).ToList(),
                limits = new { maxQueueWaitSeconds = LeaseManager.MaxQueueWaitSeconds }
            }, Json));
        }

        // v0.100.0：三域资源治理只读视图（provider 未注入 503）。
        if (method == "GET" && path == "/api/resources")
        {
            if (_resourceProvider == null) return (503, """{"error":"resources_unavailable"}""");
            ResourceGovernanceSnapshot? snap;
            try { snap = _resourceProvider(); }
            catch { snap = null; }
            if (snap == null) return (503, """{"error":"resources_unavailable"}""");
            if (string.IsNullOrEmpty(snap.NodeId)) snap.NodeId = EffectiveNodeId;
            return (200, JsonSerializer.Serialize(snap, Json));
        }

        // v0.94.0：统一 Lease/Task/Resource schema 描述（跨机发现用）。
        if (method == "GET" && path == "/api/schema")
            return (200, JsonSerializer.Serialize(
                UnifiedSchema.Describe(EffectiveNodeId, UpdateService.CurrentVersion, now), Json));

        // v0.92.0：队列只读视图 + 当前腾挪 holder + 让位建议（只读）+ 最近排队记录。
        if (method == "GET" && path == "/api/queue")
        {
            var queue = _manager.QueueSnapshot(now);
            var holder = _manager.CurrentReserving(now);
            var yield = _manager.YieldSuggestions(now);
            var recent = _manager.RecentQueue();
            return (200, JsonSerializer.Serialize(new
            {
                entries = queue.Select(QueueEntryDto).ToList(),
                holder = HolderDto(holder, now),
                yieldSuggestions = yield.Select(YieldSuggestionDto).ToList(),
                recent,
                limits = new
                {
                    maxWaitSeconds = LeaseManager.MaxQueueWaitSeconds,
                    maxQueueLength = LeaseManager.MaxQueueLength
                },
                generatedUtc = now
            }, Json));
        }

        // v0.92.0：取消排队项（只影响尚未开始腾挪的 queued 项；活跃租约请走 DELETE /api/lease/{id}）。
        if (method == "DELETE" && path.StartsWith("/api/queue/"))
        {
            var queueId = path["/api/queue/".Length..];
            if (string.IsNullOrEmpty(queueId)) return (404, """{"error":"not_found_or_not_queued"}""");
            var cancelled = _manager.CancelQueued(queueId, now);
            return cancelled == null
                ? (404, """{"error":"not_found_or_not_queued"}""")
                : (200, JsonSerializer.Serialize(cancelled, Json));
        }

        // v0.93.0：只读账本导出端点（新→旧，limit 1–1000 钳制）。
        if (method == "GET" && (path == "/api/leases/ledger"
            || path.StartsWith("/api/leases/ledger?", StringComparison.OrdinalIgnoreCase)))
        {
            int limit = ParseLimit(QueryValue(path, "limit"), 100);
            var ledger = _manager.Ledger;
            var ledgerEntries = ledger?.Query(limit) ?? (IReadOnlyList<LeaseEvidenceEntry>)Array.Empty<LeaseEvidenceEntry>();
            return (200, JsonSerializer.Serialize(new
            {
                schemaVersion = LeaseLedgerStore.SchemaVersion,
                generatedUtc = now,
                total = ledger?.Count ?? 0,
                entries = ledgerEntries
            }, Json));
        }

        // v0.93.0：租约/排队证据（活跃/排队实时派生；终态从账本或队列终态快照读取）。
        if (method == "GET" && path.StartsWith("/api/lease/", StringComparison.Ordinal)
            && path.EndsWith("/evidence", StringComparison.OrdinalIgnoreCase))
        {
            var evidenceId = path["/api/lease/".Length..^"/evidence".Length];
            if (string.IsNullOrEmpty(evidenceId)) return (404, """{"error":"not_found"}""");
            var live = _manager.FindById(evidenceId);
            if (live != null)
                return (200, JsonSerializer.Serialize(LeaseVerification.ToLiveEntry(live, now), Json));
            var queueResult = _manager.FindQueueResult(evidenceId);
            if (queueResult != null)
                return (200, JsonSerializer.Serialize(
                    LeaseVerification.ToEntry(queueResult, "queue", queueResult.State, null, now), Json));
            var ledgerHit = _manager.Ledger?.Find(evidenceId);
            if (ledgerHit != null) return (200, JsonSerializer.Serialize(ledgerHit, Json));
            return (404, """{"error":"not_found"}""");
        }

        if (method == "GET" && path == "/api/leases")
            return (200, JsonSerializer.Serialize(_manager.List(now), Json));

        if (method == "GET" && path == "/api/lease")
        {
            var lease = _manager.Current(now);
            return lease == null ? (404, """{"error":"no_lease"}""") : (200, JsonSerializer.Serialize(lease, Json));
        }

        if (method == "POST" && path.StartsWith("/api/lease/") && path.EndsWith("/renew", StringComparison.OrdinalIgnoreCase))
        {
            var renewId = path["/api/lease/".Length..^"/renew".Length];
            if (string.IsNullOrEmpty(renewId)) return (404, """{"error":"not_found"}""");

            LeaseRequest? renewReq;
            try { renewReq = JsonSerializer.Deserialize<LeaseRequest>(body, Json); }
            catch { return (400, """{"error":"bad_json"}"""); }

            var (renewed, justExpired) = _manager.Renew(renewId, renewReq?.TtlSeconds ?? 0, now);
            if (justExpired)
                // 410 与 404 分开：410 告诉调用方"这个租约存在过、已经过期、只能重申请"
                return (410, """{"error":"expired"}""");
            return renewed == null
                ? (404, """{"error":"not_found_or_expired"}""")
                : (200, JsonSerializer.Serialize(renewed, Json));
        }

        if (method == "DELETE" && path.StartsWith("/api/lease/"))
        {
            var id = path["/api/lease/".Length..];
            var released = _manager.Release(id, now);
            return released == null ? (404, """{"error":"not_found_or_expired"}""") : (200, JsonSerializer.Serialize(released, Json));
        }

        return (404, """{"error":"not_found"}""");
    }

    private static string? QueryValue(string path, string name)
    {
        var q = path.IndexOf('?');
        if (q < 0 || q + 1 >= path.Length) return null;
        foreach (var part in path[(q + 1)..].Split('&'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && string.Equals(kv[0], name, StringComparison.OrdinalIgnoreCase))
            {
                try { return Uri.UnescapeDataString(kv[1]); } catch { return kv[1]; }
            }
        }
        return null;
    }

    private static int ParseLimit(string? raw, int fallback)
        => int.TryParse(raw, out var n) ? Math.Clamp(n, 1, LeaseLedgerStore.MaxEntries) : fallback;

    private static int ParseIntQuery(string path, string name, int fallback, int min, int max)
        => int.TryParse(QueryValue(path, name), out var n) ? Math.Clamp(n, min, max) : fallback;

    private static IReadOnlyList<string>? ParseTypes(string path)
    {
        var raw = QueryValue(path, "types");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var list = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return list.Count == 0 ? null : list;
    }

    private static string EventsResponse(LeaseEventStore store, IReadOnlyList<LeaseEventEntry> events,
        long cursorSeq, DateTime nowUtc) => JsonSerializer.Serialize(new
    {
        schemaVersion = LeaseEventStore.SchemaVersion,
        generatedUtc = nowUtc.ToUniversalTime(),
        cursor = LeaseEvents.CursorOf(cursorSeq),
        latestCursor = store.LatestCursor,
        earliestCursor = store.EarliestCursor,
        events
    }, Json);

    // ================= v0.94.0：游标事件流（GET /api/events） =================

    private async Task<(int status, string json)> HandleEventsGetAsync(string path, CancellationToken ct,
        Func<bool>? clientGone)
    {
        var store = _manager.Events;
        if (store == null)
            return (503, """{"error":"events_unavailable"}""");

        int limit = ParseIntQuery(path, "limit", DefaultEventLimit, 1, MaxEventLimit);
        int wait = ParseIntQuery(path, "waitSeconds", 0, 0, MaxEventWaitSeconds);
        var types = ParseTypes(path);
        var afterRaw = QueryValue(path, "after");
        if (string.IsNullOrWhiteSpace(afterRaw))
        {
            // 初始快照：最近 limit 条（升序），cursor 指向最新已见事件。
            var recent = store.QueryRecent(limit, types);
            var latestSeq = recent.Count > 0 ? recent[^1].Seq : store.LatestSeq;
            return (200, EventsResponse(store, recent, latestSeq, DateTime.UtcNow));
        }
        if (!LeaseEvents.TryParseCursor(afterRaw, out var afterSeq))
            return (400, """{"error":"bad_cursor","detail":"cursor must look like evt-000000000042"}""");
        if (store.CursorExpired(afterSeq))
            return (410, JsonSerializer.Serialize(new
            {
                error = "cursor_expired",
                earliestCursor = store.EarliestCursor,
                latestCursor = store.LatestCursor
            }, Json));

        var events = store.Query(afterSeq, limit, types);
        if (events.Count == 0 && wait > 0)
        {
            // 长轮询：并发等待有上限，槽满时立即返回（不占住 64 普通连接槽）。
            if (_eventWaitSlots.Wait(0))
            {
                try
                {
                    var deadline = DateTime.UtcNow.AddSeconds(wait);
                    while (events.Count == 0 && DateTime.UtcNow < deadline)
                    {
                        if (ct.IsCancellationRequested) return (0, "");
                        if (clientGone != null && clientGone()) return (0, "");
                        try { await Task.Delay(50, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return (0, ""); }
                        events = store.Query(afterSeq, limit, types);
                    }
                }
                finally { _eventWaitSlots.Release(); }
            }
        }
        var nextSeq = events.Count > 0 ? events[^1].Seq : afterSeq;
        return (200, EventsResponse(store, events, nextSeq, DateTime.UtcNow));
    }

    // ================= v0.92.0：POST /api/lease（等待/超时/取消/幂等） =================

    private sealed record QueueWaitOutcome(string Kind, LeaseInfo? Lease, string? Detail);

    private async Task<(int status, string json)> HandleLeasePostAsync(string body, string idempotencyHeader,
        CancellationToken ct, Func<bool>? clientGone)
    {
        LeaseRequest? req;
        try { req = JsonSerializer.Deserialize<LeaseRequest>(body, Json); }
        catch
        {
            Helpers.Diag.Record("lease:bad-request", "400：请求体不是合法 JSON");
            return (400, """{"error":"bad_json"}""");
        }
        if (req == null || req.TargetAvailableGb <= 0)
            return (400, """{"error":"targetAvailableGb must be > 0"}""");
        // v0.23.0：负 PID 无意义；0 表示"未指定"（兼容旧客户端）。
        if (req.RequesterPid < 0)
            return (400, """{"error":"requesterPid must be >= 0"}""");
        // v0.99.0：CPU/GPU/域/硬限字段校验（稳定错误码，400）。
        var resourceError = LeaseResourceAdmission.Validate(req);
        if (resourceError != null)
            return (400, JsonSerializer.Serialize(new { error = resourceError }, Json));
        if (req.Service && req.RequesterPid <= 0)
            return (400, """{"error":"service_requires_pid"}""");
        // v0.94.0：可选 taskId（统一 Task schema；规范化 ≤64 字符）。
        req.TaskId = LeaseManager.NormalizeTaskId(req.TaskId);

        // v0.92.0：幂等键（body idempotencyKey 与 Idempotency-Key 头均可；不一致/超长 → 400）。
        if (!LeaseQueuePolicy.TryNormalizeIdempotencyKey(req.IdempotencyKey, out var bodyKey) ||
            !LeaseQueuePolicy.TryNormalizeIdempotencyKey(idempotencyHeader, out var headerKey))
            return (400, """{"error":"idempotency_key_too_long","detail":"idempotency key must be <= 128 characters"}""");
        if (bodyKey != null && headerKey != null && !string.Equals(bodyKey, headerKey, StringComparison.Ordinal))
            return (400, """{"error":"idempotency_key_mismatch","detail":"body idempotencyKey and Idempotency-Key header differ"}""");
        var idemKey = bodyKey ?? headerKey;
        req.IdempotencyKey = idemKey;
        req.WaitSeconds = LeaseQueuePolicy.NormalizeWaitSeconds(req.WaitSeconds);

        EnrichRequesterIdentity(req);
        CanonicalizeProject(req);
        ResolvePriority(req);
        ResolveBudgets(req);
        var policy = string.Equals(req.Policy, "hard", StringComparison.OrdinalIgnoreCase)
            ? LeasePolicy.Hard : LeasePolicy.Soft;

        var fingerprint = idemKey == null ? "" : LeaseQueuePolicy.Fingerprint(req);
        if (idemKey != null)
        {
            var claim = await ClaimIdempotentAsync(idemKey, fingerprint).ConfigureAwait(false);
            if (claim.Status == IdempotencyClaimStatus.Conflict)
                return (409, JsonSerializer.Serialize(new { error = "idempotency_conflict", idempotencyKey = idemKey }, Json));
            if (claim.Status == IdempotencyClaimStatus.Pending)
                return (409, JsonSerializer.Serialize(new { error = "idempotency_in_progress", idempotencyKey = idemKey, retryAfterSeconds = 1 }, Json));
            if (claim.Status == IdempotencyClaimStatus.Replay)
            {
                var snap = claim.Snapshot!;
                if (req.WaitSeconds > 0 && snap.State is "queued" or "reserving")
                {
                    int wait = snap.QueueTimeoutSeconds > 0 ? snap.QueueTimeoutSeconds : req.WaitSeconds;
                    var waitedReplay = await WaitForQueueOutcomeAsync(snap.Id, wait, DateTime.UtcNow, ct, clientGone).ConfigureAwait(false);
                    var replayOutcome = ToHttpOutcome(waitedReplay);
                    if (replayOutcome.status == 200 && replayOutcome.lease != null)
                    {
                        replayOutcome.lease.IdempotentReplay = true;
                        return (200, JsonSerializer.Serialize(replayOutcome.lease, Json));
                    }
                    return (replayOutcome.status, replayOutcome.json);
                }
                return (200, JsonSerializer.Serialize(snap, Json));
            }
            // New：继续创建；失败分支负责释放占位。
        }

        var now = DateTime.UtcNow;

        // v0.93.0：可选 planId 关联验证链（未知/过期 400 plan_not_found；指纹不一致 400 plan_mismatch）。
        var (planLink, planError) = ResolvePlanLink(req, now);
        if (planError != null)
        {
            if (idemKey != null) _manager.ForgetIdempotent(idemKey);
            return (400, JsonSerializer.Serialize(new { error = planError, planId = req.PlanId }, Json));
        }
        req.PlanLink = planLink;

        // v0.99.0：服务租约（附着已有进程）——observe-only 不腾挪、不计任务预算、根存活自动续期。
        // 不走 reserving/relief/queue 路径，直接在锁内校验 CPU/GPU 准入并创建 active 租约。
        if (req.Service)
        {
            var memNow = _mem();
            double availNow = memNow.AvailablePhysicalBytes / 1073741824.0;
            var svcLease = _manager.TryAttachService(req, availNow, now, out var svcRejected);
            if (svcLease == null)
            {
                if (idemKey != null) _manager.ForgetIdempotent(idemKey);
                return svcRejected != null
                    ? AdmissionRejectedResponse(svcRejected)
                    : (500, """{"error":"service_attach_failed"}""");
            }
            if (idemKey != null) _manager.BindIdempotent(idemKey, svcLease.Id, now);
            return (200, JsonSerializer.Serialize(svcLease, Json));
        }

        // 直接路径（槽空闲且无人排队；wait=0 或 wait>0 共用——旧行为保持）。
        // v0.9.0：先原子占位再执行腾挪。旧顺序（检查→腾挪→Acquire）在并发下会让
        // 第二个请求的 relief 已经挂起进程、却因 Acquire 失败而无人记账 → 那些进程永不恢复。
        // v0.93.0：预算超限在 TryReserve 锁内原子拒绝（不占位/不排队）。
        // v0.99.0：CPU/GPU 准入同样在锁内原子校验（admissionRejected）。
        var reserved = _manager.TryReserve(req, now, out var budgetRejected, out var admissionRejected);
        if (reserved == null && budgetRejected?.Exceeded == true)
        {
            _manager.RecordBudgetRejected(req, budgetRejected, now);
            if (idemKey != null) _manager.ForgetIdempotent(idemKey);
            return BudgetRejectedResponse(budgetRejected);
        }
        if (reserved == null && admissionRejected != null)
        {
            if (idemKey != null) _manager.ForgetIdempotent(idemKey);
            return AdmissionRejectedResponse(admissionRejected);
        }
        if (reserved != null)
        {
            if (idemKey != null) _manager.BindIdempotent(idemKey, reserved.Id, now);
            (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended) result;
            try { result = _reliefExecutor(req, policy); }
            catch (Exception ex)
            {
                // v0.93.0：失败也走 FailReservation（记录失败事件 + 账本条目），不再静默移除。
                _manager.FailReservation(reserved.Id, "relief_failed: " + ex.Message, DateTime.UtcNow);
                if (idemKey != null) _manager.ForgetIdempotent(idemKey);
                return (500, JsonSerializer.Serialize(new
                {
                    error = "relief_failed", detail = ex.Message, leaseId = reserved.Id
                }, Json));
            }
            if (IsFailedRelief(result.relief))
            {
                // 执行器返回失败结果（通常已同步回滚部分挂起的进程）；防御性再恢复残余。
                var extra = _manager.RestoreOrphanedRelief(result.suspended);
                var detail = result.relief.Error ?? "relief_failed";
                _manager.FailReservation(reserved.Id, detail, DateTime.UtcNow, result.relief, result.suspended);
                if (idemKey != null) _manager.ForgetIdempotent(idemKey);
                return (500, JsonSerializer.Serialize(new
                {
                    error = "relief_failed",
                    detail,
                    leaseId = reserved.Id,
                    rolledBack = new
                    {
                        restored = result.relief.RollbackRestored + extra.restored,
                        failed = result.relief.RollbackFailed + extra.failed
                    }
                }, Json));
            }

            var lease = _manager.CompleteReservation(reserved.Id, result.relief, DateTime.UtcNow, policy, result.suspended);
            if (lease == null)
            {
                // v0.57.0：占位在腾挪期间丢了（被让位/归还/过期）。先恢复本次 relief 已挂起的
                // 进程再报错——否则它们无人记账，正是 v0.9.0 修并发泄漏时要避免的形态。
                var restored = _manager.RestoreOrphanedRelief(result.suspended);
                _manager.FailReservation(reserved.Id, "reservation_lost", DateTime.UtcNow, result.relief, result.suspended);
                if (idemKey != null) _manager.ForgetIdempotent(idemKey);
                return (500, JsonSerializer.Serialize(new
                {
                    error = "reservation_lost",
                    leaseId = reserved.Id,
                    restored = restored.restored,
                    restoreFailed = restored.failed,
                }, Json));
            }
            // v0.103.0：直连路径也没有断连检测——客户端超时/断开后仍创建了无人持有的 active 租约。
            if (clientGone != null && clientGone())
            {
                _manager.Release(lease.Id, DateTime.UtcNow, "client_disconnected");
                if (idemKey != null) _manager.ForgetIdempotent(idemKey);
                return (0, "");
            }
            return (200, JsonSerializer.Serialize(lease, Json));
        }

        // 排队路径（waitSeconds > 0）：入队并保持连接等待授予/超时/取消。
        if (req.WaitSeconds > 0)
        {
            var entry = _manager.TryEnqueue(req, DateTime.UtcNow, out var enqueueBudget, out var enqueueAdmission);
            if (entry == null)
            {
                if (enqueueBudget?.Exceeded == true)
                {
                    _manager.RecordBudgetRejected(req, enqueueBudget, DateTime.UtcNow);
                    if (idemKey != null) _manager.ForgetIdempotent(idemKey);
                    return BudgetRejectedResponse(enqueueBudget);
                }
                if (enqueueAdmission != null)
                {
                    if (idemKey != null) _manager.ForgetIdempotent(idemKey);
                    return AdmissionRejectedResponse(enqueueAdmission);
                }
                if (idemKey != null) _manager.ForgetIdempotent(idemKey);
                return (429, JsonSerializer.Serialize(new
                {
                    error = "queue_full",
                    queueLength = LeaseManager.MaxQueueLength,
                    retryAfterSeconds = 5
                }, Json));
            }
            if (idemKey != null) _manager.BindIdempotent(idemKey, entry.Id, DateTime.UtcNow);
            Helpers.Diag.Record("lease:queued", $"排队：{entry.Requester} P{entry.Priority}（{entry.Id}）");

            var waited = await WaitForQueueOutcomeAsync(entry.Id, entry.QueueTimeoutSeconds, DateTime.UtcNow, ct, clientGone).ConfigureAwait(false);
            var outcome = ToHttpOutcome(waited);
            if (outcome.status == 200 && outcome.lease != null)
                return (200, JsonSerializer.Serialize(outcome.lease, Json));
            if (outcome.status > 0)
                Helpers.Diag.Record("lease:queue-outcome", $"{outcome.status}：{waited.Kind}（{entry.Id}）");
            return (outcome.status, outcome.json);
        }

        // wait=0 且槽被占/有排队：保持旧的 409 lease_active + holder + retryAfter 契约。
        if (idemKey != null) _manager.ForgetIdempotent(idemKey);
        var holder = _manager.PeekAny();
        // v0.23.0：409 不是死胡同——告诉等待方"谁占着、还要多久"。
        Helpers.Diag.Record("lease:busy", $"409：{holder?.Requester ?? "?"}（{holder?.State ?? "-"}）");
        int retryAfter = 5;
        if (holder != null)
        {
            // 不是"还剩多久就等多久"——对方可能随时提前归还。取剩余时间的 1/4 并封顶 10s。
            double remaining = (holder.ExpiresUtc - now).TotalSeconds;
            retryAfter = Math.Clamp((int)Math.Ceiling(remaining / 4.0), 1, 10);
        }
        return (409, JsonSerializer.Serialize(new
        {
            error = "lease_active",
            holder = HolderDto(holder, now),
            retryAfterSeconds = retryAfter
        }, Json));
    }

    /// <summary>同一 key 的并发重试可能撞上 Pending（首个请求尚在绑定）；短暂轮询等它绑定。</summary>
    private async Task<IdempotencyClaim> ClaimIdempotentAsync(string key, string fingerprint)
    {
        var claim = _manager.BeginIdempotent(key, fingerprint, DateTime.UtcNow);
        for (int i = 0; i < 20 && claim.Status == IdempotencyClaimStatus.Pending; i++)
        {
            await Task.Delay(25).ConfigureAwait(false);
            claim = _manager.BeginIdempotent(key, fingerprint, DateTime.UtcNow);
        }
        return claim;
    }

    /// <summary>
    /// v0.103.0：等待方断开/服务停止时回收本次请求可能已晋升的队列项。
    /// 旧实现只调 CancelQueued（仅处理 queued）；reserving/active 会留成幽灵租约直到 TTL。
    /// </summary>
    private void AbandonClientLease(string leaseId, string reason)
    {
        var now = DateTime.UtcNow;
        if (_manager.CancelQueued(leaseId, now) != null) return;
        var cur = _manager.FindById(leaseId);
        if (cur == null) return;
        if (cur.State == "active")
            _manager.Release(leaseId, now, reason);
        else if (cur.State == "reserving")
            _manager.FailReservation(leaseId, reason, now);
    }

    /// <summary>等待排队项结果：授予 / 超时 / 取消 / 失败 / 客户端断开 / 服务停止。</summary>
    private async Task<QueueWaitOutcome> WaitForQueueOutcomeAsync(string leaseId, int waitSeconds,
        DateTime requestedAtUtc, CancellationToken ct, Func<bool>? clientGone)
    {
        var deadline = requestedAtUtc.AddSeconds(Math.Max(0, waitSeconds));
        int missing = 0;
        while (true)
        {
            if (ct.IsCancellationRequested)
            {
                AbandonClientLease(leaseId, "service_stopped");
                return new QueueWaitOutcome("server_stopping", null, "service_stopped");
            }
            if (clientGone != null && clientGone())
            {
                AbandonClientLease(leaseId, "client_disconnected");
                return new QueueWaitOutcome("client_gone", null, "client_disconnected");
            }

            var now = DateTime.UtcNow;
            _manager.ExpireQueued(now);   // 到期项及时转 timed_out（即使队列泵正忙于腾挪）
            var cur = _manager.FindById(leaseId);
            if (cur != null)
            {
                missing = 0;
                if (cur.State == "active") return new QueueWaitOutcome("granted", cur, null);
                if (cur.State is "queued" or "reserving")
                {
                    if (cur.State == "queued" && now >= deadline)
                    {
                        // 兜底：QueueDeadlineUtc 异常/缺失时由等待方自己终止（绝不越过等待上限授予）
                        var cancelled = _manager.CancelQueued(leaseId, now);
                        if (cancelled != null)
                            return new QueueWaitOutcome("timed_out", cancelled, null);
                    }
                    try { await Task.Delay(50, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { /* 回到循环顶部处理服务停止 */ }
                    continue;
                }
                if (cur.State is "timed_out" or "cancelled" or "failed")
                    return MapTerminalOutcome(cur);
            }
            var result = _manager.FindQueueResult(leaseId);
            if (result != null) return MapTerminalOutcome(result);
            missing++;
            if (missing >= 3)
                return new QueueWaitOutcome("failed", null, "queue_entry_lost");
            try { await Task.Delay(50, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    private static QueueWaitOutcome MapTerminalOutcome(LeaseInfo lease) => lease.State switch
    {
        "timed_out" => new QueueWaitOutcome("timed_out", lease, null),
        "cancelled" => new QueueWaitOutcome("cancelled", lease, null),
        "failed" => new QueueWaitOutcome("failed", lease, lease.Details),
        _ => new QueueWaitOutcome(lease.State ?? "failed", lease, lease.Details)
    };

    /// <summary>队列等待结果 → HTTP。status=0 表示不写响应（客户端已断开/服务停止）。</summary>
    private (int status, string json, LeaseInfo? lease) ToHttpOutcome(QueueWaitOutcome outcome)
    {
        var now = DateTime.UtcNow;
        switch (outcome.Kind)
        {
            case "granted":
                return (200, "", outcome.Lease);
            case "timed_out":
                var timed = outcome.Lease;
                return (409, JsonSerializer.Serialize(new
                {
                    error = "queue_timeout",
                    queueId = timed?.Id,
                    waitedSeconds = Math.Round(timed?.WaitedSeconds ?? 0, 1),
                    queueTimeoutSeconds = timed?.QueueTimeoutSeconds ?? 0,
                    holder = HolderDto(_manager.CurrentReserving(now), now),
                    retryAfterSeconds = 5
                }, Json), null);
            case "cancelled":
                return (409, JsonSerializer.Serialize(new
                {
                    error = "queue_cancelled",
                    queueId = outcome.Lease?.Id,
                    waitedSeconds = Math.Round(outcome.Lease?.WaitedSeconds ?? 0, 1)
                }, Json), null);
            case "failed":
                return (500, JsonSerializer.Serialize(new
                {
                    error = "relief_failed",
                    queueId = outcome.Lease?.Id,
                    detail = outcome.Detail ?? ""
                }, Json), null);
            case "client_gone":
            case "server_stopping":
                return (0, "", null);
            default:
                return (500, JsonSerializer.Serialize(new
                {
                    error = "relief_failed",
                    detail = outcome.Detail ?? outcome.Kind
                }, Json), null);
        }
    }

    private static object? HolderDto(LeaseInfo? holder, DateTime now)
    {
        if (holder == null) return null;
        return new
        {
            requester = holder.Requester,
            state = holder.State,
            priority = holder.Priority,
            project = holder.Project,
            domain = holder.Domain,
            service = holder.Service,
            cpuPercent = holder.CpuPercent,
            gpuVramMb = holder.GpuVramMb,
            expiresUtc = holder.ExpiresUtc,
            remainingSeconds = Math.Round(Math.Max(0, (holder.ExpiresUtc - now).TotalSeconds), 1),
            achievedAvailableGb = holder.AchievedAvailableGb
        };
    }

    private static object QueueEntryDto(LeaseInfo l) => new
    {
        position = l.QueuePosition,
        id = l.Id,
        state = l.State,
        requester = l.Requester,
        project = l.Project,
        domain = l.Domain,
        priority = l.Priority,
        preemptible = l.Preemptible,
        policy = l.Policy,
        targetAvailableGb = Math.Round(l.TargetAvailableGb, 2),
        cpuPercent = l.CpuPercent,
        gpuVramMb = l.GpuVramMb,
        enqueuedUtc = l.EnqueuedUtc,
        deadlineUtc = l.QueueDeadlineUtc,
        timeoutSeconds = l.QueueTimeoutSeconds,
        waitedSeconds = Math.Round(l.WaitedSeconds, 1)
    };

    private static object YieldSuggestionDto(LeaseInfo l) => new
    {
        leaseId = l.Id,
        requester = l.Requester,
        project = l.Project,
        priority = l.Priority,
        preemptible = l.Preemptible,
        state = l.State,
        achievedAvailableGb = Math.Round(l.AchievedAvailableGb, 2),
        expiresUtc = l.ExpiresUtc
    };

    /// <summary>
    /// 队列泵（v0.92.0）：串行派发排队项——NextQueued → TryPromoteQueued（queued→reserving）
    /// → relief → CompleteReservation（reserving→active）。腾挪仍严格串行。
    /// </summary>
    private async Task QueueLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.UtcNow;
                _manager.ExpireQueued(now);
                // v0.99.0：服务租约维护（根失活释放 / 根存活自动续期），约每秒一次。
                if ((now - _lastServiceMaintainUtc).TotalSeconds >= 1)
                {
                    _lastServiceMaintainUtc = now;
                    try { _manager.MaintainServiceLeases(now); }
                    catch (Exception ex) { try { Helpers.Diag.Record("lease:service-maintain", ex); } catch { } }
                }
                var next = _manager.NextQueued(now);
                if (next == null)
                {
                    await Task.Delay(50, ct).ConfigureAwait(false);
                    continue;
                }
                var promo = _manager.TryPromoteQueued(next.Id, now);
                if (promo == null)
                {
                    await Task.Delay(20, ct).ConfigureAwait(false);
                    continue;
                }

                (LeaseReliefResult relief, List<LeaseSuspendedProcess> suspended) result;
                try
                {
                    result = _reliefExecutor(promo.Request, promo.Policy);
                }
                catch (Exception ex)
                {
                    _manager.FailReservation(promo.Lease.Id, "relief_failed: " + ex.Message, DateTime.UtcNow);
                    try { Helpers.Diag.Record("lease:queue-relief", ex); } catch { }
                    continue;
                }
                if (IsFailedRelief(result.relief))
                {
                    var extra = _manager.RestoreOrphanedRelief(result.suspended);
                    var detail = result.relief.Error ?? "relief_failed";
                    _manager.FailReservation(promo.Lease.Id,
                        $"{detail} (rollback restored {result.relief.RollbackRestored + extra.restored}, " +
                        $"failed {result.relief.RollbackFailed + extra.failed})", DateTime.UtcNow,
                        result.relief, result.suspended);
                    continue;
                }

                var lease = _manager.CompleteReservation(promo.Lease.Id, result.relief, DateTime.UtcNow,
                    promo.Policy, result.suspended);
                if (lease == null)
                {
                    var restored = _manager.RestoreOrphanedRelief(result.suspended);
                    _manager.FailReservation(promo.Lease.Id,
                        $"reservation_lost (restored {restored.restored}/{restored.restored + restored.failed})",
                        DateTime.UtcNow, result.relief, result.suspended);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                try { Helpers.Diag.Record("lease:queue-loop", ex); } catch { }
                try { await Task.Delay(100, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    // ================= v0.94.0：SSE 事件流（GET /api/events/stream） =================

    private static bool IsEventStreamPath(string path)
    {
        var q = path.IndexOf('?');
        var p = q >= 0 ? path[..q] : path;
        return string.Equals(p, "/api/events/stream", StringComparison.OrdinalIgnoreCase);
    }

    private async Task HandleEventStreamAsync(TcpClient client, NetworkStream stream, string path,
        string authHeader, string lastEventId, CancellationToken ct)
    {
        async Task WriteJson(int status, string json)
        {
            using var wcts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wcts.CancelAfter(WriteTimeout);
            await WriteResponseAsync(stream, status, json, wcts.Token).ConfigureAwait(false);
        }

        if (!IsAuthorized(authHeader))
        {
            Helpers.Diag.Record("lease:auth", "401：Bearer 令牌不匹配（events/stream）");
            await WriteJson(401, """{"error":"unauthorized"}""").ConfigureAwait(false);
            return;
        }
        var store = _manager.Events;
        if (store == null)
        {
            await WriteJson(503, """{"error":"events_unavailable"}""").ConfigureAwait(false);
            return;
        }

        // 游标：Last-Event-ID 头优先于 query after；都缺省 → 从当前最新开始（不重放历史）。
        var afterRaw = !string.IsNullOrWhiteSpace(lastEventId) ? lastEventId : QueryValue(path, "after");
        long afterSeq;
        if (string.IsNullOrWhiteSpace(afterRaw))
        {
            afterSeq = store.LatestSeq;
        }
        else if (!LeaseEvents.TryParseCursor(afterRaw, out afterSeq))
        {
            await WriteJson(400, """{"error":"bad_cursor","detail":"cursor must look like evt-000000000042"}""").ConfigureAwait(false);
            return;
        }
        else if (store.CursorExpired(afterSeq))
        {
            await WriteJson(410, JsonSerializer.Serialize(new
            {
                error = "cursor_expired",
                earliestCursor = store.EarliestCursor,
                latestCursor = store.LatestCursor
            }, Json)).ConfigureAwait(false);
            return;
        }

        if (!_sseSlots.Wait(0))
        {
            await WriteJson(503, JsonSerializer.Serialize(new
            {
                error = "sse_busy",
                maxSseConnections = MaxSseConnections
            }, Json)).ConfigureAwait(false);
            return;
        }

        Interlocked.Increment(ref _sseConnections);
        var types = ParseTypes(path);
        var maxDuration = DateTime.UtcNow.Add(SseMaxDuration);
        try
        {
            var header = Encoding.UTF8.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/event-stream; charset=utf-8\r\n" +
                "Cache-Control: no-cache\r\n" +
                "X-Accel-Buffering: no\r\n" +
                "Connection: close\r\n\r\n");
            using (var hcts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                hcts.CancelAfter(WriteTimeout);
                await stream.WriteAsync(header, hcts.Token).ConfigureAwait(false);
                await stream.FlushAsync(hcts.Token).ConfigureAwait(false);
            }
            await WriteSseAsync(stream, "retry: 1000\n\n", ct).ConfigureAwait(false);
            var lastPingUtc = DateTime.UtcNow;

            while (!ct.IsCancellationRequested && DateTime.UtcNow < maxDuration)
            {
                if (IsClientGone(client)) break;
                var batch = store.Query(afterSeq, 100, types);
                if (batch.Count > 0)
                {
                    var sb = new StringBuilder();
                    foreach (var ev in batch)
                    {
                        sb.Append("id: ").Append(ev.Cursor).Append('\n');
                        sb.Append("event: ").Append(ev.Type).Append('\n');
                        sb.Append("data: ").Append(JsonSerializer.Serialize(ev, Json)).Append("\n\n");
                        afterSeq = ev.Seq;
                    }
                    await WriteSseAsync(stream, sb.ToString(), ct).ConfigureAwait(false);
                    lastPingUtc = DateTime.UtcNow;
                    continue;
                }
                if (store.CursorExpired(afterSeq))
                {
                    // 极端情况：订阅期间旧游标被保留期裁剪——提示后让客户端重新同步。
                    await WriteSseAsync(stream,
                        "event: cursor_expired\ndata: {\"error\":\"cursor_expired\"}\n\n", ct).ConfigureAwait(false);
                    break;
                }
                if (DateTime.UtcNow - lastPingUtc >= SseHeartbeat)
                {
                    await WriteSseAsync(stream, $": ping {DateTime.UtcNow:O}\n\n", ct).ConfigureAwait(false);
                    lastPingUtc = DateTime.UtcNow;
                }
                try { await Task.Delay(50, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        catch { /* 客户端断开/写超时：结束订阅 */ }
        finally
        {
            Interlocked.Decrement(ref _sseConnections);
            try { _sseSlots.Release(); } catch { }
        }
    }

    private static async Task WriteSseAsync(NetworkStream stream, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        using var wcts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wcts.CancelAfter(WriteTimeout);
        await stream.WriteAsync(bytes, wcts.Token).ConfigureAwait(false);
        await stream.FlushAsync(wcts.Token).ConfigureAwait(false);
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var header = Encoding.UTF8.GetBytes(
            $"HTTP/1.1 {status} {Reason(status)}\r\nContent-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 404 => "Not Found",
        409 => "Conflict", 410 => "Gone", 429 => "Too Many Requests",
        500 => "Internal Server Error", 503 => "Service Unavailable",
        _ => status.ToString()
    };
}
