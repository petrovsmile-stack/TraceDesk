using System.Globalization;
using System.Windows;
using System.Windows.Data;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public sealed class JournalMeasureConverter : IValueConverter
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not long amount) return DependencyProperty.UnsetValue;
        if (amount < 0) return "—";
        if (Equals(parameter, nameof(Exchange.DurationMs))) return FormatDuration(amount);
        if (Equals(parameter, "ExactBytes") || amount < 1000)
            return amount.ToString("N0", Russian) + " Б";
        return amount < 1_000_000
            ? (amount / 1000m).ToString("0.##", Russian) + " кБ"
            : (amount / 1_000_000m).ToString("0.##", Russian) + " МБ";
    }

    internal static string FormatDuration(long amount)
    {
        if (amount < 0) return "—";
        if (amount < 1000) return $"{amount} мс";
        var seconds = decimal.Round(amount / 1000m, amount < 10_000 ? 2 : 0, MidpointRounding.AwayFromZero);
        return seconds.ToString("0.##", Russian) + " с";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
