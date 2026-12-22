using System.Text;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// `mempilot audit export` 的报告生成器（v0.34.0）。
///
/// ## 为什么需要它（而不只是 CSV）
/// 已有 <see cref="DecisionExport"/> 输出 CSV/JSON，适合程序读；但 B 端尽调与
/// 自证场景问的是另一类问题：
///
/// - "这个工具到底动过什么？"
/// - "它**拒绝**做了什么，为什么拒绝？"（这比"动了什么"更能证明安全）
/// - "哪个进程被反复盯上？"
///
/// 原始 JSONL 回答不了，因为要人自己 group by。本类做三件事：
/// 1. 按**拒绝原因**聚合（安全边界的实际生效证据）
/// 2. 按**进程**排行（谁最常成为候选/被处置）
/// 3. 生成**纯文本/Markdown 报告**，非技术人员能读懂
///
/// ## 纪律
/// - 纯函数：输入 entries，输出字符串。不读文件、不碰时钟，可完整单测。
/// - 不隐藏任何条目：聚合之外仍附完整时间线，避免"总结遮盖事实"。
/// - 中文标签沿用引擎既有措辞，不另造词（与 decisions.json 一致）。
/// </summary>
public static class AuditReport
{
    /// <summary>一条聚合行：某个原因出现了多少次、涉及哪些进程。</summary>
    public sealed record ReasonBucket(string Reason, int Count, IReadOnlyList<string> SampleTargets);

    /// <summary>按原因聚合。Count 降序，再按 Reason 字典序（稳定输出，便于 diff）。</summary>
    public static List<ReasonBucket> GroupByReason(IEnumerable<DecisionEntry> entries)
    {
        return entries
            .GroupBy(e => NormalizeReason(e))
            .Select(g =>
            {
                // 每个原因留最多 5 个不同目标作样例，避免报告被长列表淹没
                var targets = g.Select(e => e.Target)
                               .Where(t => !string.IsNullOrWhiteSpace(t) && t != "-")
                               .Distinct()
                               .OrderBy(t => t, StringComparer.Ordinal)
                               .Take(5)
                               .ToList();
                return new ReasonBucket(g.Key, g.Count(), targets);
            })
            .OrderByDescending(b => b.Count)
            .ThenBy(b => b.Reason, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>按目标（进程）聚合，返回「次数 + 最近一次时间」。用于回答"谁最常被盯上"。</summary>
    public static List<(string Target, int Count, DateTime LastUtc)> GroupByTarget(
        IEnumerable<DecisionEntry> entries, int top = 15)
    {
        return entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Target) && e.Target != "-")
            .GroupBy(e => e.Target)
            .Select(g => (Target: g.Key, Count: g.Count(), LastUtc: g.Max(e => e.TimestampUtc)))
            .OrderByDescending(t => t.Count)
            .ThenByDescending(t => t.LastUtc)
            .Take(top)
            .ToList();
    }

    /// <summary>
    /// 原因归一化：优先用稳定 code（v0.22.0 起），否则回退到「剥离数字后的 Reason」。
    ///
    /// 为什么要剥离数字：旧记录（Code 为空）的 Reason 里嵌着每次不同的数值，例如
    /// 「预计释放 86 MB」「预计释放 87 MB」。直接按原文分组会把同一条规则拆成十几行，
    /// 让报告失去意义。剥离数字后同一规则归为一行，具体数值仍在第 4 节原始时间线里可见，
    /// 不丢信息。
    /// </summary>
    public static string NormalizeReason(DecisionEntry e)
    {
        if (!string.IsNullOrWhiteSpace(e.Code)) return e.Code!;
        var r = (e.Reason ?? "").Trim();
        if (r.Length == 0) return "(未记录原因)";

        // 把数字（含小数、千分位）与紧邻的单位一起替换成占位符，其余字符原样保留
        var key = System.Text.RegularExpressions.Regex.Replace(r, @"\d+(?:\.\d+)?", "#");
        return key;
    }

    /// <summary>
    /// 生成 Markdown 报告。
    /// <paramref name="renderedReason"/> 允许调用方注入本地化渲染（UI 用当前语言）；
    /// 传 null 则显示 Reason 原文（给人读，**不能用归一键**——那会把数值换成 #）。
    /// </summary>
    public static string ToMarkdown(
        IEnumerable<DecisionEntry> entries,
        IEnumerable<AuditEntry>? auditEntries = null,
        Func<DecisionEntry, string>? renderedReason = null,
        DateTime? generatedAtUtc = null)
    {
        var list = entries.ToList();
        var audits = auditEntries?.ToList() ?? new List<AuditEntry>();
        // 展示用：优先注入的本地化渲染，其次 Reason 原文。
        // 归一键（NormalizeReason）只用于分组，绝不用于展示。
        var reason = renderedReason ?? (e => string.IsNullOrWhiteSpace(e.Reason) ? "(未记录原因)" : e.Reason);
        var at = (generatedAtUtc ?? DateTime.UtcNow).ToLocalTime();
        var sb = new StringBuilder();

        sb.AppendLine("# MemPilot 决策与审计报告");
        sb.AppendLine();
        sb.AppendLine($"> 生成时间：{at:yyyy-MM-dd HH:mm:ss}（本地时间）");
        sb.AppendLine($"> 决策条目：{list.Count} 条　审计条目：{audits.Count} 条");
        if (list.Count > 0)
        {
            var from = list.Min(e => e.TimestampUtc).ToLocalTime();
            var to = list.Max(e => e.TimestampUtc).ToLocalTime();
            sb.AppendLine($"> 覆盖区间：{from:yyyy-MM-dd HH:mm} — {to:yyyy-MM-dd HH:mm}");
        }
        sb.AppendLine();

        // ---- 1. 按原因聚合 ----
        sb.AppendLine("## 1. 决策原因分布");
        sb.AppendLine();
        sb.AppendLine("这张表回答「它为什么这么做/为什么不这么做」。**拒绝类原因占多数是正常且期望的**——");
        sb.AppendLine("说明安全边界在生效，而不是把所有候选都处置掉了。");
        sb.AppendLine();
        if (list.Count == 0)
        {
            sb.AppendLine("_无决策记录。_");
        }
        else
        {
            sb.AppendLine("| 次数 | 原因 | 涉及进程（最多 5 个） |");
            sb.AppendLine("|---:|---|---|");
            foreach (var b in GroupByReason(list))
            {
                // 取该分组里的第一条作为代表，用它的**原始文本**渲染。
                // 不能用 b.Reason——当 Code 为空时那是剥离数字后的归一键（含 # 占位符），
                // 给人看必须显示真实措辞；具体数值在第 4 节逐条可见。
                var sample = list.FirstOrDefault(e => NormalizeReason(e) == b.Reason);
                var label = sample != null ? reason(sample) : b.Reason;
                var targets = b.SampleTargets.Count == 0 ? "—" : string.Join("、", b.SampleTargets);
                sb.AppendLine($"| {b.Count} | {EscapeMd(label)} | {EscapeMd(targets)} |");
            }
        }
        sb.AppendLine();

        // ---- 2. 进程排行 ----
        sb.AppendLine("## 2. 最常被评估的进程");
        sb.AppendLine();
        var byTarget = GroupByTarget(list);
        if (byTarget.Count == 0)
        {
            sb.AppendLine("_无进程级记录。_");
        }
        else
        {
            sb.AppendLine("| 次数 | 进程 | 最近一次 |");
            sb.AppendLine("|---:|---|---|");
            foreach (var t in byTarget)
                sb.AppendLine($"| {t.Count} | {EscapeMd(t.Target)} | {t.LastUtc.ToLocalTime():yyyy-MM-dd HH:mm} |");
        }
        sb.AppendLine();

        // ---- 3. 处置审计 ----
        sb.AppendLine("## 3. 实际处置记录（审计日志）");
        sb.AppendLine();
        if (audits.Count == 0)
        {
            sb.AppendLine("_无处置记录。没有条目意味着这段时间内没有执行过清理/挂起/结束动作。_");
        }
        else
        {
            sb.AppendLine("| 本地时间 | 动作 | 目标 | 结果 | 内存变化 |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var a in audits.OrderBy(x => x.TimestampUtc))
            {
                var delta = a.MemoryAfterBytes - a.MemoryBeforeBytes;
                var deltaText = a.MemoryBeforeBytes == 0 && a.MemoryAfterBytes == 0
                    ? "—"
                    : $"{delta / 1024.0 / 1024.0:+0.0;-0.0;0} MB";
                sb.AppendLine($"| {a.TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | {EscapeMd(a.Action)} | "
                            + $"{EscapeMd(a.Target)} | {EscapeMd(AuditText.Render(a))} | {deltaText} |");
            }
        }
        sb.AppendLine();

        // ---- 4. 完整时间线（不隐藏任何条目）----
        sb.AppendLine("## 4. 完整决策时间线");
        sb.AppendLine();
        sb.AppendLine("按时间正序，**不做任何过滤**——上面的聚合是摘要，这里才是原始事实。");
        sb.AppendLine();
        if (list.Count == 0)
        {
            sb.AppendLine("_无记录。_");
        }
        else
        {
            sb.AppendLine("| 本地时间 | 类型 | 对象 | 决定 | 原因 |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var e in list.OrderBy(x => x.TimestampUtc))
            {
                sb.AppendLine($"| {e.TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | {EscapeMd(e.Kind)} | "
                            + $"{EscapeMd(e.Target)} | {EscapeMd(e.Decision)} | {EscapeMd(reason(e))} |");
            }
        }
        sb.AppendLine();

        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine("本报告由 `mempilot audit export` 生成，数据全部来自本机 `decisions.json` / `audit.json`，");
        sb.AppendLine("未上传任何内容到网络。原始数据可用 `--format json` 导出以便二次分析。");

        return sb.ToString();
    }

    /// <summary>Markdown 表格里的竖线与换行必须转义，否则整张表会错行。</summary>
    private static string EscapeMd(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
    }
}
