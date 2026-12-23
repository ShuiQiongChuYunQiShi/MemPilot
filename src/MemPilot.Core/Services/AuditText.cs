using System.Globalization;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 审计日志结果的双语渲染（v0.78.0，issue #9 第一切片，镜像 <see cref="DecisionText"/>）。
///
/// 背景：审计条目的 Result 一直是中文自由文本，英文用户看不懂"拒绝了什么/做了什么"。
/// 新记录带稳定 code + 参数，UI 与导出按当前语言渲染；旧记录（无 code）回退中文原文。
///
/// 约定：Args 只放**已格式化**的字符串（模板用 {0}/{1}，不做数字格式化）。
/// 迁移范围：基线、模式切换、CleanupEngine L1–L4 的稳定成功文案；变量拼接的复杂结果
/// 与异常文本保留原 Result 回退（与旧记录同一路径）。
/// </summary>
public static class AuditText
{
    /// <summary>code → 资源键（`cleanup.l1_trim` → `Audit_cleanup_l1_trim`）。</summary>
    public static string KeyOf(string code) => "Audit_" + code.Replace('.', '_').Replace('-', '_');

    /// <summary>DisposalReject → 内层资源键（`LeaseCaller` → `Guard_lease_caller`，v0.83.0）。</summary>
    public static string GuardKey(DisposalReject reason)
    {
        var name = reason.ToString();
        var sb = new System.Text.StringBuilder("Guard_");
        for (int i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c) && i > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>
    /// 本地化渲染：有 code 且模板存在 → 当前语言；否则回退原 Result。
    /// resolver 默认用 <see cref="Localization.UiStrings.Resolver"/>（App 启动时注入）；
    /// 单测可传入自己的字典来验证双语。
    /// </summary>
    public static string Render(AuditEntry entry, Func<string, string?>? resolver = null)
    {
        if (entry == null) return "";
        if (!string.IsNullOrEmpty(entry.Code))
        {
            var r = resolver ?? Localization.UiStrings.Resolver;
            if (r != null)
            {
                string? template;
                try { template = r(KeyOf(entry.Code)); }
                catch { template = null; }

                if (!string.IsNullOrEmpty(template))
                {
                    var args = entry.Args ?? Array.Empty<string>();
                    if (args.Length == 0)
                    {
                        // v0.88.0（R23-10）：模板带占位符却没有参数时不能把「{0}」原样露给用户；
                        // 有 Result 回退 Result，没有就保持模板（无占位符的静态模板）。
                        if (CountPlaceholders(template) > 0 && !string.IsNullOrEmpty(entry.Result))
                            return entry.Result;
                        return template!;
                    }
                    var rendered = args.Select(a => (object?)RenderArg(a, r)).ToArray();
                    try
                    {
                        var text = string.Format(CultureInfo.CurrentCulture, template!, rendered);
                        // v0.88.0（R23-10）：参数本身是「{0}」这类占位符时格式化后仍会残留占位符——
                        // 视为格式异常，回退 entry.Result。
                        if (CountPlaceholders(text) > 0 && !string.IsNullOrEmpty(entry.Result))
                            return entry.Result;
                        return text;
                    }
                    catch
                    {
                        // v0.88.0（R23-10）：格式异常（占位符错位/参数不足）回退 entry.Result，不露原始模板。
                        return string.IsNullOrEmpty(entry.Result) ? template! : entry.Result;
                    }
                }
            }
        }
        return entry.Result;
    }

    /// <summary>模板里的占位符最大索引 + 1（无占位符 = 0）。</summary>
    internal static int CountPlaceholders(string? template)
    {
        if (string.IsNullOrEmpty(template)) return 0;
        int max = -1;
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(template!, @"\{(\d+)\}"))
        {
            if (int.TryParse(m.Groups[1].Value, out var idx) && idx > max) max = idx;
        }
        return max + 1;
    }

    /// <summary>
    /// Args 二级解析（v0.83.0）：以 <c>#</c> 开头的元素视为资源键（去掉 # 后再查一次 resolver），
    /// 查不到则原样返回。用于组合「外层审计模板 + 内层原因模板」，而不在写盘时固化语言。
    /// </summary>
    public static string RenderArg(string arg, Func<string, string?> resolver)
    {
        if (string.IsNullOrEmpty(arg) || arg.Length < 2 || arg[0] != '#') return arg;
        try { return resolver(arg[1..]) ?? arg; }
        catch { return arg; }
    }
}
