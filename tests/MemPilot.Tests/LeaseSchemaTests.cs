using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.94.0：统一 Lease / Task / Resource schema——投影映射、taskId 规范化、
/// 事件类型清单与 /api/schema 可序列化描述。
/// </summary>
public class LeaseSchemaTests
{
    private static LeaseInfo Lease() => new()
    {
        Id = "L123",
        TaskId = "job-7",
        Requester = "trainer",
        Project = "demo",
        State = "active",
        Policy = "hard",
        Priority = 65,
        Preemptible = false,
        TargetAvailableGb = 12,
        AchievedAvailableGb = 11.4,
        StartUtc = new DateTime(2026, 12, 26, 1, 0, 0, DateTimeKind.Utc),
        ExpiresUtc = new DateTime(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc),
        Plan = new LeasePlanLink { PlanId = "plan12345678" },
        Suspended = new List<LeaseSuspendedProcess>
        {
            new() { Pid = 9, Name = "idle.exe", Outcome = "pending" }
        }
    };

    [Fact]
    public void FromLease_MapsUnifiedLeaseFields()
    {
        var u = UnifiedSchema.FromLease(Lease(), "node-a");
        Assert.Equal(1, u.SchemaVersion);
        Assert.Equal("lease", u.Kind);
        Assert.Equal("L123", u.Id);
        Assert.Equal("job-7", u.TaskId);
        Assert.Equal("trainer", u.Requester);
        Assert.Equal("demo", u.Project);
        Assert.Equal("node-a", u.NodeId);
        Assert.Equal("active", u.State);
        Assert.Equal("active", u.Verdict);
        Assert.Equal("hard", u.Policy);
        Assert.Equal(65, u.Priority);
        Assert.False(u.Preemptible);
        Assert.Equal(12, u.TargetAvailableGb);
        Assert.Equal(11.4, u.AchievedAvailableGb);
        Assert.Equal(0.6, u.ShortfallGb);
        Assert.Equal("plan12345678", u.PlanId);
        Assert.Equal(1, u.Restore.Total);
        Assert.Equal("pending", u.Restore.Verdict);
    }

    [Fact]
    public void FromLeaseToTask_FallsBackToLeaseId_WhenTaskIdMissing()
    {
        var lease = Lease();
        lease.TaskId = null;
        var task = UnifiedSchema.FromLeaseToTask(lease, "node-a");
        Assert.Equal(1, task.SchemaVersion);
        Assert.Equal("task", task.Kind);
        Assert.Equal("L123", task.TaskId);
        Assert.Equal("L123", task.LeaseId);
        Assert.Equal("trainer", task.Requester);
        Assert.Equal("node-a", task.NodeId);

        lease.TaskId = "job-9";
        Assert.Equal("job-9", UnifiedSchema.FromLeaseToTask(lease, "node-a").TaskId);
    }

    [Fact]
    public void FromResource_ComputesMemoryAndCommitPercent()
    {
        var mem = new SystemMemoryInfo
        {
            TotalPhysicalBytes = (long)(32.0 * 1073741824.0),
            AvailablePhysicalBytes = (long)(10.0 * 1073741824.0),
            TotalCommitLimitBytes = (long)(50.0 * 1073741824.0),
            TotalCommittedBytes = (long)(20.0 * 1073741824.0)
        };
        var now = new DateTime(2026, 12, 26, 3, 0, 0, DateTimeKind.Utc);
        var r = UnifiedSchema.FromResource(mem, 2, 3, "node-a", "0.94.0", now);
        Assert.Equal(1, r.SchemaVersion);
        Assert.Equal("resource", r.Kind);
        Assert.Equal("node-a", r.NodeId);
        Assert.Equal(Environment.MachineName, r.HostName);
        Assert.Equal("0.94.0", r.Version);
        Assert.Equal(now, r.CapturedUtc);
        Assert.Equal(32.0, r.TotalGb);
        Assert.Equal(10.0, r.AvailableGb);
        Assert.Equal(60.0, r.CommitFreePct);
        Assert.Equal(2, r.LeasesActive);
        Assert.Equal(3, r.QueueLength);

        var noLimit = UnifiedSchema.FromResource(
            new SystemMemoryInfo { TotalPhysicalBytes = 0, AvailablePhysicalBytes = 0 }, 0, 0, "n", null, now);
        Assert.Null(noLimit.CommitFreePct);
    }

    [Fact]
    public void NormalizeTaskId_TrimsAndClampsTo64()
    {
        Assert.Null(LeaseManager.NormalizeTaskId(null));
        Assert.Null(LeaseManager.NormalizeTaskId("   "));
        Assert.Equal("job-1", LeaseManager.NormalizeTaskId("  job-1  "));
        var longId = new string('x', 100);
        var normalized = LeaseManager.NormalizeTaskId(longId);
        Assert.Equal(64, normalized!.Length);
        Assert.Equal(new string('x', 64), normalized);
    }

    [Fact]
    public void EventTypes_AreCompleteAndUnique()
    {
        Assert.Equal(16, LeaseEventTypes.All.Length);
        Assert.Equal(LeaseEventTypes.All.Length, LeaseEventTypes.All.Distinct().Count());
        foreach (var t in new[]
                 {
                     LeaseEventTypes.Queued, LeaseEventTypes.Promoted, LeaseEventTypes.Started,
                     LeaseEventTypes.Renewed, LeaseEventTypes.Released, LeaseEventTypes.Expired,
                     LeaseEventTypes.Failed, LeaseEventTypes.RestoreIncomplete, LeaseEventTypes.GuardAlert,
                     LeaseEventTypes.QueuedTimeout, LeaseEventTypes.QueuedCancelled, LeaseEventTypes.QueuedFailed,
                     LeaseEventTypes.BudgetRejected,
                     LeaseEventTypes.ShadowRegistered, LeaseEventTypes.ShadowExceeded, LeaseEventTypes.ShadowCleared
                 })
            Assert.Contains(t, LeaseEventTypes.All);
        Assert.True(LeaseEventTypes.IsKnown("lease.started"));
        Assert.False(LeaseEventTypes.IsKnown("lease.nope"));
        Assert.False(LeaseEventTypes.IsKnown(null));
    }

    [Fact]
    public void Describe_IsSerializable_AndListsKindsEventsEndpoints()
    {
        var now = new DateTime(2026, 12, 26, 4, 0, 0, DateTimeKind.Utc);
        var json = JsonSerializer.Serialize(UnifiedSchema.Describe("node-a", "0.94.0", now),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("node-a", root.GetProperty("node").GetProperty("id").GetString());
        Assert.Equal("0.94.0", root.GetProperty("node").GetProperty("version").GetString());
        var kinds = root.GetProperty("kinds").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "task", "lease", "resource" }, kinds);
        Assert.Equal(16, root.GetProperty("eventTypes").GetArrayLength());
        Assert.Equal("evt-{seq:D12}", root.GetProperty("cursorFormat").GetString());
        var paths = root.GetProperty("endpoints").EnumerateArray()
            .Select(e => e.GetProperty("path").GetString()).ToList();
        Assert.Contains("/api/events", paths);
        Assert.Contains("/api/events/stream", paths);
        Assert.Contains("/api/schema", paths);
        Assert.Contains("/api/shadows", paths);
        Assert.Contains("/api/lease/{id}/evidence", paths);
        Assert.True(root.GetProperty("fields").TryGetProperty("task", out _));
        Assert.True(root.GetProperty("fields").TryGetProperty("lease", out _));
        Assert.True(root.GetProperty("fields").TryGetProperty("resource", out _));
    }
}
