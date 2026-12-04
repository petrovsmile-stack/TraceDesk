using Avalonia.Media;
using System.Globalization;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed class JournalDurationPalette
{
    internal sealed record Interval(long BelowMs, string Color);
    internal sealed record Settings(Interval[] Intervals, string Overflow, string Timeout);
    internal static Settings Defaults => new([
        new(80, "#52B8AF"), new(150, "#6BC38D"), new(300, "#A5BA6A"), new(1000, "#E4AF58"), new(2000, "#DE875B")
        ], "#D66972", "#9099A4");
    private readonly (long BelowMs, IBrush Color)[] intervals;
    private readonly IBrush overflow, timeout;

    internal JournalDurationPalette(Settings settings)
    {
        long previous = 0;
        intervals = new (long, IBrush)[settings.Intervals.Length];
        for (int i = 0; i < intervals.Length; i++)
        {
            var item = settings.Intervals[i];
            if (item.BelowMs <= previous) throw new FormatException("Границы должны возрастать и быть больше нуля.");
            previous = item.BelowMs;
            intervals[i] = (previous, Parse(item.Color));
        }
        overflow = Parse(settings.Overflow);
        timeout = Parse(settings.Timeout);
    }

    internal IBrush Indicator(Exchange entry)
    {
        if (entry.Response.Status is 408 or 504) return timeout;
        if (entry.DurationMs < 0) return Brushes.Transparent;
        foreach (var interval in intervals)
            if (entry.DurationMs < interval.BelowMs) return interval.Color;
        return overflow;
    }

    private static IBrush Parse(string text)
    {
        if (text.Length != 7 || text[0] != '#' || !uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            throw new FormatException("Введите цвет в формате #RRGGBB.");
        return Brush.Parse(text);
    }
}
