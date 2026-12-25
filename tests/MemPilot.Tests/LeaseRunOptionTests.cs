using MemPilot.App.Cli;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// `mempilot lease run` 的参数解析（v0.25.0）。
/// 只测解析——真正的 acquire/子进程托管要靠真机端到端（HTTP + Job Object 都不适合单测）。
/// 但解析错了会让 CLI 静默起错命令，所以边界值必须在测试里钉住。
/// </summary>
public class LeaseRunOptionTests
{
    [Fact]
    public void ParsesTargetAndCommand()
    {
        var o = LeaseRun.Options.Parse(new[] { "--gb", "16", "--", "python", "gen.py" }, out var err);

        Assert.NotNull(o);
        Assert.Null(err);
        Assert.Equal(16, o!.Gb);
        Assert.Equal(new[] { "python", "gen.py" }, o.Command);
        Assert.Equal("soft", o.Policy);          // 默认保守
        Assert.Equal(3600, o.Ttl);
        Assert.False(o.DryRun);
    }

    [Fact]
    public void ParsesHardPolicyAndRequester()
    {
        var o = LeaseRun.Options.Parse(
            new[] { "--gb", "24", "--policy", "HARD", "--requester", "claude-code", "--", "x" }, out _);

        Assert.Equal("hard", o!.Policy);
        Assert.Equal("claude-code", o.Requester);
    }

    [Fact]
    public void UnknownOptionIsRejected()
    {
        Assert.Null(LeaseRun.Options.Parse(new[] { "--gb", "8", "--nope" }, out var err));
        Assert.Contains("unknown option", err);
    }

    [Fact]
    public void MissingValueIsReported()
    {
        Assert.Null(LeaseRun.Options.Parse(new[] { "--gb" }, out var err));
        Assert.Contains("--gb", err);
    }

    [Fact]
    public void WaitAndTtlAreClamped()
    {
        var o = LeaseRun.Options.Parse(
            new[] { "--gb", "1", "--wait", "9999", "--ttl", "1", "--", "x" }, out _);

        Assert.Equal(600, o!.WaitSeconds);       // 最长 10 分钟，避免无限排队
        Assert.Equal(30, o.Ttl);                 // 服务端下限
    }

    [Fact]
    public void DryRunNeedsNoCommand()
    {
        var o = LeaseRun.Options.Parse(new[] { "--gb", "8", "--dry-run" }, out _);

        Assert.True(o!.DryRun);
        Assert.Empty(o.Command);
    }

    [Fact]
    public void ParsesTaskId_TrimsAndClamps()
    {
        var o = LeaseRun.Options.Parse(new[] { "--gb", "8", "--task-id", " job-7 ", "--", "x" }, out var err);
        Assert.NotNull(o);
        Assert.Null(err);
        Assert.Equal("job-7", o!.TaskId);

        var longId = new string('a', 80);
        var o2 = LeaseRun.Options.Parse(new[] { "--gb", "8", "--task-id", longId, "--", "x" }, out _);
        Assert.Equal(64, o2!.TaskId!.Length);

        Assert.Null(LeaseRun.Options.Parse(new[] { "--gb", "8", "--task-id", "   ", "--", "x" }, out _)!.TaskId);
        Assert.Null(LeaseRun.Options.Parse(new[] { "--gb", "8", "--task-id" }, out var err3));
        Assert.Contains("--task-id", err3);
    }

    // ---- v0.72.0：--project 省略 --gb 时的预算推导 ----

    private static readonly IReadOnlyList<ExternalProjectSpec> BudgetSpecs = ExternalProjectSource.Parse("""
    { "schemaVersion": 1, "projects": [
      { "id": "zhishiku", "memoryBudgetMb": 256 },
      { "id": "videoai", "memoryBudgetMb": 9216 },
      { "id": "nobudget" } ] }
    """).Projects;

    [Fact]
    public void ProjectWithoutGb_ParsesForDryRun()
    {
        var o = LeaseRun.Options.Parse(new[] { "--project", "zhishiku", "--dry-run" }, out var err);

        Assert.Null(err);
        Assert.Equal(0, o!.Gb);              // 没给 --gb：由 Run 用项目预算补齐
        Assert.Equal("zhishiku", o.Project);
        Assert.True(o.DryRun);
    }

    [Fact]
    public void ResolveProjectBudget_DerivesFromBudget_AndFloorsAtHalfGb()
    {
        var video = LeaseRun.ResolveProjectBudget(0, "VIDEOAI", BudgetSpecs);
        Assert.Null(video.Error);
        Assert.Equal(9.0, video.Gb);
        Assert.Equal(9216, video.BudgetMb);

        var zhi = LeaseRun.ResolveProjectBudget(0, "zhishiku", BudgetSpecs);
        Assert.Null(zhi.Error);
        Assert.Equal(0.5, zhi.Gb);           // 256 MB -> 0.25 GB，但租约下限 0.5 GB
        Assert.Equal(256, zhi.BudgetMb);
    }

    [Fact]
    public void ResolveProjectBudget_ExplicitGbWins()
    {
        var r = LeaseRun.ResolveProjectBudget(8, "videoai", BudgetSpecs);

        Assert.Null(r.Error);
        Assert.Equal(8, r.Gb);
        Assert.Null(r.BudgetMb);
    }

    [Fact]
    public void ResolveProjectBudget_MissingProjectOrBudget_IsAnError()
    {
        var none = LeaseRun.ResolveProjectBudget(0, null, BudgetSpecs);
        Assert.Contains("--gb is required", none.Error);

        var unknown = LeaseRun.ResolveProjectBudget(0, "ghost", BudgetSpecs);
        Assert.Contains("not found", unknown.Error);

        var noBudget = LeaseRun.ResolveProjectBudget(0, "nobudget", BudgetSpecs);
        Assert.Contains("no memoryBudgetMb", noBudget.Error);
    }

    // ---- v0.92.0：幂等键 ----

    [Fact]
    public void ParsesIdempotencyKey_Trimmed()
    {
        var o = LeaseRun.Options.Parse(
            new[] { "--gb", "8", "--idempotency-key", "  job-42  ", "--", "x" }, out var err);

        Assert.NotNull(o);
        Assert.Null(err);
        Assert.Equal("job-42", o!.IdempotencyKey);
        Assert.Null(LeaseRun.Options.Parse(new[] { "--gb", "8", "--", "x" }, out _)!.IdempotencyKey);
    }

    [Fact]
    public void IdempotencyKey_EmptyOrTooLong_IsRejected()
    {
        Assert.Null(LeaseRun.Options.Parse(new[] { "--gb", "8", "--idempotency-key", "   ", "--", "x" }, out var err1));
        Assert.Contains("--idempotency-key", err1);

        var tooLong = new string('k', 129);
        Assert.Null(LeaseRun.Options.Parse(new[] { "--gb", "8", "--idempotency-key", tooLong, "--", "x" }, out var err2));
        Assert.Contains("--idempotency-key", err2);
    }
}
