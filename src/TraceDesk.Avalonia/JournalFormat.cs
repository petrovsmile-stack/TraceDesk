using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Styling;
using System.Globalization;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class JournalFormat : IValueConverter
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly IBrush blue = Brush.Parse("#58BFF3");
    private static readonly IBrush paleGreen = Brush.Parse("#A8DF81");
    private static readonly IBrush green = Brush.Parse("#39A766");
    private static readonly IBrush orange = Brush.Parse("#F59A35");
    private static readonly IBrush red = Brush.Parse("#EA5056");
    private static readonly IBrush maroon = Brush.Parse("#901D46");
    private static readonly IBrush gray = Brush.Parse("#9099A4");
    private static readonly IBrush successBackground = Brush.Parse("#2839A766");
    private static readonly IBrush redirectBackground = Brush.Parse("#2858BFF3");
    private static readonly IBrush failureBackground = Brush.Parse("#28EA5056");
    private static readonly IBrush successLight = Brush.Parse("#147342");
    private static readonly IBrush successDark = Brush.Parse("#70DCA1");
    private static readonly IBrush blueLight = Brush.Parse("#155ABC");
    private static readonly IBrush blueDark = Brush.Parse("#86C4FF");
    private static readonly IBrush errorLight = Brush.Parse("#AA2838");
    private static readonly IBrush errorDark = Brush.Parse("#FFA1AA");
    private static bool IsDark => Application.Current?.RequestedThemeVariant == ThemeVariant.Dark;
    private static object? Ink => Application.Current?.Resources["Ink"];

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (parameter, value) switch
    {
        ("Time", DateTimeOffset time) => time.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
        ("Duration", long duration) => FormatDuration(duration),
        ("Size", long bytes) => FormatBytes(bytes),
        ("Alias", Exchange entry) => string.IsNullOrEmpty(entry.Alias) ? entry.Path : entry.Alias,
        ("MethodBrush", "GET") => IsDark ? successDark : successLight,
        ("MethodBrush", "POST") => IsDark ? blueDark : blueLight,
        ("MethodBrush", _) => Ink,
        ("StatusBrush", int status) => (status / 100) switch
        {
            2 => IsDark ? successDark : successLight,
            3 => IsDark ? blueDark : blueLight,
            4 or 5 => IsDark ? errorDark : errorLight,
            _ => Ink
        },
        ("StatusBackground", int status) => (status / 100) switch
        {
            2 => successBackground,
            3 => redirectBackground,
            4 or 5 => failureBackground,
            _ => Brushes.Transparent
        },
        ("DurationBrush", long duration) => duration switch
        {
            < 0 => gray, < 80 => blue, < 150 => paleGreen, < 300 => green,
            < 1000 => orange, < 2000 => red, _ => maroon
        },
        _ => null
    };

    internal static string FormatBytes(long bytes) => bytes switch
    {
        < 0 => "—",
        < 1000 => bytes.ToString("N0", Russian) + " Б",
        < 1_000_000 => (bytes / 1000m).ToString("0.##", Russian) + " кБ",
        _ => (bytes / 1_000_000m).ToString("0.##", Russian) + " МБ"
    };

    internal static string FormatDuration(long duration)
    {
        if (duration < 0) return "—";
        if (duration < 1000) return $"{duration} мс";
        var seconds = decimal.Round(duration / 1000m, duration < 10_000 ? 2 : 0, MidpointRounding.AwayFromZero);
        return seconds.ToString("0.##", Russian) + " с";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
