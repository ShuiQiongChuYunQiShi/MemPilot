using System.Text.RegularExpressions;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.78.0（#9 第一切片）：审计结果双语渲染（镜像 DecisionTextTests）。
/// 覆盖：命中 code 模板 / 旧记录回退 Result / 未知 code 回退 / 参数格式化与失败回退 / 双语 resolver。
/// </summary>
public class AuditTextTests
{
    private static readonly Dictionary<string, string> Zh = new()
    {
        ["Audit_session_baseline"] = "会话基线：本次运行开始（不代表任何处置动作）",
        ["Audit_mode_switch"] = "切换来源：{0}",
        ["Audit_cleanup_l1_trim"] = "工作集已回收",
        ["Audit_cleanup_l2_suspend"] = "进程已挂起（可在“已挂起”中恢复）",
        ["Audit_cleanup_l3_close"] = "已通过窗口消息正常关闭",
        ["Audit_cleanup_l4_kill"] = "已强制结束",
    };

    private static readonly Dictionary<string, string> En = new()
    {
        ["Audit_session_baseline"] = "Session baseline: this run started (no cleanup action performed)",
        ["Audit_mode_switch"] = "Switch source: {0}",
        ["Audit_cleanup_l1_trim"] = "Working set reclaimed",
        ["Audit_cleanup_l2_suspend"] = "Process suspended (resume it on the Suspended page)",
        ["Audit_cleanup_l3_close"] = "Closed normally via window message",
        ["Audit_cleanup_l4_kill"] = "Force-killed",
    };

    private static Func<string, string?> Resolver(Dictionary<string, string> dict)
        => k => dict.TryGetValue(k, out var v) ? v : null;

    [Fact]
    public void KeyOf_NormalizesDotsAndHyphens()
    {
        Assert.Equal("Audit_cleanup_l1_trim", AuditText.KeyOf("cleanup.l1_trim"));
        Assert.Equal("Audit_mode_switch", AuditText.KeyOf("mode.switch"));
        Assert.Equal("Audit_x_y_z", AuditText.KeyOf("x-y.z"));
    }

    [Fact]
    public void Render_HitCode_UsesCurrentLanguageTemplate()
    {
        var entry = new AuditEntry { Code = "cleanup.l1_trim", Result = "工作集已回收" };

        Assert.Equal("工作集已回收", AuditText.Render(entry, Resolver(Zh)));
        Assert.Equal("Working set reclaimed", AuditText.Render(entry, Resolver(En)));
    }

    [Fact]
    public void Render_WithArgs_FormatsInCurrentLanguage()
    {
        var entry = new AuditEntry { Code = "mode.switch", Args = new[] { "UI" }, Result = "UI" };

        Assert.Equal("切换来源：UI", AuditText.Render(entry, Resolver(Zh)));
        Assert.Equal("Switch source: UI", AuditText.Render(entry, Resolver(En)));
    }

    [Fact]
    public void Render_LegacyRecordWithoutCode_FallsBackToResult()
    {
        var entry = new AuditEntry { Result = "工作集已回收（旧记录）" };

        Assert.Equal("工作集已回收（旧记录）", AuditText.Render(entry, Resolver(En)));
        Assert.Equal("工作集已回收（旧记录）", AuditText.Render(entry, Resolver(Zh)));
    }

    [Fact]
    public void Render_UnknownCodeOrNullResolverOrThrowingResolver_FallsBackToResult()
    {
        var entry = new AuditEntry { Code = "cleanup.unknown", Result = "原始结果" };

        Assert.Equal("原始结果", AuditText.Render(entry, _ => null));
        Assert.Equal("原始结果", AuditText.Render(entry, null));
        Assert.Equal("原始结果", AuditText.Render(entry, _ => throw new InvalidOperationException("boom")));
    }

    [Fact]
    public void Render_FormatFailure_ReturnsTemplateAsIs()
    {
        // v0.88.0（R23-10）：时间线变化——无参数且模板有占位符时，有 Result 回退 Result（不露 {0}）；
        // 没有 Result 可回退才保持模板。
        var entry = new AuditEntry { Code = "mode.switch", Args = Array.Empty<string>(), Result = "x" };
        Assert.Equal("x", AuditText.Render(entry, Resolver(En)));

        var empty = new AuditEntry { Code = "mode.switch", Args = Array.Empty<string>(), Result = "" };
        Assert.Equal("Switch source: {0}", AuditText.Render(empty, Resolver(En)));
    }

    [Fact]
    public void Render_FormatFailureOrMissingArgs_FallsBackToResult()
    {
        // v0.88.0（R23-10）：模板带占位符但参数不足/占位符错位 → 回退 Result，不把「{0}」露给用户。
        var missingArgs = new AuditEntry { Code = "mode.switch", Args = null, Result = "切换来源：UI" };
        Assert.Equal("切换来源：UI", AuditText.Render(missingArgs, Resolver(En)));

        var badFormat = new AuditEntry { Code = "mode.switch", Args = new[] { "{1}" }, Result = "原始结果" };
        Assert.Equal("原始结果", AuditText.Render(badFormat, Resolver(En)));

        // 无 Result 可回退时保持模板（静态模板不露占位符的情形）。
        var noResult = new AuditEntry { Code = "mode.switch", Args = null, Result = "" };
        Assert.Equal("Switch source: {0}", AuditText.Render(noResult, Resolver(En)));
    }

    [Fact]
    public void DecisionArgs_HaveNoChineseLiterals()
    {
        // v0.88.0（R23-10）：守卫扩到 DecisionEntry —— Args 必须是稳定值（数字/#Key/名称/枚举），
        // 中文自由文本只留在 Reason。块内 // i18n-exempt: <原因> 可豁免纯透传。
        var offenders = new List<string>();
        var srcDir = Path.Combine(TestTmp.RepoRoot, "src");
        foreach (var path in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            var text = File.ReadAllText(path);
            int idx = 0;
            while ((idx = text.IndexOf("new DecisionEntry", idx, StringComparison.Ordinal)) >= 0)
            {
                int open = text.IndexOf('{', idx);
                if (open < 0) break;
                int depth = 0, end = -1;
                for (int i = open; i < text.Length; i++)
                {
                    if (text[i] == '{') depth++;
                    else if (text[i] == '}')
                    {
                        depth--;
                        if (depth == 0) { end = i; break; }
                    }
                }
                if (end < 0) break;
                var body = text[(open + 1)..end];
                var am = Regex.Match(body, @"\bArgs\s*=");
                if (am.Success && !body.Contains("i18n-exempt", StringComparison.Ordinal))
                {
                    var seg = body[am.Index..];
                    var next = Regex.Match(seg, @"\n\s*[A-Z][A-Za-z]*\s*=");
                    if (next.Success) seg = seg[..next.Index];
                    var codeOnly = string.Join("\n", seg.Split('\n')
                        .Select(l => { var c = l.IndexOf("//", StringComparison.Ordinal); return c >= 0 ? l[..c] : l; }));
                    if (Regex.IsMatch(codeOnly, "[\u4e00-\u9fff]"))
                    {
                        var line = text[..idx].Count(c => c == '\n') + 1;
                        offenders.Add($"{Path.GetFileName(path)}:{line}");
                    }
                }
                idx = end + 1;
            }
        }
        Assert.True(offenders.Count == 0, "decision Args contain Chinese literals: " + string.Join(", ", offenders));
    }

    [Fact]
    public void RenderArg_ResolvesHashPrefixedKeys_AndFallsBack()
    {
        var dict = new Dictionary<string, string>
        {
            ["Guard_self"] = "MemPilot itself",
            ["Audit_guard_rejected"] = "Safety gate rejected: {0}",
        };
        var resolver = Resolver(dict);

        // 普通字符串原样
        Assert.Equal("plain", AuditText.RenderArg("plain", resolver));
        // #Key 命中 → 内层模板
        Assert.Equal("MemPilot itself", AuditText.RenderArg("#Guard_self", resolver));
        // #Key 未命中 → 原样（含 #）
        Assert.Equal("#Guard_missing", AuditText.RenderArg("#Guard_missing", resolver));
        // 单独一个 # 或空串 → 原样
        Assert.Equal("#", AuditText.RenderArg("#", resolver));
        Assert.Equal("", AuditText.RenderArg("", resolver));

        // 外层模板组合内层模板
        var entry = new AuditEntry { Code = "guard.rejected", Args = new[] { "#Guard_self" }, Result = "拒绝：MemPilot 自身" };
        Assert.Equal("Safety gate rejected: MemPilot itself", AuditText.Render(entry, resolver));
    }

    [Fact]
    public void MigratedCodes_AllExistInBothDictionaries()
    {
        var codes = new[]
        {
            "session.baseline", "mode.switch",
            "cleanup.l1_trim", "cleanup.l2_suspend", "cleanup.l3_close", "cleanup.l4_kill",
        };
        foreach (var code in codes)
        {
            Assert.True(Zh.ContainsKey(AuditText.KeyOf(code)), $"zh 缺 {AuditText.KeyOf(code)}");
            Assert.True(En.ContainsKey(AuditText.KeyOf(code)), $"en 缺 {AuditText.KeyOf(code)}");
        }
    }

    [Fact]
    public void SourceAuditCodes_AllHaveBothResourceKeys()
    {
        // 守卫：源码里 new AuditEntry { Code = "..." } 的字面量在两种语言都有 Audit_* 模板。
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var srcDir = Path.Combine(TestTmp.RepoRoot, "src");
        foreach (var path in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            var text = File.ReadAllText(path);
            int idx = 0;
            while ((idx = text.IndexOf("new AuditEntry", idx, StringComparison.Ordinal)) >= 0)
            {
                int open = text.IndexOf('{', idx);
                if (open < 0) break;
                int depth = 0, end = -1;
                for (int i = open; i < text.Length; i++)
                {
                    if (text[i] == '{') depth++;
                    else if (text[i] == '}')
                    {
                        depth--;
                        if (depth == 0) { end = i; break; }
                    }
                }
                if (end < 0) break;
                var body = text[(open + 1)..end];
                foreach (Match c in Regex.Matches(body, @"\bCode\s*=\s*([^,\r\n]+)"))
                    foreach (Match lit in Regex.Matches(c.Groups[1].Value, "\"([a-z0-9_.\\-]+)\""))
                        codes.Add(lit.Groups[1].Value);
                idx = end + 1;
            }
        }

        Assert.Contains("session.baseline", codes);
        Assert.Contains("mode.switch", codes);

        var keysOf = new Func<string, HashSet<string>>(file =>
        {
            var text = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "Resources", file));
            return Regex.Matches(text, "x:Key=\"([^\"]+)\"")
                        .Select(m => m.Groups[1].Value)
                        .ToHashSet(StringComparer.Ordinal);
        });
        var zhKeys = keysOf("Strings.zh-CN.xaml");
        var enKeys = keysOf("Strings.en.xaml");
        foreach (var code in codes)
        {
            Assert.True(zhKeys.Contains(AuditText.KeyOf(code)), $"zh 缺 {AuditText.KeyOf(code)}（code {code}）");
            Assert.True(enKeys.Contains(AuditText.KeyOf(code)), $"en 缺 {AuditText.KeyOf(code)}（code {code}）");
        }
    }

    [Fact]
    public void EveryProductionAuditEntry_HasCode_OrExemptComment()
    {
        // 守卫（v0.83.0）：src 里每个 new AuditEntry 块都必须挂 Code，
        // 或在块内注明 // i18n-exempt: <原因>（纯透传、无法模板化的文本）。
        var offenders = new List<string>();
        var scanned = 0;
        var srcDir = Path.Combine(TestTmp.RepoRoot, "src");
        foreach (var path in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            var text = File.ReadAllText(path);
            int idx = 0;
            while ((idx = text.IndexOf("new AuditEntry", idx, StringComparison.Ordinal)) >= 0)
            {
                int open = text.IndexOf('{', idx);
                if (open < 0) break;
                int depth = 0, end = -1;
                for (int i = open; i < text.Length; i++)
                {
                    if (text[i] == '{') depth++;
                    else if (text[i] == '}')
                    {
                        depth--;
                        if (depth == 0) { end = i; break; }
                    }
                }
                if (end < 0) break;
                scanned++;
                var body = text[(open + 1)..end];
                if (!body.Contains("Code =", StringComparison.Ordinal) &&
                    !body.Contains("i18n-exempt", StringComparison.Ordinal))
                {
                    var line = text[..idx].Count(c => c == '\n') + 1;
                    offenders.Add($"{Path.GetFileName(path)}:{line}");
                }
                idx = end + 1;
            }
        }
        // 防扫描失效（假绿）：生产写入点应至少十几处。
        Assert.True(scanned >= 15, "scanned only " + scanned + " audit entries");
        Assert.True(offenders.Count == 0, "audit entries without Code: " + string.Join(", ", offenders));
    }

    [Fact]
    public void GuardKey_ConvertsEnumToSnakeCase()
    {
        Assert.Equal("Guard_self", AuditText.GuardKey(DisposalReject.Self));
        Assert.Equal("Guard_lease_caller", AuditText.GuardKey(DisposalReject.LeaseCaller));
        Assert.Equal("Guard_game_active", AuditText.GuardKey(DisposalReject.GameActive));
        Assert.Equal("Guard_in_use", AuditText.GuardKey(DisposalReject.InUse));
        Assert.Equal("Guard_multi_process_app", AuditText.GuardKey(DisposalReject.MultiProcessApp));
        Assert.Equal("Guard_none", AuditText.GuardKey(DisposalReject.None));
    }

    [Fact]
    public void GuardAndResumeInnerKeys_CoverAllCodes()
    {
        var keysOf = new Func<string, HashSet<string>>(file =>
        {
            var text = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "Resources", file));
            return Regex.Matches(text, "x:Key=\"([^\"]+)\"")
                        .Select(m => m.Groups[1].Value)
                        .ToHashSet(StringComparer.Ordinal);
        });
        var zhKeys = keysOf("Strings.zh-CN.xaml");
        var enKeys = keysOf("Strings.en.xaml");

        foreach (DisposalReject reason in Enum.GetValues(typeof(DisposalReject)))
        {
            var key = AuditText.GuardKey(reason);
            Assert.True(zhKeys.Contains(key), "zh 缺 " + key);
            Assert.True(enKeys.Contains(key), "en 缺 " + key);
        }
        foreach (var code in new[] { "no_start_time", "identity_unreadable", "exited", "pid_reused", "open_failed", "resumed", "failed" })
        {
            Assert.True(zhKeys.Contains("Resume_" + code), "zh 缺 Resume_" + code);
            Assert.True(enKeys.Contains("Resume_" + code), "en 缺 Resume_" + code);
        }
    }

    [Fact]
    public void AuditArgs_HaveNoChineseLiterals()
    {
        // v0.85.0（R-09）：审计 Args 是模板参数，必须是稳定值（数字/#Key/名称）。
        // 中文自由文本只允许留在 Result 里作旧记录回退。
        var offenders = new List<string>();
        var srcDir = Path.Combine(TestTmp.RepoRoot, "src");
        foreach (var path in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            var text = File.ReadAllText(path);
            int idx = 0;
            while ((idx = text.IndexOf("new AuditEntry", idx, StringComparison.Ordinal)) >= 0)
            {
                int open = text.IndexOf('{', idx);
                if (open < 0) break;
                int depth = 0, end = -1;
                for (int i = open; i < text.Length; i++)
                {
                    if (text[i] == '{') depth++;
                    else if (text[i] == '}')
                    {
                        depth--;
                        if (depth == 0) { end = i; break; }
                    }
                }
                if (end < 0) break;
                var body = text[(open + 1)..end];
                var am = Regex.Match(body, @"\bArgs\s*=");
                if (am.Success)
                {
                    var seg = Regex.Match(body[am.Index..], @"^Args[\s\S]*?(?=\n\s*[A-Z][A-Za-z]*\s*=|\z)").Value;
                    // 注释里可以有中文；只看代码部分。
                    var codeOnly = string.Join("\n", seg.Split('\n')
                        .Select(l => { var c = l.IndexOf("//", StringComparison.Ordinal); return c >= 0 ? l[..c] : l; }));
                    if (!seg.Contains("i18n-exempt", StringComparison.Ordinal) &&
                        Regex.IsMatch(codeOnly, "[\u4e00-\u9fff]"))
                    {
                        var line = text[..idx].Count(c => c == '\n') + 1;
                        offenders.Add($"{Path.GetFileName(path)}:{line}");
                    }
                }
                idx = end + 1;
            }
        }
        Assert.True(offenders.Count == 0, "audit Args contain Chinese literals: " + string.Join(", ", offenders));
    }

    [Fact]
    public void AuditAndDecisionTemplates_HaveContiguousPlaceholders_AndMatchAcrossLanguages()
    {
        // v0.85.0（R-09）：模板占位符必须 0..n-1 连续，且中英同一键的占位符集合一致，
        // 否则 Args 与模板错位时 string.Format 会静默丢参或抛异常回退。
        static Dictionary<string, int[]> Placeholders(string file)
        {
            var text = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "Resources", file));
            var d = new Dictionary<string, int[]>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(text, "x:Key=\"((?:Audit|Guard|Resume|Decision)_[^\"]+)\">([^<]*)<"))
            {
                var idx = Regex.Matches(m.Groups[2].Value, @"\{(\d+)\}")
                    .Select(x => int.Parse(x.Groups[1].Value)).Distinct().OrderBy(x => x).ToArray();
                d[m.Groups[1].Value] = idx;
            }
            return d;
        }
        var zh = Placeholders("Strings.zh-CN.xaml");
        var en = Placeholders("Strings.en.xaml");
        foreach (var (key, idx) in zh)
        {
            for (int i = 0; i < idx.Length; i++)
                Assert.True(idx[i] == i, $"zh {key} 占位符不连续：{string.Join(",", idx)}");
            if (en.TryGetValue(key, out var e))
                Assert.Equal(idx, e);
        }
        foreach (var (key, idx) in en)
            for (int i = 0; i < idx.Length; i++)
                Assert.True(idx[i] == i, $"en {key} 占位符不连续：{string.Join(",", idx)}");
    }
}
