using Avalonia.Data.Converters;
using Avalonia.Media;
using System.Globalization;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class JournalFormat : IValueConverter
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    internal static JournalDurationPalette DurationPalette { get; set; } = new(JournalDurationPalette.Defaults);
    private static readonly IBrush successBackground = Brush.Parse("#2839A766");
    private static readonly IBrush redirectBackground = Brush.Parse("#2858BFF3");
    private static readonly IBrush failureBackground = Brush.Parse("#28EA5056");
    private static readonly SolidColorBrush ink = new(Color.Parse("#182334"));
    private static readonly SolidColorBrush success = new(Color.Parse("#147342"));
    private static readonly SolidColorBrush redirect = new(Color.Parse("#155ABC"));
    private static readonly SolidColorBrush failure = new(Color.Parse("#AA2838"));

    internal static void ApplyPalette(bool dark, Color text)
    {
        ink.Color = text;
        success.Color = Color.Parse(dark ? "#70DCA1" : "#147342");
        redirect.Color = Color.Parse(dark ? "#86C4FF" : "#155ABC");
        failure.Color = Color.Parse(dark ? "#FFA1AA" : "#AA2838");
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (parameter, value) switch
    {
        ("Time", DateTimeOffset time) => FormatTime(time),
        ("TimeSeconds", DateTimeOffset time) => time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        ("TimeFraction", DateTimeOffset time) => time.ToLocalTime().ToString(".fff", CultureInfo.InvariantCulture),
        ("Duration", long duration) => FormatDuration(duration),
        ("Size", long bytes) => FormatBytes(bytes),
        ("Tls", bool encrypted) => encrypted ? "TLS" : "—",
        ("Tools", string tools) => tools.Split(" · ", StringSplitOptions.RemoveEmptyEntries).Select(tool => tool switch
        {
            "Подмена" => "Map", "Скрипт" => "Script", "Брейкпоинт" => "Pause", "Повтор" => "Restore", _ => "Tools"
        }).ToArray(),
        ("Alias", Exchange entry) => string.IsNullOrEmpty(entry.Alias) ? entry.Path : entry.Alias,
        ("MethodBrush", "GET") => success,
        ("MethodBrush", "POST") => redirect,
        ("MethodBrush", _) => ink,
        ("StatusBrush", int status) => (status / 100) switch
        {
            2 => success,
            3 => redirect,
            4 or 5 => failure,
            _ => ink
        },
        ("StatusBackground", int status) => (status / 100) switch
        {
            2 => successBackground,
            3 => redirectBackground,
            4 or 5 => failureBackground,
            _ => Brushes.Transparent
        },
        ("DurationBrush", Exchange entry) => DurationPalette.Indicator(entry),
        ("EndpointColor", Exchange entry) => entry.EndpointColor.Length == 7 && Color.TryParse(entry.EndpointColor, out var color)
            ? new SolidColorBrush(color) : ink,
        ("Pinned", Exchange entry) => entry.Pinned,
        _ => null
    };

    internal static string FormatTime(DateTimeOffset time) =>
        time.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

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
