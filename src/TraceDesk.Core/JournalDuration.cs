using System.Globalization;

namespace TraceDesk.Core;

internal static class JournalDuration
{
    internal static bool TryParseThreshold(string text, out long milliseconds)
    {
        var value = text.AsSpan().Trim();
        if (value.EndsWith("мс", StringComparison.OrdinalIgnoreCase))
            value = value[..^2].TrimEnd();
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out milliseconds);
    }

    internal static bool TryCompare(long milliseconds, long threshold, out int order)
    {
        order = milliseconds.CompareTo(threshold);
        return milliseconds >= 0 && threshold >= 0;
    }
}
