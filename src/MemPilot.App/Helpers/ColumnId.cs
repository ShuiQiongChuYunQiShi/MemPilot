using System.Windows;
using System.Windows.Controls;

namespace MemPilot.Helpers;

/// <summary>
/// 给 <see cref="DataGridColumn"/> 挂一个稳定 id 的附加属性（v0.36.0）。
///
/// ## 为什么需要
/// DataGridColumn **不是** FrameworkElement，没有 Tag 属性，所以无法像普通控件那样
/// 挂元数据。而列的持久化（宽度/显隐）必须靠一个**与显示语言无关**的稳定键：
///
/// 旧做法是拿表头文本反查 id：
/// <code>string.Equals(UiStrings.Get(key), col.Header?.ToString())</code>
/// 切到英文/日语后，表头是**切换前渲染的旧译文**，而 Get 返回新语言的译文，
/// 比对必然失败 → 列宽/显隐设置静默失效（用户会发现"我的列设置每次切语言就没了"）。
///
/// 现在在 XAML 里写：
/// <code>&lt;DataGridTextColumn local:ColumnId.Value="workingSet" ... /&gt;</code>
/// 反查时优先读它，与语言完全解耦。文本比对保留为老配置的兜底。
/// </summary>
public static class ColumnId
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.RegisterAttached(
            "Value",
            typeof(string),
            typeof(ColumnId),
            new PropertyMetadata(null));

    public static void SetValue(DataGridColumn column, string value)
        => column.SetValue(ValueProperty, value);

    public static string? GetValue(DataGridColumn column)
        => column.GetValue(ValueProperty) as string;
}
