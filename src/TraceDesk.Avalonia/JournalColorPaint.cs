using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Styling;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class JournalColorPaint : AvaloniaObject
{
    // The base hex is also the saved rule color. Choose text tones separately for each surface.
    private static readonly (string Name, string Value, string LightText, string DarkText)[] Palette =
    [
        ("Голубой",       "#58BFF3", "#0869A6", "#6BD4FF"),
        ("Синий",         "#4276ED", "#1D50CA", "#7AABFF"),
        ("Индиго",        "#6652D9", "#483AB6", "#A39AFF"),
        ("Фиолетовый",    "#B788E9", "#711BC4", "#C29BFF"),
        ("Орхидея",       "#B44DCB", "#9625AA", "#E898F9"),

        ("Морская волна", "#168BA4", "#10546A", "#60BBD5"),
        ("Бирюзовый",     "#29B8B8", "#006D72", "#55DFDB"),
        ("Мятный",        "#20BF98", "#037456", "#64E6B1"),
        ("Зелёный",       "#39A766", "#175E32", "#65C782"),
        ("Травяной",      "#59C735", "#417517", "#99E46E"),

        ("Лаймовый",      "#86A928", "#64720C", "#C6DF62"),
        ("Жёлтый",        "#D2AB22", "#856000", "#FFDA65"),
        ("Оранжевый",     "#F59A35", "#A94A04", "#FFB461"),
        ("Коралловый",    "#FF7043", "#BE4326", "#FF9578"),
        ("Красный",       "#EA5056", "#BA1F33", "#FF747E"),

        ("Малиновый",     "#DB235A", "#921340", "#FD719F"),
        ("Розовый",       "#E477AD", "#BB1569", "#FFA0CC"),
        ("Фуксия",        "#E142BF", "#AD198A", "#F180DC"),
        ("Какао",         "#A38D87", "#764F40", "#DDB69B"),
        ("Серый",         "#9099A4", "#525F73", "#AEBBD0")
    ];

    internal static readonly (string Name, string Value)[] Choices =
        Palette.Select(item => (item.Name, item.Value)).ToArray();

    private static readonly Dictionary<Color, (Color Light, Color Dark)> TextTones = Palette.ToDictionary(
        item => Color.Parse(item.Value), item => (Color.Parse(item.LightText), Color.Parse(item.DarkText)));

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

    internal static Color Tint(Color color, bool dark) =>
        Color.FromArgb(dark ? (byte)46 : (byte)36, color.R, color.G, color.B);

    private static Color Surface(bool dark) => ResourceColor("Surface", dark ? Colors.Black : Colors.White);

    internal static Color SelectionSurface(bool dark) =>
        Blend(Surface(dark), ResourceColor("JournalHighlight", Colors.Transparent));

    internal static FontWeight EndpointWeight =>
        Application.Current?.RequestedThemeVariant == ThemeVariant.Light ? FontWeight.Bold : FontWeight.SemiBold;

    internal static Color SwatchColor(string value, JournalColorMode mode)
    {
        var color = Color.Parse(value);
        return mode == JournalColorMode.CellText
            ? EndpointColor(color, Application.Current?.RequestedThemeVariant == ThemeVariant.Dark)
            : color;
    }

    internal static Color EndpointColor(Color color, bool dark)
    {
        if (TextTones.TryGetValue(color, out var tones))
            color = dark ? tones.Dark : tones.Light;
        return ReadableText(color, Surface(dark), SelectionSurface(dark));
    }

    private static Color ResourceColor(string key, Color fallback) =>
        Application.Current?.Resources.TryGetResource(key, null, out object? value) == true && value is ISolidColorBrush brush
            ? brush.Color : fallback;

    private static Color ReadableText(Color color, Color normal, Color selected)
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

public sealed class JournalEndpointWeightConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is IBrush ? JournalColorPaint.EndpointWeight : FontWeight.Normal;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        global::Avalonia.Data.BindingOperations.DoNothing;
}
