using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ClassIsland.Converters;

/// <summary>
/// 根据分体岛开关与间距计算组件的水平外边距。
/// </summary>
public class SplitIslandComponentMarginConverter : IMultiValueConverter
{
    /// <summary>
    /// 小岛背景边缘到组件内容的距离。
    /// </summary>
    private const double SplitIslandContentPadding = 15;

    /// <summary>
    /// 分体岛关闭时组件原有的水平外边距。
    /// </summary>
    private const double NormalComponentMargin = 6;

    /// <inheritdoc />
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var isSplitIslandEnabled = values.Length > 0 && values[0] is true;
        var spacing = values.Length > 1 && values[1] is double d && !double.IsNaN(d) ? Math.Max(0, d) : 0;
        var margin = isSplitIslandEnabled
            ? spacing / 2 + SplitIslandContentPadding
            : NormalComponentMargin;
        return new Thickness(margin, 0, margin, 0);
    }

    /// <inheritdoc />
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        return Array.Empty<object>();
    }
}
