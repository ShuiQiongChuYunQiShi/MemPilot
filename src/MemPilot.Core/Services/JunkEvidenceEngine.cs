using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>证据轴的结论。Unknown 表示**数据不足**，不是"清白"（DG 完备性守卫的直接移植）。</summary>
public enum AxisVerdict
{
    /// <summary>证据不足，不下结论。绝不等同于 Pass。</summary>
    Unknown,
    /// <summary>证据显示它可能只是正常后台组件。</summary>
    Pass,
    /// <summary>证据指向"无用户价值却常驻"。</summary>
    Fail
}

/// <summary>证据强度分级（对应 download-guard 的 Tier A/B/C）。</summary>
public enum EvidenceTier
{
    /// <summary>本机实测确认（behavior.json 有足够观测）。</summary>
    A,
    /// <summary>权威来源：签名厂商 + 已知更新器/助手命名模式。</summary>
    B,
    /// <summary>推断：仅命名或路径模式，未经实测。</summary>
    C,
    /// <summary>规则已过期（超过 ReviewDue），按 C 处理。</summary>
    Stale
}

/// <summary>单条证据信号。Group 用于"组内取 max、组间求和"，避免同源信号叠加刷分。</summary>
public sealed record JunkSignal(
    string Id,
    string Axis,
    EvidenceTier Tier,
    int Weight,
    string Reason);

/// <summary>单轴结论。IsComplete=false 时 Verdict 必须是 Unknown。</summary>
public sealed record JunkAxis(string Axis, AxisVerdict Verdict, bool IsComplete, string Detail);

/// <summary>证据评估结果。Grade 只用于排序/建议/（高证据时）自动处置的输入之一。</summary>
public sealed record JunkEvidenceResult(
    int Score,
    AxisVerdict Grade,
    IReadOnlyList<JunkSignal> Signals,
    IReadOnlyList<JunkAxis> Axes,
    string Basis)
{
    public bool IsActionable => Grade == AxisVerdict.Fail;
    /// <summary>最高证据等级（用于"能不能自动处置"）。无信号时返回 Stale（最低）。</summary>
    /// <remarks>
    /// v0.31.0 修正：此前用 <c>Max((int)Tier)</c>，而枚举是 A=0/B=1/C=2/Stale=3，
    /// 取 max 拿到的是**最弱**等级——与注释"最高证据等级"正好相反。
    /// 后果是：一条 A 级规则 + 一条 C 级规则同时命中时，BestTier 报 C，
    /// 自动处置的门控（要求 A/B）会错误地拒绝一个本该放行的候选。
    /// </remarks>
    public EvidenceTier BestTier => Signals.Count == 0
        ? EvidenceTier.Stale
        : Signals.Min(s => (int)s.Tier) switch
        {
            0 => EvidenceTier.A,
            1 => EvidenceTier.B,
            2 => EvidenceTier.C,
            _ => EvidenceTier.Stale
        };
    /// <summary>数据不足的轴（UI 解释用："因为缺少 X，所以只给灰"）。</summary>
    public IReadOnlyList<string> UnknownAxes => Axes.Where(a => a.Verdict == AxisVerdict.Unknown)
        .Select(a => a.Axis).ToList();
}

/// <summary>
/// 垃圾证据引擎（v0.28.0）——把 download-guard 的判定范式搬到进程域。
///
/// ## 为什么需要它
/// 旧判定是 `if (JunkNames.Contains(name)) return Bloatware;`：命中名单即垃圾，
/// 不在名单即非垃圾。本机实测暴露了两个后果：
/// 1. 行为账本里 vmmemWSL 100% 无窗口 / 95% 空闲，只因不在名单就从未被评估；
/// 2. JunkAdvice 建议 2002 次、真正执行 3 次——识别出的只有 1–2 个进程、几十 MB。
///
/// ## 从 download-guard 搬来的三条原则
/// 1. **"我们的数据里没有" ≠ "它不属于"**：任何轴数据不足 → Unknown，
///    绝不因为"没找到反证"就判清白。这是 WPS 误红事件的直接产物。
/// 2. **证据分级 + 到期复核**：每条规则带 Tier 与 ReviewDue，过期降级为 C，
///    避免"规则写完就再也不看"。
/// 3. **同源信号取 max、组间求和**：同一轴内多条信号不叠加，否则同一件事记三遍就能刷到红。
///
/// ## 边界（不可逾越）
/// 本引擎**只产出证据与分数**，不做任何处置决定。处置顺序固定为：
/// `JunkSafetyFilter.IsEligible`（硬安全规则）→ 证据分（排序/建议/自动处置输入）。
/// 受保护/系统关键/安全软件/反作弊/驱动/服务/前台/发声/白名单：证据分再高也不处置。
/// </summary>
public static class JunkEvidenceEngine
{
    /// <summary>行为轴所需的最小观测数。低于此值 → 行为轴 Unknown（不是 Pass）。</summary>
    public const int MinBehaviorObservations = 20;

    /// <summary>
    /// 红级分数阈值（组内 max、组间求和后）。
    ///
    /// **v0.38.0 诚实标注：这是先验值，未经语料标定。**
    /// download-guard 的纪律（design v0.8 §8.3）要求阈值由语料拟合：
    /// `T_red` = 使正样本误报率 ≤1% 的最小阈值，且要达到 ≤1% 的宣称必须 n≥400。
    /// 我们当前的观测样本只有个位数判红——按 Wilson 上界，n=6 全对也只支持
    /// "误报率 < 39%"，**不足以支撑"零误报"的说法**。
    /// 详见 docs/JUNK-CALIBRATION.md。阈值本身不动（没有拟合数据就改阈值是另一种拍脑袋），
    /// 但对外宣称必须带样本量与置信上界。
    /// </summary>
    public const int RedThreshold = 60;

    /// <summary>
    /// 黄级分数阈值。
    /// **同样未经语料标定**——DG 的 `T_yellow` 要求 n≥60 才能宣称 ≤5%。
    /// 见 <see cref="RedThreshold"/> 的说明。
    /// </summary>
    public const int YellowThreshold = 25;

    /// <summary>
    /// 评估一个进程。procs 用于父进程解析与同名兄弟判断；behaviors 是行为账本。
    /// 纯函数：不读文件、不调系统 API、不改变任何状态。
    /// </summary>
    public static JunkEvidenceResult Evaluate(
        ProcessInfo p,
        IReadOnlyList<ProcessInfo> procs,
        IReadOnlyDictionary<string, ProcessBehavior> behaviors,
        IReadOnlyList<JunkRule> rules,
        int foregroundPid,
        IReadOnlySet<int> audioPids,
        DateTime nowUtc,
        DateTime? dayStartUtc = null)
    {
        var axes = new List<JunkAxis>();
        var signals = new List<JunkSignal>();

        // ---------- 硬性反证短路（安全不变式的第一道门） ----------
        // 前台 / 正在发声 / 有可见窗口 → 无论身份证据多强，都不可能是垃圾。
        // 为什么必须在轴计算之前短路：测试暴露过真实缺陷——wpsupdate 命中签名厂商规则，
        // 身份轴独立判 Fail，导致"用户正在前台用它"仍被判红。
        // 硬性反证是**否决权**，不是"减分项"。
        if (p.Pid == foregroundPid)
            return Ineligible("behavior", "当前前台进程");
        if (p.AudioActive || audioPids.Contains(p.Pid))
            return Ineligible("behavior", "正在发声");
        if (p.HasVisibleWindow)
            return Ineligible("behavior", "当前有可见窗口");
        // 服务/受保护进程：证据分再高也不处置（与 JunkSafetyFilter 的第一条对齐）
        if (p.IsProtected || p.IsSystemProcess || p.IsService)
            return Ineligible("safety", "受保护/系统/服务进程");

        // ---------- 硬判绿（v0.31.0，学 download-guard 的 VerifiedWhitelist） ----------
        // 已在核验名单里的系统/驱动组件直接 Pass——不是"减分"，是"别再算了"。
        // 顺序放在硬性反证之后：即使一个 Windows 组件此刻在前台，也应该被更早的规则挡住，
        // 而不是因为"它在前台所以不是垃圾"——两者理由不同，前者更具体。
        // v0.40.0：传路径做校验——系统组件类条目必须来自 Windows 目录，
        // 防止一个叫 `svchost.exe` 的同名进程靠名字白拿 Pass。
        var verified = VerifiedProcessWhitelist.Find(p.Name, p.ExecutablePath, nowUtc);
        if (verified != null)
            return new JunkEvidenceResult(0, AxisVerdict.Pass,
                Array.Empty<JunkSignal>(),
                new[] { new JunkAxis("identity", AxisVerdict.Pass, true, $"已验证正常后台（{verified.Family}）") },
                $"不参与评估：已验证正常后台——{verified.Why}");

        // ---------- 轴 1：身份（它自称是什么） ----------
        var identity = EvaluateIdentity(p, rules ?? Array.Empty<JunkRule>(), nowUtc);
        axes.Add(identity.Axis);
        signals.AddRange(identity.Signals);

        // ---------- 轴 2：行为（它实际在干什么） ----------
        var behavior = EvaluateBehavior(p, behaviors, foregroundPid, audioPids);
        axes.Add(behavior.Axis);
        signals.AddRange(behavior.Signals);

        // ---------- 轴 3：关系（谁拉起了它、它依附谁） ----------
        // v0.31.0：传 dayStartUtc 与 behaviors —— 启动项信号需要"今天是否用过"才能成立。
        var relation = EvaluateRelation(p, procs, behaviors, dayStartUtc, nowUtc);
        axes.Add(relation.Axis);
        signals.AddRange(relation.Signals);

        // ---------- 轴 4：生命周期（驻留多久、有没有产出） ----------
        var lifecycle = EvaluateLifecycle(p, nowUtc);
        axes.Add(lifecycle.Axis);
        signals.AddRange(lifecycle.Signals);

        int score = Score(signals);
        int failAxes = axes.Count(a => a.Verdict == AxisVerdict.Fail);

        // 分级。
        //
        // 判红需要"两条独立轴 + 足够分数"，单轴再强也不判红——
        // 这是"同源信号取 max、不叠加"在轴层面的延伸：一个进程"无窗口 100%"
        // 只说明一件事，不能因为它在三条规则里都命中就变成三件事。
        //
        // 身份轴不完备时的额外守卫（测试暴露的缺陷）：
        // 若连"它自称是什么"都不知道，仅凭行为+生命周期判红等于凭"它没窗口"
        // 就下结论——这正是 download-guard 反复强调的"数据缺失 ≠ 矛盾"。
        // 此时把等级封顶为 Unknown（仍给分数供排序），并在 Basis 里说明原因。
        var identityAxis = axes.First(a => a.Axis == "identity");
        bool identityUsable = identityAxis.IsComplete;

        // v0.31.0（真实数据校准，2026-12-03）：identity 轴必须**真的产生信号**才允许判红。
        //
        // 教训：我一度只用 identityUsable（"有签名数据"）放行，结果判红 14/40，
        // 其中 tailscaled / wharf / chrome / msedgewebview2 / node 全是误报——
        // 它们无窗口、空闲、常驻，行为+生命周期两轴必然 Fail，但身份上**完全清白**。
        //
        // DG 的对应纪律是"判红需要 ≥2 个**独立证据组**"，且 Green 要求 claimPass。
        // 这里的等价物：行为轴说的"它没在干活"和生命周期说的"它驻留很久"，
        // 其实是**同一件事**（无窗口空闲进程的特征），不能算两条独立证据。
        // 必须有身份证据（它自称/签名指向"我是个推广组件"）才能把两者串起来。
        bool identityHasSignal = identity.Signals.Count > 0;

        // v0.31.0（真实数据校准第二轮）：判红必须至少有一条**强证据**（Tier A/B）。
        //
        // 教训：DefenderSessionHelper 被判红 90 分，靠的是 N-SERVICE-HELPER（名字含
        // "helper"，Tier C 推断）+ ID-SELF-DESCRIBED-UPDATER + 行为轴。它是 Windows
        // Defender 的组件——纯属误报。
        //
        // Tier C 是"仅命名推断"，它可以是**加分项**，但不能是判红的支柱。
        // 这与 DG 的纪律一致：R-a/R-b/R-c' 用的都是结构性判据（签名主体、
        // 注册表写入、主体矛盾），从不靠"文件名像不像"判死。
        // v0.40.0：**自述类与厂商级证据都不再算"强证据"**。
        //
        // 旧实现只要求 Tier ≤ B，而 ID-SELF-DESCRIBED-UPDATER（Tier B/权重 30）
        // 和 V-KINGSOFT-PROMO（SignerVendor，Tier B/权重 30）都满足。
        //
        // 后果实测：WPS 主程序拿到
        //   identity=Unknown(1 条信号) + behavior=Fail + lifecycle=Fail
        //   → 总分 75 ≥ 60、2 条轴 Fail、hasStrongIdentity=true → **判红**。
        // 也就是说"厂商签名"这一个弱语义，能把两个通用轴串成一次判红。
        //
        // 「它说自己是更新器」是声明；「它家厂商做过推广」是厂商级印象。
        // 两者都不是"这个进程本身的结构性事实"。判红需要来自该进程自己的硬证据：
        // 名字命中已核验的垃圾规则（NamePattern/PathFragment）、或路径特征。
        bool hasStrongIdentity = identity.Signals.Any(s =>
            s.Tier <= EvidenceTier.B
            && !IsSelfDescribedSignal(s.Id)
            && !IsVendorLevelSignal(s.Id, rules));

        // v0.40.0：**厂商级规则不再硬短路判红**。
        //
        // 旧实现（v0.31.0，学 DG 的 R-a）是：签名主体命中「以捆绑推广著称的厂商」
        // → 直接 Fail，不看分数。当时的理由是「厂商身份是结构性事实」。
        //
        // 但进程域和文件域不一样：DG 的黑名单主体是**恶意/盗版厂商**，
        // 而我们的名单里是**金山、阿里这样的正常厂商**——它们的主程序是用户要用的东西。
        // 缺陷现场（2026-12-06 实测）：WPS 主程序、微信输入法主程序、罗技 G HUB 主程序
        // 全部 Score=95 / Grade=Fail，只要后台无窗口就进"建议结束"卡片。
        // 用户在用微信输入法——这就是真实误伤。
        //
        // 现在：厂商级规则只作**加分项**（30 分，计入 score），不再单独判红。
        // 要判红仍然需要"分数达标 + ≥2 条独立轴 Fail + 有强身份证据"。
        // 若将来确实需要"某厂商是恶意"的硬红，应该单独立一条专门的规则类型
        // （如 MaliciousVendor），而不是复用"推广著称"这种弱语义。
        bool vendorStructuralFail = false;

        // v0.31.0：删掉冗余三元——原写法 `score > 0 ? Unknown : Unknown` 两个分支相同。
        // 非 Fail 一律 Unknown 是有意的：证据不足/不成立时**不判绿**，
        // 因为"没找到反证"不等于"它清白"（download-guard 的核心纪律）。
        AxisVerdict grade =
            vendorStructuralFail ? AxisVerdict.Fail
            : score >= RedThreshold && failAxes >= 2 && identityUsable && hasStrongIdentity ? AxisVerdict.Fail
            : AxisVerdict.Unknown;

        string basis = vendorStructuralFail
            ? $"判红：签名主体属于已知捆绑推广厂商（结构判据，不依赖分数；分数 {score}）"
            : BuildBasis(score, axes, failAxes, identityUsable);
        return new JunkEvidenceResult(score, grade, signals, axes, basis);
    }

    /// <summary>组内取 max、组间求和，封顶 100（与 DG 的 Score 同构）。</summary>
    public static int Score(IReadOnlyList<JunkSignal> signals) =>
        Math.Min(100, signals.GroupBy(s => s.Axis).Select(g => g.Max(s => s.Weight)).Sum());

    /// <summary>硬性反证：返回 Pass 而非 Unknown——这是明确的"不是垃圾"，不是"不知道"。</summary>
    private static JunkEvidenceResult Ineligible(string axis, string reason) =>
        new(0, AxisVerdict.Pass,
            Array.Empty<JunkSignal>(),
            new[] { new JunkAxis(axis, AxisVerdict.Pass, true, reason) },
            $"不参与评估：{reason}");

    private sealed record AxisEval(JunkAxis Axis, List<JunkSignal> Signals);

    // ---------------- 身份轴 ----------------
    // "声称"= 它自己说自己是什么：文件名、描述、产品名、公司、签名主体、安装路径。
    private static AxisEval EvaluateIdentity(ProcessInfo p, IReadOnlyList<JunkRule> rules, DateTime nowUtc)
    {
        var signals = new List<JunkSignal>();
        var unknown = new List<string>();

        string name = p.Name ?? "";
        string path = p.ExecutablePath ?? "";
        string desc = p.FileDescription ?? "";
        string product = p.ProductName ?? "";
        string company = p.Company ?? "";
        string subject = p.SignatureSubject ?? "";

        // 身份数据是否完备。
        //
        // v0.31.0 的关键教训（2026-12-03 真实枚举验证）：
        // 我一度把"有版本资源"也算完备，结果判红从 0 个涨到 14 个——而其中
        // wharf / tailscaled / FlClash / chrome / msedgewebview2 全是**误报**：
        // 它们无窗口、空闲、常驻，和垃圾的画像完全一样，区别只在"它到底是什么"。
        //
        // 结论：**身份完备不等于有身份数据，等于有可判定的身份证据**。
        // 版本资源（公司名/产品名）是**自述**，谁都能填，不能作为判红依据；
        // 只有签名主体是结构性事实（需要证书，成本高、可核验）。
        // 所以完备性仍严格要求签名；版本资源只用于产生**信号**（见下），不用于解除封顶。
        bool hasIdentityData = !string.IsNullOrEmpty(path)
                               && (p.IsSigned || p.SignatureVerified || !string.IsNullOrEmpty(p.SignatureSubject));

        // v0.31.0：规则匹配同时看**原始名**与**家族名**。
        // 理由：junk-rules.json 里可能写精确名（^wetype_update$），也可能写家族名（^wps$）。
        // 用家族名匹配让一条规则覆盖同一厂商的全部变体，不必每加一个组件就改规则。
        //
        // v0.40.0 **重要修正：主程序不参与家族连带匹配**。
        // 缺陷现场（2026-12-06 实测）：`wps.exe`（用户在写文档）、`wetype`（用户在用
        // 微信输入法）、`lghub`（G HUB 主程序）都被"更新器/云服务"规则命中，
        // Score=95 / Grade=Fail。规则里含 `^wps$` 之类的家族根名是原因之一。
        //
        // 即使规则作者又把根名写回去，这道闸也会挡住：
        // 主程序只允许**精确名匹配**，不允许通过家族名连带命中。
        string family = ProcessFamilyMap.FamilyOf(name);
        bool isFlagship = ProcessFamilyMap.IsFlagship(name);

        foreach (var rule in rules)
        {
            if (rule.Kind != JunkRuleKind.NamePattern) continue;
            if (!IsRuleActive(rule, nowUtc)) continue;

            bool exactHit = SafeMatch(rule.Pattern, name);
            bool familyHit = !isFlagship && family != name && SafeMatch(rule.Pattern, family);

            if (!exactHit && !familyHit) continue;
            signals.Add(new JunkSignal(rule.Id, "identity", EffectiveTier(rule, nowUtc), EffectiveWeight(rule, nowUtc), rule.Description));
        }

        // 描述/产品名里的"更新器/助手/推广"自述——它自己说的，可信度高于文件名猜测
        if (LooksLikeUpdater(desc) || LooksLikeUpdater(product))
            signals.Add(new JunkSignal("ID-SELF-DESCRIBED-UPDATER", "identity", EvidenceTier.B, 30,
                $"文件自述为更新器/助手（{FirstNonEmpty(desc, product)}）"));

        if (LooksLikePromo(desc) || LooksLikePromo(product))
            signals.Add(new JunkSignal("ID-SELF-DESCRIBED-PROMO", "identity", EvidenceTier.B, 40,
                $"文件自述为推广/推广组件（{FirstNonEmpty(desc, product)}）"));

        // 签名主体是已知的"以捆绑/推广著称"的厂商（DG 的 BlacklistSubject 同构，但这里是降权不是判红）
        foreach (var rule in rules)
        {
            if (rule.Kind != JunkRuleKind.SignerVendor) continue;
            if (!IsRuleActive(rule, nowUtc)) continue;
            if (!subject.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase)) continue;
            signals.Add(new JunkSignal(rule.Id, "identity", EffectiveTier(rule, nowUtc), EffectiveWeight(rule, nowUtc),
                $"签名主体命中厂商规则（{rule.Pattern}）：{rule.Description}"));
        }

        // 安装路径片段（v0.31.0：此前 JunkRuleKind.PathFragment 是死枚举值，
        // junk-rules.json 里写了也不生效）。用于"装在特定目录"的证据，
        // 比如 C:\ProgramData\<厂商>\ 下的常驻更新器。
        foreach (var rule in rules)
        {
            if (rule.Kind != JunkRuleKind.PathFragment) continue;
            if (!IsRuleActive(rule, nowUtc)) continue;
            if (string.IsNullOrEmpty(path)) continue;
            if (!path.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase)) continue;
            signals.Add(new JunkSignal(rule.Id, "identity", EffectiveTier(rule, nowUtc), EffectiveWeight(rule, nowUtc),
                $"安装路径命中片段（{rule.Pattern}）：{rule.Description}"));
        }

        // 路径特征：装在用户目录的 AppData\Local\Temp 或安装器的临时目录
        if (path.Contains(@"\temp\", StringComparison.OrdinalIgnoreCase))
            signals.Add(new JunkSignal("ID-TEMP-PATH", "identity", EvidenceTier.C, 15,
                "从临时目录运行（通常是安装器残留）"));

        if (!hasIdentityData) unknown.Add("identity");

        // v0.38.0（一致性矩阵发现的真实契约违背）：
        // `JunkAxis` 的契约写明「IsComplete=false 时 Verdict 必须是 Unknown」，
        // 而旧实现只按信号权重判 Fail、不看 hasIdentityData——
        // 于是"身份数据不完备"的进程也能拿到 identity=Fail。
        // 这正是 download-guard 反复强调的矛盾："轴说它有罪，但这个轴的数据是缺的"。
        // 现在：数据不完备 → 强制 Unknown（分数仍保留供排序）。
        var verdict = !hasIdentityData ? AxisVerdict.Unknown
            : signals.Count == 0 ? AxisVerdict.Unknown
            : signals.Any(s => s.Weight >= 40) ? AxisVerdict.Fail
            : AxisVerdict.Unknown;

        return new AxisEval(
            new JunkAxis("identity", verdict, hasIdentityData,
                signals.Count == 0 ? "身份证据不足"
                    : !hasIdentityData ? $"身份数据不完备（{signals.Count} 条信号仅用于排序）"
                    : $"{signals.Count} 条身份信号"),
            signals);
    }

    // ---------------- 行为轴 ----------------
    // "证据"= 它实际在干什么。核心是行为账本：无窗口占比、空闲占比、音频、瞬态弹窗。
    private static AxisEval EvaluateBehavior(
        ProcessInfo p,
        IReadOnlyDictionary<string, ProcessBehavior> behaviors,
        int foregroundPid,
        IReadOnlySet<int> audioPids)
    {
        var signals = new List<JunkSignal>();

        bool hasBehavior = behaviors.TryGetValue(p.Name, out var b)
                           && b != null
                           && b.Observations >= MinBehaviorObservations;

        if (!hasBehavior)
        {
            // 数据不足 → Unknown。这是本引擎最重要的一条：不能把"没观测过"当成"没问题"。
            return new AxisEval(
                new JunkAxis("behavior", AxisVerdict.Unknown, false,
                    b == null
                        ? "无行为账本记录"
                        : $"观测不足（{b.Observations}/{MinBehaviorObservations}）"),
                signals);
        }

        // v0.28.0 升级兼容：BusyObs 是新增字段，历史 behavior.json 里全为 0。
        // 若把它当作"从不干活"，所有老进程会立刻被判垃圾——这是最危险的一类误判。
        // 处理：没有任何 busy 观测且 idle 也不足时，行为轴按 Unknown（等新数据积累），
        // 而不是按 Fail。约 1 小时（≈60 个 tick）后即可正常判定。
        if (b!.BusyObs == 0 && b.IdleObs == 0 && b.NoWindowObs == b.Observations)
        {
            return new AxisEval(
                new JunkAxis("behavior", AxisVerdict.Unknown, false,
                    "忙闲数据尚未采集（升级后需重新观测）"),
                signals);
        }

        int obs = b!.Observations;
        double noWindow = (double)b.NoWindowObs / obs;
        double idle = (double)b.IdleObs / obs;
        double audio = (double)b.AudioObs / obs;
        double busy = (double)b.BusyObs / obs;

        // 硬性反证：此刻在前台 / 正在发声 → 行为轴直接 Pass（绝不可能判垃圾）
        if (p.Pid == foregroundPid || p.AudioActive || audioPids.Contains(p.Pid))
        {
            return new AxisEval(
                new JunkAxis("behavior", AxisVerdict.Pass, true,
                    p.Pid == foregroundPid ? "当前前台" : "正在发声"),
                signals);
        }

        // 有可见窗口 → 也不判垃圾（可能正在用），但记录
        if (p.HasVisibleWindow)
        {
            return new AxisEval(
                new JunkAxis("behavior", AxisVerdict.Pass, true, "当前有可见窗口"),
                signals);
        }

        // 干活证据反证（v0.28.0 关键修正）：无窗口但在干活 ≠ 垃圾。
        // 真实数据回放暴露的误判：python / llama-server / git / node 100% 无窗口，
        // 但它们在编译、推理、跑服务。无窗口只说明"没有界面"。
        // 判据是「无窗口 **且** 无 CPU **且** 无 IO **且** 无网络」——busy 占比够高就是正常后台。
        if (busy >= 0.2)
        {
            return new AxisEval(
                new JunkAxis("behavior", AxisVerdict.Pass, true,
                    $"无窗口但在干活（CPU/IO/网络活跃占比 {busy:P0}）"),
                signals);
        }

        if (noWindow >= 0.9)
            signals.Add(new JunkSignal("BH-NO-WINDOW", "behavior", EvidenceTier.A, 35,
                $"无窗口占比 {noWindow:P0}（{b.NoWindowObs}/{obs} 次观测）"));

        if (idle >= 0.9)
            signals.Add(new JunkSignal("BH-IDLE", "behavior", EvidenceTier.A, 30,
                $"空闲占比 {idle:P0}（{b.IdleObs}/{obs} 次观测）"));

        if (audio <= 0.01)
            signals.Add(new JunkSignal("BH-NO-AUDIO", "behavior", EvidenceTier.A, 15,
                $"从未发声（{b.AudioObs}/{obs}）"));

        if (busy <= 0.02)
            signals.Add(new JunkSignal("BH-NO-WORK", "behavior", EvidenceTier.A, 30,
                $"几乎从不干活（CPU/IO/网络活跃仅 {busy:P0}）"));

        // 瞬态窗口：营销弹窗的典型模式（有窗口但 ≤5 分钟、无音频、低 CPU）
        if (b.TransientWindowObs >= 3)
            signals.Add(new JunkSignal("BH-TRANSIENT-POPUP", "behavior", EvidenceTier.A, 30,
                $"瞬态弹窗 {b.TransientWindowObs} 次（营销弹窗模式）"));

        // 孤儿观测：宿主退出后仍在场
        if (b.OrphanObs >= 5)
            signals.Add(new JunkSignal("BH-ORPHAN", "behavior", EvidenceTier.A, 25,
                $"孤儿在场 {b.OrphanObs} 次（宿主已退出）"));

        var verdict = signals.Count == 0 ? AxisVerdict.Pass : AxisVerdict.Fail;
        return new AxisEval(
            new JunkAxis("behavior", verdict, true,
                signals.Count == 0 ? "行为证据不支持垃圾" : $"{signals.Count} 条行为信号"),
            signals);
    }

    // ---------------- 关系轴 ----------------
    // 谁拉起的它：explorer 拉起 = 用户主动；services 拉起 = 系统服务；
    // 安装器/更新器拉起 = 后台组件。
    private static AxisEval EvaluateRelation(ProcessInfo p, IReadOnlyList<ProcessInfo> procs,
        IReadOnlyDictionary<string, ProcessBehavior>? behaviors = null, DateTime? dayStartUtc = null,
        DateTime nowUtc = default)
    {
        var signals = new List<JunkSignal>();

        // v0.53.0：遗留守护进程（工作已结束但仍活着）。AutoSafe=false 的规则（如无窗口 javaw）
        // 不产生证据，只留在规则表里供将来显示——宁可漏杀。
        // weight 35 < identity 的 Fail 门槛，且单独一条不足以判红（还需要另一轴 + 强身份）。
        var daemon = OrphanDaemonPolicy.Match(p, procs, nowUtc == default ? DateTime.UtcNow : nowUtc);
        if (daemon is { AutoSafe: true })
            signals.Add(new JunkSignal("REL-ORPHAN-DAEMON", "relation", EvidenceTier.B, 35,
                $"遗留守护进程：{daemon.DisplayName}（{(daemon.OrphanOnly ? "宿主已退出" : "工具链后台")}）"));

        // 今天是否活跃过（用于启动项组合判据）。缺账本时按"可能活跃"处理——
        // 数据缺失不等于矛盾，不能让"没观测过"变成垃圾证据。
        bool todayActive = true;
        if (behaviors != null && dayStartUtc.HasValue
            && behaviors.TryGetValue(p.Name ?? "", out var pb) && pb != null)
            todayActive = pb.LastActiveUtc >= dayStartUtc.Value;

        // v0.31.0：启动项组合判据必须**先于**父进程解析。
        // 旧写法把启动项信号放在"父进程未知就 return"之后，而开机自启的进程
        // 父进程往往已退出或读不到 → 信号永远发不出来，等于没实现。
        if ((p.IsStartupItem || p.IsScheduledTask) && !p.HasVisibleWindow && !todayActive)
        {
            signals.Add(new JunkSignal("REL-STARTUP-IDLE", "relation", EvidenceTier.B, 30,
                p.IsStartupItem
                    ? "登记为开机启动项，且今天从未被使用"
                    : "由计划任务拉起，且今天从未被使用"));
        }

        if (p.ParentPid <= 0 || p.ParentPid == p.Pid)
        {
            // 父进程不可解析：关系轴数据不完备，但上面已产生的启动项信号仍然有效。
            var verdict0 = signals.Count == 0 ? AxisVerdict.Unknown : AxisVerdict.Fail;
            return new AxisEval(
                new JunkAxis("relation", verdict0, signals.Count > 0, "父进程未知"),
                signals);
        }

        var parent = procs.FirstOrDefault(x => x.Pid == p.ParentPid);
        if (parent == null)
        {
            // 父进程已退出 → 孤儿关系（但只有配合行为证据才算）
            signals.Add(new JunkSignal("REL-PARENT-GONE", "relation", EvidenceTier.B, 20,
                $"父进程 {p.ParentPid} 已退出"));
            return new AxisEval(
                new JunkAxis("relation", AxisVerdict.Fail, true, "父进程已退出"),
                signals);
        }

        string pname = parent.Name ?? "";

        // explorer 拉起 = 用户双击/开机自启的用户级程序 → 关系轴 Pass
        if (pname.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return new AxisEval(new JunkAxis("relation", AxisVerdict.Pass, true, "由 explorer 拉起"), signals);

        // services 拉起 = Windows 服务宿主 → 不判垃圾（服务需手动禁用）
        if (pname.Equals("services", StringComparison.OrdinalIgnoreCase)
            || pname.Equals("svchost", StringComparison.OrdinalIgnoreCase))
            return new AxisEval(new JunkAxis("relation", AxisVerdict.Pass, true, "由服务控制管理器拉起"), signals);

        // 父进程本身是更新器/安装器 → 子进程大概率是后台组件
        if (LooksLikeUpdater(pname))
            signals.Add(new JunkSignal("REL-PARENT-UPDATER", "relation", EvidenceTier.B, 25,
                $"父进程 {pname} 是更新器/安装器"));

        var verdict = signals.Count == 0 ? AxisVerdict.Unknown : AxisVerdict.Fail;
        return new AxisEval(
            new JunkAxis("relation", verdict, true,
                signals.Count == 0 ? $"父进程 {pname}（无垃圾关系证据）" : $"{signals.Count} 条关系信号"),
            signals);
    }

    // ---------------- 生命周期轴 ----------------
    // 驻留多久、CPU 时间占比多少、内存是否持续增长。
    private static AxisEval EvaluateLifecycle(ProcessInfo p, DateTime nowUtc)
    {
        var signals = new List<JunkSignal>();

        if (p.StartTime == DateTime.MinValue)
            return new AxisEval(new JunkAxis("lifecycle", AxisVerdict.Unknown, false, "启动时间不可读"), signals);

        var uptime = nowUtc - p.StartTime.ToUniversalTime();
        if (uptime < TimeSpan.Zero) uptime = TimeSpan.Zero;

        // CPU 时间占驻留时长：极低 = 几乎没干活
        if (uptime.TotalMinutes >= 30)
        {
            double cpuRatio = p.Memory.TotalCpuTime.TotalSeconds / uptime.TotalSeconds;
            if (cpuRatio < 0.001)
                signals.Add(new JunkSignal("LC-NO-CPU", "lifecycle", EvidenceTier.A, 25,
                    $"驻留 {uptime.TotalHours:F1}h，CPU 占比 {cpuRatio:P2}（几乎未运行）"));
            else if (cpuRatio < 0.01)
                signals.Add(new JunkSignal("LC-LOW-CPU", "lifecycle", EvidenceTier.A, 10,
                    $"驻留 {uptime.TotalHours:F1}h，CPU 占比 {cpuRatio:P1}"));
        }
        else
        {
            // 驻留太短无法评估生命周期 —— 不是"没问题"，是"还不知道"
            return new AxisEval(
                new JunkAxis("lifecycle", AxisVerdict.Unknown, false,
                    $"驻留仅 {uptime.TotalMinutes:F0} 分钟，不足以评估"),
                signals);
        }

        // 内存持续增长且无产出 → 疑似泄漏/堆积
        if (p.MemoryGrowthBytes > 512L * 1024 * 1024)
            signals.Add(new JunkSignal("LC-MEMORY-GROWTH", "lifecycle", EvidenceTier.A, 20,
                $"观察窗口内工作集增长 {p.MemoryGrowthBytes / 1048576} MB"));

        var verdict = signals.Count == 0 ? AxisVerdict.Pass : AxisVerdict.Fail;
        return new AxisEval(
            new JunkAxis("lifecycle", verdict, true,
                signals.Count == 0 ? "生命周期证据不支持垃圾" : $"{signals.Count} 条生命周期信号"),
            signals);
    }

    // ---------------- 辅助 ----------------

    /// <summary>
    /// 是否为"厂商级"信号（v0.40.0）。这类规则说明的是**厂商的声誉**，
    /// 不是"这个进程本身是垃圾"的结构性事实。只作加分项。
    /// </summary>
    private static bool IsVendorLevelSignal(string signalId, IReadOnlyList<JunkRule>? rules)
        => rules != null && rules.Any(r => r.Id == signalId && r.Kind == JunkRuleKind.SignerVendor);

    /// <summary>
    /// 是否为"文件自述"类信号（v0.40.0）。
    /// 这类证据来自进程自己的元数据（Description / ProductName），不是独立验证，
    /// 因此只作加分项，不能作为判红的支柱。
    /// </summary>
    private static bool IsSelfDescribedSignal(string signalId) =>
        signalId is "ID-SELF-DESCRIBED-UPDATER" or "ID-SELF-DESCRIBED-PROMO";

    /// <summary>
    /// 规则是否参与本轮匹配（v0.40.0 重写）。
    ///
    /// 旧实现是 `!rule.IsActive(DateTime.UtcNow)`——**过期即整条消失**。
    /// 两个问题：
    /// 1. **定时炸弹**：8 条内置规则全部 `ReviewDue = 2027-02-28`。到期后所有规则
    ///    被跳过，`hasStrongIdentity` 永远 false、`vendorStructuralFail` 永不触发——
    ///    整个判红能力**静默归零**，不报错、不告警。
    /// 2. **墙钟依赖**：用 `DateTime.UtcNow` 而不是注入的 `nowUtc`，判定不可测。
    ///
    /// 现在：过期规则**降级为 C 级继续参与**（像 DG v0.9 处理 stale 那样），
    /// 从"判红支柱"退化为"加分项"，而不是凭空消失。
    /// </summary>
    private static bool IsRuleActive(JunkRule rule, DateTime nowUtc) => rule != null;

    /// <summary>
    /// 过期规则的有效权重（v0.50.0）。tier 降为 Stale 还不够：identity 轴的 Fail 判据
    /// 只看 Weight ≥ 40（见 :380-383），一条过期的 A 级规则仍能让该轴 Fail。
    /// 真正降级 = 权重也压到 C 级加分项（≤20）。
    /// </summary>
    private static int EffectiveWeight(JunkRule rule, DateTime nowUtc) =>
        rule.IsStale(nowUtc) ? Math.Min(rule.Weight, 20) : rule.Weight;

    /// <summary>规则的有效等级（v0.40.0：用注入的 nowUtc，过期降级为 Stale/C）。</summary>
    private static EvidenceTier EffectiveTier(JunkRule rule, DateTime nowUtc) =>
        rule.IsStale(nowUtc) ? EvidenceTier.Stale : rule.Tier;

    private static EvidenceTier EffectiveTier(JunkRule rule) =>
        rule.IsStale(DateTime.UtcNow) ? EvidenceTier.Stale : rule.Tier;

    private static bool LooksLikeUpdater(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var kw in UpdaterKeywords)
            if (text.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool LooksLikePromo(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var kw in PromoKeywords)
            if (text.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>更新器/助手类关键词。命中只说明"它自述是后台组件"，不是判垃圾。</summary>
    /// <summary>
    /// 自述为"更新器/安装器"的关键词（v0.31.0 收紧）。
    ///
    /// 为什么删掉 helper / assistant / 助手 / 守护 / 维护：
    /// 这些词是**中性**的——Windows Defender 的组件就叫 DefenderSessionHelper，
    /// NVIDIA 有 nvcontainer，几乎所有正经软件都有 *Helper.exe。
    /// 实测它们导致 DefenderSessionHelper 被判红 90 分（纯误报）。
    ///
    /// 保留的只有真正的"自我更新/安装"语义：一个进程自称 updater/installer，
    /// 才是"它是被安排来更新别人的，不是给用户用的"这个意思。
    /// </summary>
    private static readonly string[] UpdaterKeywords =
    {
        "updater", "update service", "upgrade", "installer", "升级程序", "更新程序"
    };

    /// <summary>推广/营销类关键词——权重高于更新器。</summary>
    private static readonly string[] PromoKeywords =
    {
        "promotion", "promo", "advert", "ads", "marketing", "recommend", "bundle", "offer",
        "推广", "广告", "推荐", "营销", "弹窗", "福利"
    };

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    private static bool SafeMatch(string pattern, string text)
    {
        try { return System.Text.RegularExpressions.Regex.IsMatch(text, pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(200)); }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; }
        catch (ArgumentException) { return false; }   // 非法正则不影响判定
    }

    private static string BuildBasis(int score, IReadOnlyList<JunkAxis> axes, int failAxes, bool identityUsable)
    {
        var unknown = axes.Where(a => a.Verdict == AxisVerdict.Unknown && !a.IsComplete)
            .Select(a => a.Axis).ToList();
        string tail = unknown.Count > 0 ? $"；数据不足：{string.Join("/", unknown)}" : "";
        string cap = !identityUsable && score >= RedThreshold ? "；身份轴不完备，等级封顶为不确定" : "";
        return $"证据分 {score}，{failAxes} 条轴指向垃圾{tail}{cap}";
    }
}
