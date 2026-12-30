using System.Text.Json;
using MemPilot.App.Cli;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// A04（2026-12-15 执行手册）：只读任务判断（preflight）与租约语义。
///
/// 覆盖：当前 2 / 目标 16 / 候选提交 32 / 驻留 16 MiB 的主结论必须是当前差 14、上界不放行；
/// 双卡不可定位、GPU 不可读、需求为空分别给出缺口或未知；不把未知映射为 0；
/// 租约三态结果/退出码独立；旧字段保持不变。
/// </summary>
public class PreflightTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    private static Preflight.MachineSnapshot Snap(double? ram, double? commit, double? gpu,
        string gpuSource = "single-gpu-adapter", string? gpuReason = null, DateTime? sampled = null)
        => new()
        {
            SampledAtUtc = sampled ?? Now,
            AvailableRamGib = ram,
            CommitHeadroomGib = commit,
            SingleGpuFreeGib = gpu,
            GpuSource = gpuSource,
            GpuUnknownReason = gpuReason,
        };

    // ================= A04-C1 =================

    [Fact]
    public void C1_RamShort14_WithGpuUnknown_IsInsufficient_AndJsonKeepsNulls()
    {
        // 手册场景：当前可用 2、目标 16、提交余量 10、目标 GPU 未知
        var snap = Snap(2, 10, null, "none", "target_gpu_unavailable");
        var r = Preflight.Evaluate(snap, ramReq: 16, commitReq: 6, vramReq: 8, nowUtc: Now);

        Assert.Equal("insufficient", r.Assessment);
        Assert.Equal("GiB", r.Unit);
        Assert.Equal(1, r.SchemaVersion);
        Assert.Equal(2, r.Ram.Observed);
        Assert.Equal(16, r.Ram.Required);
        Assert.Equal(14, r.Ram.Shortfall);
        Assert.Equal("insufficient", r.Ram.State);
        Assert.Equal("system-memory", r.Ram.Source);
        Assert.Equal("meets", r.CommitHeadroom.State);
        Assert.Equal(0, r.CommitHeadroom.Shortfall);
        Assert.Equal("unknown", r.TargetGpu.State);
        Assert.Null(r.TargetGpu.Observed);
        Assert.Equal(8, r.TargetGpu.Required);
        Assert.Null(r.TargetGpu.Shortfall);
        Assert.Contains("ram_below_target", r.Reasons);
        Assert.Contains("target_gpu_unavailable", r.Reasons);
        Assert.Empty(r.ActionsTaken);

        var json = Preflight.Serialize(r);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("insufficient", root.GetProperty("assessment").GetString());
        Assert.Equal("GiB", root.GetProperty("unit").GetString());
        Assert.Equal(2, root.GetProperty("ram").GetProperty("observed").GetDouble());
        Assert.Equal(14, root.GetProperty("ram").GetProperty("shortfall").GetDouble());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("targetGpu").GetProperty("observed").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("targetGpu").GetProperty("shortfall").ValueKind);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("actionsTaken").ValueKind);
        Assert.Equal(0, root.GetProperty("actionsTaken").GetArrayLength());
        Assert.Contains("ram_below_target", json);
    }

    [Fact]
    public void C1_HardUpperBound_NeverWrittenIntoObservedOrCurrent()
    {
        // 当前 2 GiB、hard 上界 34 GiB：plan 保留 2 个字段的原义，上界只在 projected + projectionBasis
        var localNow = DateTime.Now;
        var procs = new[] { new ProcessInfo
        {
            Pid = 900, Name = "candidate", Category = ProcessCategory.ThirdPartyApp,
            StartTime = localNow.AddHours(-3),
            Memory = new MemoryMetrics
            {
                CpuPercent = 0, PrivateBytes = 32L * 1024 * 1024 * 1024,
                PrivateWorkingSetBytes = 16L * 1024 * 1024, CommitBytes = 32L * 1024 * 1024 * 1024
            }
        } };
        var plan = LeasePlanner.Build(procs, -1, new HashSet<int>(), localNow,
            targetAvailableGb: 16, LeasePolicy.Hard, currentAvailableGb: 2, snapshotAgeSeconds: 3,
            minAgeSeconds: 7200);

        Assert.Equal(2, plan.CurrentAvailableGb);            // 整机实测水位
        Assert.Equal(34, plan.ProjectedAvailableGb);         // 上界估计
        Assert.Equal("hard-upper-bound", plan.ProjectionBasis);
        Assert.True(plan.Feasible);                          // v1 字段原义保留：上界 >= target
        Assert.Equal(0, plan.ShortfallGb);                   // v1 原义：对预计值（上界）的缺口

        // 主结论（preflight）只认实测水位，不把上界当放行：当前 2 距目标 16 差 14
        var pf = Preflight.Evaluate(Snap(2, 10, null, "none", "target_gpu_unavailable"),
            ramReq: 16, commitReq: null, vramReq: null, nowUtc: Now);
        Assert.Equal("insufficient", pf.Assessment);
        Assert.Equal(14, pf.Ram.Shortfall);
        Assert.DoesNotContain("projected", Preflight.Serialize(pf));

        var json = JsonSerializer.Serialize(plan,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.Contains("\"currentAvailableGb\":2", json);
        Assert.Contains("\"projectedAvailableGb\":34", json);
        Assert.Contains("\"projectionBasis\":\"hard-upper-bound\"", json);
    }

    // ================= A04-C2 =================

    [Fact]
    public void C2_GpuMapping_DualCardUnknown_Unreadable_AndSingleShortfall()
    {
        var a12 = new GpuAdapterInfo { DedicatedVideoMemoryBytes = 16L << 30, UsedVideoMemoryBytes = 4L << 30, UsageSource = "pdh" };
        var b12 = new GpuAdapterInfo { DedicatedVideoMemoryBytes = 16L << 30, UsedVideoMemoryBytes = 4L << 30, UsageSource = "pdh" };

        // 双卡合计 24GB 足够，但目标单卡不可定位 → 未知（不拿总量顶替）
        var dual = Preflight.EvaluateSingleGpu(new[] { a12, b12 });
        Assert.Null(dual.FreeGb);
        Assert.Equal("target_gpu_unidentified", dual.UnknownReason);

        // GPU 完全不可读 → 未知（不是"没有显卡"、不是 0）
        var none = Preflight.EvaluateSingleGpu(Array.Empty<GpuAdapterInfo>());
        Assert.Null(none.FreeGb);
        Assert.Equal("target_gpu_unavailable", none.UnknownReason);

        // 单卡容量可读但用量不可读 → 未知
        var noUsage = new GpuAdapterInfo { DedicatedVideoMemoryBytes = 16L << 30, UsedVideoMemoryBytes = 0, UsageSource = "" };
        Assert.Equal("target_gpu_usage_unavailable", Preflight.EvaluateSingleGpu(new[] { noUsage }).UnknownReason);

        // 单卡可用 4GB，需求 8GB → 缺口 4
        var shortAdapter = new GpuAdapterInfo
        {
            DedicatedVideoMemoryBytes = 8L << 30, UsedVideoMemoryBytes = 3L << 30, UsageSource = "pdh"
        };
        var one = Preflight.EvaluateSingleGpu(new[] { shortAdapter });
        Assert.Equal(5, one.FreeGb);
        var snap = Snap(32, 32, one.FreeGb, "single-gpu-adapter", one.UnknownReason);
        var r = Preflight.Evaluate(snap, null, null, vramReq: 9, nowUtc: Now);
        Assert.Equal("insufficient", r.Assessment);
        Assert.Equal(4, r.TargetGpu.Shortfall);
        Assert.Contains("target_gpu_memory_below_requirement", r.Reasons);
    }

    [Fact]
    public void C2_EmptyRequirements_ReportsUnknown_WithObservedOnly()
    {
        var snap = Snap(12, 8, 6);
        var r = Preflight.Evaluate(snap, null, null, null, nowUtc: Now);

        Assert.Equal("unknown", r.Assessment);
        Assert.Contains("no_requirements_provided", r.Reasons);
        Assert.Equal("not_requested", r.Ram.State);
        Assert.Null(r.Ram.Required);
        Assert.Null(r.Ram.Shortfall);
        Assert.Equal(12, r.Ram.Observed);
        Assert.Equal("not_requested", r.CommitHeadroom.State);
        Assert.Equal("not_requested", r.TargetGpu.State);
    }

    [Fact]
    public void C2_UnknownIsNotMappedToZero_AndStaleSnapshotPromptsResample()
    {
        // 需求明确但观测为 null：状态 unknown，不是 meets/insufficient
        var unknownRam = Snap(null, 5, 4, "single-gpu-adapter", null);
        var r = Preflight.Evaluate(unknownRam, ramReq: 16, null, null, nowUtc: Now);
        Assert.Equal("unknown", r.Assessment);
        Assert.Equal("unknown", r.Ram.State);
        Assert.Null(r.Ram.Observed);
        Assert.Null(r.Ram.Shortfall);
        Assert.Contains("ram_unavailable", r.Reasons);

        // 满足已声明条件
        var ok = Preflight.Evaluate(Snap(20, 12, 10), 16, 6, 8, Now);
        Assert.Equal("meets_declared_requirements", ok.Assessment);
        Assert.Equal("meets", ok.Ram.State);
        Assert.Equal("meets", ok.CommitHeadroom.State);
        Assert.Equal("meets", ok.TargetGpu.State);
        Assert.Empty(ok.Reasons);

        // 快照过期：提示重采（未知/不可靠判定 → unknown）
        var stale = Preflight.Evaluate(Snap(20, 12, 10, sampled: Now.AddSeconds(-60)), 16, 6, 8, Now);
        Assert.Equal("unknown", stale.Assessment);
        Assert.Contains("snapshot_stale", stale.Reasons);
        Assert.Equal(60, stale.SnapshotAgeSeconds);

        // 已有明确缺口时同时保留缺口与过期提示
        var staleShort = Preflight.Evaluate(Snap(2, 12, 10, sampled: Now.AddSeconds(-60)), 16, 6, 8, Now);
        Assert.Equal("insufficient", staleShort.Assessment);
        Assert.Contains("ram_below_target", staleShort.Reasons);
        Assert.Contains("snapshot_stale", staleShort.Reasons);
    }

    [Fact]
    public void Options_RejectsBadInput_AndAllowsDuplicateSameValue()
    {
        Assert.Null(Preflight.Options.Parse(new[] { "preflight", "--ram-gib", "-1" }, out var e1));
        Assert.Contains("--ram-gib", e1);
        Assert.Null(Preflight.Options.Parse(new[] { "preflight", "--commit-gib", "NaN" }, out var e2));
        Assert.Contains("finite", e2);
        Assert.Null(Preflight.Options.Parse(new[] { "preflight", "--vram-gib", "1e309" }, out var e3));
        Assert.Contains("finite", e3);
        Assert.Null(Preflight.Options.Parse(new[] { "preflight", "--ram-gib", "1e30" }, out _));
        Assert.Null(Preflight.Options.Parse(new[] { "preflight", "--what" }, out var e4));
        Assert.Contains("unknown option", e4);

        var conflict = Preflight.Options.Parse(new[] { "preflight", "--ram-gib", "16", "--ram-gib", "8" }, out var e5);
        Assert.Null(conflict);
        Assert.Contains("conflicting duplicate", e5);

        var ok = Preflight.Options.Parse(new[] { "preflight", "--ram-gib", "16", "--ram-gib", "16", "--json" }, out var e6);
        Assert.NotNull(ok);
        Assert.Null(e6);
        Assert.Equal(16, ok!.RamGib);
        Assert.True(ok.Json);

        var none = Preflight.Options.Parse(new[] { "preflight" }, out _);
        Assert.NotNull(none);
        Assert.Null(none!.RamGib);
        Assert.Null(none.CommitGib);
        Assert.Null(none.VramGib);
    }

    [Fact]
    public void Preflight_IsReadOnlyByConstruction_NoLeaseHttpOrWrites()
    {
        var src = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "Cli", "Preflight.cs"));
        Assert.DoesNotContain("LeaseHttp", src);
        Assert.DoesNotContain("HttpClient", src);
        Assert.DoesNotContain("ConfigStore", src);
        Assert.DoesNotContain("CreateDirectory", src);
        Assert.DoesNotContain("TrimWorkingSets", src);
        Assert.DoesNotContain("SuspendTimed", src);
        Assert.Contains("SampleMachineForCli", src);

        // 仅首个参数是 preflight 才拦截：lease run 后面的同名子命令不受影响
        var app = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "App.xaml.cs"));
        Assert.Contains("e.Args[0] is \"preflight\"", app);
        var leaseBranch = app.IndexOf("e.Args[0] is \"lease\" or \"/lease\"", StringComparison.Ordinal);
        var preflightBranch = app.IndexOf("e.Args[0] is \"preflight\"", StringComparison.Ordinal);
        Assert.True(leaseBranch > 0 && preflightBranch > 0);
    }

    // ================= A04-C3 =================

    [Fact]
    public void C3_TwoWaterLevelRequests_AndTtlExpiry_DoNotOverwriteEachOther()
    {
        var m = new LeaseManager();
        var a = m.Acquire(new LeaseRequest
        {
            TargetAvailableGb = 12, TtlSeconds = 60, Policy = "soft", Requester = "job-a"
        }, new LeaseReliefResult(2, 12, "a"), Now)!;
        var b = m.Acquire(new LeaseRequest
        {
            TargetAvailableGb = 12, TtlSeconds = 3600, Policy = "soft", Requester = "job-b"
        }, new LeaseReliefResult(2, 12, "b"), Now.AddMinutes(0))!;

        Assert.Equal(2, m.List(Now.AddSeconds(30)).Count);
        Assert.Equal(12, m.FindById(a.Id)!.TargetAvailableGb);
        Assert.Equal(12, m.FindById(b.Id)!.TargetAvailableGb);

        // A 的 TTL 到期：只影响 A，B 原样保留
        var alive = m.List(Now.AddMinutes(2));
        Assert.Single(alive);
        Assert.Equal(b.Id, alive[0].Id);
        Assert.Null(m.FindById(a.Id));
        Assert.Equal(12, m.FindById(b.Id)!.TargetAvailableGb);
        Assert.Equal(2, m.FindById(b.Id)!.BeforeAvailableGb);
        Assert.Equal(12, m.FindById(b.Id)!.AfterAvailableGb);
    }

    [Fact]
    public void C3_LeaseRun_KeepsChildExit_AndSignalsCleanupFailuresSeparately()
    {
        Assert.Equal(0, LeaseRun.ComposeExit(0, "ok", "ok"));
        Assert.Equal(3, LeaseRun.ComposeExit(3, "ok", "ok"));              // 子进程失败原样透传
        Assert.Equal(3, LeaseRun.ComposeExit(3, "failed", "incomplete"));  // 不被清理结果覆盖
        Assert.Equal(5, LeaseRun.ComposeExit(0, "failed", "ok"));          // 归还失败
        Assert.Equal(5, LeaseRun.ComposeExit(0, "skipped", "unknown"));    // 没有 id = 清理不完整
        Assert.Equal(6, LeaseRun.ComposeExit(0, "ok", "incomplete"));      // 恢复不完整

        var line = LeaseRun.FormatResultLine(0, "failed", "incomplete");
        Assert.StartsWith("[mempilot] result: ", line);
        using var doc = JsonDocument.Parse(line["[mempilot] result: ".Length..]);
        Assert.Equal(0, doc.RootElement.GetProperty("childExit").GetInt32());
        Assert.Equal("failed", doc.RootElement.GetProperty("leaseRelease").GetString());
        Assert.Equal("incomplete", doc.RootElement.GetProperty("restore").GetString());

        var (restored, total) = LeaseRun.ReadRestoreCounts(
            """{"suspended":[{"pid":1,"restored":true},{"pid":2,"restored":false}]}""");
        Assert.Equal(1, restored);
        Assert.Equal(2, total);
        var (r0, t0) = LeaseRun.ReadRestoreCounts("""{"suspended":[]}""");
        Assert.Equal(0, r0);
        Assert.Equal(0, t0);
    }

    // v0.106.0（D36 Task B）：文档口径守卫——未知不是 0/没有显卡；退出码 0 只表示检查完成。
    [Fact]
    public void Docs_PreflightSemantics_UnknownIsNotZero_AndExitZeroIsNotSuccess()
    {
        var root = TestTmp.RepoRoot;
        var zh = File.ReadAllText(Path.Combine(root, "docs", "README-zh.md"));
        var en = File.ReadAllText(Path.Combine(root, "README.md"));
        Assert.Contains("既不是 0", zh);
        Assert.Contains("退出码 `0` 只表示检查完成", zh);
        Assert.Contains("不代表任务会成功", zh);
        Assert.Contains("neither zero nor", en);
        Assert.Contains("Exit code `0` means the check **ran**, not that your job will", en);

        var actual = Preflight.Evaluate(
            Snap(null, null, null, gpuSource: "none", gpuReason: "target_gpu_unavailable"), 16, 6, 8, Now);
        var text = Preflight.FormatText(actual);
        Assert.Contains("本次未修改", text);
        Assert.Contains("未把未知当作 0", text);
    }
}
