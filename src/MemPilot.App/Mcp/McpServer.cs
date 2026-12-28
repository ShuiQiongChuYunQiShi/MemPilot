using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MemPilot.Services;

namespace MemPilot.App.Mcp;

/// <summary>
/// 最小 MCP server（stdio 传输，newline-delimited JSON-RPC 2.0）。
///
/// 为什么手写而不是引 SDK：项目运行时只有 1 个 NuGet 包，官方 SDK 会把依赖树变成十几个，
/// 而这里只需要 initialize / tools/list / tools/call / ping 四个方法（约 300 行）。
///
/// 为什么不直接调 Core：租约账本只活在常驻 GUI 进程里，见 <see cref="LeaseHttp"/> 的注释。
///
/// 异常纪律：任何异常都只写 stderr 或转成 isError 的 tool 结果，绝不抛给宿主——
/// 客户端把它当"tool 失败"处理，比当"server 崩了"更好恢复。
/// </summary>
internal static class McpServer
{
    private const string ProtocolVersion = "2024-11-05";
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        // 本地 stdio，不经 HTML：中文原样输出，否则 details 里的中文全是 \uXXXX，
        // 模型和人都读不动。
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static int Run()
    {
        // 必须在**脱离** SynchronizationContext 的线程上跑。
        // OnStartup 的 Dispatcher 线程带 DispatcherSynchronizationContext，同步等待
        // async（GetAwaiter().GetResult()）时，await 的 continuation 会被 Post 回那个
        // 正被阻塞的线程 → 经典死锁。实测表现：卡在第一个 HTTP 请求，10 秒内无任何输出。
        return Task.Run(RunAsync).GetAwaiter().GetResult();
    }

    private static async Task<int> RunAsync()
    {
        try
        {
            using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
            {
                AutoFlush = true     // 客户端等的是即时响应，不能靠缓冲
            };
            var client = new LeaseHttp();
            if (!client.HasToken)
                Log("no lease token found. Start MemPilot once, enable Settings -> 租约 API, then retry.");

            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string? response;
                try { response = await HandleAsync(line, client).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    Log(ex.Message);
                    response = Error(null, -32603, "internal error: " + ex.Message);
                }
                if (response != null) writer.WriteLine(response);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Log("fatal: " + ex.Message);
            return 1;
        }
    }

    /// <summary>出问题时才说话：缺令牌/fatal 走 Log，正常路径保持安静（MCP 客户端会显示 stderr）。</summary>
    private static void Log(string message)
    {
        try { Console.Error.WriteLine("[mempilot-mcp] " + message); } catch { /* 无 stderr 句柄 */ }
    }

    /// <summary>逐请求诊断。默认关闭——正常路径不产生 stderr 噪音；排查时设 MEMPILOT_MCP_DEBUG=1。</summary>
    internal static void Trace(string message)
    {
        if (!DebugEnabled) return;
        Log(message);
    }

    internal static readonly bool DebugEnabled =
        Environment.GetEnvironmentVariable("MEMPILOT_MCP_DEBUG") == "1";

    /// <summary>协议层入口。internal 供单测直接喂 JSON —— 不需要为了测 tools/call 起真 HTTP。</summary>
    internal static async Task<string?> HandleAsync(string line, ILeaseApi client)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(line); }
        catch { return Error(null, -32700, "parse error"); }
        if (node is not JsonObject msg) return Error(null, -32600, "invalid request");

        var id = msg["id"];
        var method = msg["method"]?.GetValue<string>() ?? "";
        // 通知（notifications/initialized、notifications/cancelled…）没有 id，绝不能回复
        var isNotification = id == null;

        JsonNode? result = method switch
        {
            "initialize" => Initialize(),
            "tools/list" => ToolsList(),
            "tools/call" => await ToolsCallAsync(msg["params"], client),
            "ping" => new JsonObject(),
            _ => null
        };

        if (isNotification) return null;
        return result == null
            ? Error(id, -32601, $"method not found: {method}")
            : Response(id!, result);
    }

    private static string Response(JsonNode id, JsonNode result) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id.DeepClone(),
        ["result"] = result
    }.ToJsonString(PrettyJson);

    private static string Error(JsonNode? id, int code, string message) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    }.ToJsonString(PrettyJson);

    // 单一来源：与 --metrics / --version / 更新器同值（此前读 EntryAssembly，见 UpdateService 注释）。
    private static string Version() => UpdateService.CurrentVersion;

    private static JsonObject Initialize() => new()
    {
        ["protocolVersion"] = ProtocolVersion,
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["serverInfo"] = new JsonObject { ["name"] = "mempilot", ["version"] = Version() },
        ["instructions"] =
            "MemPilot manages Windows system RAM through leases. Before a memory-heavy job " +
            "(model load, video generation, big test run) call mem_plan — it takes no action and " +
            "reports whether the memory can be freed and which processes would be suspended. " +
            "Then mem_lease action=acquire, and branch on achievedAvailableGb / shortfallGb — " +
            "never on HTTP 200 alone. Renew before ttlSeconds expires (expiry restores suspended " +
            "processes immediately) and release when done, including on failure. " +
            "Pass requesterPid so your own process tree is never suspended. " +
            "For a long-running command, prefer wrapping it with the `mempilot lease run` CLI — " +
            "release is then guaranteed by the process boundary. " +
            "Full guidance: skills/mempilot/SKILL.md in the MemPilot repository."
    };

    private static JsonNode Schema(string json) => JsonNode.Parse(json)!;

    private static JsonObject ToolsList() => new()
    {
        ["tools"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "mem_status",
                ["description"] =
                    "Current memory state of the machine and the lease API's capabilities. " +
                    "Call this first: it tells you the port is reachable, whether an active lease " +
                    "exists, and which lease features this build supports.",
                ["inputSchema"] = Schema("""
                {"type":"object","properties":{},"additionalProperties":false}
                """)
            },
            new JsonObject
            {
                ["name"] = "mem_plan",
                ["description"] =
                    "Preview a memory lease WITHOUT touching any process. Returns measured current " +
                    "available memory (whole-machine water level, not an exclusive reservation), an " +
                    "upper-bound projection, which processes WOULD be suspended, how many processes " +
                    "the safety rules exclude (and why), and anonymous protection basis entries " +
                    "(lease root identity state; no process names). Use it to decide whether to " +
                    "start a large job. projectionBasis tells you how the projection was derived: " +
                    "'hard-upper-bound' (advanced: may suspend idle processes; actual freed <= this " +
                    "guess) or 'current-only' (no assumptions; a lower bound). snapshotAgeSeconds " +
                    "and samplingWarm tell you how fresh the snapshot is. Multiple active leases " +
                    "do NOT add guarantees — total available memory is shared.",
                ["inputSchema"] = Schema("""
                {
                  "type":"object",
                  "properties":{
                    "targetAvailableGb":{"type":"number","description":"How much available memory the job needs, in GB."},
                    "policy":{"type":"string","enum":["soft","hard"],"description":"soft = purge standby + trim idle working sets only. hard = also suspend up to 8 idle processes (restored on release). Default soft."},
                    "requester":{"type":"string","description":"Who is asking (written to the decision log), e.g. 'claude-code'."},
                    "requesterPid":{"type":"integer","description":"PID of your own task process. That process and its whole subtree will never be suspended."},
                    "denyNames":{"type":"array","items":{"type":"string"},"description":"Process names you do NOT want touched (exact, case-insensitive), e.g. [\"Weixin\"]. Only narrows the candidate set; it never widens it. Use it after mem_plan shows something you want left alone."},
                    "taskId":{"type":"string","description":"Optional task id (<=64 chars) linking the plan/lease to a workload across events and evidence (v0.94)."},
                    "domain":{"type":"string","enum":["system","third_party","project"],"description":"Resource domain (v0.99.0; default project)."},
                    "cpuPercent":{"type":"integer","description":"Optional CPU commitment percent 1-100 (v0.99.0); sum across active leases must stay <= 100%."},
                    "gpuVramMb":{"type":"integer","description":"Optional GPU VRAM requirement in MB (v0.99.0). Probe unavailable -> fail-closed."},
                    "gpuMode":{"type":"string","enum":["shared","exclusive"],"description":"GPU mode (v0.99.0; default shared; exclusive is cross-project mutex)."},
                    "gpuIndex":{"type":"integer","description":"Target GPU index (required when multiple GPUs exist)."},
                    "maxMemoryMb":{"type":"integer","description":"Optional hard job memory limit in MB (v0.99.0)."},
                    "autoRenew":{"type":"boolean","description":"Mark lease auto-renew (v0.99.0)."}
                  },
                  "required":["targetAvailableGb"],
                  "additionalProperties":false
                }
                """)
            },
            new JsonObject
            {
                ["name"] = "mem_lease",
                ["description"] =
                    "Acquire, renew or release a memory lease. Acquire returns the amount ACTUALLY " +
                    "freed (achievedAvailableGb) and how big the shortfall is (shortfallGb) — branch " +
                    "on that number, do not assume success. Several leases can be active at once " +
                    "(v0.60), but relief runs one at a time. Pass waitSeconds to wait in the server-side " +
                    "queue (v0.92; older servers fall back to retrying 409 lease_active). If your job may " +
                    "outlive the TTL, call renew instead of letting it expire: on expiry the suspended " +
                    "processes are restored immediately, i.e. memory is taken back exactly when your job " +
                    "needs it most. Always release with the returned id when done. Pass idempotencyKey " +
                    "so a retried acquire returns the same lease instead of creating a second one. " +
                    "v0.93: pass planId (from mem_plan) to link the plan -> acquire -> measured -> " +
                    "release -> restore evidence chain; a configured project/app budget may reject " +
                    "the acquire with 409 lease_budget_exceeded. Release responses include verdict " +
                    "(verified/shortfall/observed_only/restore_incomplete/failed).",
                ["inputSchema"] = Schema("""
                {
                  "type":"object",
                  "properties":{
                    "action":{"type":"string","enum":["acquire","release","renew"],"description":"acquire a new lease, renew an existing one, or release it."},
                    "targetAvailableGb":{"type":"number","description":"acquire: how much available memory the job needs, in GB."},
                    "ttlSeconds":{"type":"integer","description":"acquire: max hold in seconds (30-86400, default 3600). renew: the new TTL from now (default 3600)."},
                    "waitSeconds":{"type":"integer","description":"acquire: if the relief slot is busy, wait up to N seconds in the server-side queue (0-120; newer servers queue server-side, older servers are retried client-side). Default 0 = fail immediately with the current holder."},
                    "policy":{"type":"string","enum":["soft","hard"],"description":"acquire: soft (default) or hard."},
                    "requester":{"type":"string","description":"acquire: who is asking (written to the decision log)."},
                    "requesterPid":{"type":"integer","description":"acquire: PID of your own task process; it and its subtree are never suspended."},
                    "denyNames":{"type":"array","items":{"type":"string"},"description":"acquire: process names you do NOT want touched (exact, case-insensitive), e.g. [\"Weixin\"]. Only narrows the candidate set."},
                    "priority":{"type":"integer","description":"acquire: lease priority 0-100 (default 50). Used for listing and for 'who should yield' suggestions; it never changes the achieved amount."},
                    "project":{"type":"string","description":"acquire: project this job belongs to. Matching an external project manifest id (case-insensitive) is canonicalised to that id (v0.72.0); unknown strings are kept as-is."},
                    "idempotencyKey":{"type":"string","description":"acquire: optional idempotency key. Retrying with the same key and the same request returns the same lease instead of creating another one; reusing a key with a different request returns 409 idempotency_conflict."},
                    "planId":{"type":"string","description":"acquire: optional planId returned by mem_plan for the same request; links the plan -> lease evidence chain (409/400 if unknown or mismatched)."},
                    "taskId":{"type":"string","description":"acquire: optional task id (<=64 chars) forwarded to lease/events/evidence (v0.94)."},
                    "leaseId":{"type":"string","description":"release/renew: the id returned by acquire. Omit to use the highest-priority lease held by your requester."},
                    "domain":{"type":"string","enum":["system","third_party","project"],"description":"acquire: resource domain (v0.99.0; default project)."},
                    "cpuPercent":{"type":"integer","description":"acquire: CPU commitment percent 1-100 (v0.99.0; sum <= 100%)."},
                    "gpuVramMb":{"type":"integer","description":"acquire: GPU VRAM requirement in MB (v0.99.0; fail-closed when probe unavailable)."},
                    "gpuMode":{"type":"string","enum":["shared","exclusive"],"description":"acquire: GPU mode (v0.99.0; default shared; exclusive is cross-project mutex)."},
                    "gpuIndex":{"type":"integer","description":"acquire: target GPU index."},
                    "maxMemoryMb":{"type":"integer","description":"acquire: hard job memory limit MB."},
                    "autoRenew":{"type":"boolean","description":"acquire: mark lease auto-renew (v0.99.0)."},
                    "service":{"type":"boolean","description":"acquire: attach a Service=true observe-only lease to requesterPid (v0.99.0; excluded from task budgets)."}
                  },
                  "required":["action"],
                  "additionalProperties":false
                }
                """)
            },
            new JsonObject
            {
                ["name"] = "mem_events",
                ["description"] =
                    "Read the lease lifecycle event stream (v0.94). Cursor-based: pass `after` from a " +
                    "previous response's `cursor` to get only newer events, or omit it to fetch the latest " +
                    "`limit` events. With waitSeconds > 0 the call long-polls until an event arrives or the " +
                    "wait expires (max 30s). An expired cursor returns 410 cursor_expired — call again " +
                    "without `after` to resync. Events cover lease.queued/promoted/started/renewed/" +
                    "released/expired/failed/restore_incomplete/guard_alert, queue timeout/cancel/fail, " +
                    "and lease.budget_rejected.",
                ["inputSchema"] = Schema("""
                {
                  "type":"object",
                  "properties":{
                    "after":{"type":"string","description":"Opaque cursor (e.g. evt-000000000042) from a previous response; omit for the latest events."},
                    "limit":{"type":"integer","description":"Max events to return (1-500, default 100)."},
                    "types":{"type":"array","items":{"type":"string"},"description":"Optional event type filter, e.g. [\"lease.started\",\"lease.failed\"]."},
                    "waitSeconds":{"type":"integer","description":"Long-poll up to N seconds (0-30, default 0) for events after `after`."}
                  },
                  "additionalProperties":false
                }
                """)
            },
            new JsonObject
            {
                ["name"] = "mem_queue",
                ["description"] =
                    "Inspect or cancel the server-side lease queue (v0.92+). action=list (default) returns " +
                    "waiting entries, the current relief holder, read-only yield suggestions and recent " +
                    "queue history. action=cancel requires queueId and only cancels a request that has not " +
                    "started relief yet (release active leases with mem_lease action=release).",
                ["inputSchema"] = Schema("""
                {
                  "type":"object",
                  "properties":{
                    "action":{"type":"string","enum":["list","cancel"],"description":"list (default) or cancel."},
                    "queueId":{"type":"string","description":"cancel: id returned by list/acquire (queue entry id)."}
                  },
                  "additionalProperties":false
                }
                """)
            },
            new JsonObject
            {
                ["name"] = "mem_evidence",
                ["description"] =
                    "Read lease verification-chain evidence (v0.93+). With leaseId: returns live evidence " +
                    "for an active/queued lease or the terminal ledger entry (plan -> acquire/relief -> " +
                    "release -> budget -> restore/verdict). Without leaseId: returns the terminal lease " +
                    "ledger (newest first, max `limit` entries).",
                ["inputSchema"] = Schema("""
                {
                  "type":"object",
                  "properties":{
                    "leaseId":{"type":"string","description":"Lease or queue id to fetch evidence for."},
                    "limit":{"type":"integer","description":"Without leaseId: max ledger entries (1-1000, default 50)."}
                  },
                  "additionalProperties":false
                }
                """)
            }
        }
    };

    // ---- tools/call ----

    private static async Task<JsonNode> ToolsCallAsync(JsonNode? p, ILeaseApi client)
    {
        var name = p?["name"]?.GetValue<string>() ?? "";
        var args = p?["arguments"] as JsonObject ?? new JsonObject();
        return name switch
        {
            "mem_status" => await StatusAsync(client),
            "mem_plan" => await PlanAsync(args, client),
            "mem_lease" => await LeaseAsync(args, client),
            "mem_events" => await EventsAsync(args, client),
            "mem_queue" => await QueueAsync(args, client),
            "mem_evidence" => await EvidenceAsync(args, client),
            _ => ToolError($"Unknown tool '{name}'. Available: mem_status, mem_plan, mem_lease, mem_events, mem_queue, mem_evidence.")
        };
    }

    private static async Task<JsonNode> EventsAsync(JsonObject args, ILeaseApi client)
    {
        var parts = new List<string>();
        var limit = Math.Clamp((int?)Num(args, "limit") ?? 100, 1, 500);
        parts.Add("limit=" + limit);
        if (Str(args, "after") is { } after) parts.Add("after=" + Uri.EscapeDataString(after.Trim()));
        if (args["types"] is JsonArray types && types.Count > 0)
        {
            var joined = string.Join(",", types
                .Select(t => (string?)t)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s!.Trim()));
            if (joined.Length > 0) parts.Add("types=" + Uri.EscapeDataString(joined));
        }
        var wait = Math.Clamp((int?)Num(args, "waitSeconds") ?? 0, 0, 30);
        if (wait > 0) parts.Add("waitSeconds=" + wait);
        var r = await client.CallAsync(HttpMethod.Get, "/api/events?" + string.Join("&", parts),
            timeout: TimeSpan.FromSeconds(wait + 20));
        if (!r.Ok) return ToolError(client.Explain(r));
        return ToolText(Pretty(r.Body));
    }

    private static async Task<JsonNode> QueueAsync(JsonObject args, ILeaseApi client)
    {
        var action = (Str(args, "action") ?? "list").ToLowerInvariant();
        if (action == "cancel")
        {
            var id = Str(args, "queueId");
            if (string.IsNullOrEmpty(id)) return ToolError("action=cancel requires queueId");
            var r = await client.CallAsync(HttpMethod.Delete, "/api/queue/" + Uri.EscapeDataString(id));
            if (!r.Ok) return ToolError(client.Explain(r));
            return ToolText($"Queued request {id} cancelled.\n\n" + Pretty(r.Body));
        }
        if (action != "list") return ToolError("action must be 'list' or 'cancel'");
        var list = await client.CallAsync(HttpMethod.Get, "/api/queue");
        if (!list.Ok) return ToolError(client.Explain(list));
        return ToolText(Pretty(list.Body));
    }

    private static async Task<JsonNode> EvidenceAsync(JsonObject args, ILeaseApi client)
    {
        var id = Str(args, "leaseId");
        string path;
        if (!string.IsNullOrEmpty(id))
        {
            path = "/api/lease/" + Uri.EscapeDataString(id) + "/evidence";
        }
        else
        {
            int limit = Math.Clamp((int?)Num(args, "limit") ?? 50, 1, 1000);
            path = $"/api/leases/ledger?limit={limit}";
        }
        var r = await client.CallAsync(HttpMethod.Get, path);
        if (!r.Ok) return ToolError(client.Explain(r));
        return ToolText(Pretty(r.Body));
    }

    private static async Task<JsonNode> StatusAsync(ILeaseApi client)
    {
        var r = await client.CallAsync(HttpMethod.Get, "/api/status");
        return r.Ok ? ToolText(Pretty(r.Body)) : ToolError(client.Explain(r));
    }

    private static async Task<JsonNode> PlanAsync(JsonObject args, ILeaseApi client)
    {
        var gb = Num(args, "targetAvailableGb");
        if (gb is null || gb <= 0) return ToolError("targetAvailableGb must be a number > 0");

        var body = new JsonObject
        {
            ["targetAvailableGb"] = gb,
            ["policy"] = Str(args, "policy") ?? "soft",
            ["requester"] = Str(args, "requester") ?? "mcp",
            // 默认排除 MCP 自己（它通常就是 agent 的子进程）；模型可以传自己的任务 PID 扩大保护范围
            ["requesterPid"] = Pid(args) ?? Environment.ProcessId
        };
        if (Str(args, "taskId") is { } planTaskId && planTaskId.Trim().Length > 0) body["taskId"] = planTaskId.Trim();
        CopyDenyNames(args, body);
        CopyResourceFields(args, body);
        var r = await client.CallAsync(HttpMethod.Post, "/api/plan", body.ToJsonString());
        if (!r.Ok) return ToolError(client.Explain(r));
        // 刚启动时 CPU/IO 采样没有基线，inUse 虚高 → 候选为空。
        // 明确告诉模型"稍后重试"，而不是让它据此放弃。
        var warmNote = IsSamplingCold(r.Body)
            ? "NOTE: MemPilot just started and its CPU/IO sampling is not warm yet — 'inUse' is " +
              "inflated and wouldSuspend may be empty. Retry in about 30 seconds before concluding " +
              "this machine cannot free memory.\n\n"
            : "";
        return ToolText(warmNote + Pretty(r.Body));
    }

    private static bool IsSamplingCold(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("samplingWarm", out var w)
                   && w.ValueKind == JsonValueKind.False;
        }
        catch { return false; }
    }

    private static async Task<JsonNode> LeaseAsync(JsonObject args, ILeaseApi client)
    {
        var action = Str(args, "action") ?? "";
        if (action == "acquire")
        {
            var gb = Num(args, "targetAvailableGb");
            if (gb is null || gb <= 0) return ToolError("acquire requires targetAvailableGb > 0");

            var body = new JsonObject
            {
                ["targetAvailableGb"] = gb,
                ["ttlSeconds"] = (int?)Num(args, "ttlSeconds") ?? 3600,
                ["policy"] = Str(args, "policy") ?? "soft",
                ["requester"] = Str(args, "requester") ?? "mcp",
                ["requesterPid"] = Pid(args) ?? Environment.ProcessId,
                ["priority"] = (int?)Num(args, "priority") ?? 50
            };
            if (Str(args, "project") is { } project) body["project"] = project;
            if (Str(args, "idempotencyKey") is { } idemKey) body["idempotencyKey"] = idemKey;
            // v0.93.0：透传可选 planId（来自 mem_plan 响应）以关联计划→租约证据链。
            if (Str(args, "planId") is { } planId && !string.IsNullOrWhiteSpace(planId)) body["planId"] = planId.Trim();
            // v0.94.0：透传可选 taskId（统一 Task schema；进入租约/事件/证据）。
            if (Str(args, "taskId") is { } taskId && taskId.Trim().Length > 0) body["taskId"] = taskId.Trim();
            CopyDenyNames(args, body);
            CopyResourceFields(args, body);

            // v0.92.0：waitSeconds 进请求体——新服务端在服务端排队/长轮询（超时返回 409 queue_timeout），
            // 旧服务端忽略未知字段并返回 409 lease_active，下面保留客户端退避重试兜底。
            int waitSeconds = Math.Clamp((int?)Num(args, "waitSeconds") ?? 0, 0, 120);
            if (waitSeconds > 0) body["waitSeconds"] = waitSeconds;
            var started = DateTime.UtcNow;
            var deadline = started.AddSeconds(waitSeconds);
            // 长轮询可能等满 waitSeconds 再执行腾挪：单次请求超时 = 等待 + 腾挪余量。
            TimeSpan? callTimeout = waitSeconds > 0 ? TimeSpan.FromSeconds(waitSeconds + 75) : null;

            while (true)
            {
                var r = await client.CallAsync(HttpMethod.Post, "/api/lease", body.ToJsonString(), timeout: callTimeout);
                if (r.Ok)
                {
                    var summary = SummarizeLease(r.Body);
                    double waited = Math.Max((DateTime.UtcNow - started).TotalSeconds, ReadWaitedSeconds(r.Body));
                    // v0.26.1：阈值 1s 太贴近 Task.Delay 的计时边界，实测会偶发落到 0.99x，
                    // 让"等过"的提示消失（测试因此 flaky）。半秒以上就值得说。
                    if (waitSeconds > 0 && waited >= 0.5)
                        summary = $"Waited {waited:F0}s for the previous lease to clear. " + summary;
                    return ToolText(summary + "\n\n" + Pretty(r.Body));
                }
                if (r.Status != 409) return ToolError(client.Explain(r));

                var code = ReadErrorCode(r.Body);
                if (code == "queue_timeout")
                {
                    double waitedTimed = Math.Max((DateTime.UtcNow - started).TotalSeconds, ReadWaitedSeconds(r.Body));
                    return ToolError($"Timed out after {waitedTimed:F0}s waiting. " + DescribeConflict(r.Body));
                }
                if (code == "queue_cancelled")
                    return ToolError("The queued lease request was cancelled before it could run. " + Pretty(r.Body));
                if (code == "idempotency_conflict")
                    return ToolError(client.Explain(r));
                if (code == "lease_budget_exceeded")
                    return ToolError(client.Explain(r));
                if (code is "cpu_exceeded" or "lease_admission_rejected"
                    || code.StartsWith("gpu_", StringComparison.Ordinal))
                    return ToolError(client.Explain(r));
                if (code == "idempotency_in_progress" && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(100);
                    continue;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    double waited = (DateTime.UtcNow - started).TotalSeconds;
                    var prefix = waitSeconds > 0 ? $"Timed out after {waited:F0}s waiting. " : "";
                    return ToolError(prefix + DescribeConflict(r.Body));
                }

                var retryAfter = ReadRetryAfter(r.Body) ?? 5;
                var remaining = Math.Max(1, (deadline - DateTime.UtcNow).TotalSeconds);
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(retryAfter, remaining)));
            }
        }

        if (action == "release")
        {
            var id = Str(args, "leaseId");
            if (string.IsNullOrEmpty(id))
            {
                // v0.60：不带 id 时只释放"你自己的"租约。旧实现取 /api/lease 的最高优先级租约，
                // 多租约下可能释放别人的。
                var (ownId, err) = await FindOwnLeaseIdAsync(client, Str(args, "requester") ?? "mcp");
                if (ownId == null) return ToolText(err ?? "No active lease to release.");
                id = ownId;
            }

            var r = await client.CallAsync(HttpMethod.Delete, "/api/lease/" + Uri.EscapeDataString(id));
            if (!r.Ok) return ToolError(client.Explain(r));
            return ToolText(SummarizeRelease(r.Body) + "\n\n" + Pretty(r.Body));
        }

        if (action == "renew")
        {
            var id = Str(args, "leaseId");
            if (string.IsNullOrEmpty(id))
            {
                var (ownId, err) = await FindOwnLeaseIdAsync(client, Str(args, "requester") ?? "mcp");
                if (ownId == null) return ToolText(err ?? "No active lease to renew.");
                id = ownId;
            }

            var body = new JsonObject { ["ttlSeconds"] = (int?)Num(args, "ttlSeconds") ?? 3600 };
            var r = await client.CallAsync(HttpMethod.Post,
                $"/api/lease/{Uri.EscapeDataString(id)}/renew", body.ToJsonString());
            if (!r.Ok) return ToolError(client.Explain(r));   // 410 由 Explain 说清"已过期、只能重申请"
            return ToolText(SummarizeRenew(r.Body) + "\n\n" + Pretty(r.Body));
        }

        return ToolError("action must be 'acquire', 'release' or 'renew'");
    }

    // ---- 摘要（模型先读这句，再决定要不要看 JSON）----

    /// <summary>
    /// 找到属于指定 requester 的活跃租约 id（v0.60 多租约）。
    ///
    /// v0.68.0（Q02 整改）：只在**唯一明确匹配**时操作。同一 requester 有多个活跃租约时
    /// 要求显式 leaseId；旧服务端回退路径只有在能确认租约归属时才使用，绝不猜"最高优先级"。
    /// </summary>
    private static async Task<(string? id, string? error)> FindOwnLeaseIdAsync(ILeaseApi client, string requester)
    {
        var list = await client.CallAsync(HttpMethod.Get, "/api/leases");
        if (list.Ok)
        {
            try
            {
                if (JsonNode.Parse(list.Body) is JsonArray arr)
                {
                    var matches = new List<string>();
                    foreach (var node in arr)
                    {
                        if (node is not JsonObject o) continue;
                        if (!string.Equals((string?)o["requester"], requester, StringComparison.OrdinalIgnoreCase)) continue;
                        if ((string?)o["state"] != "active") continue;
                        var id = (string?)o["id"];
                        if (!string.IsNullOrEmpty(id)) matches.Add(id);
                    }
                    return matches.Count switch
                    {
                        0 => (null, $"No active lease held by requester '{requester}'."),
                        1 => (matches[0], null),
                        _ => (null, $"Requester '{requester}' holds {matches.Count} active leases; pass leaseId explicitly."),
                    };
                }
            }
            catch { /* 解析失败 → 走兼容路径 */ }
        }

        // 兼容路径：旧服务端只有 /api/lease（最高优先级，可能不属于本 requester）。
        var cur = await client.CallAsync(HttpMethod.Get, "/api/lease");
        if (cur.Status == 404) return (null, "No active lease.");
        if (!cur.Ok) return (null, client.Explain(cur));
        var curId = TryReadId(cur.Body);
        if (string.IsNullOrEmpty(curId))
            return (null, "Could not read the active lease id: " + cur.Body);
        var owner = TryReadRequester(cur.Body);
        if (owner == null || !string.Equals(owner, requester, StringComparison.OrdinalIgnoreCase))
            return (null, $"The active lease does not belong to requester '{requester}'; pass leaseId explicitly.");
        return (curId, null);
    }

    /// <summary>denyNames 原样透传（服务端再归一化：精确名、忽略大小写、去空）。</summary>
    private static void CopyDenyNames(JsonObject args, JsonObject body)
    {
        if (args["denyNames"] is JsonArray deny && deny.Count > 0)
            body["denyNames"] = deny.DeepClone();
    }

    /// <summary>v0.99.0：三域/多维资源/硬限/服务租约字段透传（数值原样交给服务端校验并返回 400）。</summary>
    private static void CopyResourceFields(JsonObject args, JsonObject body)
    {
        if (Str(args, "domain") is { } domain) body["domain"] = domain;
        if (Num(args, "cpuPercent") is { } cpu) body["cpuPercent"] = (int)Math.Round(cpu);
        if (Num(args, "gpuVramMb") is { } vram) body["gpuVramMb"] = (int)Math.Round(vram);
        if (Str(args, "gpuMode") is { } gpuMode) body["gpuMode"] = gpuMode;
        if (Num(args, "gpuIndex") is { } gpuIndex) body["gpuIndex"] = (int)Math.Round(gpuIndex);
        if (Num(args, "maxMemoryMb") is { } maxMemory) body["maxMemoryMb"] = (int)Math.Round(maxMemory);
        if (args["autoRenew"] is JsonValue ar && ar.TryGetValue<bool>(out var autoRenew) && autoRenew)
            body["autoRenew"] = true;
        if (args["service"] is JsonValue sv && sv.TryGetValue<bool>(out var service) && service)
            body["service"] = true;
    }

    private static string SummarizeLease(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            double achieved = root.TryGetProperty("achievedAvailableGb", out var a) ? a.GetDouble() : 0;
            double target = root.TryGetProperty("targetAvailableGb", out var t) ? t.GetDouble() : 0;
            double shortfall = root.TryGetProperty("shortfallGb", out var s) ? s.GetDouble() : 0;
            int suspended = root.TryGetProperty("suspended", out var su) && su.ValueKind == JsonValueKind.Array
                ? su.GetArrayLength() : 0;
            return $"Lease active: achieved {achieved:F1} GB of {target:F1} GB requested " +
                   $"(shortfall {shortfall:F1} GB), {suspended} process(es) suspended. " +
                   (shortfall > 0.05
                       ? "The job may not fit — consider reducing its memory footprint, then release this lease."
                       : "Call mem_lease with action=release and this id when the job finishes.");
        }
        catch { return "Lease acquired."; }
    }

    /// <summary>409 的可读版本：谁占着、还剩多久、腾了多少——比原始 JSON 更适合模型决策。</summary>
    private static string DescribeConflict(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("holder", out var h) || h.ValueKind != JsonValueKind.Object)
                return "A lease is already active. Release it (mem_lease action=release) or retry with waitSeconds.";
            var who = h.TryGetProperty("requester", out var rq) ? rq.GetString() : "?";
            double rem = h.TryGetProperty("remainingSeconds", out var rs) && rs.TryGetDouble(out var d) ? d : 0;
            double gb = h.TryGetProperty("achievedAvailableGb", out var ag) && ag.TryGetDouble(out var g) ? g : 0;
            return $"A lease is already active: held by \"{who}\", {rem:F0}s left, {gb:F1} GB. " +
                   "Release it (mem_lease action=release) or retry with waitSeconds.";
        }
        catch
        {
            return "A lease is already active. Release it (mem_lease action=release) or retry with waitSeconds.";
        }
    }

    private static double? ReadRetryAfter(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("retryAfterSeconds", out var r) && r.TryGetDouble(out var d))
                return Math.Clamp(d, 1, 30);
        }
        catch { /* 服务端没给就按默认退避 */ }
        return null;
    }

    private static string ReadErrorCode(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String
                ? e.GetString() ?? "" : "";
        }
        catch { return ""; }
    }

    private static double ReadWaitedSeconds(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("waitedSeconds", out var w) && w.TryGetDouble(out var d)
                ? Math.Max(0, d) : 0;
        }
        catch { return 0; }
    }

    private static string SummarizeRenew(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var expires = root.TryGetProperty("expiresUtc", out var e) ? e.GetString() : "?";
            int count = root.TryGetProperty("renewCount", out var rc) && rc.TryGetInt32(out var n) ? n : 0;
            double remaining = root.TryGetProperty("remainingSeconds", out var rs) && rs.TryGetDouble(out var s) ? s : 0;
            return $"Lease renewed (#{count}), valid for another {remaining / 60:F0} min (until {expires}).";
        }
        catch { return "Lease renewed."; }
    }

    private static string SummarizeRelease(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var state = root.TryGetProperty("state", out var st) ? st.GetString() : "?";
            int total = 0, restored = 0, exited = 0;
            if (root.TryGetProperty("suspended", out var su) && su.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in su.EnumerateArray())
                {
                    total++;
                    var outcome = p.TryGetProperty("outcome", out var oc) && oc.ValueKind == JsonValueKind.String
                        ? (oc.GetString() ?? "").ToLowerInvariant() : "";
                    if (outcome == "exited") exited++;
                    else if (outcome == "restored" || p.TryGetProperty("restored", out var r) && r.ValueKind == JsonValueKind.True)
                        restored++;
                }
            }
            var verdict = root.TryGetProperty("verdict", out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;
            var text = $"Lease {state}. Suspended processes restored: {restored}/{total}.";
            if (exited > 0) text += $" ({exited} already exited)";
            if (!string.IsNullOrEmpty(verdict)) text += $" Verdict: {verdict}.";
            return text;
        }
        catch { return "Lease released."; }
    }

    private static string TryReadId(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "";
        }
        catch { return ""; }
    }

    private static string? TryReadRequester(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("requester", out var r) ? r.GetString() : null;
        }
        catch { return null; }
    }

    // ---- JSON 小工具 ----

    private static string Pretty(string json)
    {
        try { return JsonNode.Parse(json)?.ToJsonString(PrettyJson) ?? json; }
        catch { return json; }
    }

    private static double? Num(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    private static int? Pid(JsonObject o, string key = "requesterPid") =>
        o[key] is JsonValue v && v.TryGetValue<int>(out var i) && i > 0 ? i : null;

    private static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static JsonNode ToolText(string text) => new JsonObject
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
        ["isError"] = false
    };

    private static JsonNode ToolError(string message) => new JsonObject
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = message } },
        ["isError"] = true
    };
}
