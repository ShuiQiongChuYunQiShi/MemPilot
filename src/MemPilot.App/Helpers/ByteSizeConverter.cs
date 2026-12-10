using System.Globalization;
using System.Windows.Data;

namespace MemPilot.Helpers;

/// <summary>Human-readable byte sizes for grid bindings (raw byte counts are unreadable).</summary>
public class ByteSizeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not long b) return "";
        var (v, unit) = ByteFormat.Split(b);
        return $"{v:F1} {unit}";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
