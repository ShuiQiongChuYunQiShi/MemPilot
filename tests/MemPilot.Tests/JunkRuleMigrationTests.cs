using System.Text.Json;
using System.Text.Json.Serialization;
using MemPilot.Helpers;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.43.0（P0）：**修了内置规则，用户机器上不生效**。
///
/// ## 缺陷现场（2026-12-07）
/// <see cref="JunkRuleSet"/> 的加载语义是「用户文件 <c>rules</c> 非空 → 整体覆盖内置规则」。
/// 这本身是对的（用户掌控权最高），但它带来一个后果：
/// **内置规则的修正永远送不到已有安装。**
///
/// 真实现场：`V-WETYPE-UPDATE` 把输入法引擎 `wetype_server` 当更新器匹配。
/// 改 `BuiltinRules` 之后，用户机器上那份旧的 `junk-rules.json:37`
/// 仍写着 `^(wetype_update|wetype_server|wetype_renderer)$` —— **改代码等于白改**。
///
/// ## 修复
/// ① 文件格式加 <c>schemaVersion</c>（缺失 = 0 = 旧版本）。
/// ② 旧版本文件在加载时迁移：按 <see cref="JunkRule.Id"/> 用内置规则 **upsert**（内置为准），
///    用户自加的规则（Id 不在内置表里）原样保留。
/// ③ 迁移前先写 `.bak` —— 用户对原文件的手工调整是唯一回退路径。
/// ④ `schemaVersion >= Current` 时**不做任何合并**：用户明确改过的规则永远优先。
///
/// ## 为什么以"内置为准"
/// 旧文件里的内置规则是**旧副本**，它带着已修正的错误。迁移的目的就是把这些
/// 过时副本换成当前正确版本。用户真正自定义的规则用自己的 Id，不会被覆盖。
///
/// 这个类此前**零测试覆盖** —— 就是因为没有测试，覆盖式加载的隐患一直没人发现。
/// </summary>
[Collection("diag-global")]
public class JunkRuleMigrationTests : IDisposable
{
    private readonly string _dir;

    public JunkRuleMigrationTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-junkrules-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        Diag.Reset();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string RulesPath => Path.Combine(_dir, JunkRuleSet.FileName);
    private string BackupPath => RulesPath + ".bak";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>写一份"旧版本"规则文件：没有 schemaVersion 字段。</summary>
    private void WriteLegacyFile(IEnumerable<object> rules)
    {
        var dto = new { comment = "旧版本文件", rules };
        File.WriteAllText(RulesPath, JsonSerializer.Serialize(dto, JsonOpts));
    }

    private static object LegacyUpdaterRule(string pattern = @"^(wetype_update|wetype_server|wetype_renderer)$")
        => new
        {
            id = "V-WETYPE-UPDATE",
            kind = "NamePattern",
            pattern,
            weight = 35,
            tier = "A",
            description = "微信输入法更新器",
            verifiedOn = "2026-11-30",
            reviewDue = "2027-02-28"
        };

    private static object CustomRule(string id = "USER-MY-RULE", string pattern = @"^mygarbageapp$")
        => new
        {
            id,
            kind = "NamePattern",
            pattern,
            weight = 40,
            tier = "B",
            description = "用户自定义",
            verifiedOn = "2026-12-01",
            reviewDue = "2099-01-01"
        };

    private JunkRule? Find(JunkRuleSet set, string id)
        => set.Rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    // ================= 核心：旧文件必须被迁移 =================

    [Fact]
    public void OldSchemaFile_IsMigrated_EngineNoLongerMatches()
    {
        // **本文件的核心断言**。
        // 旧文件里 V-WETYPE-UPDATE 匹配三个名字 → 迁移后必须只剩 wetype_update。
        WriteLegacyFile(new[] { LegacyUpdaterRule() });

        var set = JunkRuleSet.LoadOrCreate(_dir);

        var rule = Find(set, "V-WETYPE-UPDATE");
        Assert.NotNull(rule);
        Assert.Equal(@"^(wetype_update)$", rule!.Pattern);
        // 输入法引擎/渲染器不该再被这条规则命中
        Assert.DoesNotContain("wetype_server", rule.Pattern);
        Assert.DoesNotContain("wetype_renderer", rule.Pattern);
    }

    [Fact]
    public void Migration_WritesSchemaVersionToDisk()
    {
        WriteLegacyFile(new[] { LegacyUpdaterRule() });

        JunkRuleSet.LoadOrCreate(_dir);

        // 落盘后必须带 schemaVersion，否则每次启动都会重复迁移
        var text = File.ReadAllText(RulesPath);
        using var doc = JsonDocument.Parse(text);
        Assert.True(doc.RootElement.TryGetProperty("schemaVersion", out var v),
            "迁移后文件必须写 schemaVersion——否则下次启动还会再迁一次");
        Assert.Equal(JunkRuleSet.CurrentSchemaVersion, v.GetInt32());
    }

    // ================= 迁移不能丢用户的东西 =================

    [Fact]
    public void Migration_PreservesUserCustomRules()
    {
        // 用户自加的规则（Id 不在内置表）必须原样保留 —— 这是硬约束。
        WriteLegacyFile(new[] { LegacyUpdaterRule(), CustomRule() });

        var set = JunkRuleSet.LoadOrCreate(_dir);

        var custom = Find(set, "USER-MY-RULE");
        Assert.NotNull(custom);
        Assert.Equal(@"^mygarbageapp$", custom!.Pattern);
        Assert.Equal(40, custom.Weight);
        Assert.Equal(EvidenceTier.B, custom.Tier);
    }

    [Fact]
    public void Migration_KeepsAllBuiltinRules()
    {
        // 迁移不是"只修那一条"——内置规则一条都不能少
        WriteLegacyFile(new[] { LegacyUpdaterRule() });

        var set = JunkRuleSet.LoadOrCreate(_dir);

        Assert.Equal(JunkRuleSet.BuiltinRules.Count,
            set.Rules.Count(r => r.Id != "USER-MY-RULE"));
        foreach (var builtin in JunkRuleSet.BuiltinRules)
            Assert.NotNull(Find(set, builtin.Id));
    }

    // ================= 备份是唯一的回退路径 =================

    [Fact]
    public void Migration_WritesBackupBeforeOverwrite()
    {
        WriteLegacyFile(new[] { LegacyUpdaterRule() });
        var original = File.ReadAllText(RulesPath);

        JunkRuleSet.LoadOrCreate(_dir);

        Assert.True(File.Exists(BackupPath), "迁移前必须写 .bak——用户手工调整的唯一回退路径");
        // 备份内容必须是**迁移前**的原文，不是迁移后的
        Assert.Equal(original, File.ReadAllText(BackupPath));
    }

    // ================= 幂等：不能每次启动都迁 =================

    [Fact]
    public void Migration_IsIdempotent()
    {
        WriteLegacyFile(new[] { LegacyUpdaterRule() });

        var first = JunkRuleSet.LoadOrCreate(_dir);
        var afterFirst = File.ReadAllText(RulesPath);

        // 第二次加载：schemaVersion 已是 Current → 不再迁移
        var second = JunkRuleSet.LoadOrCreate(_dir);
        var afterSecond = File.ReadAllText(RulesPath);

        Assert.Equal(afterFirst, afterSecond);   // 文件没被再写一次
        Assert.Equal(first.Rules.Count, second.Rules.Count);
    }

    // ================= 用户已是最新版本 → 绝不覆盖 =================

    [Fact]
    public void CurrentSchemaFile_IsNotMerged()
    {
        // 用户文件已有 schemaVersion = Current，且他手工把 pattern 改成了别的值。
        // 迁移**不能**碰它——用户明确的意图优先于内置规则。
        var dto = new
        {
            schemaVersion = JunkRuleSet.CurrentSchemaVersion,
            comment = "用户手改过",
            rules = new[] { LegacyUpdaterRule(@"^only-this-one$") }
        };
        File.WriteAllText(RulesPath, JsonSerializer.Serialize(dto, JsonOpts));

        var set = JunkRuleSet.LoadOrCreate(_dir);

        var rule = Find(set, "V-WETYPE-UPDATE");
        Assert.NotNull(rule);
        Assert.Equal(@"^only-this-one$", rule!.Pattern);   // 用户的值被保留
        Assert.Single(set.Rules);                           // 没有补内置规则进来
        Assert.False(File.Exists(BackupPath), "不做迁移就不该产生备份");
    }

    // ================= 损坏/空文件：回落内置 + 留证据 =================

    [Fact]
    public void CorruptFile_FallsBackToBuiltin_AndRecordsDiag()
    {
        File.WriteAllText(RulesPath, "{ this is not json ");

        var set = JunkRuleSet.LoadOrCreate(_dir);

        Assert.Equal(JunkRuleSet.BuiltinRules.Count, set.Rules.Count);
        Assert.Contains(Diag.Recent(), l => l.Contains("junk-rules", StringComparison.Ordinal));
    }

    [Fact]
    public void EmptyRules_FallsBackToBuiltin()
    {
        File.WriteAllText(RulesPath, """{"rules":[]}""");

        var set = JunkRuleSet.LoadOrCreate(_dir);

        Assert.Equal(JunkRuleSet.BuiltinRules.Count, set.Rules.Count);
        Assert.Contains(Diag.Recent(), l => l.Contains("junk-rules", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingFile_CreatesDefaultWithSchemaVersion()
    {
        var set = JunkRuleSet.LoadOrCreate(_dir);

        Assert.True(File.Exists(RulesPath));
        Assert.Equal(JunkRuleSet.BuiltinRules.Count, set.Rules.Count);

        using var doc = JsonDocument.Parse(File.ReadAllText(RulesPath));
        Assert.True(doc.RootElement.TryGetProperty("schemaVersion", out var v));
        Assert.Equal(JunkRuleSet.CurrentSchemaVersion, v.GetInt32());
    }

    // ================= 纯函数层：Migrate 本身 =================

    [Fact]
    public void Migrate_BelowCurrent_ReturnsBuiltinUpsert()
    {
        var user = new List<JunkRule>
        {
            new() { Id = "V-WETYPE-UPDATE", Pattern = @"^(old|pattern)$", Weight = 99 },
        };

        var (rules, from) = JunkRuleSet.Migrate(user, 0);

        Assert.Equal(0, from);
        var rule = rules.First(r => r.Id == "V-WETYPE-UPDATE");
        Assert.Equal(@"^(wetype_update)$", rule.Pattern);   // 内置为准
        Assert.NotEqual(99, rule.Weight);
    }

    [Fact]
    public void Migrate_AtCurrent_ReturnsInputUnchanged()
    {
        var user = new List<JunkRule>
        {
            new() { Id = "V-WETYPE-UPDATE", Pattern = @"^user-owns-this$", Weight = 99 },
        };

        var (rules, from) = JunkRuleSet.Migrate(user, JunkRuleSet.CurrentSchemaVersion);

        Assert.Null(from);
        Assert.Same(user, rules);   // 同一个引用，没做任何拷贝/合并
    }

    [Fact]
    public void Migrate_AboveCurrent_ReturnsInputUnchanged()
    {
        // 未来版本的文件（用户用新版程序改过，又降级回来）——
        // 不能因为"我们看不懂"就覆盖它。
        var user = new List<JunkRule> { new() { Id = "X", Pattern = "^x$" } };

        var (rules, from) = JunkRuleSet.Migrate(user, JunkRuleSet.CurrentSchemaVersion + 1);

        Assert.Null(from);
        Assert.Same(user, rules);
    }

    // ================= 源码守卫：默认文件必须写 version =================

    [Fact]
    public void WriteDefault_EmitsSchemaVersion()
    {
        // 新装用户拿到的文件必须已经是当前版本，否则首次启动就白跑一次迁移。
        var root = Directory.GetParent(TestTmp.Dir)!.FullName;
        var src = File.ReadAllText(Path.Combine(root, "src", "MemPilot.Core", "Services", "JunkRuleSet.cs"));

        Assert.Contains("SchemaVersion = CurrentSchemaVersion", src);
    }
}
