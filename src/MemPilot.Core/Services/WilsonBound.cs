namespace MemPilot.Services;

/// <summary>
/// 误报率置信上界（v0.38.0）——download-guard 的统计纪律移植。
///
/// ## 为什么需要它
/// 旧文档写"389 个进程，判红 6 个全部正确，零误报"。按二项分布，**样本量 n=6 时
/// 即使零误报，95% 置信上界仍有 ~39%**——"全部正确"是事实，但"零误报"是统计幻觉。
///
/// download-guard 的硬门槛（design v0.8 §8.3）：
/// | 目标误报率 | 观测到 0 误报所需最小正样本量 |
/// |≤5%| 60 |
/// |≤2%| 190 |
/// |**≤1%（红级门槛）**| **384 → 取 400** |
///
/// 即：**正样本 < 400 时，不允许对外宣称"红级误报率 < 1%"**。
/// 这条纪律的意义不在数学，在于它强制把"我觉得很准"换成"我有多准，误差多大"。
/// </summary>
public static class WilsonBound
{
    /// <summary>红级误报率目标的样本量门槛（DG §8.3）。</summary>
    public const int RedTierMinSamples = 400;
    /// <summary>黄级误报率目标的样本量门槛。</summary>
    public const int YellowTierMinSamples = 60;

    /// <summary>
    /// Wilson score interval 的**单侧上界**（95%，z≈1.959964）。
    ///
    /// 用于回答："n 个样本、观测到 k 次误报时，真实误报率最坏可能是多少？"
    /// k=0 时不会返回 0——这正是旧宣称的问题所在。
    /// </summary>
    /// <param name="falsePositives">观测到的误报数（k）。</param>
    /// <param name="samples">样本总数（n）。</param>
    /// <param name="z">置信系数；默认 1.959964（95% 双侧）。</param>
    public static double UpperBound(int falsePositives, int samples, double z = 1.959964)
    {
        if (samples <= 0) return 1.0;                    // 没样本 → 什么都不知道
        if (falsePositives < 0) falsePositives = 0;
        if (falsePositives > samples) falsePositives = samples;

        double n = samples;
        double p = falsePositives / n;
        double z2 = z * z;
        double denom = 1 + z2 / n;
        double center = p + z2 / (2 * n);
        double margin = z * Math.Sqrt(p * (1 - p) / n + z2 / (4 * n * n));
        double upper = (center + margin) / denom;
        return Math.Min(1.0, Math.Max(0.0, upper));
    }

    /// <summary>
    /// 把上界翻译成**可以对外说**的话。
    /// 样本量不足时明确写"不足以支撑该宣称"，而不是含蓄地省略。
    /// </summary>
    public static string Describe(int falsePositives, int samples, double targetRate)
    {
        if (samples <= 0) return "无样本，不能得出任何误报率结论";
        double ub = UpperBound(falsePositives, samples);
        var sufficient = ub <= targetRate;
        var text = $"n={samples}，误报 {falsePositives} 次 → 误报率 95% 上界 {ub:P1}";
        return sufficient
            ? text + $"（满足 ≤{targetRate:P0} 的宣称门槛）"
            : text + $"（**不足以宣称 ≤{targetRate:P0}**；需 n≥{MinimumSamplesFor(falsePositives)}）";
    }

    /// <summary>
    /// 达到目标上界所需的最小样本量（**精确反解**，不是近似公式）。
    ///
    /// 观测 0 误报时 Wilson 上界化简为 `z²/(n+z²)`，于是 `n = z²/t - z²`。
    /// 注意这与 download-guard 文档里的近似式 `3.84/(n+3.84)` 略有出入：
    /// DG 的 60 样本对应近似上界 6.0%（精确值 6.02%），其文档写"≤5% 需 60"
    /// 是近似取整。本实现给精确值，文档里两者都写明。
    /// </summary>
    public static int MinimumSamplesFor(int falsePositives, double targetRate = 0.01, double z = 1.959964)
    {
        if (targetRate <= 0) return int.MaxValue;
        if (falsePositives > 0)
            return int.MaxValue;   // 已有误报就不可能达到任意低的误报率上界，需先修规则

        // 0 误报：解 z²/(n+z²) ≤ t
        double z2 = z * z;
        double n = z2 / targetRate - z2;
        return (int)Math.Ceiling(Math.Max(0, n));
    }
}
