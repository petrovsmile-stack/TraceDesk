using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace TraceDesk.Avalonia;

public sealed class JournalColorPaint : AvaloniaObject
{
    public static readonly AttachedProperty<IBrush?> CellBackgroundProperty =
        AvaloniaProperty.RegisterAttached<JournalColorPaint, Control, IBrush?>("CellBackground", inherits: true);
    public static readonly AttachedProperty<IBrush?> CellTextProperty =
        AvaloniaProperty.RegisterAttached<JournalColorPaint, Control, IBrush?>("CellText", inherits: true);
    public static readonly AttachedProperty<IBrush?> SelectedBackgroundProperty =
        AvaloniaProperty.RegisterAttached<JournalColorPaint, Control, IBrush?>("SelectedBackground", inherits: true);

    public static IBrush? GetCellBackground(Control target) => target.GetValue(CellBackgroundProperty);
    public static IBrush? GetCellText(Control target) => target.GetValue(CellTextProperty);
    public static IBrush? GetSelectedBackground(Control target) => target.GetValue(SelectedBackgroundProperty);

    internal static Color Blend(Color under, Color over) => Mix(under, over, over.A / 255.0);

    internal static Color ReadableText(Color color, Color normal, Color selected)
    {
        double MinimumContrast(Color foreground) => Math.Min(Contrast(foreground, normal), Contrast(foreground, selected));
        if (MinimumContrast(color) >= 4.5) return color;
        var target = MinimumContrast(Colors.Black) > MinimumContrast(Colors.White) ? Colors.Black : Colors.White;
        for (int step = 1; step <= 20; step++)
        {
            var candidate = Mix(color, target, step / 20.0);
            if (MinimumContrast(candidate) >= 4.5) return candidate;
        }
        return target;
    }

    private static Color Mix(Color start, Color end, double amount)
    {
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromRgb(Channel(start.R, end.R), Channel(start.G, end.G), Channel(start.B, end.B));
    }

    internal static double Contrast(Color a, Color b)
    {
        static double Linear(byte channel)
        {
            double srgb = channel / 255.0;
            return srgb <= .04045 ? srgb / 12.92 : Math.Pow((srgb + .055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        double first = Luminance(a);
        double second = Luminance(b);
        return (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
    }
}

public sealed class JournalEndpointTextConverter : IMultiValueConverter
{
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values[0] as IBrush ?? values[1] as IBrush;
}
