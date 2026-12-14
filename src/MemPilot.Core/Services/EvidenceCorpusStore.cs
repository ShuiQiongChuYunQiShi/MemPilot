using System.Text.Json;
using System.Text.Json.Serialization;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 一条带标签的证据语料（v0.38.0）——用于将来标定阈值。
///
/// ## 为什么需要它
/// `docs/JUNK-CALIBRATION.md` 写明：阈值 60/25 是**先验值，未经语料标定**。
/// 要标定就得有语料，而语料不是等到要做的时候再去凑——它必须在日常运行里自然积累。
///
/// DG 的做法是维护三套语料（正样本 ≥400 / 负样本 ≥100 / 长尾 ≥200）。
/// 本项目规模小得多，但同样的结构可以留着：每条记录带**判决 + 标签 + 当时的信号快照**，
/// 样本够了就能跑拟合。
///
/// ## 标签从哪来（可信度从高到低）
/// 1. <see cref="CorpusLabel.UserRejected"/> — 用户右键"这不是垃圾"：最可靠的**误报标注**
/// 2. <see cref="CorpusLabel.UserDisposed"/> — 用户真的结束了它：倾向真垃圾，但仍可能是误操作
/// 3. <see cref="CorpusLabel.AutoRedUnconfirmed"/> — 引擎判红但没人复核：只能当候补
/// </summary>
public sealed class EvidenceCorpusEntry
{
    public string TimestampUtc { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    /// <summary>引擎给出的等级：Fail / Unknown / Pass。</summary>
    public string Grade { get; set; } = "";
    public int Score { get; set; }
    /// <summary>信号 ID 列表——标定时要按判据分组统计误报率。</summary>
    public List<string> SignalIds { get; set; } = new();
    /// <summary>信号的 (ID, 轴, 等级, 权重) 快照，便于事后复盘"当时为什么判的"。</summary>
    public List<CorpusSignal> Signals { get; set; } = new();
    public string Label { get; set; } = "";
    public string? Note { get; set; }
    /// <summary>写入时的规则 schema 版本（v0.58.0）：旧语料必须配旧规则才有意义。</summary>
    public int RulesVersion { get; set; }
    /// <summary>写入时的内置规则集指纹（v0.58.0），用于判断语料是否可跨规则版本混用。</summary>
    public string RuleSetHash { get; set; } = "";
}

public sealed record CorpusSignal(string Id, string Axis, string Tier, int Weight);

/// <summary>语料标签。</summary>
public static class CorpusLabel
{
    /// <summary>用户纠正"这不是垃圾"——最可靠的误报样本。</summary>
    public const string UserRejected = "user_rejected";
    /// <summary>用户实际处置（结束/挂起）——倾向真垃圾。</summary>
    public const string UserDisposed = "user_disposed";
    /// <summary>引擎判红但无人复核——候补，不能直接当正/负样本。</summary>
    public const string AutoRedUnconfirmed = "auto_red_unconfirmed";
    /// <summary>人工复核确认"确实是垃圾"（v0.58.0）——正样本。</summary>
    public const string ConfirmedTp = "confirmed_tp";
    /// <summary>人工发现"明明是垃圾却没判红"（v0.58.0）——漏报样本。</summary>
    public const string FalseNegative = "false_negative";
}

/// <summary>
/// 语料记录器（v0.38.0）。落盘格式：JSONL，一行一条，便于增量追加与外部脚本读取。
///
/// 设计约束：
/// - **只追加，不修改**——语料一旦写入就是历史事实，不能因为规则改了就把旧标签改写掉。
///   这正是 DG "corpusHash 绑定规则版本"的前提：旧语料配旧规则才有意义。
/// - **失败静默**——语料收集是辅助功能，绝不能因为它出错影响主流程。
/// - **有上限**——文件超过 <see cref="MaxBytes"/> 就轮转，避免无限增长。
/// </summary>
public sealed class EvidenceCorpusStore
{
    private const string FileName = "junk-corpus.jsonl";
    private const long MaxBytes = 32L * 1024 * 1024;   // 32 MB 轮转
    private readonly string _path;
    private readonly object _gate = new();

    public string Path => _path;

    /// <summary>内置规则集指纹（v0.58.0）：id|kind|pattern|weight|tier 排序后的 SHA256 前 16 位。</summary>
    public static string RulesFingerprint { get; } = ComputeRulesFingerprint();

    private static string ComputeRulesFingerprint()
    {
        try
        {
            var text = string.Join("\n", JunkRuleSet.BuiltinRules
                .OrderBy(r => r.Id, StringComparer.Ordinal)
                .Select(r => $"{r.Id}|{r.Kind}|{r.Pattern}|{r.Weight}|{r.Tier}"));
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text));
            return Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }
        catch { return ""; }
    }

    public EvidenceCorpusStore(string dataDir, bool readOnly = false)
    {
        // v0.67.0：只读入口（corpus stats）不得建目录；写入路径仍保证目录存在。
        if (readOnly)
        {
            _path = System.IO.Path.Combine(dataDir, FileName);
            return;
        }
        try
        {
            Directory.CreateDirectory(dataDir);
            _path = System.IO.Path.Combine(dataDir, FileName);
        }
        catch
        {
            _path = System.IO.Path.Combine(AppContext.BaseDirectory, FileName);
        }
    }

    /// <summary>
    /// 记录一条语料。整个过程包在 try 里：语料是辅助数据，失败不能影响识别主流程。
    /// </summary>
    public void Record(ProcessInfo p, JunkEvidenceResult result, string label, string? note = null)
    {
        try
        {
            var entry = new EvidenceCorpusEntry
            {
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                ProcessName = p.Name ?? "",
                ExecutablePath = p.ExecutablePath ?? "",
                Grade = result.Grade.ToString(),
                Score = result.Score,
                SignalIds = result.Signals.Select(s => s.Id).Distinct(StringComparer.Ordinal).ToList(),
                Signals = result.Signals
                    .Select(s => new CorpusSignal(s.Id, s.Axis, s.Tier.ToString(), s.Weight))
                    .ToList(),
                Label = label,
                Note = note,
                RulesVersion = JunkRuleSet.CurrentSchemaVersion,
                RuleSetHash = RulesFingerprint,
            };

            var json = JsonSerializer.Serialize(entry, JsonOpts);
            lock (_gate)
            {
                RotateIfNeeded();
                File.AppendAllText(_path, json + Environment.NewLine);
            }
        }
        catch { /* 辅助数据：静默失败 */ }
    }

    /// <summary>读取全部语料（诊断/标定脚本用）。坏行跳过，不让一行损坏毁掉整个文件。</summary>
    public List<EvidenceCorpusEntry> ReadAll()
    {
        var list = new List<EvidenceCorpusEntry>();
        try
        {
            // v0.58.0：轮转文件也要读。旧实现只读当前文件 → 轮转后历史样本从统计里消失，
            // 可能把"400 条"悄悄清零。
            var dir = System.IO.Path.GetDirectoryName(_path);
            if (dir != null && Directory.Exists(dir))
                foreach (var bak in Directory.GetFiles(dir, FileName + ".*.bak")
                             .OrderBy(x => x, StringComparer.Ordinal))
                    ReadFile(bak, list);
            ReadFile(_path, list);   // 当前文件最后（最新）
        }
        catch { }
        return list;
    }

    private static void ReadFile(string path, List<EvidenceCorpusEntry> list)
    {
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var e = JsonSerializer.Deserialize<EvidenceCorpusEntry>(line, JsonOpts);
                if (e != null) list.Add(e);
            }
            catch { /* 坏行跳过 */ }
        }
    }

    /// <summary>
    /// 语料统计：按标签分组。
    /// 这是"我们够不够标定"的直接答案——见 docs/JUNK-CALIBRATION.md 的样本量门槛。
    /// </summary>
    public CorpusStats Stats()
    {
        var all = ReadAll();
        return new CorpusStats(
            Total: all.Count,
            UserRejected: all.Count(e => e.Label == CorpusLabel.UserRejected),
            UserDisposed: all.Count(e => e.Label == CorpusLabel.UserDisposed),
            AutoRedUnconfirmed: all.Count(e => e.Label == CorpusLabel.AutoRedUnconfirmed),
            // v0.58.0：只有"判红却被用户否定"才是误报。旧口径把任何 UserRejected
            // （包括 Grade=Unknown 的）都算误报，分子分母不是同一总体。
            RejectedButRed: all.Count(e => e.Label == CorpusLabel.UserRejected && e.Grade == "Fail"),
            ConfirmedTp: all.Count(e => e.Label == CorpusLabel.ConfirmedTp),
            FalseNegative: all.Count(e => e.Label == CorpusLabel.FalseNegative));
    }

    private void RotateIfNeeded()
    {
        try
        {
            var fi = new FileInfo(_path);
            if (!fi.Exists || fi.Length < MaxBytes) return;
            var archived = _path + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + ".bak";
            File.Move(_path, archived, overwrite: true);
        }
        catch { }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>语料统计快照。</summary>
public sealed record CorpusStats(
    int Total, int UserRejected, int UserDisposed, int AutoRedUnconfirmed,
    // v0.58.0：-1 = 旧构造没有提供独立红级复核计数。
    int RejectedButRed = -1, int ConfirmedTp = 0, int FalseNegative = 0)
{
    /// <summary>已复核样本数（用户纠正 + 用户处置）；保留旧语义供展示，**不再作宣称分母**。</summary>
    public int Labeled => UserRejected + UserDisposed;

    /// <summary>
    /// 真正的误报样本：判红且被用户否定（v0.58.0）。
    /// 旧口径把 Grade=Unknown 的否定也算进来，分子分母不是同一总体。
    /// </summary>
    public int FalsePositiveSamples => RejectedButRed >= 0 ? RejectedButRed : 0;

    /// <summary>
    /// 已独立复核的红级样本数（v0.68.0，宣称分母）。
    ///
    /// 为什么不能再用 <see cref="Labeled"/>：它包含"判 Unknown 却被否定"的非红样本与
    /// 弱标签 UserDisposed——400 条非红否定就能让旧口径宣告"达到 ≤1% 门槛"（复盘 Q06），
    /// 而真实已复核红级样本是 0。红级样本 = 判红且被用户否定 + 判红且被用户确认。
    /// </summary>
    public int ReviewedRedSamples => RejectedButRed >= 0 ? RejectedButRed + ConfirmedTp : 0;

    /// <summary>这些样本够不够支撑 ≤1% 的宣称：红级分母 ≥400 且 Wilson 上界 ≤1%。</summary>
    public bool SupportsOnePercentClaim =>
        ReviewedRedSamples >= WilsonBound.RedTierMinSamples
        && WilsonBound.UpperBound(FalsePositiveSamples, Math.Max(ReviewedRedSamples, 1)) <= 0.01;

    public string Describe()
    {
        if (Total == 0) return "语料为空，0 个可复核样本；精度不可估计";
        return $"n={Total}（用户纠正 {UserRejected} / 用户处置 {UserDisposed} / 未复核 {AutoRedUnconfirmed}）"
               + (SupportsOnePercentClaim
                   ? $"；已复核红级 {ReviewedRedSamples} 条（误判 {FalsePositiveSamples}），满足 ≤1% 宣称门槛"
                   : $"；已复核红级 {ReviewedRedSamples} 条，不足以支撑 ≤1% 宣称（需 {WilsonBound.RedTierMinSamples}）");
    }
}
