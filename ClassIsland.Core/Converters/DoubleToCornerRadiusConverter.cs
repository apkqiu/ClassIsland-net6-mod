using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ClassIsland.Core.Converters;

/// <summary>
/// 将圆角半径转换为 <see cref="CornerRadius"/>。
/// </summary>
public class DoubleToCornerRadiusConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var radius = value is double d && !double.IsNaN(d) ? Math.Max(0, d) : 0;
        return new CornerRadius(radius);
    }

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is CornerRadius radius ? radius.TopLeft : 0;
    }
}
