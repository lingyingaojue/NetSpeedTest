using System.Globalization;
using System.Windows.Data;
using NetSpeedTest.Helpers;

namespace NetSpeedTest.Converters;

public class RateDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        // 大号读数和单位分开排版，沿用 FormatRate 的切换阈值和小数精度。
        var formatted = value is double d ? FormatHelper.FormatRate(d) : "--";
        var separator = formatted.IndexOf(' ');
        return parameter switch
        {
            "Number" when separator >= 0 => formatted[..separator],
            "Unit" => separator >= 0 ? formatted[(separator + 1)..] : string.Empty,
            _ => formatted
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return Binding.DoNothing;
    }
}
