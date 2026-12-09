using System.Diagnostics;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

public class SuspendRegistryTests : IDisposable
{
    private readonly string _dir;

    public SuspendRegistryTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-susp-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void AddRemove_RoundTripsThroughFile()    {
        using var self = Process.GetCurrentProcess();
        var reg = new SuspendRegistry(_dir);
        Assert.False(reg.IsSuspended(self.Id));

        reg.Add(self.Id, self.StartTime, "self", "test");
        Assert.True(reg.IsSuspended(self.Id));
        Assert.True(File.Exists(Path.Combine(_dir, "suspended.json")), "registry must persist on mutation");
        Assert.Contains(reg.LiveRecords(), r => r.Pid == self.Id);

        // a brand-new registry over the same directory must reload the record (still alive, same pid+startTime)
        var reloaded = new SuspendRegistry(_dir);
        Assert.True(reloaded.IsSuspended(self.Id));
        Assert.Contains(reloaded.LiveRecords(), r => r.Pid == self.Id && r.Name == "self");

        Assert.True(reloaded.Remove(self.Id));
        var afterRemove = new SuspendRegistry(_dir);
        Assert.False(afterRemove.IsSuspended(self.Id));
    }

    [Fact]
    public void DeadOrReusedPid_IsDroppedOnLoad()
    {
        var reg = new SuspendRegistry(_dir);
        reg.Add(999999, DateTime.Now, "ghost", "test"); // pid almost certainly not running

        var reloaded = new SuspendRegistry(_dir);
        Assert.False(reloaded.IsSuspended(999999));
        Assert.Empty(reloaded.LiveRecords());
    }

    [Fact]
    public void DeadRecord_IsPrunedFromFile_NotJustMemory()
    {
        // v0.20.0（P1）：旧实现只清内存不落盘 → suspended.json 永久残留幽灵记录
        // （实测 11-18 的两条挂起记录在文件里躺了 5 天，UI 看不到、文件永远脏）
        var reg = new SuspendRegistry(_dir);
        reg.Add(999999, DateTime.Now, "ghost", "test");
        var path = Path.Combine(_dir, "suspended.json");
        Assert.Equal(1, JsonArrayLength(path));

        _ = new SuspendRegistry(_dir);                    // 模拟重启：加载时丢弃死记录
        Assert.Equal(0, JsonArrayLength(path));           // 且必须写回文件
    }

    private static int JsonArrayLength(string path)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetArrayLength();
    }

    [Fact]
    public void StartTimeMismatch_IsRejected()
    {
        // register the real current process but with a wrong start time (simulating pid reuse)
        using var self = Process.GetCurrentProcess();
        var reg = new SuspendRegistry(_dir);
        reg.Add(self.Id, self.StartTime.AddHours(-5), "imposter", "test");

        var reloaded = new SuspendRegistry(_dir);
        Assert.False(reloaded.IsSuspended(self.Id));
    }

    [Fact]
    public void LeaseOwner_SurvivesRestart_SoOrphansCanBeIdentified()
    {
        // 租约账本只在内存（LeaseManager._current），挂起记录却落盘。
        // 崩溃重启后，启动时的孤儿恢复靠**结构化的 Owner** 判断"这批进程是租约挂的"，
        // 不再依赖 Reason 文本（v0.45.0；Reason 仍原样保留供展示/审计）。
        using var self = Process.GetCurrentProcess();
        var reg = new SuspendRegistry(_dir);
        reg.Add(self.Id, self.StartTime, "self", CleanupEngine.LeaseSuspendReason);

        var reloaded = new SuspendRegistry(_dir);      // 模拟重启：重新加载
        var record = Assert.Single(reloaded.LiveRecords());
        Assert.Equal(CleanupEngine.LeaseSuspendReason, record.Reason);
        Assert.Equal(SuspendOwners.Lease, record.Owner);
    }

    [Fact]
    public void LegacyRecord_WithoutOwner_IsMigratedOnLoad()
    {
        // 旧版 suspended.json 没有 Owner 字段。加载时必须推断，否则租约挂起会被当孤儿。
        using var self = Process.GetCurrentProcess();
        Directory.CreateDirectory(_dir);
        var legacy = new[]
        {
            new
            {
                Pid = self.Id,
                StartTime = self.StartTime.ToUniversalTime(),
                Name = "self",
                SuspendedAtUtc = DateTime.UtcNow,
                ResumeAtUtc = (DateTime?)null,
                Reason = CleanupEngine.LeaseSuspendReason,
                RetryCount = 0,
            },
        };
        File.WriteAllText(Path.Combine(_dir, "suspended.json"),
            System.Text.Json.JsonSerializer.Serialize(legacy));

        var reg = new SuspendRegistry(_dir);
        var rec = Assert.Single(reg.LiveRecords());
        Assert.Equal(SuspendOwners.Lease, rec.Owner);
    }

    [Theory]
    [InlineData("租约挂起", false, SuspendOwners.Lease)]
    [InlineData("租约挂起（恢复失败，5 分钟后重试）", false, SuspendOwners.Lease)]
    [InlineData("手动挂起", false, SuspendOwners.Manual)]
    [InlineData("随便什么", true, SuspendOwners.Scheduled)]   // 有到期时间优先
    [InlineData("随便什么", false, SuspendOwners.Unknown)]
    public void InferOwner_FromLegacyFields(string reason, bool hasResumeAt, string expected)
    {
        var resumeAt = hasResumeAt ? DateTime.UtcNow.AddHours(1) : (DateTime?)null;
        Assert.Equal(expected, SuspendOwners.Infer(reason, resumeAt));
    }
}
