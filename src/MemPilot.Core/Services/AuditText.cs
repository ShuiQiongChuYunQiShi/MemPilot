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
                    if (args.Length == 0) return template!;
                    try { return string.Format(CultureInfo.CurrentCulture, template!, args.Cast<object?>().ToArray()); }
                    catch { return template!; }
                }
            }
        }
        return entry.Result;
    }
}
