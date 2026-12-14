using MemPilot.Helpers;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// T14 / Q12 验收（2026-12-14 复盘）：
/// 同一 ID 重复禁用时，旧实现先 RemoveAll 旧记录，再把**当前值（已经是禁用值）**
/// 当成原值存进账本——首次原值永久丢失；恢复后清账 Save 的返回值被忽略，
/// 全部失败也可能显示"没有可恢复的启动项"。
///
/// 守卫：首次原值只记一次；外部修改不覆盖；写后回读；清账失败报"待同步"。
/// 全部用内存替身，不触碰真实注册表。
/// </summary>
public class StartupActionReversibilityTests : IDisposable
{
    private readonly string _dir;
    private readonly MemoryApprovalStore _store = new();
    private bool _failSave;

    public StartupActionReversibilityTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "startup-rev-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class MemoryApprovalStore : IStartupApprovalStore
    {
        public readonly Dictionary<(string, string, string), byte[]> Values = new();
        public bool FailWrites;

        public byte[]? Read(string hive, string keyPath, string valueName)
            => Values.TryGetValue((hive, keyPath, valueName), out var v) ? v : null;

        public bool Write(string hive, string keyPath, string valueName, byte[] value)
        {
            if (FailWrites) return false;
            Values[(hive, keyPath, valueName)] = value;
            return true;
        }

        public bool Delete(string hive, string keyPath, string valueName)
        {
            if (FailWrites) return false;
            Values.Remove((hive, keyPath, valueName));
            return true;
        }
    }

    private StartupActionLedger Ledger()
        => new(_dir, _store, (path, records) => _failSave ? false : JsonFileStore.Save(path, records));

    private static StartupEntry Entry(StartupSource source = StartupSource.RunKey) => new()
    {
        Id = "HKCU|Run|Demo",
        Name = "Demo",
        Source = source,
        Hive = "HKCU",
        KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run",
        ValueName = "Demo",
        CanDisable = source is StartupSource.RunKey or StartupSource.RunOnceKey or StartupSource.StartupFolder,
    };

    private static readonly byte[] OriginalValue = { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    private (string hive, string path, string name) Key()
    {
        var e = Entry();
        return (e.Hive, StartupService.ApprovalPathFor(e)!, e.ValueName);
    }

    [Fact]
    public void RepeatedDisable_KeepsTheFirstOriginalValue()
    {
        var (hive, path, name) = Key();
        _store.Values[(hive, path, name)] = OriginalValue;
        var ledger = Ledger();

        Assert.Equal(StartupActionOutcome.Disabled, ledger.Disable(Entry(), DateTime.UtcNow));
        var first = Assert.Single(ledger.List());
        Assert.Equal(Convert.ToHexString(OriginalValue), first.OriginalHex);

        // 第二次禁用：不得用"禁用值"覆盖第一份原值。
        Assert.Equal(StartupActionOutcome.AlreadyDisabled, ledger.Disable(Entry(), DateTime.UtcNow));
        var second = Assert.Single(ledger.List());
        Assert.Equal(Convert.ToHexString(OriginalValue), second.OriginalHex);
    }

    [Fact]
    public void Restore_WritesTheOriginalBack_AndClearsTheLedger()
    {
        var (hive, path, name) = Key();
        _store.Values[(hive, path, name)] = OriginalValue;
        var ledger = Ledger();

        Assert.Equal(StartupActionOutcome.Disabled, ledger.Disable(Entry(), DateTime.UtcNow));
        Assert.NotEqual(OriginalValue, _store.Values[(hive, path, name)]);   // 已写禁用值

        Assert.Equal(StartupActionOutcome.RestoreSucceeded, ledger.Restore(Entry().Id));
        Assert.Equal(OriginalValue, _store.Values[(hive, path, name)]);
        Assert.Empty(ledger.List());
    }

    [Fact]
    public void Restore_WithoutOriginalValue_DeletesTheApprovalValue()
    {
        var (hive, path, name) = Key();
        var ledger = Ledger();

        Assert.Equal(StartupActionOutcome.Disabled, ledger.Disable(Entry(), DateTime.UtcNow));
        Assert.Null(ledger.List()[0].OriginalHex);

        Assert.Equal(StartupActionOutcome.RestoreSucceeded, ledger.Restore(Entry().Id));
        Assert.Null(_store.Read(hive, path, name));
    }

    [Fact]
    public void Restore_ExternalModification_IsAConflict_NotAnOverwrite()
    {
        var (hive, path, name) = Key();
        _store.Values[(hive, path, name)] = OriginalValue;
        var ledger = Ledger();
        Assert.Equal(StartupActionOutcome.Disabled, ledger.Disable(Entry(), DateTime.UtcNow));

        var external = new byte[] { 0x02, 9, 9, 9 };
        _store.Values[(hive, path, name)] = external;

        Assert.Equal(StartupActionOutcome.Conflict, ledger.Restore(Entry().Id));
        Assert.Equal(external, _store.Values[(hive, path, name)]);   // 外部值不被覆盖
        Assert.Single(ledger.List());                                 // 记录保留，等待人工核对
    }

    [Fact]
    public void Disable_LedgerSaveFailure_DoesNotTouchTheSystem()
    {
        var (hive, path, name) = Key();
        _store.Values[(hive, path, name)] = OriginalValue;
        var ledger = Ledger();
        _failSave = true;

        Assert.Equal(StartupActionOutcome.Failed, ledger.Disable(Entry(), DateTime.UtcNow));
        Assert.Equal(OriginalValue, _store.Values[(hive, path, name)]);
        Assert.Empty(ledger.List());
    }

    [Fact]
    public void Disable_SystemWriteFailure_KeepsARecordForReconciliation()
    {
        var (hive, path, name) = Key();
        _store.Values[(hive, path, name)] = OriginalValue;
        var ledger = Ledger();
        _store.FailWrites = true;

        Assert.Equal(StartupActionOutcome.Failed, ledger.Disable(Entry(), DateTime.UtcNow));
        Assert.Single(ledger.List());                                // 记录保留（含原值）
        _store.FailWrites = false;

        // 系统其实没被改：恢复只需清账，不覆盖任何值。
        var valueBefore = _store.Values[(hive, path, name)];
        Assert.Equal(StartupActionOutcome.RestoreSucceeded, ledger.Restore(Entry().Id));
        Assert.Equal(valueBefore, _store.Values[(hive, path, name)]);
        Assert.Empty(ledger.List());
    }

    [Fact]
    public void Restore_LedgerSaveFailure_ReportsPendingSync()
    {
        var (hive, path, name) = Key();
        _store.Values[(hive, path, name)] = OriginalValue;
        var ledger = Ledger();
        Assert.Equal(StartupActionOutcome.Disabled, ledger.Disable(Entry(), DateTime.UtcNow));

        _failSave = true;
        Assert.Equal(StartupActionOutcome.RestorePendingSync, ledger.Restore(Entry().Id));
        Assert.Equal(OriginalValue, _store.Values[(hive, path, name)]);   // 系统已恢复
        Assert.Single(ledger.List());                                      // 账本待同步
    }

    [Fact]
    public void Services_AreRejected()
    {
        var ledger = Ledger();
        Assert.Equal(StartupActionOutcome.Rejected, ledger.Disable(Entry(StartupSource.Service), DateTime.UtcNow));
    }
}
