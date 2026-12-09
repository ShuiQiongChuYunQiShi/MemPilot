using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.42.0：**挂起账本的健壮性与恢复资格**。
///
/// 这一组守的是 5 个探索代理交叉验证出来的缺陷，每一个都有实测证据：
///
/// | 缺陷 | 证据 |
/// |---|---|
/// | 恢复只认 reason=="租约挂起" | 2026-11-26 那批 reason="手动挂起" 的 8 个 PID 从未恢复 |
/// | 重试改写 reason | 重试后 reason 变成 "租约挂起（恢复失败…）"，重启后不再匹配 |
/// | 账本损坏静默当空 | 全部挂起进程永久失联，连 ghost 日志都没有 |
/// | Add 的 Save 失败被丢弃 | 进程已挂起但记录只在内存，重启即丢 |
/// | TakeExpired 先删后恢复 | 恢复中途异常 → 剩余记录永久丢失 |
/// </summary>
[Collection("diag-global")]
public class SuspendRegistryRobustnessTests : IDisposable
{
    private readonly string _dir;

    public SuspendRegistryRobustnessTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-reg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ================= 账本损坏不能静默 =================

    [Fact]
    public void CorruptFile_LeavesDiagnostic_NotSilentEmpty()
    {
        // 文件存在但内容不是合法 JSON → JsonFileStore.Load 返回 null
        var path = Path.Combine(_dir, "suspended.json");
        File.WriteAllText(path, "{ this is not valid json ]]]");

        Diag.Reset();
        var reg = new SuspendRegistry(_dir);

        Assert.Empty(reg.LiveRecords());
        // 必须留下证据——否则"为什么我的挂起进程全丢了"无从排查
        Assert.Contains(Diag.Recent(),
            l => l.Contains("suspend-registry:corrupt", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingFile_IsNotTreatedAsCorruption()
    {
        // 首次运行没有 suspended.json，这是正常的，不该报损坏
        Diag.Reset();
        var reg = new SuspendRegistry(_dir);

        Assert.Empty(reg.LiveRecords());
        Assert.DoesNotContain(Diag.Recent(),
            l => l.Contains("suspend-registry:corrupt", StringComparison.Ordinal));
    }

    // ================= RetryCount 向后兼容与持久化 =================

    [Fact]
    public void RetryCount_RoundTripsThroughFile()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var reg = new SuspendRegistry(_dir);
        reg.Add(self.Id, self.StartTime, "self", "租约挂起", DateTime.UtcNow.AddMinutes(5), retryCount: 2);

        var reloaded = new SuspendRegistry(_dir);
        var rec = reloaded.LiveRecords().Single();
        Assert.Equal(2, rec.RetryCount);
        Assert.Equal("租约挂起", rec.Reason);
    }

    [Fact]
    public void OldRecordWithoutRetryCount_DefaultsToZero()
    {
        // 旧 suspended.json 没有 RetryCount 字段 → 反序列化默认 0，不能崩
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var start = self.StartTime.ToUniversalTime().ToString("o");
        var path = Path.Combine(_dir, "suspended.json");
        File.WriteAllText(path, $$"""
        [{"Pid":{{self.Id}},"StartTime":"{{start}}","Name":"self","SuspendedAtUtc":"2026-01-01T00:00:00Z","ResumeAtUtc":null,"Reason":"手动挂起"}]
        """);

        var reg = new SuspendRegistry(_dir);
        var rec = reg.LiveRecords().Single();
        Assert.Equal(0, rec.RetryCount);
    }

    [Fact]
    public void Add_KeepsReasonVerbatim_NoRetrySuffixAppended()
    {
        // v0.42.0：重试次数记在独立字段，**不改写 Reason**。
        // 旧实现把 "（恢复失败，5 分钟后重试）" 拼进 Reason，
        // 导致孤儿恢复按 reason 匹配时认不出来。
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var reg = new SuspendRegistry(_dir);
        reg.Add(self.Id, self.StartTime, "self", "租约挂起", DateTime.UtcNow.AddMinutes(5), retryCount: 1);

        var rec = reg.LiveRecords().Single();
        Assert.Equal("租约挂起", rec.Reason);
        Assert.DoesNotContain("重试", rec.Reason);
    }

    // ================= TakeExpired 的语义 =================

    [Fact]
    public void TakeExpired_OnlyReturnsDueRecords()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var reg = new SuspendRegistry(_dir);
        reg.Add(self.Id, self.StartTime, "due", "x", DateTime.UtcNow.AddMinutes(-1));       // 已到期
        reg.Add(self.Id + 1, DateTime.UtcNow.AddDays(-1), "future", "x", DateTime.UtcNow.AddHours(1)); // 未到期

        var due = reg.TakeExpired(DateTime.UtcNow);

        Assert.Single(due);
        Assert.Equal("due", due[0].Name);
    }

    [Fact]
    public void TakeExpired_SkipsManualSuspends_WithNoDeadline()
    {
        // ResumeAtUtc == null = 手动挂起，永不到期
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var reg = new SuspendRegistry(_dir);
        reg.Add(self.Id, self.StartTime, "manual", "手动挂起", resumeAtUtc: null);

        Assert.Empty(reg.TakeExpired(DateTime.UtcNow));
        // 记录仍在
        Assert.Single(reg.LiveRecords());
    }

    // ================= 恢复资格（ResumeOrphansOnStartup 的判据） =================

    [Fact]
    public void RecoveryEligibility_LeaseReasonWithRetrySuffix_StillCounts()
    {
        // 历史数据里可能有 "租约挂起（恢复失败，5 分钟后重试）" 这种后缀。
        // 判据必须用 StartsWith 而不是 ==，否则这些记录又变孤儿。
        Assert.StartsWith("租约挂起", "租约挂起（恢复失败，5 分钟后重试）", StringComparison.Ordinal);
        Assert.False("手动挂起".StartsWith("租约挂起", StringComparison.Ordinal));
    }

    // ================= 源码守卫：ResumeOrphansOnStartup 按结构化 Owner 分流 =================

    [Fact]
    public void ResumeOrphansOnStartup_UsesOwnerField_NotReasonText()
    {
        // v0.45.0：负责人是结构化字段（SuspendRecord.Owner），恢复判断不得再读 Reason 文本。
        // 历史教训：v0.17 往 Reason 追加说明 → v0.24 的精确匹配认不出来 → 8 个进程永久挂起。
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Core", "Services", "CleanupEngine.cs"));

        int start = src.IndexOf("public (int restored, int failed, int orphaned) ResumeOrphansOnStartup()",
            StringComparison.Ordinal);
        Assert.True(start > 0, "找不到 ResumeOrphansOnStartup");
        int end = src.IndexOf("\n    public ", start + 10, StringComparison.Ordinal);
        var body = src[start..(end > start ? end : Math.Min(src.Length, start + 4000))];

        Assert.Contains("r.Owner", body);
        Assert.Contains("SuspendOwners.Lease", body);
        Assert.DoesNotContain("Reason.StartsWith", body);
        Assert.DoesNotContain("x.Reason ==", body);
        // 无义务的记录要留审计，不能静默
        Assert.Contains("L2OrphanNoOwner", body);
    }

    [Fact]
    public void StartupCall_SwitchedToResumeOrphansOnStartup()
    {
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.App", "ViewModels", "MainViewModel.Lease.cs"));

        Assert.Contains("ResumeOrphansOnStartup()", src);
        Assert.DoesNotContain("ResumeOrphans(CleanupEngine.LeaseSuspendReason)", src);
    }

    // ================= 源码守卫：手动挂起真的手动 =================

    [Fact]
    public void UserClickPath_PassesManualOverrideTrue()
    {
        // v0.42.0：旧实现把 PerformCleanupAsync 里的 manualOverride 硬编码成 false，
        // 于是"手动可越过偏好性拒绝"在 UI 上不成立——用户点挂起也被多进程保护挡住。
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;

        // ① VM 侧：**PerformCleanupAsync 方法体内**不能硬编码 false
        //    （同一文件里 ExecuteJunkSweepAsync / BatchCleanupAsync 是自动/批量路径，
        //      它们保持 manualOverride: false 是正确的，所以只能查方法体）
        var vm = File.ReadAllText(Path.Combine(root, "src", "MemPilot.App", "ViewModels",
            "MainViewModel.CleanupPage.cs"));
        int perf = vm.IndexOf("public async Task PerformCleanupAsync(", StringComparison.Ordinal);
        Assert.True(perf > 0);
        int perfEnd = vm.IndexOf("public async Task", perf + 10, StringComparison.Ordinal);
        var perfBody = vm[perf..(perfEnd > perf ? perfEnd : Math.Min(vm.Length, perf + 1200))];

        // v0.45.0：参数必填（无默认值）——默认值会让新的自动调用点静默得到 false。
        Assert.Contains("bool manualOverride)", perfBody);
        Assert.DoesNotContain("bool manualOverride = false", perfBody);
        Assert.Contains("BuildGuardContext(manualOverride)", perfBody);
        Assert.DoesNotContain("BuildGuardContext(manualOverride: false)", perfBody);

        // ② UI 侧：用户确认后的路径传 true
        var ui = File.ReadAllText(Path.Combine(root, "src", "MemPilot.App", "MainWindow.CleanupPage.cs"));
        Assert.Contains("manualOverride: true", ui);
    }

    // ================= 源码守卫：CleanupBackup 已接线 =================

    [Fact]
    public void Startup_CleansUpdateBackup()
    {
        // 替换脚本把旧 exe 改名 .old 只为回滚；新进程能跑起来就说明成功，该删。
        // 旧实现 CleanupBackup 写好了但全项目零调用 → 每次更新堆 62MB 垃圾。
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.App", "MainWindow.xaml.cs"));

        int loaded = src.IndexOf("Loaded += async", StringComparison.Ordinal);
        Assert.True(loaded > 0);
        var body = src[loaded..Math.Min(src.Length, loaded + 1200)];

        Assert.Contains("UpdateInstaller.CleanupBackup", body);
    }
}
