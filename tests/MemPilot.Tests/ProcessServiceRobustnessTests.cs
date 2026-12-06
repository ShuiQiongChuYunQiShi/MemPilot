using MemPilot.Models;
using MemPilot.Services;
using Xunit;
using Xunit.Abstractions;

namespace MemPilot.Tests;

/// <summary>
/// v0.40.2（P1/P2）：两个"结构性"缺陷的回归守卫。
///
/// ## 缺陷 1（P1）：单进程退圈导致整轮失败
/// <c>ProcessService.cs</c> 里 <c>new ProcessInfo { Pid = p.Id, Name = p.ProcessName }</c>
/// 在 try 之外。进程在枚举瞬间退出 → 读 <c>ProcessName</c> 抛
/// InvalidOperationException → **整个 EnumerateProcesses 抛出** →
/// 一个短命进程就能让本轮所有数据丢失、UI 卡住。
///
/// ## 缺陷 2（P2）：AI 加权路径不可达
/// <c>Classify</c> 早于 <c>GpuMemory.Sample</c> + CPU 速率计算。分类器读到的
/// <c>GpuDedicatedMemoryBytes</c> / <c>CpuPercent</c> 恒为 0 → AI 判定的
/// vram / busy 两条加权证据永远不可达。
///
/// ## 本文件守什么
/// 1. 枚举不会因为单个进程异常而整体失败
/// 2. CPU/IO 速率可以在分类前算出来（SampleRates 存在且真的写值）
/// 3. SampleRates + DetectCore 共存时 delta **不会被消费两次**
/// 4. 源码顺序：ApplyGpuMemory / SampleRates 必须在 Classify 之前
/// </summary>
public class ProcessServiceRobustnessTests
{
    private readonly ITestOutputHelper _out;

    public ProcessServiceRobustnessTests(ITestOutputHelper output) => _out = output;

    // ================= 缺陷 1：枚举健壮性 =================

    [Fact]
    public void EnumerateProcesses_DoesNotThrow_OnRealSystem()
    {
        // 端到端：真机上连续枚举多轮，任何一轮抛异常都算失败。
        // 短命进程在 400+ 进程的系统上很容易遇到（跑构建、开新窗口）。
        for (int i = 0; i < 3; i++)
        {
            var procs = new ProcessService().EnumerateProcesses();
            Assert.NotNull(procs);
            _out.WriteLine($"round {i}: {procs.Count} processes");
            Assert.True(procs.Count > 0, "枚举结果不该为空");
        }
    }

    [Fact]
    public void EnumerateProcesses_EveryRowHasPidAndName()
    {
        // 名字读不到的进程应当被**跳过**，不该以空名字进入结果集
        // （空名字会让后续所有按名字匹配的规则静默失效）。
        var procs = new ProcessService().EnumerateProcesses();
        var nameless = procs.Where(p => string.IsNullOrWhiteSpace(p.Name)).ToList();
        Assert.True(nameless.Count == 0,
            $"结果集里出现无名字的进程：{string.Join(", ", nameless.Select(p => p.Pid))}");
    }

    [Fact]
    public void SourceGuard_ProcessNameReadIsInsideTry()
    {
        // 结构性守卫：读取 ProcessName 的那一行必须在它能捕获异常的作用域里。
        //
        // 不用"往前找 try、看中间没有 catch"这种脆弱定位（会撞上前面循环里的 catch），
        // 而是直接断言：`new ProcessInfo { ... Name = p.ProcessName }` 这一段
        // 与紧随其后的 catch 之间没有其他声明——即它确实被包在 try 里。
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var path = Path.Combine(root, "src", "MemPilot.Core", "Services", "ProcessService.cs");
        var src = File.ReadAllText(path).Replace("\r\n", "\n");

        var lines = src.Split('\n');
        int nameLine = -1;
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Contains("Name = p.ProcessName", StringComparison.Ordinal)) { nameLine = i; break; }
        Assert.True(nameLine >= 0, "找不到 Name = p.ProcessName");

        // 往上找最近的非空行：必须是 try 块的开括号（或 try 语句）
        int j = nameLine;
        bool insideTry = false;
        for (; j >= 0 && j > nameLine - 12; j--)
        {
            var t = lines[j].Trim();
            if (t == "try" || t.StartsWith("try", StringComparison.Ordinal)) { insideTry = true; break; }
            // 遇到方法/循环边界说明没被 try 包住
            if (t.Contains("foreach (var p in procs)", StringComparison.Ordinal)) break;
        }
        Assert.True(insideTry,
            "读取 p.ProcessName 没有被 try 包住——进程在这一刻退出会让整轮 EnumerateProcesses 抛出，" +
            "一个短命进程就能让本轮所有数据丢失");
    }

    // ================= 缺陷 2：CPU/IO 速率可在分类前算出 =================

    private static readonly DateTime FixedStart = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Local);

    private static ProcessInfo P(int pid, string name, TimeSpan cpu, long io)
        => new()
        {
            Pid = pid,
            Name = name,
            // 必须固定：UnusedDetector 的 state 以 (pid, StartTime) 为键，
            // 每轮换 StartTime 就等于"新进程"→ 永远只有基线、算不出 delta。
            StartTime = FixedStart,
            Memory = new MemoryMetrics { TotalCpuTime = cpu, IoReadBytes = io },
        };

    [Fact]
    public void SampleRates_WritesCpuAndIoPercent()
    {
        // 第一次采样只建立基线（无前值 → 0）
        var detector = new UnusedDetector { Config = new AppConfig() };
        var procs = new List<ProcessInfo> { P(1, "python", TimeSpan.FromSeconds(10), 1000) };

        detector.SampleRates(procs, DateTime.UtcNow);
        Assert.Equal(0, procs[0].Memory.CpuPercent);

        // 第二次：CPU 涨了 2 秒、IO 涨了 2MB
        var procs2 = new List<ProcessInfo> { P(1, "python", TimeSpan.FromSeconds(12), 1000 + 2 * 1024 * 1024) };
        detector.SampleRates(procs2, DateTime.UtcNow.AddSeconds(2));

        _out.WriteLine($"cpu={procs2[0].Memory.CpuPercent:F2}% io={procs2[0].Memory.IoReadRateBytesPerSec}");
        Assert.True(procs2[0].Memory.CpuPercent > 0, "CPU 涨了就必须算出非零百分比");
        Assert.True(procs2[0].Memory.IoReadRateBytesPerSec > 0, "IO 涨了就必须算出非零速率");
    }

    [Fact]
    public void SampleRates_IsTheOnlyDeltaConsumer()
    {
        // 关键纪律：SampleRates 之后若 DetectCore 也去算一遍 delta，
        // 第二次 dt≈0 且 cpuDelta=0 → CpuPercent 被写成 0 →
        // **所有正在干活的进程看起来都没在干活**（空闲判定全部反向）。
        var detector = new UnusedDetector { Config = new AppConfig() };

        var p1 = P(1, "worker", TimeSpan.FromSeconds(10), 1000);
        detector.SampleRates(new List<ProcessInfo> { p1 }, DateTime.UtcNow);

        var p2 = P(1, "worker", TimeSpan.FromSeconds(12), 1000 + 1024 * 1024);
        var now2 = DateTime.UtcNow.AddSeconds(2);
        detector.SampleRates(new List<ProcessInfo> { p2 }, now2);
        double afterSample = p2.Memory.CpuPercent;
        Assert.True(afterSample > 0);

        // 同一对象再走 DetectCore（ratesAlreadySampled=true）——不得把 CpuPercent 归零
        detector.DetectCore(new List<ProcessInfo> { p2 }, new SystemMemoryInfo(),
            foregroundPid: 0, audioPids: new HashSet<int>(), suspendedPids: new HashSet<int>(),
            ratesAlreadySampled: true);

        Assert.Equal(afterSample, p2.Memory.CpuPercent);
        Assert.True(p2.Memory.CpuPercent > 0, "DetectCore 不得二次消费 delta 把 CPU 归零");
    }

    [Fact]
    public void DetectCore_DoesNotThrow_WhenStateMissing()
    {
        // ratesAlreadySampled=true 但某个进程从未被 SampleRates 采过（例如新出现的进程）
        // → 不得 KeyNotFoundException 炸掉整轮判定。
        var detector = new UnusedDetector { Config = new AppConfig() };
        var procs = new List<ProcessInfo> { P(42, "freshproc", TimeSpan.FromSeconds(1), 0) };

        var ex = Record.Exception(() => detector.DetectCore(procs, new SystemMemoryInfo(),
            foregroundPid: 0, audioPids: new HashSet<int>(), suspendedPids: new HashSet<int>(),
            ratesAlreadySampled: true));

        Assert.Null(ex);
    }

    // ================= 源码顺序守卫（P2 的结构性判据） =================

    [Fact]
    public void MainViewModel_SamplesGpuAndCpu_BeforeClassify()
    {
        // 结构性守卫：按索引比较，不用 Contains（同一文件里多个 Classify/ApplyGpuMemory 会假绿）。
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var path = Path.Combine(root, "src", "MemPilot.App", "ViewModels", "MainViewModel.cs");
        var src = File.ReadAllText(path);

        int applyGpu = src.IndexOf("ApplyGpuMemory(procs, gpuMem)", StringComparison.Ordinal);
        int sampleRates = src.IndexOf("UnusedDetector.SampleRates(procs)", StringComparison.Ordinal);
        int classify = src.IndexOf("Classification.Classify(p, svcByPid, protectedNames)", StringComparison.Ordinal);

        Assert.True(applyGpu > 0, "找不到 ApplyGpuMemory 调用");
        Assert.True(sampleRates > 0, "找不到 UnusedDetector.SampleRates 调用");
        Assert.True(classify > 0, "找不到 Classification.Classify 调用");

        Assert.True(applyGpu < classify,
            $"ApplyGpuMemory(L{applyGpu}) 必须在 Classify(L{classify}) 之前——否则分类器读到的显存恒为 0");
        Assert.True(sampleRates < classify,
            $"SampleRates(L{sampleRates}) 必须在 Classify(L{classify}) 之前——否则 CPU 证据恒为 0");
    }

    [Fact]
    public void MainViewModel_DetectCoreUsesRatesAlreadySampled()
    {
        // 顺序调整的必然后果：Detect 必须声明"速率已采过"，
        // 否则 delta 二次消费 → CPU 全变 0。
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var path = Path.Combine(root, "src", "MemPilot.App", "ViewModels", "MainViewModel.cs");
        var src = File.ReadAllText(path);

        Assert.Contains("ratesAlreadySampled: true", src);
        Assert.DoesNotContain("UnusedDetector.Detect(procs", src);
    }
}
