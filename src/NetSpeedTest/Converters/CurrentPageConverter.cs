using System.Globalization;
using System.Windows.Data;

namespace NetSpeedTest.Converters;

/// <summary>首页没有内嵌内容。其他入口直接比较页面类型，不额外维护导航索引。</summary>
public sealed class CurrentPageConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => parameter is Type pageType ? pageType.IsInstanceOfType(value) : value is null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
