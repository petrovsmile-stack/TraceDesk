using System.Globalization;
using Avalonia.Data.Converters;

namespace TraceDesk.Avalonia;

internal sealed class InspectorSearchStatus : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string text = value as string ?? "";
        if (text.StartsWith("No match", StringComparison.OrdinalIgnoreCase)) return "Нет совпадений";
        if (text.TrimEnd('.') == "1 match") return "1 из 1";
        return text.Replace(" of ", " из ", StringComparison.Ordinal)
            .Replace(" matches", " совп.", StringComparison.Ordinal);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
