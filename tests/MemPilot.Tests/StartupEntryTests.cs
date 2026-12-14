using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.51.0：启动项全景与可逆禁用。
/// StartupApproved 的值格式来自实测：12 字节，首字节状态（0x01/0x02/0x03/0x06 都出现过），
/// 第 4–11 字节是禁用时的 FILETIME（启用时全零）。
/// </summary>
public class StartupEntryTests
{
    // ================= StartupApproved 解析 =================

    [Fact]
    public void Parse_Null_IsEnabled()
    {
        var (enabled, at) = StartupApproval.Parse(null);
        Assert.True(enabled);
        Assert.Null(at);
    }

    [Theory]
    [InlineData(0x02)]
    [InlineData(0x06)]
    public void Parse_ZeroFileTime_IsEnabled_RegardlessOfFirstByte(int firstByte)
    {
        var data = new byte[12];
        data[0] = (byte)firstByte;
        var (enabled, at) = StartupApproval.Parse(data);
        Assert.True(enabled);
        Assert.Null(at);
    }

    [Theory]
    [InlineData(0x01)]
    [InlineData(0x03)]
    public void Parse_NonZeroFileTime_IsDisabled_WithTime(int firstByte)
    {
        var when = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
        var data = StartupApproval.DisabledValue(when);
        data[0] = (byte)firstByte;
        var (enabled, at) = StartupApproval.Parse(data);
        Assert.False(enabled);
        Assert.Equal(when, at);
    }

    [Fact]
    public void DisabledValue_RoundTrips()
    {
        var when = DateTime.UtcNow;
        var (enabled, at) = StartupApproval.Parse(StartupApproval.DisabledValue(when));
        Assert.False(enabled);
        Assert.NotNull(at);
        Assert.Equal(when.ToFileTimeUtc(), at!.Value.ToFileTimeUtc());
    }

    [Fact]
    public void EnabledValue_IsEnabled()
    {
        Assert.True(StartupApproval.Parse(StartupApproval.EnabledValue()).Enabled);
    }

    // ================= 命令行解析 =================

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" /background", @"C:\Program Files\App\app.exe")]
    [InlineData("C:\\Tools\\updater.exe --silent", @"C:\Tools\updater.exe")]
    [InlineData("C:\\Tools\\plain.exe", @"C:\Tools\plain.exe")]
    [InlineData("", "")]
    public void ParseExecutable(string command, string expected)
    {
        Assert.Equal(expected, StartupService.ParseExecutable(command));
    }

    // ================= 账本的拒绝路径 =================

    [Fact]
    public void Ledger_RefusesServices_AndNonDisablableEntries()
    {
        var dir = Path.Combine(TestTmp.Dir, "mt-tests-startup-" + Guid.NewGuid().ToString("N"));
        var ledger = new StartupActionLedger(dir);
        try
        {
            var svc = new StartupEntry
            {
                Id = "svc|x", Source = StartupSource.Service, Hive = "HKLM",
                KeyPath = "x", ValueName = "x", CanDisable = false,
            };
            Assert.Equal(StartupActionOutcome.Rejected, ledger.Disable(svc, DateTime.UtcNow));

            var run = new StartupEntry
            {
                Id = "run|x", Source = StartupSource.RunKey, Hive = "HKCU",
                KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName = "x",
                CanDisable = false,
            };
            Assert.Equal(StartupActionOutcome.Rejected, ledger.Disable(run, DateTime.UtcNow));

            Assert.Equal(StartupActionOutcome.Rejected, ledger.Restore("does-not-exist"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ================= 枚举不崩、字段自洽 =================

    [Fact]
    public void EnumerateDetailed_ReturnsConsistentEntries()
    {
        // 只读真实注册表；不断言具体条目（随机器变化），只断言结构不变量。
        var entries = new StartupService().EnumerateDetailed();
        Assert.All(entries, e =>
        {
            Assert.False(string.IsNullOrEmpty(e.Id));
            Assert.False(string.IsNullOrEmpty(e.SourceLabel));
            if (e.Source is StartupSource.Service or StartupSource.ScheduledTask)
                Assert.False(e.CanDisable, "服务/计划任务不得被本工具禁用");
        });
    }
}
