using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// T10 / Q08 验收（2026-12-14 复盘）：
/// SelfCostRecorder 复用同一个 Process 对象读取 WorkingSet64/PrivateMemorySize64，
/// 而 System.Diagnostics.Process 会缓存这些属性（不 Refresh 就永远返回首次快照）。
/// 现场证据：合成进程增加 64 MiB 并触页后，记录仍为私有 9 / 工作集 34 MiB，
/// 新对象读到 72 / 98 MiB；历史 self-*.jsonl 因此不能用于内存回归。
///
/// 守卫：构造记录器（建立首次快照）→ 分配并触页 64 MiB → 再次结算，
/// 读数必须同向显著增长。修复前读数恒定（红的唯一可能就是它）。
/// </summary>
public class SelfCostTruthfulnessTests : IDisposable
{
    private readonly string _dir;

    public SelfCostTruthfulnessTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "selfcost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void RecordedPrivateMemory_TracksRealAllocation()
    {
        var recorder = new SelfCostRecorder(_dir);
        var before = recorder.FlushForTests();
        Assert.NotNull(before);

        // 分配并逐页触碰，防止大页惰性映射与 GC 提前回收。
        var buffer = new byte[64 * 1024 * 1024];
        for (int i = 0; i < buffer.Length; i += 4096) buffer[i] = 1;
        GC.KeepAlive(buffer);

        var after = recorder.FlushForTests();
        Assert.NotNull(after);
        Assert.True(after!.PrivateMb - before!.PrivateMb >= 32,
            $"私有内存读数未跟随真实分配：before={before.PrivateMb} MiB, after={after.PrivateMb} MiB");
        Assert.True(after.Rss - before.Rss >= 32,
            $"工作集读数未跟随真实分配：before={before.Rss} MiB, after={after.Rss} MiB");
        GC.KeepAlive(buffer);
    }
}
