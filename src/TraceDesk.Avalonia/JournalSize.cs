using System.Globalization;

namespace TraceDesk.Avalonia;

internal static class JournalSize
{
    // Use the journal's decimal units, but keep the exact byte count for comparisons.
    internal static long ParseBytes(string input)
    {
        string text = input.Trim();
        int split = text.Length;
        while (split > 0 && char.IsLetter(text[split - 1])) split--;
        int scale = text[split..].ToUpperInvariant() switch
        {
            "" or "Б" or "B" => 1,
            "КБ" or "KB" => 1000,
            "МБ" or "MB" => 1_000_000,
            _ => 0
        };
        if (scale == 0) return -1;
        string number = text[..split].TrimEnd().Replace(',', '.');
        int point = number.IndexOf('.');
        if (point >= 0 && (point == 0 || point == number.Length - 1 || number.Length - point > 7)) return -1;
        if (!decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount) ||
            amount > long.MaxValue / (decimal)scale) return -1;
        decimal bytes = amount * scale;
        return bytes == decimal.Truncate(bytes) ? (long)bytes : -1;
    }

    internal static string Caption(long bytes)
    {
        var culture = CultureInfo.GetCultureInfo("ru-RU");
        return bytes switch
        {
            < 1000 => $"{bytes} Б",
            < 1_000_000 => (bytes / 1000m).ToString("0.###", culture) + " кБ",
            _ => (bytes / 1_000_000m).ToString("0.######", culture) + " МБ"
        };
    }
}
