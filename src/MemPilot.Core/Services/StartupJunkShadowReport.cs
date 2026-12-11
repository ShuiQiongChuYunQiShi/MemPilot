using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>影子模式一天的表现（本地日）。</summary>
public class StartupJunkShadowDay
{
    public DateTime Date { get; set; }
    public int ShadowCount { get; set; }
    public int ExecutedCount { get; set; }
    public int BlockedCount { get; set; }
    public Dictionary<string, int> Tiers { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> BlockedReasons { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> Targets { get; set; } = new(StringComparer.Ordinal);

    public string TierSummary => Tiers.Count == 0
        ? "—" : string.Join(" · ", Tiers.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"));
}

/// <summary>
/// 开机清理影子结算（v0.56.0，仿 <see cref="SceneShadowReport"/>）。
///
/// 为什么需要：`StartupJunkPolicy` 是唯一允许自动 L4 的路径，而它的影子记录此前
/// 「只写不读」——没有汇总就没有办法回答「开一周会做什么、会误杀谁」。
/// 本报告把 DecisionLog 里 Kind=StartupJunk 的条目聚合成日表与结论。
///
/// 诚实的边界：影子记录没有"用户是否同意"的标签，只能给频率、分级分布与
/// 网关拒绝原因，不能算准确率。
/// </summary>
public class StartupJunkShadowReport
{
    public int Days { get; private set; }
    public List<StartupJunkShadowDay> Daily { get; } = new();

    public int ShadowTotal { get; private set; }
    public int ExecutedTotal { get; private set; }
    public int BlockedTotal { get; private set; }
    public Dictionary<string, int> Tiers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> BlockedReasons { get; } = new(StringComparer.Ordinal);

    public string Text { get; private set; } = "";

    public static StartupJunkShadowReport Build(
        IEnumerable<DecisionEntry> decisions, DateTime nowUtc, int days = 7)
    {
        var report = new StartupJunkShadowReport { Days = Math.Max(1, days) };
        var todayLocal = nowUtc.ToLocalTime().Date;
        for (int i = report.Days - 1; i >= 0; i--)
            report.Daily.Add(new StartupJunkShadowDay { Date = todayLocal.AddDays(-i) });

        StartupJunkShadowDay? Bucket(DateTime utc)
        {
            var d = utc.ToLocalTime().Date;
            return report.Daily.FirstOrDefault(x => x.Date == d);
        }

        foreach (var e in decisions)
        {
            if (!string.Equals(e.Kind, "StartupJunk", StringComparison.Ordinal)) continue;
            var day = Bucket(e.TimestampUtc);
            if (day == null) continue;

            if (e.Code == "startup_junk.shadow")
            {
                day.ShadowCount++;
                report.ShadowTotal++;
                var tier = LastToken(e.Decision);
                if (tier.Length > 0)
                {
                    Bump(day.Tiers, tier); Bump(report.Tiers, tier);
                }
                Bump(day.Targets, e.Target);
            }
            else if (e.Code == "startup_junk.execute")
            {
                day.ExecutedCount++;
                report.ExecutedTotal++;
            }
            else if (e.Code == "startup_junk.blocked")
            {
                day.BlockedCount++;
                report.BlockedTotal++;
                var reason = BlockedReason(e.Reason);
                if (reason.Length > 0) { Bump(day.BlockedReasons, reason); Bump(report.BlockedReasons, reason); }
            }
        }

        report.Text = Compose(report);
        return report;
    }

    /// <summary>"影子：会 Kill" / "执行 Kill" / "拦住 Kill" → 最后一个词。</summary>
    private static string LastToken(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? "" : parts[^1];
    }

    /// <summary>Reason 形如 "...；网关拒绝：RecentlyActive：今天用过" → 取原因名。</summary>
    private static string BlockedReason(string? reason)
    {
        if (string.IsNullOrEmpty(reason)) return "";
        int i = reason.IndexOf("网关拒绝：", StringComparison.Ordinal);
        if (i < 0) return "";
        var rest = reason[(i + "网关拒绝：".Length)..];
        int colon = rest.IndexOf('：');
        return (colon > 0 ? rest[..colon] : rest).Trim();
    }

    private static void Bump(Dictionary<string, int> d, string key)
        => d[key] = d.TryGetValue(key, out var n) ? n + 1 : 1;

    private static string Compose(StartupJunkShadowReport r)
    {
        var head = $"近 {r.Days} 天：开机清理影子 {r.ShadowTotal} 次，实际执行 {r.ExecutedTotal} 次，网关拒绝 {r.BlockedTotal} 次";
        var tiers = r.Tiers.Count == 0 ? "无"
            : string.Join(" · ", r.Tiers.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"));
        var top = r.BlockedReasons.Count == 0 ? "无"
            : string.Join(" · ", r.BlockedReasons.OrderByDescending(kv => kv.Value).Take(5).Select(kv => $"{kv.Key} {kv.Value}"));

        string advice;
        if (r.ShadowTotal == 0 && r.ExecutedTotal == 0)
            advice = "建议：没有影子数据。开启策略并保持影子模式跑一周，再评估是否执行。";
        else if (r.ExecutedTotal == 0)
            advice = r.Tiers.TryGetValue("Kill", out var kill) && kill > 0
                ? $"建议：影子期有 {kill} 次会 Kill，先逐条核对名单（旗舰/游戏/厂商服务），再决定是否放开。"
                : "建议：影子期没有 Kill，可先放开 Trim/Close。";
        else
            advice = $"建议：已在执行（{r.ExecutedTotal} 次）。对照网关拒绝 Top：{top}。";

        return head + "\n" + $"分级：{tiers}\n" + advice;
    }
}
