using System.Globalization;
using System.Windows.Data;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.Helpers;

/// <summary>
/// 审计日志 Result 列（v0.78.0，issue #9）：有 Code 的记录按当前语言渲染，旧记录回退中文原文。
/// 绑定源是整行 AuditEntry。
/// </summary>
public sealed class AuditResultConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is AuditEntry e ? AuditText.Render(e) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
