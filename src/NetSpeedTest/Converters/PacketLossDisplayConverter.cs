using System.Globalization;
using System.Windows.Data;
using NetSpeedTest.Helpers;

namespace NetSpeedTest.Converters;

public sealed class PacketLossDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        FormatHelper.FormatPacketLoss(value as double?);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
