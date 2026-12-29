using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MemPilot.Services;

namespace MemPilot.App;

/// <summary>
/// 「策略」页（v0.91.0）：三分区（策略规则 / 生效与命中 / 处置前预览）、规则表单保存/删除/载入/预填、
/// 筛选芯片与预览刷新。预览只读，不提供任何执行入口（执行仍走对应页面/同一安全网关）。
/// </summary>
public partial class MainWindow : Window
{
    private bool _policiesTabInit;

    private void InitPoliciesTab()
    {
        if (_policiesTabInit || PolicyTargetKindCombo == null) return;
        _policiesTabInit = true;
        SelectPolicyComboByTag(PolicyTargetKindCombo, "path");
        SelectPolicyComboByTag(PolicyModeCombo, "whitelist");
        SelectPolicyComboByTag(PolicyPressureActionCombo, "inherit");
    }

    private static void SelectPolicyComboByTag(ComboBox? combo, string tag)
    {
        if (combo == null) return;
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static string PolicyComboTag(ComboBox? combo)
        => (combo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";

    private void PolicySection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb) return;
        if (PolicyRulesToggle == null || PolicyHitsToggle == null || PolicyPreviewToggle == null ||
            PolicyRulesPanel == null || PolicyHitsPanel == null || PolicyPreviewPanel == null) return;
        bool rules = ReferenceEquals(tb, PolicyRulesToggle);
        bool hits = ReferenceEquals(tb, PolicyHitsToggle);
        PolicyRulesToggle.IsChecked = rules;
        PolicyHitsToggle.IsChecked = hits;
        PolicyPreviewToggle.IsChecked = !rules && !hits;
        PolicyRulesPanel.Visibility = rules ? Visibility.Visible : Visibility.Collapsed;
        PolicyHitsPanel.Visibility = hits ? Visibility.Visible : Visibility.Collapsed;
        PolicyPreviewPanel.Visibility = rules || hits ? Visibility.Collapsed : Visibility.Visible;
        if (!rules && !hits && _vm != null) _vm.RefreshPolicyPreview();
    }

    private void PolicyFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb || PolicyFilterPanel == null) return;
        foreach (var b in PolicyFilterPanel.Children.OfType<ToggleButton>()) b.IsChecked = ReferenceEquals(b, tb);
        _vm.PolicyFilter = tb.Tag?.ToString() ?? "all";
    }

    private void PolicyRuleGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm?.SelectedPolicyRule is { } row) FillPolicyForm(row);
    }

    /// <summary>选中规则行时把字段回填到编辑表单（便于查看/修改/删除）。</summary>
    private void FillPolicyForm(PolicyRuleRow row)
    {
        SelectPolicyComboByTag(PolicyTargetKindCombo, row.TargetKind);
        if (PolicyTargetBox != null) PolicyTargetBox.Text = row.Target;
        SelectPolicyComboByTag(PolicyModeCombo, string.IsNullOrEmpty(row.Mode) ? "whitelist" : row.Mode);
        SelectPolicyComboByTag(PolicyPressureActionCombo,
            string.IsNullOrEmpty(row.PressureAction) ? "inherit" : row.PressureAction);
        if (PolicyBudgetBox != null) PolicyBudgetBox.Text = row.BudgetText == "—" ? "" : row.BudgetText.Replace(" MB", "");
        if (PolicyNoteBox != null) PolicyNoteBox.Text = row.Note;
    }

    private void PolicySaveRule_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.SavePolicyRule(
            PolicyComboTag(PolicyTargetKindCombo),
            PolicyTargetBox?.Text,
            PolicyComboTag(PolicyModeCombo),
            PolicyBudgetBox?.Text,
            PolicyNoteBox?.Text,
            _vm.SelectedPolicyRule?.Id,
            PolicyComboTag(PolicyPressureActionCombo));
    }

    private void PolicyDeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        // v0.104.0（D04）：删除规则加确认（显示目标与模式，避免误删）。
        var row = _vm.SelectedPolicyRule;
        if (row != null &&
            MessageBox.Show(
                UiStrings.F("Policy_DeleteConfirm", row.Target, row.TargetKindText + " · " + row.ModeText),
                UiStrings.Get("Common_Confirm"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        _vm.DeleteSelectedPolicyRule();
        if (_vm.SelectedPolicyRule == null) ClearPolicyForm();
    }

    private void PolicyClearForm_Click(object sender, RoutedEventArgs e) => ClearPolicyForm();

    private void ClearPolicyForm()
    {
        if (PolicyTargetBox != null) PolicyTargetBox.Text = "";
        if (PolicyBudgetBox != null) PolicyBudgetBox.Text = "";
        if (PolicyNoteBox != null) PolicyNoteBox.Text = "";
        SelectPolicyComboByTag(PolicyTargetKindCombo, "path");
        SelectPolicyComboByTag(PolicyModeCombo, "whitelist");
        SelectPolicyComboByTag(PolicyPressureActionCombo, "inherit");
        if (_vm != null) _vm.SelectedPolicyRule = null;
    }

    /// <summary>「为此应用新建规则」：把选中应用的路径/名称与白名单模式预填到规则表单并切到规则区。</summary>
    private void PolicyPrefillSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var pre = _vm.PrefillPolicyTarget();
        if (pre == null)
        {
            _vm.SetActionStatus(UiStrings.Get("Policy_SelectAppFirst"));
            return;
        }
        SelectPolicyComboByTag(PolicyTargetKindCombo, pre.Value.Kind);
        if (PolicyTargetBox != null) PolicyTargetBox.Text = pre.Value.Target;
        SelectPolicyComboByTag(PolicyModeCombo, pre.Value.Mode);
        SelectPolicyComboByTag(PolicyPressureActionCombo, "inherit");
        if (PolicyBudgetBox != null) PolicyBudgetBox.Text = "";
        if (PolicyNoteBox != null) PolicyNoteBox.Text = "";
        _vm.SelectedPolicyRule = null;
        if (PolicyRulesToggle != null) PolicySection_Click(PolicyRulesToggle, new RoutedEventArgs());
    }

    private void PolicyRefreshPreview_Click(object sender, RoutedEventArgs e) => _vm?.RefreshPolicyPreview();

    // v0.99.0：优先级快捷设置（选中规则 / 选中应用）
    private void PolicyPriorityLow_Click(object sender, RoutedEventArgs e) => _vm?.SetSelectedPolicyRulePriority(LeasePriorityPolicy.Low);
    private void PolicyPriorityNormal_Click(object sender, RoutedEventArgs e) => _vm?.SetSelectedPolicyRulePriority(LeasePriorityPolicy.Normal);
    private void PolicyPriorityHigh_Click(object sender, RoutedEventArgs e) => _vm?.SetSelectedPolicyRulePriority(LeasePriorityPolicy.High);
    private void PolicyAppPriorityLow_Click(object sender, RoutedEventArgs e) => _vm?.SetSelectedPolicyAppPriority(LeasePriorityPolicy.Low);
    private void PolicyAppPriorityNormal_Click(object sender, RoutedEventArgs e) => _vm?.SetSelectedPolicyAppPriority(LeasePriorityPolicy.Normal);
    private void PolicyAppPriorityHigh_Click(object sender, RoutedEventArgs e) => _vm?.SetSelectedPolicyAppPriority(LeasePriorityPolicy.High);
}
