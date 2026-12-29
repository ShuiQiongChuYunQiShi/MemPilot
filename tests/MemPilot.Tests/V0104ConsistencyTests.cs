using System.Text.RegularExpressions;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.104.0 一致性守卫：
/// - D22 记忆项目码头清单入库（.gitignore 不再吞掉了）；
/// - D04 L4/远程写确认矩阵；
/// - D23 设置页保存语义（即时项标注、脏状态、离开提醒）；
/// - D24 租约/节点/反馈入口与只读 GPU 租约卡；
/// - D25 英文界面无中文硬编码、Process_PathMissing 等键；
/// - D26 对比度、弹性布局、可访问名称、页面标题统一。
/// </summary>
public class V0104ConsistencyTests
{
    private static string Root => TestTmp.RepoRoot;
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(parts).ToArray()));
    private static string AppFile(string name) => Read("src", "MemPilot.App", name);

    // ---------- D22 ----------

    [Fact]
    public void D22_WharfProjectJson_IsNotIgnored_AndKeepsDefaultLease()
    {
        var ignore = Read(".gitignore");
        Assert.Contains("!wharf.project.json", ignore);
        Assert.DoesNotMatch(@"(?m)^wharf\.project\.json\s*$", ignore);
        var manifest = Read("wharf.project.json");
        Assert.Contains("\"id\": \"memorytool\"", manifest);
        Assert.Contains("\"mode\": \"default\"", manifest);
    }

    // ---------- D04 ----------

    [Fact]
    public void D04_ConfirmationMatrix_L4SecondConfirmAndConfirmBeforeWrites()
    {
        var cleanup = AppFile("MainWindow.CleanupPage.cs");
        var batch = Slice(cleanup, "private async void BatchSuggested_Click", "// 进程页右键菜单");
        Assert.Contains("Cleanup_BatchL4Confirm", batch);
        Assert.Contains("if (l4 > 0)", batch);
        Assert.True(batch.IndexOf("Cleanup_BatchL4Confirm", StringComparison.Ordinal)
            < batch.IndexOf("BatchCleanupAsync(cands)", StringComparison.Ordinal));
        Assert.True(CountOccurrences(batch, "MessageBox.Show") >= 2);

        var sweep = Slice(cleanup, "private async void SweepJunk_Click", "private async void TrimAllWs_Click");
        Assert.Contains("Cleanup_JunkL4Confirm", sweep);
        Assert.Contains("if (kills > 0)", sweep);
        Assert.True(sweep.IndexOf("Cleanup_JunkL4Confirm", StringComparison.Ordinal)
            < sweep.IndexOf("ExecuteJunkSweepAsync", StringComparison.Ordinal));

        var makeRoom = AppFile("MainWindow.MakeRoomPage.cs");
        var exec = Slice(makeRoom, "private async void ExecuteMakeRoom_Click", "private void CancelMakeRoom_Click");
        Assert.Contains("MakeRoom_L4Confirm", exec);
        Assert.Contains("KillIfCloseFails", exec);
        Assert.True(exec.IndexOf("MakeRoom_L4Confirm", StringComparison.Ordinal)
            < exec.IndexOf("ExecuteMakeRoomAsync", StringComparison.Ordinal));

        var policies = AppFile("MainWindow.PoliciesPage.cs");
        var del = Slice(policies, "private void PolicyDeleteRule_Click", "private void PolicyClearForm_Click");
        Assert.Contains("Policy_DeleteConfirm", del);
        Assert.True(del.IndexOf("Policy_DeleteConfirm", StringComparison.Ordinal)
            < del.IndexOf("DeleteSelectedPolicyRule", StringComparison.Ordinal));

        var node = AppFile("MainWindow.NodePage.cs");
        Assert.Contains("Node_FreezeConfirm", node);
        Assert.Contains("Node_UnfreezeConfirm", node);
        Assert.True(node.IndexOf("Node_FreezeConfirm", StringComparison.Ordinal)
            < node.IndexOf("FreezeNodeGroupAsync(row.Group)", StringComparison.Ordinal));
        Assert.Contains("Node_CancelJobConfirm", node);
        Assert.True(node.IndexOf("Node_CancelJobConfirm", StringComparison.Ordinal)
            < node.IndexOf("CancelNodeJobAsync(row.Id)", StringComparison.Ordinal));
    }

    // ---------- D23 ----------

    [Fact]
    public void D23_SettingsSemantics_ImmediateNote_DirtyHint_LeavePrompt()
    {
        var xaml = AppFile("MainWindow.xaml");
        Assert.Contains("x:Name=\"SettingsRoot\"", xaml);
        Assert.Contains("Settings_ImmediateNote", xaml);
        Assert.Contains("x:Name=\"SettingsDirtyHint\"", xaml);
        Assert.Contains("Settings_UnsavedHint", xaml);

        var cs = AppFile("MainWindow.SettingsPage.cs");
        foreach (var token in new[]
                 {
                     "CaptureSettingsFingerprint", "SettingsDirty", "HookSettingsWatchers", "UpdateSettingsDirtyHint"
                 })
            Assert.Contains(token, cs);
        // 即时保存项仍单独落盘，且明确列入顶部说明（文案键在字典里）
        Assert.Contains("UpdateCheck_Changed", cs);
        Assert.Contains("Language_Changed", cs);
        foreach (var f in new[] { "Strings.en.xaml", "Strings.zh-CN.xaml" })
            Assert.Contains("x:Key=\"Settings_ImmediateNote\"", Read("src", "MemPilot.App", "Resources", f));

        var tabs = AppFile("MainWindow.Tabs.cs");
        Assert.Contains("Settings_LeavePrompt", tabs);
        Assert.Contains("if (_lastSelectedTabTag == \"settings\" && tag != \"settings\" && !_handlingSettingsLeave && SettingsDirty)", tabs);
        Assert.Contains("SaveSettings_Click(this, new RoutedEventArgs())", tabs);
        Assert.Contains("_settingsTabInit = false;", tabs);
    }

    // ---------- D24 ----------

    [Fact]
    public void D24_LeasesPage_HasCliAndApiSettingsEntry()
    {
        var xaml = AppFile("MainWindow.xaml");
        Assert.Contains("Click=\"LeaseCopyCliExample_Click\"", xaml);
        Assert.Contains("Click=\"LeaseOpenApiSettings_Click\"", xaml);
        Assert.Contains("x:Name=\"LeaseApiCard\"", xaml);
        var cs = AppFile("MainWindow.LeasesPage.cs");
        Assert.Contains("mempilot lease run --gb", cs);
        Assert.Contains("LeaseApiCard?.BringIntoView()", cs);
        // 仍然没有释放/续期/处置入口
        foreach (var bad in new[] { "Cleanup.Execute", "ProcessService", "KillExecution", "Release(" })
            Assert.DoesNotContain(bad, cs);
    }

    [Fact]
    public void D24_FeedbackPage_IsNotInHiddenSet()
    {
        var tabs = AppFile("MainWindow.Tabs.cs");
        var m = Regex.Match(tabs, @"hiddenTags\s*=\s*new HashSet<string>\s*\{([^}]*)\}");
        Assert.True(m.Success, "找不到 hiddenTags 集合");
        Assert.DoesNotContain("\"feedback\"", m.Groups[1].Value);
        Assert.Contains("\"audit\"", m.Groups[1].Value);
        Assert.Contains("\"mode\"", m.Groups[1].Value);
    }

    [Fact]
    public void D24_NodePage_HasSettingsShortcut_AndReadOnlyGpuLeasesCard()
    {
        var xaml = AppFile("MainWindow.xaml");
        Assert.Contains("Click=\"NodeOpenSettings_Click\"", xaml);
        Assert.Contains("x:Name=\"NodeSettingsCard\"", xaml);
        Assert.Contains("Node_GpuLeasesTitle", xaml);
        Assert.Contains("ItemsSource=\"{Binding NodeGpuLeaseRows}\"", xaml);
        Assert.Contains("Text=\"{Binding NodeGpuLeasesSummaryText}\"", xaml);
        var cs = AppFile("MainWindow.NodePage.cs");
        Assert.Contains("NodeSettingsCard?.BringIntoView()", cs);
        var vm = Read("src", "MemPilot.App", "ViewModels", "MainViewModel.NodePage.cs");
        Assert.Contains("\"/api/node/gpu/leases\"", vm);
        Assert.Contains("NodeGpuLeasesResponse", vm);
        Assert.Contains("BuildNodeGpuLeasesUi", vm);
        foreach (var bad in new[] { "ToggleNodeKill", "NodeKill", "RunNodeCommand", "ResetNodeGpu", "KillNodeGpu" })
            Assert.DoesNotContain(bad, xaml);
    }

    [Fact]
    public void D24_PolicyFormHint_IsAtTop()
    {
        var xaml = AppFile("MainWindow.xaml");
        var formStart = xaml.IndexOf("Policies_FormTitle", StringComparison.Ordinal);
        var hint = xaml.IndexOf("Text=\"{Binding PolicyFormHint}\"", formStart, StringComparison.Ordinal);
        var firstField = xaml.IndexOf("Policies_FieldKind", formStart, StringComparison.Ordinal);
        Assert.True(hint > 0 && firstField > 0 && hint < firstField,
            "PolicyFormHint 必须在表单顶部（第一个字段之前）");
    }

    // ---------- D25 ----------

    [Fact]
    public void D25_ProcessPathMissingKey_ExistsInBothDictionaries()
    {
        foreach (var f in new[] { "Strings.en.xaml", "Strings.zh-CN.xaml" })
            Assert.Contains("x:Key=\"Process_PathMissing\"", Read("src", "MemPilot.App", "Resources", f));
    }

    [Fact]
    public void D25_UiCodeBehind_HasNoHardcodedChineseStringLiterals()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(Root, "src", "MemPilot.App"), "*.cs"))
        {
            var name = Path.GetFileName(file);
            if (!(name.StartsWith("MainWindow", StringComparison.Ordinal)
                  || name == "CompactWindow.xaml.cs" || name == "App.xaml.cs")) continue;
            var text = StripComments(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(text, "\"((?:[^\"\\\\]|\\\\.)*)\""))
            {
                var val = m.Groups[1].Value;
                if (Regex.IsMatch(val, @"[\u4e00-\u9fff]"))
                    offenders.Add($"{name}: {val}");
            }
        }
        Assert.True(offenders.Count == 0, "UI 代码里存在硬编码中文（英文界面会泄漏）：\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void D25_Xaml_NoHardcodedChineseInVisibleAttributes_EvenWithBindings()
    {
        var xaml = Regex.Replace(AppFile("MainWindow.xaml"), "<!--.*?-->", "", RegexOptions.Singleline);
        // 语言选择器（语言名用母语写法）是唯一允许的例外。
        xaml = Regex.Replace(xaml, "<ComboBox x:Name=\"SetLanguage\".*?</ComboBox>", "", RegexOptions.Singleline);
        foreach (Match m in Regex.Matches(xaml, "(?:Text|Content|Header|ToolTip|StringFormat)=\"([^\"]*[\u4e00-\u9fff][^\"]*)\""))
            Assert.Fail("XAML 属性存在硬编码中文：" + m.Value);
        var compact = AppFile("CompactWindow.xaml");
        Assert.DoesNotContain("StringFormat=可用", compact);
        Assert.Contains("{DynamicResource Mini_Available}", compact);
    }

    [Fact]
    public void D25_PartialLanguages_AreDocumented()
    {
        var readme = Read("README.md");
        var readmeZh = Read("docs", "README-zh.md");
        var i18n = Read("docs", "I18N.md");
        // 部分翻译如实声明（不把 44 键说成完整支持）
        Assert.Contains("partial", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("部分翻译", readmeZh);
        Assert.Contains("部分翻译", i18n);
    }

    // ---------- D26 ----------

    [Fact]
    public void D26_ContrastTokens_Meet4Point5OnLightSurfaces()
    {
        var app = AppFile("App.xaml");
        string ColorOf(string key)
        {
            var m = Regex.Match(app, "<SolidColorBrush x:Key=\"" + Regex.Escape(key) + "\" Color=\"(#[0-9A-Fa-f]{6})\"/>");
            Assert.True(m.Success, "缺少颜色令牌：" + key);
            return m.Groups[1].Value;
        }
        foreach (var fg in new[]
                 {
                     "AccentBlue", "AccentRed", "AccentGreen", "AccentAmber",
                     "TextPrimary", "TextSecondary", "TextMuted", "TimestampMuted"
                 })
        {
            foreach (var bg in new[] { "CardBg", "PanelBg" })
            {
                var ratio = ContrastRatio(ColorOf(fg), ColorOf(bg));
                Assert.True(ratio >= 4.5, $"{fg} on {bg} 对比度 {ratio:F2} < 4.5");
            }
        }
    }

    [Fact]
    public void D26_Layout_IsResponsive_AndAccessible()
    {
        var xaml = AppFile("MainWindow.xaml");
        Assert.Contains("MinWidth=\"1120\"", xaml);
        Assert.DoesNotContain("<ColumnDefinition Width=\"500\"/>", xaml);
        Assert.DoesNotContain("<ColumnDefinition Width=\"360\"/>", xaml);
        Assert.Contains("<Viewbox Height=\"100\" Stretch=\"Fill\"", xaml);
        Assert.Contains("<WrapPanel Margin=\"0,12,0,4\">", xaml);
        Assert.DoesNotContain("<UniformGrid Columns=\"5\"", xaml);

        // 租约列宽收紧 + 文本列 ToolTip（默认 1280 窗口不截断）
        Assert.Contains("MinWidth=\"80\"", xaml);
        Assert.Contains("<Setter Property=\"ToolTip\" Value=\"{Binding Requester}\"/>", xaml);
        Assert.Contains("<Setter Property=\"ToolTip\" Value=\"{Binding MemoryText}\"/>", xaml);

        // 图标按钮可访问名称 + ToolTip 不再错绑行数据
        Assert.True(Regex.Matches(xaml, "AutomationProperties.Name=\"\\{DynamicResource Occupancy_ToggleExpand\\}\"").Count >= 2);
        var compact = AppFile("CompactWindow.xaml");
        Assert.Contains("AutomationProperties.Name=\"{DynamicResource Mini_Collapse}\"", compact);

        // 页面主标题统一 PageTitle
        foreach (var key in new[]
                 {
                     "Projects_Title", "Programs_Title", "Policies_Title", "MakeRoom_Title",
                     "Leases_Title", "Network_Title", "Node_Title"
                 })
        {
            Assert.Contains($"Text=\"{{DynamicResource {key}}}\" Style=\"{{StaticResource PageTitle}}\"", xaml);
        }
    }

    // ---------- helpers ----------

    private static string Slice(string text, string startMarker, string endMarker)
    {
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, "找不到起始标记：" + startMarker);
        var end = text.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(end > start, "找不到结束标记：" + endMarker);
        return text[start..end];
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string StripComments(string text)
    {
        text = Regex.Replace(text, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(text, @"//[^\n]*", "");
    }

    private static double Luminance(string hex)
    {
        var h = hex.TrimStart('#');
        double Channel(int offset)
        {
            var value = int.Parse(h.Substring(offset, 2), System.Globalization.NumberStyles.HexNumber) / 255.0;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    private static double ContrastRatio(string a, string b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        if (la < lb) (la, lb) = (lb, la);
        return (la + 0.05) / (lb + 0.05);
    }
}
