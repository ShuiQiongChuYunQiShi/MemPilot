using System.Text.RegularExpressions;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// XAML 静态守卫（2026-10-31 真机事故教训）：资源键存在性 + 资源类型匹配，在编译期无法发现，
/// 只能在启动时 XamlParseException 崩溃（当时 DropShadowEffect.Color 被赋了 SolidColorBrush 资源）。
/// 纯文本扫描两个 XAML 文件，任何键缺失或类型错配即红，不需要启动 WPF。
/// </summary>
public class XamlResourceTests
{
    private static string RepoRoot() => Directory.GetParent(TestTmp.Dir)!.FullName;

    private static (string app, string win) Load()
    {
        var root = RepoRoot();
        return (File.ReadAllText(Path.Combine(root, "src", "MemPilot.App", "App.xaml")),
                File.ReadAllText(Path.Combine(root, "src", "MemPilot.App", "MainWindow.xaml")));
    }

    [Fact]
    public void EveryReferencedResourceKey_IsDefined()
    {
        var (app, win) = Load();
        // v0.19.0：文案键来自合并的 Strings.*.xaml 字典，必须一并计入"已定义"集合
        var dictDir = Path.Combine(RepoRoot(), "src", "MemPilot.App", "Resources");
        var dicts = Directory.Exists(dictDir)
            ? string.Concat(Directory.GetFiles(dictDir, "Strings.*.xaml").Select(File.ReadAllText))
            : "";
        var defined = Regex.Matches(app + win + dicts, "x:Key=\"([^\"]+)\"")
                           .Select(m => m.Groups[1].Value).ToHashSet();
        var used = Regex.Matches(win + app, "\\{(?:Static|Dynamic)Resource\\s+([^}]+)\\}")
                        .Select(m => m.Groups[1].Value.Trim())
                        .Where(k => !k.StartsWith("{")) // 跳过 {x:Type ...} 这类标记扩展键
                        .ToHashSet();

        var missing = used.Where(k => !defined.Contains(k)).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, "未定义的资源键：" + string.Join(", ", missing));
    }

    [Fact]
    public void ColorTypedProperties_NeverReferenceBrushResources()
    {
        var (app, win) = Load();
        // Color="{DynamicResource K}" 只能指向 <Color x:Key="K">，不能是 SolidColorBrush（真机 bug）
        var colorRefs = Regex.Matches(win, "Color=\"\\{(?:Static|Dynamic)Resource\\s+([^}]+)\\}\"")
                            .Select(m => m.Groups[1].Value.Trim()).ToList();
        foreach (var key in colorRefs)
        {
            var colorDefined = Regex.IsMatch(app + win, "<Color x:Key=\"" + Regex.Escape(key) + "\"");
            Assert.True(colorDefined,
                $"资源 {key} 被赋给 Color 属性，但不是 <Color> 类型（SolidColorBrush 会让启动崩溃）");
        }
    }

    [Fact]
    public void VisibleText_IsNeverHardcodedChinese()
    {
        // v0.34.1 守卫：XAML 里写死的中文在英文界面下会原样露出来。
        // 真机发现于截图时——「Daily maintenance」卡片正文整句是中文，
        // 而它本该走资源键。注释里的中文是允许的（不渲染），所以先剥掉 XML 注释。
        var (_, win) = Load();
        var noComments = Regex.Replace(win, "<!--.*?-->", "", RegexOptions.Singleline);

        var offenders = new List<string>();

        // 属性形式：Text="中文" / Content="中文" 等，跳过 {Binding}/{DynamicResource}
        foreach (Match m in Regex.Matches(noComments, @"(?:Text|Content|Header|ToolTip)=""([^""]*)"""))
        {
            var val = m.Groups[1].Value;
            if (val.Contains('{')) continue;
            if (Regex.IsMatch(val, @"[\u4e00-\u9fff]"))
            {
                var line = noComments[..m.Index].Count(c => c == '\n') + 1;
                // 例外：语言选择器里的语言名必须用该语言自己的写法显示（i18n 标准做法，
                // 见 MainWindow.xaml 的 SetLanguage）。这类文本对所有界面语言都一样，
                // 不属于"英文界面露中文"的缺陷。
                if (IsLanguagePickerItem(noComments, m.Index)) continue;
                offenders.Add($"L{line}: {val.Trim()}");
            }
        }

        // 元素文本形式：>中文<
        foreach (Match m in Regex.Matches(noComments, @">\s*([^<>{]*[\u4e00-\u9fff][^<>{]*?)\s*<"))
        {
            var val = m.Groups[1].Value.Trim();
            if (val.Length == 0 || val.Contains('{')) continue;
            var line = noComments[..m.Index].Count(c => c == '\n') + 1;
            offenders.Add($"L{line}: {val}");
        }

        Assert.True(offenders.Count == 0,
            "XAML 里存在用户可见的硬编码中文（英文界面会露中文），请改用资源键：\n"
            + string.Join("\n", offenders));
    }

    /// <summary>
    /// 判断某个属性是否位于语言选择器（ComboBox x:Name="SetLanguage"）内部。
    /// 语言名要用各自母语写，这是唯一允许的中文硬编码场景。
    /// </summary>
    private static bool IsLanguagePickerItem(string xaml, int attrIndex)
    {
        const string marker = "x:Name=\"SetLanguage\"";
        var start = xaml.LastIndexOf(marker, attrIndex, StringComparison.Ordinal);
        if (start < 0) return false;
        // 到该 ComboBox 闭合标签为止都算语言选择器内部
        var close = xaml.IndexOf("</ComboBox>", start, StringComparison.Ordinal);
        return close > attrIndex;
    }
}
