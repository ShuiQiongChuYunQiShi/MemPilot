using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using MemPilot.Localization;

namespace MemPilot.App.Localization;

/// <summary>
/// WPF 侧的语言字典加载器（v0.19.0；v0.35.0 扩到 6 种语言）。
/// Core 只认 <see cref="UiStrings.Resolver"/>，这里负责把 ResourceDictionary 接上，
/// 并支持运行时切换（DynamicResource 自动刷新）。
///
/// ## 加一门语言的完整步骤（v0.35.0 起只有三步）
/// 1. 复制 `Strings.en.xaml` → `Strings.<culture>.xaml`，翻译值，**键必须一字不改**
/// 2. 在 <see cref="Supported"/> 里加一行（culture + 显示名）
/// 3. 在 `MainWindow.xaml` 的语言下拉里加一个 `ComboBoxItem Tag="<culture>"`
///
/// 键集合一致性由 `DecisionCodeCoverageTests.ZhAndEn_HaveIdenticalKeySets` 与
/// `LocalizationParityTests` 守卫——漏翻一个键会红，不会静默回退。
/// </summary>
public static class WpfStrings
{
    private static ResourceDictionary? _current;

    /// <summary>
    /// 已支持的语言。**顺序即下拉顺序**（auto 单独在最前，不在此表内）。
    /// 加语言只改这里 + 资源文件 + XAML 里的 ComboBoxItem。
    /// </summary>
    public static readonly IReadOnlyList<(string Culture, string DisplayName)> Supported = new[]
    {
        ("zh-CN", "简体中文"),
        ("en",    "English"),
        ("ja",    "日本語"),
        ("ko",    "한국어"),
        ("de",    "Deutsch"),
        ("ru",    "Русский"),
    };

    /// <summary>当前生效的语言（zh-CN / en / ja / ko / de / ru）。</summary>
    public static string Culture { get; private set; } = "zh-CN";

    /// <summary>语言切换后触发：code-behind 重建动态文案（状态栏/列表）用。</summary>
    public static event Action? Changed;

    /// <summary>
    /// auto → 跟随系统 UI 语言；其余按 <see cref="Supported"/> 匹配（前缀匹配，
    /// 这样 `zh-TW` / `en-GB` / `de-AT` 都能落到对应语言）；不支持的一律回退 en。
    ///
    /// 为什么回退 en 而不是 zh-CN：这是给非中文用户的软件，看不懂的语言回退到
    /// 国际通用语比回退到中文更可能可用。
    /// </summary>
    public static string Resolve(string? language)
    {
        if (string.IsNullOrWhiteSpace(language) ||
            language.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var ui = System.Globalization.CultureInfo.CurrentUICulture;
            return MatchOrFallback(ui.Name, ui.TwoLetterISOLanguageName);
        }
        return MatchOrFallback(language, language);
    }

    private static string MatchOrFallback(params string[] candidates)
    {
        foreach (var cand in candidates)
        {
            if (string.IsNullOrWhiteSpace(cand)) continue;

            // 完整 culture 精确命中（zh-CN）
            var exact = Supported.FirstOrDefault(s =>
                s.Culture.Equals(cand, StringComparison.OrdinalIgnoreCase));
            if (exact.Culture != null) return exact.Culture;

            // 两字母前缀命中（zh → zh-CN，de-AT → de，ja-JP → ja）
            var two = cand.Length >= 2 ? cand[..2] : cand;
            var byPrefix = Supported.FirstOrDefault(s =>
                s.Culture.Equals(two, StringComparison.OrdinalIgnoreCase) ||
                s.Culture.StartsWith(two + "-", StringComparison.OrdinalIgnoreCase));
            if (byPrefix.Culture != null) return byPrefix.Culture;
        }
        return "en";
    }

    /// <summary>加载并切换语言字典。必须在 Application 存在后调用（窗口创建前最佳）。</summary>
    public static void Apply(string? language)
    {
        var app = Application.Current ?? throw new InvalidOperationException("WpfStrings.Apply requires an Application");
        var culture = Resolve(language);

        var dict = LoadDict(culture);
        ResourceDictionary? fallback = null;

        // 关键（v0.35.0）：XAML 里的 {DynamicResource Key} **只查当前字典**，
        // 不走 UiStrings.Resolver。若语言包不全，缺的键会渲染成**空白**而不是回退。
        // 真机表现：切到日语后整页卡片标题/按钮全空。
        // 解决：把英文基准作为子字典并入，DynamicResource 会沿 MergedDictionaries 继续查找。
        if (!culture.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            fallback = LoadDict("en");
            dict.MergedDictionaries.Add(fallback);
        }

        if (_current != null) app.Resources.MergedDictionaries.Remove(_current);
        app.Resources.MergedDictionaries.Add(dict);
        _current = dict;
        Culture = culture;

        UiStrings.Resolver = key =>
        {
            if (dict.Contains(key)) return dict[key] as string;
            if (fallback != null && fallback.Contains(key)) return fallback[key] as string;
            return null;
        };
        Changed?.Invoke();
    }

    private static ResourceDictionary LoadDict(string culture)
    {
        var uri = new Uri($"pack://application:,,,/MemPilot;component/Resources/Strings.{culture}.xaml", UriKind.Absolute);
        return new ResourceDictionary { Source = uri };
    }
}
