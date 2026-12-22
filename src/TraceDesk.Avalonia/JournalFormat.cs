using Avalonia.Data.Converters;
using Avalonia.Media;
using System.Globalization;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class JournalFormat : IValueConverter
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    internal static JournalDurationPalette DurationPalette { get; set; } = new(JournalDurationPalette.Defaults);
    private static readonly SolidColorBrush successBackground = new(Color.Parse("#2432D74B"));
    private static readonly SolidColorBrush redirectBackground = new(Color.Parse("#24FF9F0A"));
    private static readonly SolidColorBrush failureBackground = new(Color.Parse("#26FF453A"));
    private static readonly SolidColorBrush ink = new(Color.Parse("#182334"));
    private static readonly SolidColorBrush success = new(Color.Parse("#147342"));
    private static readonly SolidColorBrush redirect = new(Color.Parse("#155ABC"));
    private static readonly SolidColorBrush failure = new(Color.Parse("#AA2838"));

    private static readonly SolidColorBrush getBackground = new(Color.Parse("#260A84FF"));
    private static readonly SolidColorBrush get = new(Color.Parse("#155ABC"));

    internal static void ApplyPalette(bool dark, Color text, bool modern)
    {
        ink.Color = text;
        getBackground.Color = Color.Parse(modern ? "#185FD7AE" : "#260A84FF");
        get.Color = Color.Parse(modern ? "#5FD7AE" : dark ? "#6FB6FF" : "#155ABC");
        success.Color = Color.Parse(modern ? "#5FD7AE" : dark ? "#4CD964" : "#147342");
        redirect.Color = Color.Parse(dark ? "#FFC270" : "#834600");
        failure.Color = Color.Parse(modern ? "#FF8EA2" : dark ? "#FF827A" : "#AA2838");
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (parameter, value) switch
    {
        ("Time", DateTimeOffset time) => FormatTime(time),
        ("TimeSeconds", DateTimeOffset time) => time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        ("TimeFraction", DateTimeOffset time) => time.ToLocalTime().ToString(".fff", CultureInfo.InvariantCulture),
        ("Duration", long duration) => FormatDuration(duration),
        ("ExactDuration", long duration) => ExactDuration(duration),
        ("Size", long bytes) => FormatBytes(bytes),
        ("Tls", bool encrypted) => encrypted ? "TLS" : "—",
        ("Tools", string tools) => tools.Split(" · ", StringSplitOptions.RemoveEmptyEntries).Select(tool => tool switch
        {
            "Подмена" => "Map", "Скрипт" => "Script", "Брейкпоинт" => "Pause", "Задержка" => "Clock",
            "Без кэша" => "StorageOff", "Повтор" => "Restore", _ => "Tools"
        }).ToArray(),
        ("Alias", Exchange entry) => string.IsNullOrEmpty(entry.Alias) ? entry.Path : entry.Alias,
        ("Endpoint", Exchange entry) => entry.IsTlsFailure ? entry.JournalAddress : !string.IsNullOrEmpty(entry.Alias)
            ? entry.Alias : entry.Path + (entry.Query.Length > 0 ? "?" + entry.Query : ""),
        ("MethodBrush", "GET") => get,
        ("MethodBackground", "GET") => getBackground,
        ("MethodBackground", "POST") => redirectBackground,
        ("MethodBackground", _) => Brushes.Transparent,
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
        ("SocketOpen", _) => value is SocketConnectionState.Open,
        ("SocketClosed", _) => value is SocketConnectionState.Closed,
        ("DurationBrush", Exchange entry) => DurationPalette.Indicator(entry),
        ("DefaultTextBrush", _) => ink,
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

    internal static string ExactDuration(long duration) => duration < 0 ? "Нет данных" : $"{duration} мс";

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
