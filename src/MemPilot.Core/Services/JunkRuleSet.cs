using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MemPilot.Helpers;

namespace MemPilot.Services;

/// <summary>垃圾规则种类（决定匹配字段）。</summary>
public enum JunkRuleKind
{
    /// <summary>进程名正则。</summary>
    NamePattern,
    /// <summary>签名主体包含（不区分大小写）。</summary>
    SignerVendor,
    /// <summary>安装路径片段。</summary>
    PathFragment
}

/// <summary>
/// 一条垃圾规则（v0.28.0）。移植自 download-guard 的 <c>Rule</c> + <c>SoftwareEntry</c>：
/// 带 Tier 与复核日期，到期自动降级，避免"规则写完就再也不看"。
/// </summary>
public sealed class JunkRule
{
    public string Id { get; set; } = "";
    public JunkRuleKind Kind { get; set; } = JunkRuleKind.NamePattern;
    /// <summary>正则（NamePattern）或子串（SignerVendor / PathFragment）。</summary>
    public string Pattern { get; set; } = "";
    public int Weight { get; set; } = 20;
    public EvidenceTier Tier { get; set; } = EvidenceTier.C;
    public string Description { get; set; } = "";
    /// <summary>核验日期（yyyy-MM-dd）。</summary>
    public string? VerifiedOn { get; set; }
    /// <summary>复核到期日（yyyy-MM-dd）。过期即降级为 C。</summary>
    public string? ReviewDue { get; set; }

    public bool IsStale(DateTime utcNow) =>
        ReviewDue is not null && DateOnly.TryParse(ReviewDue, out var due)
        && due < DateOnly.FromDateTime(utcNow);

    /// <summary>规则是否仍在有效期内（过期规则不参与匹配，而不是用旧权重继续跑）。</summary>
    public bool IsActive(DateTime utcNow) => !IsStale(utcNow);
}

/// <summary>
/// 垃圾规则集（v0.28.0）。外置到 <c>%APPDATA%\MemPilot\junk-rules.json</c>，
/// 与 workload-rules.json 同模式：文件里的非空数组**覆盖**内置规则；
/// 空数组/缺字段/文件损坏 → 回落内置并记诊断。手滑清空不会让识别失效。
/// </summary>
public sealed class JunkRuleSet
{
    public const string FileName = "junk-rules.json";

    public IReadOnlyList<JunkRule> Rules { get; }

    private JunkRuleSet(IReadOnlyList<JunkRule> rules) { Rules = rules; }

    /// <summary>内置规则：只收本机实测确认或权威来源可验证的，宁少勿滥。</summary>
    public static IReadOnlyList<JunkRule> BuiltinRules { get; } = new List<JunkRule>
    {
        // ---- 厂商级（B：签名主体可验证） ----
        //
        // v0.40.0 **重要修正**：这条规则不再触发 vendorStructuralFail。
        //
        // 缺陷现场（2026-12-06 实测）：WPS 主程序 `wps.exe`、微信输入法主程序 `wetype`、
        // 罗技 G HUB 主程序 `lghub` 都会被判成垃圾（Score=95, Grade=Fail）。
        // 根因是两层叠加：
        //   ① 下方三条 NamePattern 规则里含家族根名（^wps$ / ^wetype$ / ^lghub$），
        //      而引擎同时用原始名与家族名匹配 → 主程序拿到"更新器/云服务"信号；
        //   ② 这条厂商级规则一旦命中就走 vendorStructuralFail **直接判红、不看分数**，
        //      于是"金山签名 + 后台无窗口"= 必然垃圾。
        //
        // 用户在用微信输入法——它被判红就是真实误伤。WPS 主程序同理。
        // 「以捆绑推广著称」说明的是**这个厂商的附属组件**可能有问题，
        // 不说明该厂商的主程序是垃圾。DG 也从不把正常厂商整体拉黑。
        //
        // 现在：降为普通加分项（见 JunkEvidenceEngine 的 signerVendorIsAdditiveOnly）。
        new()
        {
            Id = "V-KINGSOFT-PROMO", Kind = JunkRuleKind.SignerVendor, Pattern = "kingsoft office",
            Weight = 30, Tier = EvidenceTier.B, VerifiedOn = "2026-11-30", ReviewDue = "2027-02-28",
            Description = "金山办公以捆绑推广著称（WPS 系列更新器/云服务）"
        },
        new()
        {
            Id = "V-ALIBABA-PROTECT", Kind = JunkRuleKind.NamePattern,
            Pattern = @"^(alibabaprotect|alipaladin|alipaladin64)$",
            Weight = 40, Tier = EvidenceTier.A, VerifiedOn = "2026-11-30", ReviewDue = "2027-02-28",
            Description = "阿里保护进程：无窗口常驻，随安装包静默驻留"
        },
        new()
        {
            Id = "V-WPS-CLOUD", Kind = JunkRuleKind.NamePattern,
            // v0.40.0：**移除 `^wps$`**（WPS 主程序）。
            //
            // v0.31.0 当初加它是想「一条规则覆盖家族全部变体」，但 ProcessFamilyMap
            // 会把 wpscenter/wpscloudsvr/wpsupdate 归到 "wps" 家族，而引擎同时用
            // 原始名与家族名匹配——于是 `wps.exe`（用户正在写文档的主程序）也命中了
            // 「云服务/更新器」规则。实测 Score=95 / Grade=Fail。
            // 变体名已经逐个列出，不需要家族根名兜底。
            Pattern = @"^(wpscenter|wpscloudsvr|wpscloudlaunch|wpsupdate|wpsnotify|wpsdeskmatting|promecefpluginhost)$",
            Weight = 35, Tier = EvidenceTier.A, VerifiedOn = "2026-11-30", ReviewDue = "2027-02-28",
            Description = "WPS 云服务/更新器：无窗口常驻，宿主退出后仍留"
        },
        new()
        {
            Id = "V-WETYPE-UPDATE", Kind = JunkRuleKind.NamePattern,
            // v0.40.0：**移除 `^wetype$`**（微信输入法主程序）。
            // 用户实际在用微信输入法；它被判红是真实误伤（实测 Score=95/Fail）。
            // 只匹配更新器/后台服务/渲染器，不碰主程序。
            Pattern = @"^(wetype_update|wetype_server|wetype_renderer)$",
            Weight = 35, Tier = EvidenceTier.A, VerifiedOn = "2026-11-30", ReviewDue = "2027-02-28",
            Description = "微信输入法更新器：47 次出镜，宿主未运行仍驻留"
        },
        new()
        {
            Id = "V-LGHUB-UPDATER", Kind = JunkRuleKind.NamePattern,
            // v0.40.0：**移除 `^lghub$`**（G HUB 主程序）。理由同上。
            Pattern = @"^(lghub_updater|lghub_agent|lghub_system_tray)$",
            Weight = 35, Tier = EvidenceTier.A, VerifiedOn = "2026-11-30", ReviewDue = "2027-02-28",
            Description = "罗技 G HUB 更新器：宿主退出后仍常驻"
        },
        new()
        {
            Id = "V-PROMECEF", Kind = JunkRuleKind.NamePattern,
            Pattern = @"^promecefpluginhost$",
            Weight = 30, Tier = EvidenceTier.A, VerifiedOn = "2026-11-30", ReviewDue = "2027-02-28",
            Description = "WPS 内置浏览器宿主：无窗口常驻"
        },

        // ---- 命名模式级（C：仅命名推断，需行为证据佐证才可能判红） ----
        new()
        {
            Id = "N-UPDATER-SUFFIX", Kind = JunkRuleKind.NamePattern,
            Pattern = @"(updater|update|upgrade)(\.exe)?$",
            Weight = 20, Tier = EvidenceTier.C, VerifiedOn = "2026-11-30", ReviewDue = "2027-02-28",
            Description = "名字以 updater/update 结尾（后台更新组件命名模式）"
        },
        new()
        {
            // v0.31.0：降权 15 → 10，并改写描述。
            // "名字含 helper" 太宽：DefenderSessionHelper / nvcontainer 这类
            // 正经组件全部命中。它是 C 级推断，只能当加分项，不能当判红支柱
            // （判红另有一条 hasStrongIdentity 要求至少 Tier A/B）。
            Id = "N-SERVICE-HELPER", Kind = JunkRuleKind.NamePattern,
            Pattern = @"(helper|assistant|daemon)(\.exe)?$",
            Weight = 10, Tier = EvidenceTier.C, VerifiedOn = "2026-11-30", ReviewDue = "2027-02-28",
            Description = "名字以 helper/assistant 结尾（弱信号：仅命名推断，不可单独支撑判红）"
        }
    };

    /// <summary>
    /// 规则到期自检（v0.40.0）。
    ///
    /// 为什么要它：8 条内置规则全部 `ReviewDue = 2027-02-28`。到期后旧实现会**整条跳过**，
    /// 于是判红能力静默归零——不报错、不告警。（v0.40.0 已改为"过期降级为 Stale 继续参与"，
    /// 但降级意味着判红门槛实际提高了，用户仍需知道"该复核规则了"。）
    ///
    /// 返回：即将到期（<paramref name="warnDays"/> 天内）与已过期的规则 id。
    /// 纯函数，不写任何状态——调用方决定怎么呈现。
    /// </summary>
    public static (IReadOnlyList<string> ExpiringSoon, IReadOnlyList<string> Expired)
        AuditExpiry(IReadOnlyList<JunkRule> rules, DateTime nowUtc, int warnDays = 30)
    {
        var soon = new List<string>();
        var expired = new List<string>();
        if (rules == null) return (soon, expired);

        var cutoff = DateOnly.FromDateTime(nowUtc.AddDays(warnDays));
        var today = DateOnly.FromDateTime(nowUtc);

        foreach (var r in rules)
        {
            if (r?.ReviewDue == null) continue;
            if (!DateOnly.TryParse(r.ReviewDue, out var due)) continue;
            if (due < today) expired.Add(r.Id);
            else if (due <= cutoff) soon.Add(r.Id);
        }
        return (soon, expired);
    }

    /// <summary>
    /// 加载规则集。dataDir 下存在 junk-rules.json 且含非空数组时覆盖内置。
    /// **绝不抛异常**：调用方在刷新链路上。
    /// </summary>
    public static JunkRuleSet LoadOrCreate(string dataDir)
    {
        var path = Path.Combine(dataDir, FileName);
        try
        {
            if (!File.Exists(path))
            {
                WriteDefault(path);
                return new JunkRuleSet(BuiltinRules);
            }

            var json = File.ReadAllText(path);
            var dto = JsonSerializer.Deserialize<RuleFileDto>(json, JsonOptions);
            if (dto?.Rules is { Count: > 0 })
            {
                var valid = dto.Rules.Where(r => !string.IsNullOrWhiteSpace(r.Id)
                                                 && !string.IsNullOrWhiteSpace(r.Pattern)).ToList();
                if (valid.Count > 0) return new JunkRuleSet(valid);
            }
            // 空数组/缺字段：按"手滑清空"处理，回落内置（不静默失效）
            Diag.Record("junk-rules", new InvalidOperationException("规则文件为空或无效，回落内置规则"));
            return new JunkRuleSet(BuiltinRules);
        }
        catch (Exception ex)
        {
            Diag.Record("junk-rules", ex);
            return new JunkRuleSet(BuiltinRules);
        }
    }

    private static void WriteDefault(string path)
    {
        try
        {
            var dto = new RuleFileDto
            {
                Comment = "垃圾证据规则。非空数组覆盖内置规则；空数组或删除文件回落内置。Tier: A=本机实测 B=权威来源 C=推断。ReviewDue 到期后规则自动失效。",
                Rules = BuiltinRules.ToList()
            };
            File.WriteAllText(path, JsonSerializer.Serialize(dto, JsonOptions));
        }
        catch (Exception ex) { Diag.Record("junk-rules:write", ex); }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed class RuleFileDto
    {
        public string? Comment { get; set; }
        public List<JunkRule> Rules { get; set; } = new();
    }
}
