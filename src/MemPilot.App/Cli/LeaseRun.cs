using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using MemPilot.Helpers;
using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot lease run --gb 16 [--ttl 3600] [--policy soft|hard] [--wait 60] [--dry-run] -- python gen.py`
///
/// 为什么需要这个命令：租约的 MCP 形态只覆盖"有 MCP 客户端的 agent"，而现实里 AI 任务是
/// agent 直接跑一条命令行脚本——让 agent 自己管"申请-执行-归还"很容易漏 release。
/// 一条命令把任务包住，归还由进程边界保证（finally），agent 只需在命令前面加几个字。
///
/// requesterPid 传**包装进程自己**的 PID：子进程是它的孩子，服务端的子树遍历会自动覆盖，
/// 所以租约永远不会把任务自己的进程挂起——不需要先起子进程再回头改租约。
///
/// 退出码（v0.69.0 把三个状态分开）：子进程的退出码原样透传；2 = 参数错误；
/// 3 = MemPilot 未运行/租约 API 未开；4 = 租约被占用且 --wait 用尽；
/// 5 = 子任务成功但租约归还失败；6 = 子任务成功、归还成功但挂起进程恢复不完整；
/// 130 = Ctrl+C。每次运行结束都向 stderr 输出一行可机读结果：
/// `[mempilot] result: {"childExit":0,"leaseRelease":"ok|failed|skipped","restore":"ok|incomplete|unknown"}`。
/// </summary>
internal static class LeaseRun
{
    private const int ExitUsage = 2;
    private const int ExitUnavailable = 3;
    private const int ExitConflict = 4;
    private const int ExitReleaseFailed = 5;
    private const int ExitRestoreIncomplete = 6;
    /// <summary>v0.99.0：硬限（--max-memory-mb / --cpu-percent）无法绑定到子进程 Job 时返回（E_LEASE_HARD_LIMIT）。</summary>
    private const int ExitHardLimit = 7;
    private const int ExitInterrupted = 130;

    internal sealed record ChildRun(int? ExitCode, bool HardLimitFailure);

    internal const string HardLimitCode = "E_LEASE_HARD_LIMIT";

    public static int Run(string[] args)
    {
        var opt = Options.Parse(args, out var parseError);
        if (opt == null)
        {
            Console.Error.WriteLine("[mempilot] " + parseError);
            PrintUsage();
            return ExitUsage;
        }
        if (opt.Gb <= 0)
        {
            // v0.72.0：--gb 可省，但必须配 --project 且外部项目清单里有 memoryBudgetMb。
            var projects = LoadExternalProjectsReadOnly();
            if (opt.Project != null)
            {
                var spec = ExternalProjectSource.FindById(projects.Projects, opt.Project);
                if (spec != null) opt.Project = spec.Id;   // 本地规范化（老服务端也能看到规范 id）
            }
            var resolved = ResolveProjectBudget(0, opt.Project, projects.Projects);
            if (resolved.Error != null)
            {
                Console.Error.WriteLine("[mempilot] " + resolved.Error);
                PrintUsage();
                return ExitUsage;
            }
            opt.Gb = resolved.Gb;
            Console.Error.WriteLine(
                $"[mempilot] project '{opt.Project}': using memoryBudgetMb {resolved.BudgetMb:0.#} MB -> {opt.Gb:0.##} GB");
        }
        if (!opt.DryRun && opt.Command.Count == 0)
        {
            Console.Error.WriteLine("[mempilot] no command given; put it after `--` (e.g. `-- python gen.py`)");
            PrintUsage();
            return ExitUsage;
        }

        var http = new LeaseHttp(port: opt.Port);
        if (!http.HasToken)
        {
            Console.Error.WriteLine("[mempilot] no lease token found. Start MemPilot once and enable " +
                                    "Settings -> 租约 API, then retry.");
            return ExitUnavailable;
        }

        var status = http.CallAsync(HttpMethod.Get, "/api/status").GetAwaiter().GetResult();
        if (!status.Ok)
        {
            Console.Error.WriteLine("[mempilot] " + http.Explain(status));
            return ExitUnavailable;
        }

        // v0.92.0：每次运行生成幂等键（可用 --idempotency-key 覆盖）——重试不重复创建租约；
        // waitSeconds 进请求体：新服务端排队，旧服务端忽略未知字段仍走客户端退避。
        var idemKey = opt.IdempotencyKey ?? ("cli-" + Guid.NewGuid().ToString("N")[..16]);
        var bodyFields = new Dictionary<string, object?>
        {
            ["targetAvailableGb"] = opt.Gb,
            ["ttlSeconds"] = opt.Ttl,
            ["policy"] = opt.Policy,
            ["requester"] = opt.Requester,
            ["requesterPid"] = Environment.ProcessId,
            ["priority"] = opt.Priority,
            ["project"] = opt.Project,
            ["waitSeconds"] = opt.WaitSeconds,
            ["idempotencyKey"] = idemKey
        };
        if (!string.IsNullOrEmpty(opt.TaskId)) bodyFields["taskId"] = opt.TaskId;
        // v0.99.0：多维资源准入与硬限/自动续期字段
        if (opt.CpuPercent is { } cpuPercent) bodyFields["cpuPercent"] = cpuPercent;
        if (opt.GpuVramMb is { } gpuVram)
        {
            bodyFields["gpuVramMb"] = gpuVram;
            bodyFields["gpuMode"] = opt.GpuMode ?? "shared";
        }
        if (opt.GpuIndex is { } gpuIndex) bodyFields["gpuIndex"] = gpuIndex;
        if (opt.MaxMemoryMb is { } maxMemoryMb) bodyFields["maxMemoryMb"] = maxMemoryMb;
        if (opt.AutoRenew) bodyFields["autoRenew"] = true;

        if (opt.DryRun)
        {
            var planBody = JsonSerializer.Serialize(bodyFields);
            var plan = http.CallAsync(HttpMethod.Post, "/api/plan", planBody).GetAwaiter().GetResult();
            if (!plan.Ok)
            {
                Console.Error.WriteLine("[mempilot] " + http.Explain(plan));
                return ExitUnavailable;
            }
            Console.WriteLine(Pretty(plan.Body));
            return 0;
        }

        // v0.93.0：先尽力预演并把 planId 带进申请，形成 plan→申请 的验证链；
        // 旧服务端响应无 planId（或预演接口不可用）时直接申请，不阻断任务。
        var planId = TryPlanFirst(http, bodyFields);
        if (!string.IsNullOrEmpty(planId)) bodyFields["planId"] = planId;
        var body = JsonSerializer.Serialize(bodyFields);

        var (lease, message, conflict) = AcquireWithWait(http, body, opt.WaitSeconds);
        if (lease is null)
        {
            Console.Error.WriteLine("[mempilot] " + message);
            return conflict ? ExitConflict : ExitUnavailable;
        }

        string? id = lease.Value.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        var leaseBody = lease.Value.GetRawText();
        double achieved = ReadDouble(lease.Value, "achievedAvailableGb");
        double shortfall = ReadDouble(lease.Value, "shortfallGb");
        int suspended = ReadArrayLength(lease.Value, "suspended");

        Console.WriteLine($"[mempilot] lease {id}: achieved {achieved:F1}/{opt.Gb:F1} GB" +
                          (shortfall > 0.05 ? $", shortfall {shortfall:F1} GB" : "") +
                          (suspended > 0 ? $", {suspended} suspended" : "") +
                          $" · ttl {opt.Ttl}s (到期自动归还并恢复挂起进程；本包装器不自动续期，可在到期前调 POST /api/lease/{{id}}/renew)");
        if (shortfall > 0.05)
            Console.Error.WriteLine("[mempilot] warning: memory is short — the job may still struggle; " +
                                    "continuing anyway (default compatible behavior; no strict mode yet)");

        int childExit = ExitUnavailable;
        string? hardLimitCode = null;
        string releaseStatus = "skipped";
        string restoreStatus = "unknown";
        string? verdict = null;
        try
        {
            var child = RunChild(opt, http, id);
            if (child.HardLimitFailure)
            {
                hardLimitCode = HardLimitCode;
                childExit = ExitHardLimit;
            }
            else
            {
                childExit = child.ExitCode ?? ExitUnavailable;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[mempilot] child failed: " + ex.Message);
            childExit = ExitUnavailable;
        }
        finally
        {
            if (string.IsNullOrEmpty(id))
            {
                Console.Error.WriteLine("[mempilot] warning: lease id was missing; nothing to release");
            }
            else
            {
                var release = http.CallAsync(HttpMethod.Delete, "/api/lease/" + id).GetAwaiter().GetResult();
                if (release.Ok)
                {
                    releaseStatus = "ok";
                    // v0.93.0：exited（进程已退出）是中性结果，不算恢复失败；只有 failed/pending 才 incomplete。
                    var outcomes = ReadRestoreOutcomes(release.Body);
                    restoreStatus = outcomes.total == 0 || outcomes.failed == 0 ? "ok" : "incomplete";
                    Console.WriteLine($"[mempilot] released: {RestoredSummary(release.Body)}");
                    verdict = ReadVerdict(release.Body) ?? ComputeVerdictFrom(leaseBody, restoreStatus);
                }
                else
                {
                    releaseStatus = "failed";
                    verdict = "failed";
                    Console.Error.WriteLine("[mempilot] release failed: " + http.Explain(release));
                }
            }
            if (string.IsNullOrEmpty(id)) verdict = "failed";
            // v0.69.0：任务结果 / 租约释放 / 恢复完整性各自独立，且总有一条可机读结果行（v0.93 加 verdict；v0.99 加 hardLimit）。
            Console.Error.WriteLine(FormatResultLine(
                hardLimitCode != null ? null : childExit, releaseStatus, restoreStatus, verdict, hardLimitCode));
        }
        return ComposeExit(hardLimitCode != null ? null : childExit, releaseStatus, restoreStatus, hardLimitCode);
    }

    /// <summary>
    /// 组合退出码（v0.69.0，纯函数）：保留子进程退出语义；子任务成功而清理失败时给出独立非零码。
    /// </summary>
    // ---- 项目预算推导（v0.72.0） ----

    internal sealed record ProjectBudgetResult(double Gb, double? BudgetMb, string? Error);

    /// <summary>
    /// 目标 GB 解析（v0.72.0，纯函数）：显式 --gb 优先；省略时用 --project 在外部项目清单里的
    /// memoryBudgetMb 推导（max(0.5, mb/1024)）。查不到/无预算返回错误文本（调用方 exit 2）。
    /// </summary>
    internal static ProjectBudgetResult ResolveProjectBudget(
        double requestedGb, string? projectId, IReadOnlyList<ExternalProjectSpec> projects)
    {
        if (requestedGb > 0) return new ProjectBudgetResult(requestedGb, null, null);
        if (string.IsNullOrWhiteSpace(projectId))
            return new ProjectBudgetResult(0, null,
                "--gb is required unless --project matches an external project with memoryBudgetMb");
        var spec = ExternalProjectSource.FindById(projects, projectId);
        if (spec == null)
            return new ProjectBudgetResult(0, null,
                $"project '{projectId.Trim()}' not found in external project manifest; pass --gb explicitly");
        if (spec.MemoryBudgetMb is not { } mb || mb <= 0)
            return new ProjectBudgetResult(0, null,
                $"project '{spec.Id}' has no memoryBudgetMb; pass --gb explicitly");
        var gb = Math.Max(0.5, Math.Round(mb / 1024.0, 2));
        return new ProjectBudgetResult(gb, mb, null);
    }

    /// <summary>只读加载外部项目清单（不建数据目录、不写盘；失败返回 Ok=false 的空清单）。
    /// v0.91.0：项目策略的本地预算覆盖（policies.json）同样只读应用，--project 推导与项目页同口径。</summary>
    internal static ExternalProjectSourceResult LoadExternalProjectsReadOnly()
    {
        try
        {
            var dataDir = MemPilotPaths.ResolveDataDirReadOnly();
            var cfg = new ConfigStore(dataDir, readOnly: true).Config;
            var path = ExternalProjectSource.ResolveDefaultPath(cfg.ExternalProjectsPath, dataDir);
            var loaded = ExternalProjectSource.LoadFile(path);
            if (loaded.Ok)
            {
                var rules = new PolicyStore(dataDir).Rules();
                foreach (var spec in loaded.Projects)
                {
                    var rule = PolicyMatcher.MatchProject(rules, spec.Id);
                    if (rule?.BudgetMb is > 0) spec.MemoryBudgetMb = rule.BudgetMb;
                }
            }
            return loaded;
        }
        catch { return new ExternalProjectSourceResult { Ok = false, Error = "load_failed" }; }
    }

    internal static int ComposeExit(int? childExit, string releaseStatus, string restoreStatus,
        string? hardLimit = null)
    {
        if (!string.IsNullOrEmpty(hardLimit)) return ExitHardLimit;
        if (childExit is not { } code) return ExitUnavailable;
        if (code != 0) return code;
        if (releaseStatus != "ok") return ExitReleaseFailed;
        if (restoreStatus == "incomplete") return ExitRestoreIncomplete;
        return 0;
    }

    /// <summary>可机读结果行：任务结果、租约释放、恢复完整性、验证结论（v0.93.0 追加 verdict；
    /// v0.99.0 硬限失败时追加 hardLimit 且 childExit=null）。</summary>
    internal static string FormatResultLine(int? childExit, string releaseStatus, string restoreStatus,
        string? verdict = null, string? hardLimit = null)
    {
        object payload;
        if (string.IsNullOrEmpty(hardLimit))
        {
            payload = new
            {
                childExit,
                leaseRelease = releaseStatus,
                restore = restoreStatus,
                verdict = verdict ?? ""
            };
        }
        else
        {
            payload = new
            {
                childExit = (int?)null,
                leaseRelease = releaseStatus,
                restore = restoreStatus,
                verdict = verdict ?? "",
                hardLimit
            };
        }
        return "[mempilot] result: " + JsonSerializer.Serialize(payload);
    }

    /// <summary>尽力预演一次并返回 planId（v0.93.0）；失败/旧服务端返回 null（不阻断申请）。</summary>
    private static string? TryPlanFirst(LeaseHttp http, Dictionary<string, object?> bodyFields)
    {
        try
        {
            var plan = http.CallAsync(HttpMethod.Post, "/api/plan", JsonSerializer.Serialize(bodyFields),
                timeout: TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            if (!plan.Ok) return null;
            using var doc = JsonDocument.Parse(plan.Body);
            if (doc.RootElement.TryGetProperty("planId", out var el) && el.ValueKind == JsonValueKind.String)
            {
                var id = el.GetString();
                return string.IsNullOrWhiteSpace(id) ? null : id;
            }
        }
        catch { /* 预演失败/旧服务端：不阻断任务 */ }
        return null;
    }

    /// <summary>读取归还响应里的 verdict（v0.93.0 新服务端）；旧服务端返回 null。</summary>
    internal static string? ReadVerdict(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("verdict", out var v) && v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString();
                return string.IsNullOrWhiteSpace(s) ? null : s;
            }
        }
        catch { }
        return null;
    }

    /// <summary>旧服务端无 verdict 时从申请响应 + 恢复状态推导验证结论（v0.93.0）。</summary>
    internal static string? ComputeVerdictFrom(string? acquireBody, string restoreStatus)
    {
        if (string.IsNullOrWhiteSpace(acquireBody)) return null;
        try
        {
            using var doc = JsonDocument.Parse(acquireBody);
            var root = doc.RootElement;
            if (root.TryGetProperty("relief", out var relief) && relief.ValueKind == JsonValueKind.Object
                && relief.TryGetProperty("action", out var act) && act.ValueKind == JsonValueKind.String
                && string.Equals(act.GetString(), "observe-only", StringComparison.OrdinalIgnoreCase))
                return "observed_only";
            if (string.Equals(restoreStatus, "incomplete", StringComparison.OrdinalIgnoreCase))
                return "restore_incomplete";
            if (ReadDouble(root, "shortfallGb") > 0.05) return "shortfall";
            return "verified";
        }
        catch { return null; }
    }

    /// <summary>从归还响应读取挂起进程恢复结果（v0.93.0：按 outcome 分类；旧数据回退到 restored 布尔）。</summary>
    internal static (int restored, int exited, int failed, int total) ReadRestoreOutcomes(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            int total = 0, restored = 0, exited = 0, failed = 0;
            if (doc.RootElement.TryGetProperty("suspended", out var sus) && sus.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in sus.EnumerateArray())
                {
                    total++;
                    var outcome = p.TryGetProperty("outcome", out var o) && o.ValueKind == JsonValueKind.String
                        ? (o.GetString() ?? "").ToLowerInvariant()
                        : "";
                    bool restoredFlag = p.TryGetProperty("restored", out var r) && r.ValueKind == JsonValueKind.True;
                    if (outcome == "exited") exited++;
                    else if (outcome == "failed" || outcome == "pending") failed++;
                    else if (outcome == "restored" || restoredFlag) restored++;
                    else failed++;
                }
            }
            return (restored, exited, failed, total);
        }
        catch { return (0, 0, 0, 0); }
    }

    /// <summary>从归还响应读取 hard 挂起进程的恢复计数（0/0 表示没有挂起需要恢复）。</summary>
    internal static (int restored, int total) ReadRestoreCounts(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            int total = 0, restored = 0;
            if (doc.RootElement.TryGetProperty("suspended", out var sus) && sus.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in sus.EnumerateArray())
                {
                    total++;
                    if (p.TryGetProperty("restored", out var r) && r.ValueKind == JsonValueKind.True) restored++;
                }
            }
            return (restored, total);
        }
        catch { return (0, 0); }
    }

    // ---- 子进程托管 ----

    internal static TimeSpan AutoRenewDelay(int ttlSeconds)
        => TimeSpan.FromSeconds(Math.Max(1.0, Math.Max(30, ttlSeconds) / 2.0));

    private static void AutoRenewLoop(LeaseHttp http, string leaseId, int ttl, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { Task.Delay(AutoRenewDelay(ttl), ct).Wait(ct); }
            catch { return; }
            if (ct.IsCancellationRequested) return;
            var body = JsonSerializer.Serialize(new { ttlSeconds = ttl });
            var r = http.CallAsync(HttpMethod.Post, "/api/lease/" + leaseId + "/renew", body,
                timeout: TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            if (r.Status is 404 or 410) return;
            if (r.Ok)
                Console.Error.WriteLine($"[mempilot] auto-renew: lease {leaseId} renewed for {ttl}s");
            else
                Console.Error.WriteLine("[mempilot] auto-renew failed: " + http.Explain(r));
        }
    }

    internal static ChildRun RunChild(Options opt, LeaseHttp? http = null, string? leaseId = null,
        Stream? stdoutSink = null, Stream? stderrSink = null)
    {
        var (fileName, prefixArgs) = ResolveExecutable(opt.Command[0]);

        // 当本进程 stdout/stderr 被重定向（例如 wharf 通过管道调用）时，子进程若只继承
        // 无控制台句柄会丢失输出；改为重定向并异步转发到本进程的标准流，保证调用方
        // （wharf test 的计数解析等）能拿到子进程输出。直接终端调用仍保持继承控制台。
        bool redirectOutput = stdoutSink != null || stderrSink != null
            || Console.IsOutputRedirected || Console.IsErrorRedirected;
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false        // 需要进程句柄做 Job 绑定
        };
        if (redirectOutput)
        {
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
        }
        foreach (var a in prefixArgs) psi.ArgumentList.Add(a);
        for (int i = 1; i < opt.Command.Count; i++) psi.ArgumentList.Add(opt.Command[i]);

        long? memoryLimitBytes = opt.MaxMemoryMb is { } maxMb ? maxMb * 1024L * 1024L : null;
        int? cpuPercent = opt.CpuPercent;
        bool hardLimitsRequested = memoryLimitBytes != null || cpuPercent != null;

        using var job = new JobObject(memoryLimitBytes, cpuPercent);
        if (!job.IsValid)
        {
            if (hardLimitsRequested)
            {
                Console.Error.WriteLine("[mempilot] hard limit failed (" + HardLimitCode + "): " + job.LastError);
                return new ChildRun(null, true);
            }
            Console.Error.WriteLine("[mempilot] warning: could not create a job object — the child will " +
                                    "keep running if this wrapper is killed");
        }

        Process proc;
        try
        {
            proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[mempilot] failed to start '{opt.Command[0]}': {ex.Message}");
            return new ChildRun(ExitUnavailable, false);
        }

        using (proc)
        {
            Task? outPump = null;
            Task? errPump = null;
            if (redirectOutput)
            {
                Console.Out.Flush();
                Console.Error.Flush();
                outPump = PumpAsync(proc.StandardOutput.BaseStream, stdoutSink ?? Console.OpenStandardOutput());
                errPump = PumpAsync(proc.StandardError.BaseStream, stderrSink ?? Console.OpenStandardError());
            }
            // v0.106.0（D35）已知边界：Job 绑定发生在 Process.Start 之后——.NET Process.Start 不提供
            // CREATE_SUSPENDED，子进程在被调度后、Assign 前的极短窗口里创建的后代可能不在 Job 内；
            // 硬限场景绑定失败即终止子进程（fail-closed），软场景仅告警。
            if (job.IsValid && !job.Assign(proc))
            {
                if (hardLimitsRequested)
                {
                    Console.Error.WriteLine("[mempilot] hard limit failed (" + HardLimitCode +
                                            "): could not bind the child to a job object; terminating child");
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    try { proc.WaitForExit(5000); } catch { }
                    return new ChildRun(null, true);
                }
                Console.Error.WriteLine("[mempilot] warning: could not bind the child to a job object — " +
                                        "it will keep running if this wrapper is killed");
            }

            using var renewCts = new CancellationTokenSource();
            Task? renewTask = null;
            if (opt.AutoRenew && !string.IsNullOrEmpty(leaseId) && http != null)
                renewTask = Task.Run(() => AutoRenewLoop(http, leaseId!, opt.Ttl, renewCts.Token));

            var interrupted = false;
            ConsoleCancelEventHandler cancelHandler = (_, e) =>
            {
                e.Cancel = true;           // 不让进程直接退出，先收尾（还租约）
                interrupted = true;
            };
            Console.CancelKeyPress += cancelHandler;

            try
            {
                while (!proc.WaitForExit(500))
                {
                    if (!interrupted) continue;
                    Console.Error.WriteLine("[mempilot] interrupted, terminating the child…");
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    break;
                }
                proc.WaitForExit();
            }
            finally
            {
                // v0.106.0（D35）：退出前解绑，避免 handler 在进程内残留（重复运行/宿主复用）。
                Console.CancelKeyPress -= cancelHandler;
                try { renewCts.Cancel(); } catch { }
            }

            if (interrupted) return new ChildRun(ExitInterrupted, false);
            if (outPump != null || errPump != null)
            {
                try
                {
                    var pumps = new[] { outPump, errPump }.Where(t => t != null).Cast<Task>().ToArray();
                    Task.WaitAll(pumps);
                }
                catch { /* 子进程输出已结束；pump 异常不影响退出码 */ }
            }
            Console.WriteLine($"[mempilot] child exited with code {proc.ExitCode}");
            return new ChildRun(proc.ExitCode, false);
        }
    }

    private static async Task PumpAsync(Stream src, Stream dst)
    {
        var buf = new byte[8192];
        while (true)
        {
            int n;
            try { n = await src.ReadAsync(buf.AsMemory(0, buf.Length)); } catch { break; }
            if (n <= 0) break;
            try { await dst.WriteAsync(buf.AsMemory(0, n)); } catch { break; }
        }
        try { await dst.FlushAsync(); } catch { }
    }

    /// <summary>.bat/.cmd 需要 cmd.exe /c 包一层，否则 UseShellExecute=false 起不来。</summary>
    private static (string fileName, string[] prefix) ResolveExecutable(string command)
    {
        var ext = Path.GetExtension(command);
        if (ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
            return ("cmd.exe", new[] { "/c", command });
        return (command, Array.Empty<string>());
    }

    // ---- 申请（含 --wait 退避）----

    private static (JsonElement? lease, string message, bool conflict) AcquireWithWait(
        LeaseHttp http, string body, int waitSeconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(waitSeconds);
        while (true)
        {
            // v0.92.0：新服务端会等满 waitSeconds（长轮询）；单次请求超时 = 剩余等待 + 腾挪余量。
            TimeSpan? timeout = waitSeconds > 0
                ? TimeSpan.FromSeconds(Math.Max(1, (deadline - DateTime.UtcNow).TotalSeconds) + 75)
                : null;
            var r = http.CallAsync(HttpMethod.Post, "/api/lease", body, timeout: timeout).GetAwaiter().GetResult();
            if (r.Ok)
            {
                try
                {
                    using var doc = JsonDocument.Parse(r.Body);
                    return (doc.RootElement.Clone(), "", false);
                }
                catch (Exception ex)
                {
                    return (null, "lease API returned malformed JSON: " + ex.Message, false);
                }
            }
            if (r.Status != 409) return (null, http.Explain(r), false);

            var code = ReadErrorCode(r.Body);
            if (code == "queue_cancelled")
                return (null, http.Explain(r), true);
            if (code == "idempotency_conflict")
                return (null, http.Explain(r), true);
            if (code == "lease_budget_exceeded")
                return (null, http.Explain(r), true);
            if (code == "cpu_exceeded" || code == "lease_admission_rejected"
                || code.StartsWith("gpu_", StringComparison.Ordinal))
                return (null, http.Explain(r), true);
            if (code == "idempotency_in_progress" && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
                continue;
            }
            if (code == "queue_timeout")
            {
                var holder = DescribeHolder(r.Body);
                return (null, $"queued lease request timed out{(holder is null ? "" : $" ({holder})")}. " +
                              "Wait longer with --wait, or release it from the other job.", true);
            }

            if (DateTime.UtcNow >= deadline)
            {
                var holder = DescribeHolder(r.Body);
                return (null, $"a lease is already active{(holder is null ? "" : $" ({holder})")}. " +
                              "Wait with --wait, or release it from the other job.", true);
            }

            var retry = ReadRetryAfter(r.Body);
            var remaining = Math.Max(1, (deadline - DateTime.UtcNow).TotalSeconds);
            Thread.Sleep(TimeSpan.FromSeconds(Math.Min(retry, remaining)));
        }
    }

    private static string? DescribeHolder(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("holder", out var h) || h.ValueKind != JsonValueKind.Object)
                return null;
            var who = h.TryGetProperty("requester", out var rq) ? rq.GetString() : "?";
            double rem = ReadDouble(h, "remainingSeconds");
            return $"held by \"{who}\", {rem:F0}s left";
        }
        catch { return null; }
    }

    private static double ReadRetryAfter(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("retryAfterSeconds", out var r) && r.TryGetDouble(out var d))
                return Math.Clamp(d, 1, 30);
        }
        catch { }
        return 5;
    }

    // ---- 输出 ----

    private static string RestoredSummary(string body)
    {
        try
        {
            var o = ReadRestoreOutcomes(body);
            if (o.total == 0) return "no suspended processes to restore";
            var text = $"restored {o.restored}/{o.total}";
            if (o.exited > 0) text += $", {o.exited} already exited";
            if (o.failed > 0) text += $", {o.failed} failed";
            return text;
        }
        catch { return "released"; }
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

    private static double ReadDouble(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : 0;

    private static int ReadArrayLength(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.GetArrayLength() : 0;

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

    private static void PrintUsage() => Console.Error.WriteLine(
        """
        usage: mempilot lease run --gb <GB> [options] -- <command> [args...]
               mempilot lease run --project <id> [options] -- <command> [args...]

          --gb <GB>         how much available memory the job needs; required unless --project
                            matches an external project with memoryBudgetMb (--gb still wins)
          --ttl <seconds>   lease TTL, default 3600, range 30-86400; at expiry the lease is
                            released and suspended processes are restored; this wrapper does
                            NOT auto-renew (renew via POST /api/lease/{id}/renew before expiry)
          --policy <p>      soft (default) or hard (may suspend idle processes)
          --wait <seconds>  queue up to N seconds when another relief is in progress (default 0;
                            v0.92 server-side queue; older servers are retried client-side)
          --requester <n>   who is asking (written to the decision log), default "cli"
          --priority <0-100> lease priority for listing/suggestions, default 50
          --project <id>    project this job belongs to; matched case-insensitively against
                            external project manifest ids and canonicalised (v0.72.0)
          --task-id <id>    optional task id (<=64 chars) forwarded to events/evidence/lease
                            (v0.94.0 unified task schema)
          --idempotency-key <key>  override the per-run idempotency key (<=128 chars); retrying
                            with the same key and request returns the same lease
          --cpu-percent <1-100>   admit a CPU commitment (sum of active leases <= 100%)
          --gpu-vram-mb <MB>      admit GPU VRAM (shared default; probe unavailable -> fail-closed)
          --gpu-mode <m>          shared (default) or exclusive (cross-project mutex)
          --gpu-index <n>         target GPU index (required when multiple GPUs are present)
          --max-memory-mb <MB>    hard job memory limit (JobObject JOB_OBJECT_LIMIT_JOB_MEMORY)
          --auto-renew            renew the lease at half TTL while the child is alive
          --port <port>     override the lease API port
          --dry-run         only run plan, do not acquire or start anything

        shortage: achieved < requested is only warned (default compatible behavior: the child
                  still runs). No strict mode / full-job guarantee is implemented yet.

        v0.93.0: before acquiring, the wrapper calls /api/plan best-effort and forwards planId so
                  the lease evidence chain records plan -> acquire -> measured -> release -> restore.
                  On release the result line also carries verdict (verified/shortfall/observed_only/
                  restore_incomplete/failed). A suspended process that already exited is neutral
                  (not a restore failure). Project/app budgets configured in MemPilot may reject the
                  request with 409 lease_budget_exceeded (exit 4).

        exit codes: child exit code is passed through; 2 = usage; 3 = MemPilot/API unavailable;
                    4 = lease conflict/budget/admission rejected after --wait; 5 = child succeeded but
                    lease release failed; 6 = child succeeded but suspended restore was incomplete;
                    7 = hard limit requested but could not be applied (E_LEASE_HARD_LIMIT; child is
                    terminated and not started unbounded); 130 = Ctrl+C.
        A machine-readable result line is written to stderr:
          [mempilot] result: {"childExit":0,"leaseRelease":"ok","restore":"ok","verdict":"verified"}
          (hard limit failure: {"childExit":null,...,"hardLimit":"E_LEASE_HARD_LIMIT"})

        examples:
          mempilot lease run --gb 16 -- python gen.py --steps 40
          mempilot lease run --gb 24 --policy hard -- python train.py
          mempilot lease run --gb 16 --wait 120 -- .\build.cmd
          mempilot lease run --project zhishiku -- python gen.py   (target GB from memoryBudgetMb)
        """);

    // ---- 参数 ----

    internal sealed class Options
    {
        public double Gb;
        public int Ttl = 3600;
        public string Policy = "soft";
        public int WaitSeconds;
        public bool DryRun;
        public string Requester = "cli";
        public int Priority = 50;
        public string? Project;
        public string? TaskId;
        public string? IdempotencyKey;
        public int? CpuPercent;
        public int? GpuVramMb;
        public string? GpuMode;
        public int? GpuIndex;
        public int? MaxMemoryMb;
        public bool AutoRenew;
        public int? Port;
        public List<string> Command = new();

        public static Options? Parse(string[] args, out string? error)
        {
            error = null;
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (a == "--")
                {
                    o.Command = args.Skip(i + 1).ToList();
                    break;
                }
                switch (a.ToLowerInvariant())
                {
                    case "--gb":
                        if (!TryNext(args, ref i, out var gb) || !double.TryParse(gb, out o.Gb))
                        { error = "--gb needs a number"; return null; }
                        break;
                    case "--ttl":
                        if (!TryNext(args, ref i, out var ttl) || !int.TryParse(ttl, out o.Ttl))
                        { error = "--ttl needs an integer"; return null; }
                        break;
                    case "--wait":
                        if (!TryNext(args, ref i, out var wait) || !int.TryParse(wait, out o.WaitSeconds))
                        { error = "--wait needs an integer"; return null; }
                        break;
                    case "--port":
                        if (!TryNext(args, ref i, out var port) || !int.TryParse(port, out var p))
                        { error = "--port needs an integer"; return null; }
                        o.Port = p;
                        break;
                    case "--policy":
                        if (!TryNext(args, ref i, out var pol)) { error = "--policy needs a value"; return null; }
                        o.Policy = pol.ToLowerInvariant() == "hard" ? "hard" : "soft";
                        break;
                    case "--requester":
                        if (!TryNext(args, ref i, out var req)) { error = "--requester needs a value"; return null; }
                        o.Requester = req;
                        break;
                    case "--priority":
                        if (!TryNext(args, ref i, out var pri) || !int.TryParse(pri, out var pv))
                        { error = "--priority needs an integer 0-100"; return null; }
                        o.Priority = Math.Clamp(pv, 0, 100);
                        break;
                    case "--project":
                        if (!TryNext(args, ref i, out var proj)) { error = "--project needs a value"; return null; }
                        o.Project = proj;
                        break;
                    case "--task-id":
                        if (!TryNext(args, ref i, out var taskId)) { error = "--task-id needs a value"; return null; }
                        o.TaskId = LeaseManager.NormalizeTaskId(taskId);
                        break;
                    case "--idempotency-key":
                        if (!TryNext(args, ref i, out var idem)) { error = "--idempotency-key needs a value"; return null; }
                        if (!LeaseQueuePolicy.TryNormalizeIdempotencyKey(idem, out var idemKey) || idemKey == null)
                        { error = "--idempotency-key must be 1-128 characters"; return null; }
                        o.IdempotencyKey = idemKey;
                        break;
                    case "--cpu-percent":
                        if (!TryNext(args, ref i, out var cpuRaw) || !int.TryParse(cpuRaw, out var cpuVal)
                            || cpuVal < 1 || cpuVal > 100)
                        { error = "--cpu-percent needs an integer 1-100"; return null; }
                        o.CpuPercent = cpuVal;
                        break;
                    case "--gpu-vram-mb":
                        if (!TryNext(args, ref i, out var vramRaw) || !int.TryParse(vramRaw, out var vramVal)
                            || vramVal <= 0 || vramVal > 1048576)
                        { error = "--gpu-vram-mb needs a positive integer (MB)"; return null; }
                        o.GpuVramMb = vramVal;
                        break;
                    case "--gpu-mode":
                        if (!TryNext(args, ref i, out var modeRaw)) { error = "--gpu-mode needs a value"; return null; }
                        var modeNorm = modeRaw.Trim().ToLowerInvariant();
                        if (modeNorm != "shared" && modeNorm != "exclusive")
                        { error = "--gpu-mode must be shared or exclusive"; return null; }
                        o.GpuMode = modeNorm;
                        break;
                    case "--gpu-index":
                        if (!TryNext(args, ref i, out var gpuIdxRaw) || !int.TryParse(gpuIdxRaw, out var gpuIdxVal)
                            || gpuIdxVal < 0)
                        { error = "--gpu-index needs a non-negative integer"; return null; }
                        o.GpuIndex = gpuIdxVal;
                        break;
                    case "--max-memory-mb":
                        if (!TryNext(args, ref i, out var maxMemRaw) || !int.TryParse(maxMemRaw, out var maxMemVal)
                            || maxMemVal <= 0 || maxMemVal > 1048576)
                        { error = "--max-memory-mb needs a positive integer (MB)"; return null; }
                        o.MaxMemoryMb = maxMemVal;
                        break;
                    case "--auto-renew":
                        o.AutoRenew = true;
                        break;
                    case "--dry-run":
                        o.DryRun = true;
                        break;
                    default:
                        error = $"unknown option: {a}";
                        return null;
                }
            }
            if (o.GpuVramMb == null && (o.GpuMode != null || o.GpuIndex != null))
            {
                error = "--gpu-mode/--gpu-index require --gpu-vram-mb";
                return null;
            }
            if (o.GpuVramMb != null && o.GpuMode == null) o.GpuMode = "shared";
            o.WaitSeconds = Math.Clamp(o.WaitSeconds, 0, 600);
            o.Ttl = Math.Clamp(o.Ttl, 30, 86400);
            return o;
        }

        private static bool TryNext(string[] args, ref int i, out string value)
        {
            if (i + 1 >= args.Length) { value = ""; return false; }
            value = args[++i];
            return true;
        }
    }
}
