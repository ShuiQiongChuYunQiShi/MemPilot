using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot lease <status|plan|acquire|renew|release|queue|cancel|events|evidence|ledger>`（v0.94.0）：
/// 面向 agent/脚本的完整租约 HTTP 客户端（与 `lease run` / `lease export` 并存）。
///
/// 安全边界不变：只做 HTTP 调用与输出格式化，不直接处置进程；`--json` 输出可机读 JSON。
/// 退出码：0 成功，1 请求失败（含 404/410/500），2 参数错误，3 不可达/未授权，4 冲突（409 或预算拒绝）。
/// </summary>
internal static class LeaseClient
{
    public const int ExitFailed = 1;
    public const int ExitUsage = 2;
    public const int ExitUnavailable = 3;
    public const int ExitConflict = 4;

    private static readonly string[] CommonValueOpts = { "--port", "--data-dir", "--token" };

    private sealed class Spec
    {
        public string[] ValueOpts = Array.Empty<string>();
        public string[] FlagOpts = Array.Empty<string>();
        public int MaxPos;
    }

    private sealed class Parsed
    {
        public Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Pos = new();
        public bool Json => Flags.Contains("--json");
    }

    public static int Run(string sub, string[] args) => RunWithIO(sub, args, Console.Out, Console.Error);

    internal static int RunWithIO(string sub, string[] args, TextWriter stdout, TextWriter stderr,
        ILeaseApi? api = null, Func<bool>? stop = null)
    {
        var cmd = (sub ?? "").Trim().ToLowerInvariant();
        if (cmd == "" || cmd is "help" or "--help" or "-h" or "/?")
        {
            PrintUsage(stdout);
            return 0;
        }
        var spec = SpecFor(cmd);
        if (spec == null)
        {
            stderr.WriteLine($"unknown lease command: {sub}");
            PrintUsage(stderr);
            return ExitUsage;
        }
        var p = Parse(args, spec, out var parseError);
        if (p == null)
        {
            stderr.WriteLine(parseError);
            return ExitUsage;
        }
        if (p.Flags.Contains("--help"))
        {
            PrintUsage(stdout);
            return 0;
        }

        ILeaseApi client;
        if (api != null)
        {
            client = api;
        }
        else
        {
            int? port = null;
            if (p.Values.TryGetValue("--port", out var portRaw))
            {
                if (!int.TryParse(portRaw, out var portVal) || portVal <= 0 || portVal > 65535)
                {
                    stderr.WriteLine("--port needs an integer 1-65535");
                    return ExitUsage;
                }
                port = portVal;
            }
            var dataDir = p.Values.TryGetValue("--data-dir", out var dd) && dd.Length > 0
                ? dd
                : MemPilotPaths.ResolveDataDirReadOnly();
            p.Values.TryGetValue("--token", out var tokenOverride);
            client = new LeaseHttp(dataDir, port, tokenOverride);
            if (!client.HasToken)
            {
                stderr.WriteLine("[mempilot] no lease token found. Start MemPilot once and enable " +
                                  "Settings -> 租约 API, then retry.");
                return ExitUnavailable;
            }
        }

        return cmd switch
        {
            "status" => Status(client, p, stdout, stderr),
            "plan" => Plan(client, p, stdout, stderr),
            "acquire" => Acquire(client, p, stdout, stderr),
            "renew" => Renew(client, p, stdout, stderr),
            "release" => Release(client, p, stdout, stderr),
            "queue" => Queue(client, p, stdout, stderr),
            "cancel" => Cancel(client, p, stdout, stderr),
            "events" => Events(client, p, stdout, stderr, stop),
            "evidence" => Evidence(client, p, stdout, stderr),
            "ledger" => Ledger(client, p, stdout, stderr),
            _ => ExitUsage
        };
    }

    private static Spec? SpecFor(string cmd) => cmd switch
    {
        "status" => new Spec { MaxPos = 0 },
        "plan" => new Spec
        {
            ValueOpts = new[] { "--gb", "--policy", "--requester", "--pid", "--priority", "--ttl", "--project", "--task-id", "--deny" },
            MaxPos = 0
        },
        "acquire" => new Spec
        {
            ValueOpts = new[]
            {
                "--gb", "--ttl", "--policy", "--wait", "--requester", "--priority", "--project", "--task-id",
                "--idempotency-key", "--plan-id", "--pid", "--deny"
            },
            MaxPos = 0
        },
        "renew" => new Spec { ValueOpts = new[] { "--id", "--ttl" }, MaxPos = 1 },
        "release" => new Spec { ValueOpts = new[] { "--id" }, MaxPos = 1 },
        "queue" => new Spec { MaxPos = 0 },
        "cancel" => new Spec { ValueOpts = new[] { "--id" }, MaxPos = 1 },
        "events" => new Spec
        {
            ValueOpts = new[] { "--after", "--limit", "--types", "--wait" },
            FlagOpts = new[] { "--follow", "--json-lines" },
            MaxPos = 0
        },
        "evidence" => new Spec { ValueOpts = new[] { "--id" }, MaxPos = 1 },
        "ledger" => new Spec { ValueOpts = new[] { "--limit" }, MaxPos = 0 },
        _ => null
    };

    private static Parsed? Parse(string[] args, Spec spec, out string? error)
    {
        error = null;
        var p = new Parsed();
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("-", StringComparison.Ordinal)) { p.Pos.Add(a); continue; }
            var lower = a.ToLowerInvariant();
            if (lower is "--help" or "-h" or "/?") { p.Flags.Add("--help"); continue; }
            if (lower == "--json") { p.Flags.Add("--json"); continue; }
            if (spec.FlagOpts.Contains(lower, StringComparer.OrdinalIgnoreCase))
            {
                p.Flags.Add(lower);
                continue;
            }
            if (spec.ValueOpts.Contains(lower, StringComparer.OrdinalIgnoreCase)
                || CommonValueOpts.Contains(lower, StringComparer.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length) { error = $"{a} needs a value"; return null; }
                p.Values[lower] = args[++i];
                continue;
            }
            error = $"unknown option: {a}";
            return null;
        }
        if (p.Pos.Count > spec.MaxPos)
        {
            error = "unexpected positional argument(s)";
            return null;
        }
        return p;
    }

    // ================= commands =================

    private static int Status(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr)
    {
        var r = Call(api, HttpMethod.Get, "/api/status");
        if (!r.Ok) return Fail(api, r, stderr);
        if (p.Json) { WriteJson(stdout, r.Body); return 0; }
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            int active = root.TryGetProperty("leases", out var leases) && leases.ValueKind == JsonValueKind.Array
                ? leases.GetArrayLength() : 0;
            stdout.WriteLine($"MemPilot {Str(root, "version")} · available {Num(root, "availableGb"):F1}/" +
                             $"{Num(root, "totalGb"):F1} GB · active leases {active} · " +
                             $"events {Str(root, "eventsLatestCursor")} · schema v{Int(root, "schemaVersion")}");
            if (root.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Array)
            {
                var list = caps.EnumerateArray().Select(c => c.GetString() ?? "").Where(s => s.Length > 0);
                stdout.WriteLine("capabilities: " + string.Join(", ", list));
            }
            return 0;
        }
        catch (Exception ex) { stderr.WriteLine("bad status JSON: " + ex.Message); return ExitFailed; }
    }

    private static int Plan(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr)
    {
        var body = BuildLeaseBody(p, out var bodyError, forPlan: true);
        if (body == null) return Usage(stderr, bodyError!);
        var r = Call(api, HttpMethod.Post, "/api/plan", JsonSerializer.Serialize(body));
        if (!r.Ok) return Fail(api, r, stderr, conflictOn409: false);
        if (p.Json) { WriteJson(stdout, r.Body); return 0; }
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            bool feasible = root.TryGetProperty("feasible", out var f) && f.ValueKind == JsonValueKind.True;
            int wouldSuspend = root.TryGetProperty("wouldSuspend", out var ws) && ws.ValueKind == JsonValueKind.Array
                ? ws.GetArrayLength() : 0;
            int excluded = root.TryGetProperty("excluded", out var ex) && ex.ValueKind == JsonValueKind.Object
                ? Int(ex, "total") : 0;
            stdout.WriteLine($"plan {Str(root, "planId")}: {(feasible ? "feasible" : "shortfall")} · " +
                             $"projected {Num(root, "projectedAvailableGb"):F1} GB · shortfall {Num(root, "shortfallGb"):F1} GB · " +
                             $"wouldSuspend {wouldSuspend} · excluded {excluded} · basis {Str(root, "projectionBasis")}");
            return 0;
        }
        catch (Exception ex) { stderr.WriteLine("bad plan JSON: " + ex.Message); return ExitFailed; }
    }

    private static int Acquire(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr)
    {
        var body = BuildLeaseBody(p, out var bodyError, forPlan: false);
        if (body == null) return Usage(stderr, bodyError!);
        int wait = 0;
        if (p.Values.TryGetValue("--wait", out var waitRaw))
        {
            if (!int.TryParse(waitRaw, out wait) || wait < 0)
                return Usage(stderr, "--wait needs a non-negative integer");
            wait = LeaseQueuePolicy.NormalizeWaitSeconds(wait);
            body["waitSeconds"] = wait;
        }
        if (p.Values.TryGetValue("--idempotency-key", out var idem))
        {
            if (!LeaseQueuePolicy.TryNormalizeIdempotencyKey(idem, out var normalized) || normalized == null)
                return Usage(stderr, "--idempotency-key must be 1-128 characters");
            body["idempotencyKey"] = normalized;
        }
        else
        {
            body["idempotencyKey"] = "cli-" + Guid.NewGuid().ToString("N")[..16];
        }
        if (p.Values.TryGetValue("--plan-id", out var planId) && !string.IsNullOrWhiteSpace(planId))
            body["planId"] = planId.Trim();

        TimeSpan? timeout = wait > 0 ? TimeSpan.FromSeconds(wait + 75) : null;
        var r = Call(api, HttpMethod.Post, "/api/lease", JsonSerializer.Serialize(body), timeout);
        if (!r.Ok) return Fail(api, r, stderr);
        if (p.Json) { WriteJson(stdout, r.Body); return 0; }
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            var id = Str(root, "id");
            stdout.WriteLine($"lease {id}: state {Str(root, "state")} · achieved {Num(root, "achievedAvailableGb"):F1}/" +
                             $"{Num(root, "targetAvailableGb"):F1} GB" +
                             (Num(root, "shortfallGb") > 0.05 ? $" · shortfall {Num(root, "shortfallGb"):F1} GB" : "") +
                             $" · verdict {Str(root, "verdict")} · expires {Str(root, "expiresUtc")}");
            return 0;
        }
        catch (Exception ex) { stderr.WriteLine("bad lease JSON: " + ex.Message); return ExitFailed; }
    }

    private static int Renew(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr)
    {
        var id = IdArg(p);
        if (string.IsNullOrEmpty(id)) return Usage(stderr, "renew needs --id <leaseId>");
        int ttl = 0;
        if (p.Values.TryGetValue("--ttl", out var ttlRaw) && (!int.TryParse(ttlRaw, out ttl) || ttl < 0))
            return Usage(stderr, "--ttl needs a non-negative integer");
        var r = Call(api, HttpMethod.Post, "/api/lease/" + Uri.EscapeDataString(id) + "/renew",
            JsonSerializer.Serialize(new { ttlSeconds = ttl }));
        if (!r.Ok) return Fail(api, r, stderr, conflictOn409: false);
        if (p.Json) { WriteJson(stdout, r.Body); return 0; }
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            stdout.WriteLine($"renewed lease {id}: expires {Str(root, "expiresUtc")} · renewCount {Int(root, "renewCount")}");
            return 0;
        }
        catch (Exception ex) { stderr.WriteLine("bad renew JSON: " + ex.Message); return ExitFailed; }
    }

    private static int Release(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr)
    {
        var id = IdArg(p);
        if (string.IsNullOrEmpty(id)) return Usage(stderr, "release needs --id <leaseId>");
        var r = Call(api, HttpMethod.Delete, "/api/lease/" + Uri.EscapeDataString(id));
        if (!r.Ok) return Fail(api, r, stderr, conflictOn409: false);
        if (p.Json) { WriteJson(stdout, r.Body); return 0; }
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            int total = 0, failed = 0;
            if (root.TryGetProperty("suspended", out var sus) && sus.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in sus.EnumerateArray())
                {
                    total++;
                    var outcome = Str(s, "outcome").ToLowerInvariant();
                    if (outcome is "failed" or "pending") failed++;
                }
            }
            stdout.WriteLine($"released lease {id}: state {Str(root, "state")} · verdict {Str(root, "verdict")} · " +
                             (total == 0 ? "no suspended processes" : $"restore failed {failed}/{total}"));
            return 0;
        }
        catch (Exception ex) { stderr.WriteLine("bad release JSON: " + ex.Message); return ExitFailed; }
    }

    private static int Queue(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr)
    {
        var r = Call(api, HttpMethod.Get, "/api/queue");
        if (!r.Ok) return Fail(api, r, stderr);
        if (p.Json) { WriteJson(stdout, r.Body); return 0; }
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            var entries = root.TryGetProperty("entries", out var e) && e.ValueKind == JsonValueKind.Array
                ? e.EnumerateArray().ToList() : new List<JsonElement>();
            stdout.WriteLine($"queue: {entries.Count} waiting" +
                             (entries.Count == 0 ? " (empty)" : ""));
            foreach (var en in entries)
            {
                stdout.WriteLine($"  #{Int(en, "position")} {Str(en, "id")} · {Str(en, "requester")} · " +
                                 $"P{Int(en, "priority")} · target {Num(en, "targetAvailableGb"):F1} GB · " +
                                 $"waited {Num(en, "waitedSeconds"):F0}/{Int(en, "timeoutSeconds")}s · {Str(en, "state")}");
            }
            return 0;
        }
        catch (Exception ex) { stderr.WriteLine("bad queue JSON: " + ex.Message); return ExitFailed; }
    }

    private static int Cancel(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr)
    {
        var id = IdArg(p);
        if (string.IsNullOrEmpty(id)) return Usage(stderr, "cancel needs --id <queueId>");
        var r = Call(api, HttpMethod.Delete, "/api/queue/" + Uri.EscapeDataString(id));
        if (!r.Ok) return Fail(api, r, stderr, conflictOn409: false);
        if (p.Json) { WriteJson(stdout, r.Body); return 0; }
        stdout.WriteLine($"cancelled queued request {id}");
        return 0;
    }

    private static int Evidence(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr)
    {
        var id = IdArg(p);
        if (string.IsNullOrEmpty(id)) return Usage(stderr, "evidence needs --id <leaseId>");
        var r = Call(api, HttpMethod.Get, "/api/lease/" + Uri.EscapeDataString(id) + "/evidence");
        if (!r.Ok) return Fail(api, r, stderr, conflictOn409: false);
        if (p.Json) { WriteJson(stdout, r.Body); return 0; }
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            stdout.WriteLine($"evidence {Str(root, "id")}: kind {Str(root, "kind")} · outcome {Str(root, "outcome")} · verdict {Str(root, "verdict")}");
            stdout.WriteLine($"requester {Str(root, "requester")} · project {Str(root, "project")} · " +
                             $"target {Num(root, "targetAvailableGb"):F1} GB · achieved {Num(root, "achievedAvailableGb"):F1} GB · " +
                             $"shortfall {Num(root, "shortfallGb"):F1} GB");
            if (root.TryGetProperty("restore", out var restore) && restore.ValueKind == JsonValueKind.Object)
                stdout.WriteLine($"restore: total {Int(restore, "total")} · restored {Int(restore, "restored")} · " +
                                 $"exited {Int(restore, "exited")} · failed {Int(restore, "failed")} · " +
                                 $"pending {Int(restore, "pending")} · {Str(restore, "verdict")}");
            return 0;
        }
        catch (Exception ex) { stderr.WriteLine("bad evidence JSON: " + ex.Message); return ExitFailed; }
    }

    private static int Ledger(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr)
    {
        int limit = 100;
        if (p.Values.TryGetValue("--limit", out var limitRaw) && (!int.TryParse(limitRaw, out limit) || limit < 1))
            return Usage(stderr, "--limit needs a positive integer");
        var r = Call(api, HttpMethod.Get, $"/api/leases/ledger?limit={limit}");
        if (!r.Ok) return Fail(api, r, stderr);
        if (p.Json) { WriteJson(stdout, r.Body); return 0; }
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            var entries = root.TryGetProperty("entries", out var e) && e.ValueKind == JsonValueKind.Array
                ? e.EnumerateArray().ToList() : new List<JsonElement>();
            stdout.WriteLine($"ledger: {entries.Count} entries (total {Int(root, "total")})");
            foreach (var en in entries)
                stdout.WriteLine($"  {Str(en, "recordedUtc")} {Str(en, "id")} · {Str(en, "kind")} · " +
                                 $"{Str(en, "outcome")} · {Str(en, "verdict")} · {Str(en, "requester")} · " +
                                 $"target {Num(en, "targetAvailableGb"):F1} GB");
            return 0;
        }
        catch (Exception ex) { stderr.WriteLine("bad ledger JSON: " + ex.Message); return ExitFailed; }
    }

    private static int Events(ILeaseApi api, Parsed p, TextWriter stdout, TextWriter stderr, Func<bool>? stop)
    {
        int limit = 100, wait = 0;
        if (p.Values.TryGetValue("--limit", out var limitRaw) && (!int.TryParse(limitRaw, out limit) || limit < 1))
            return Usage(stderr, "--limit needs a positive integer");
        if (p.Values.TryGetValue("--wait", out var waitRaw) && (!int.TryParse(waitRaw, out wait) || wait < 0))
            return Usage(stderr, "--wait needs a non-negative integer");
        wait = Math.Clamp(wait, 0, 30);
        p.Values.TryGetValue("--after", out var after);
        p.Values.TryGetValue("--types", out var types);
        bool follow = p.Flags.Contains("--follow");
        bool jsonLines = p.Flags.Contains("--json-lines");

        int iterations = 0;
        while (true)
        {
            iterations++;
            var path = BuildEventsPath(after, limit, types, follow ? Math.Max(wait, 1) : wait);
            var timeout = TimeSpan.FromSeconds((follow ? Math.Max(wait, 1) : wait) + 20);
            var r = Call(api, HttpMethod.Get, path, timeout: timeout);
            if (!r.Ok) return Fail(api, r, stderr, conflictOn409: false);
            string? nextCursor = null;
            try
            {
                using var doc = JsonDocument.Parse(r.Body);
                var root = doc.RootElement;
                nextCursor = root.TryGetProperty("cursor", out var c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString() : null;
                var events = root.TryGetProperty("events", out var evs) && evs.ValueKind == JsonValueKind.Array
                    ? evs.EnumerateArray().ToList() : new List<JsonElement>();
                if (p.Json && !jsonLines)
                {
                    WriteJson(stdout, r.Body);
                }
                else if (jsonLines)
                {
                    foreach (var ev in events) stdout.WriteLine(JsonSerializer.Serialize(ev, CompactJson));
                }
                else if (!follow || events.Count > 0)
                {
                    if (events.Count == 0)
                        stdout.WriteLine($"no new events (cursor {nextCursor ?? after ?? ""})");
                    foreach (var ev in events) stdout.WriteLine(DescribeEvent(ev));
                    if (!follow)
                        stdout.WriteLine($"cursor {nextCursor} · latest {Str(root, "latestCursor")}");
                }
            }
            catch (Exception ex) { stderr.WriteLine("bad events JSON: " + ex.Message); return ExitFailed; }

            if (!follow) return 0;
            if (!string.IsNullOrEmpty(nextCursor)) after = nextCursor;
            if (stop != null && stop()) return 0;
            if (iterations > 100000) return 0;   // 防御：极端情况下不让循环无限跑
        }
    }

    // ================= helpers =================

    private static Dictionary<string, object?>? BuildLeaseBody(Parsed p, out string? error, bool forPlan)
    {
        error = null;
        if (!p.Values.TryGetValue("--gb", out var gbRaw)
            || !double.TryParse(gbRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var gb) || gb <= 0)
        {
            error = "--gb <GB> is required and must be > 0";
            return null;
        }
        var body = new Dictionary<string, object?> { ["targetAvailableGb"] = gb };
        if (p.Values.TryGetValue("--policy", out var pol))
            body["policy"] = pol.Trim().ToLowerInvariant() == "hard" ? "hard" : "soft";
        else if (forPlan)
            body["policy"] = "soft";
        if (p.Values.TryGetValue("--requester", out var req)) body["requester"] = req;
        else if (!forPlan) body["requester"] = "cli";
        if (p.Values.TryGetValue("--project", out var proj)) body["project"] = proj;
        if (p.Values.TryGetValue("--task-id", out var taskId) && !string.IsNullOrWhiteSpace(taskId))
            body["taskId"] = taskId.Trim();
        if (p.Values.TryGetValue("--pid", out var pidRaw))
        {
            if (!int.TryParse(pidRaw, out var pid) || pid < 0) { error = "--pid needs a non-negative integer"; return null; }
            body["requesterPid"] = pid;
        }
        if (p.Values.TryGetValue("--priority", out var priRaw))
        {
            if (!int.TryParse(priRaw, out var pri)) { error = "--priority needs an integer 0-100"; return null; }
            body["priority"] = Math.Clamp(pri, 0, 100);
        }
        if (p.Values.TryGetValue("--ttl", out var ttlRaw))
        {
            if (!int.TryParse(ttlRaw, out var ttl) || ttl <= 0) { error = "--ttl needs a positive integer"; return null; }
            body["ttlSeconds"] = Math.Clamp(ttl, 30, 86400);
        }
        if (p.Values.TryGetValue("--deny", out var denyRaw) && !string.IsNullOrWhiteSpace(denyRaw))
        {
            var names = denyRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(n => n.Length > 0).ToList();
            if (names.Count > 0) body["denyNames"] = names;
        }
        if (forPlan)
        {
            // /api/plan 不接受 waitSeconds/idempotencyKey/planId；请求体只保留预演相关字段。
            body.Remove("waitSeconds");
            body.Remove("idempotencyKey");
            body.Remove("planId");
        }
        return body;
    }

    private static string IdArg(Parsed p)
    {
        if (p.Values.TryGetValue("--id", out var id) && !string.IsNullOrWhiteSpace(id)) return id.Trim();
        return p.Pos.Count > 0 ? p.Pos[0].Trim() : "";
    }

    private static string BuildEventsPath(string? after, int limit, string? types, int wait)
    {
        var parts = new List<string> { "limit=" + limit.ToString(CultureInfo.InvariantCulture) };
        if (!string.IsNullOrWhiteSpace(after)) parts.Add("after=" + Uri.EscapeDataString(after.Trim()));
        if (!string.IsNullOrWhiteSpace(types)) parts.Add("types=" + Uri.EscapeDataString(types.Trim()));
        if (wait > 0) parts.Add("waitSeconds=" + wait.ToString(CultureInfo.InvariantCulture));
        return "/api/events?" + string.Join("&", parts);
    }

    private static string DescribeEvent(JsonElement ev)
    {
        var time = "--:--:--";
        if (ev.TryGetProperty("timeUtc", out var te) && te.ValueKind == JsonValueKind.String
            && DateTime.TryParse(te.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
            time = dt.ToLocalTime().ToString("HH:mm:ss");
        var type = Str(ev, "type");
        var id = Str(ev, "leaseId");
        if (id.Length == 0 && ev.TryGetProperty("entity", out var ent) && ent.ValueKind == JsonValueKind.Object)
            id = Str(ent, "id");
        var requester = Str(ev, "requester");
        var detail = Str(ev, "detail");
        return $"{time}  {type,-26}  {id,-12}  {requester}{(detail.Length > 0 ? "  " + detail : "")}";
    }

    private static LeaseHttp.Result Call(ILeaseApi api, HttpMethod method, string path, string? json = null,
        TimeSpan? timeout = null)
        => api.CallAsync(method, path, json, timeout: timeout).GetAwaiter().GetResult();

    private static int Fail(ILeaseApi api, LeaseHttp.Result r, TextWriter stderr, bool conflictOn409 = true)
    {
        stderr.WriteLine("[mempilot] " + api.Explain(r));
        if (r.Status == 0 || r.Status == 401 || r.Status == 503) return ExitUnavailable;
        if (r.Status == 409 && conflictOn409) return ExitConflict;
        return ExitFailed;
    }

    private static int Usage(TextWriter stderr, string message)
    {
        stderr.WriteLine(message);
        PrintUsage(stderr);
        return ExitUsage;
    }

    private static string Pretty(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement,
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
        }
        catch { return json; }
    }

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static void WriteJson(TextWriter stdout, string body) => stdout.WriteLine(Pretty(body));

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double Num(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : 0;

    private static int Int(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("""
            usage: mempilot lease <command> [options]

            commands (v0.94.0 HTTP client; --json prints machine-readable JSON):
              status                         lease API status / capabilities / limits
              plan --gb <GB> [options]       zero-action preview (returns planId + budget)
              acquire --gb <GB> [options]    acquire a lease (wait/idempotency/planId/taskId)
              renew --id <id> [--ttl <s>]    renew a lease
              release --id <id>              release a lease (restores suspended processes)
              queue                          server-side queue snapshot
              cancel --id <id>               cancel a queued request
              events [--after C] [--limit N] [--types a,b] [--wait N] [--follow] [--json-lines]
                                             cursor event stream (--follow long-polls forever)
              evidence --id <id>             verification chain evidence for a lease/queue id
              ledger [--limit N]             terminal evidence ledger (newest first)
              export ...                     local lease-ledger.jsonl export (see `lease export --help`)
              run ...                        wrap a command with automatic acquire/release (see `lease run --help`)

            common options:
              --json                         machine-readable output
              --port <port>                  override lease API port
              --data-dir <dir>               data directory for token/config
              --token <token>                override bearer token
              --help, -h                     show this help

            lease options: --policy soft|hard --ttl <s> --wait <s> --requester <name> --priority <0-100>
              --project <id> --task-id <id> --pid <pid> --deny <a,b> --idempotency-key <k> --plan-id <p>

            exit codes: 0 ok, 1 request failed, 2 bad arguments, 3 unreachable/unauthorized, 4 conflict/budget.
            """);
    }
}
