using MemPilot.Services;

namespace MemPilot.App.Cli;

/// <summary>
/// `mempilot corpus stats`：查看证据语料的规模与可宣称程度（v0.38.0）。
///
/// ## 为什么需要它
/// `docs/JUNK-CALIBRATION.md` 的核心纪律是：**样本不够就不许宣称误报率**。
/// 但"够不够"不能靠感觉——它得能被一条命令问出来。这个命令就是那个出口。
///
/// 输出同时说明"现在最多能宣称到什么程度"，避免下次有人又写"零误报"。
///
/// ## 只读约束
/// 与 <see cref="AuditExport"/> 相同：只读 `junk-corpus.jsonl`，不写、不启动 GUI、
/// 不碰单实例 Mutex。
///
/// ## 退出码
/// 0 = 成功；1 = 读取失败；2 = 参数错误。
/// </summary>
public static class CorpusStatsCommand
{
    public static int Run(string[] args)
    {
        // args: ["corpus", "stats"] 或 ["corpus"]
        string? dataDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--data" or "-d" && i + 1 < args.Length) dataDir = args[++i];
        }
        dataDir ??= MemPilotPaths.ResolveDataDirReadOnly();   // v0.67.0：只读入口不建目录

        try
        {
            var store = new EvidenceCorpusStore(dataDir, readOnly: true);
            var stats = store.Stats();

            Console.WriteLine("证据语料（junk-corpus.jsonl）");
            Console.WriteLine($"  路径：{store.Path}");
            Console.WriteLine($"  总量：{stats.Total}");
            Console.WriteLine($"  用户纠正（否认垃圾判定，最可靠误报样本）：{stats.UserRejected}");
            Console.WriteLine($"  用户处置（实际结束/挂起，弱标签，不进宣称分母）：{stats.UserDisposed}");
            Console.WriteLine($"  引擎判红未复核（候补，不能直接当样本）：{stats.AutoRedUnconfirmed}");
            Console.WriteLine($"  已复核红级（判红且被否定 + 判红且被确认，宣称分母）：{stats.ReviewedRedSamples}");
            Console.WriteLine($"  其中判红被否定（误判）：{stats.FalsePositiveSamples}");
            Console.WriteLine();
            Console.WriteLine("可宣称程度");
            Console.WriteLine($"  {stats.Describe()}");
            var upper = WilsonBound.UpperBound(stats.FalsePositiveSamples,
                Math.Max(stats.ReviewedRedSamples, 1));
            Console.WriteLine($"  红级误判率 Wilson 95% 上界：{upper:P2}"
                              + (stats.ReviewedRedSamples == 0 ? "（0 分母，不可估计）" : ""));
            Console.WriteLine();
            Console.WriteLine("门槛（docs/JUNK-CALIBRATION.md）");
            Console.WriteLine($"  ≤5% 误报率需 {WilsonBound.YellowTierMinSamples}+ 已复核红级样本");
            Console.WriteLine($"  ≤1% 误报率需 {WilsonBound.RedTierMinSamples}+ 已复核红级样本");
            Console.WriteLine($"  当前 RedThreshold=60 / YellowThreshold=25 仍是**先验值**，未标定");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("corpus stats 失败：" + ex.Message);
            return 1;
        }
    }
}
