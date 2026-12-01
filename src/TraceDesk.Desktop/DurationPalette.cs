using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal sealed record DurationInterval(long BelowMs, string Color);
internal sealed record DurationSettings(DurationInterval[] Intervals, string Overflow, string Timeout)
{
    internal static DurationSettings Defaults() => new([
        new(80, "#58BFF3"), new(150, "#A8DF81"), new(300, "#39A766"),
        new(1000, "#F59A35"), new(2000, "#EA5056")], "#901D46", "#9099A4");
}

internal sealed class DurationPalette
{
    internal DurationSettings Settings { get; }
    private readonly SolidColorBrush[] colors;
    private readonly SolidColorBrush overflow, timeout;
    internal static SolidColorBrush Brush(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0]!='#' ||
            !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            throw new FormatException("Введите цвет в формате #RRGGBB.");
        var brush=new SolidColorBrush(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
        brush.Freeze();
        return brush;
    }
    internal DurationPalette(DurationSettings settings)
    {
        Settings=settings;
        if(settings.Intervals==null) throw new FormatException("Отсутствуют интервалы длительности.");
        long previous=0;
        colors=new SolidColorBrush[settings.Intervals.Length];
        for(int i=0;i<colors.Length;i++)
        {
            var interval=settings.Intervals[i];
            if(interval==null || interval.BelowMs<=previous)
                throw new FormatException("Границы должны быть положительными и возрастать сверху вниз.");
            colors[i]=Brush(interval.Color);
            previous=interval.BelowMs;
        }
        overflow=Brush(settings.Overflow);
        timeout=Brush(settings.Timeout);
    }
    internal Brush Indicator(Exchange row)
    {
        if(row.Response.Status is 408 or 504) return timeout;
        if(row.DurationMs<0) return Brushes.Transparent;
        for(int i=0;i<colors.Length;i++)
            if(row.DurationMs<Settings.Intervals[i].BelowMs) return colors[i];
        return overflow;
    }
}

public sealed class DurationIndicatorConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [Exchange row, DurationPalette palette] ? palette.Indicator(row) : Brushes.Transparent;
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
