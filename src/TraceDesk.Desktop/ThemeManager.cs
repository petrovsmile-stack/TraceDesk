using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TraceDesk.Desktop;

internal sealed record ThemeOption(string Id, string Name, bool Dark, string PreviewBrush = "Surface");
internal sealed record EndpointTint(string Label, string Key, string? Light = null, string? Dark = null);

internal static class ThemeManager
{
    public static IReadOnlyList<EndpointTint> EndpointTints { get; } =
    [
        new("Синий", "JsonKey"),
        new("Зелёный", "JsonLiteral"),
        new("Фиолетовый", "JsonNumber"),
        new("Бирюзовый", "EndpointTeal", "#005C69", "#A2EEFF"),
        new("Лаймовый", "EndpointLime", "#4A5913", "#D7EB8C"),
        new("Жёлтый", "EndpointYellow", "#654800", "#F8E498"),
        new("Оранжевый", "EndpointOrange", "#873800", "#FFC092"),
        new("Красный", "EndpointRed", "#982A2A", "#FFB3B1"),
        new("Розовый", "EndpointPink", "#86235F", "#F7B6DD"),
        new("Серый", "EndpointGray", "#454C54", "#CDD3DC")
    ];

    public static IReadOnlyList<ThemeOption> Themes { get; } = Array.AsReadOnly(new[]
    {
        new ThemeOption("paper", "Фарфор", false),
        new ThemeOption("midnight", "Графит", true),
        new ThemeOption("meadow", "Шалфей", false, "Accent"),
        new ThemeOption("plum", "Слива", true, "SideActive"),
        new ThemeOption("grayLight", "Светло-серая", false, "SurfaceAlt"),
        new ThemeOption("grayMedium", "Серая", true),
        new ThemeOption("grayDark", "Тёмно-серая", true)
    });

    private static readonly Dictionary<string, ResourceDictionary> palettes = [];
    private static ThemeOption active = Themes[0];
    public static string CurrentId => active.Id;

    static ThemeManager()
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => ColorTitleBar((Window)sender)));
    }

    public static void Load(string dataDirectory)
    {
        string path = Path.Combine(dataDirectory, "theme.txt");
        string? saved = File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        Apply(Themes.FirstOrDefault(theme => theme.Id == saved) ?? Themes[0]);
    }

    public static void Select(string id, string dataDirectory)
    {
        var theme = Find(id);
        _ = Palette(theme);
        Directory.CreateDirectory(dataDirectory);
        string path = Path.Combine(dataDirectory, "theme.txt");
        string temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, id);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
        Apply(theme);
    }

    public static Brush Swatch(string id, string key) => (Brush)Palette(Find(id))[key];

    private static ThemeOption Find(string id) => Themes.FirstOrDefault(theme => theme.Id == id)
        ?? throw new ArgumentException("Неизвестная тема оформления.", nameof(id));

    private static ResourceDictionary Palette(ThemeOption theme)
    {
        if (palettes.TryGetValue(theme.Id, out var existing)) return existing;
        string filename = char.ToUpperInvariant(theme.Id[0]) + theme.Id.Substring(1);
        var palette = new ResourceDictionary { Source = new Uri($"/TraceDesk;component/Themes/{filename}.xaml", UriKind.Relative) };
        foreach (var tint in EndpointTints)
            if ((theme.Dark ? tint.Dark : tint.Light) is string hex)
                palette[tint.Key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        foreach (var brush in palette.Values.OfType<SolidColorBrush>())
            if (brush.CanFreeze) brush.Freeze();
        // Native WPF parts (popup borders, selections, menu text) also use system brush keys.
        foreach (var (key, name) in new (ResourceKey, string)[]
        {
            (SystemColors.WindowBrushKey, "Surface"), (SystemColors.WindowTextBrushKey, "Ink"),
            (SystemColors.ControlBrushKey, "SurfaceAlt"), (SystemColors.ControlTextBrushKey, "Ink"),
            (SystemColors.MenuBrushKey, "Surface"), (SystemColors.MenuTextBrushKey, "Ink"),
            (SystemColors.MenuBarBrushKey,"Surface"), (SystemColors.MenuHighlightBrushKey,"Hover"),
            (SystemColors.HighlightBrushKey, "Selection"), (SystemColors.HighlightTextBrushKey,"SelectionInk"),
            (SystemColors.InactiveSelectionHighlightBrushKey,"Selection"), (SystemColors.InactiveSelectionHighlightTextBrushKey,"SelectionInk"),
            (SystemColors.ControlDarkBrushKey,"InputLine"), (SystemColors.GrayTextBrushKey,"Muted")
        }) palette[key] = palette[name];
        palettes.Add(theme.Id, palette);
        return palette;
    }

    private static void Apply(ThemeOption theme)
    {
        var app = Application.Current;
        app.Dispatcher.VerifyAccess();
        var merged = app.Resources.MergedDictionaries;
        var palette = Palette(theme);
        // The first merged dictionary is the color palette. The control templates stay loaded.
        if (!ReferenceEquals(merged[0], palette)) merged[0] = palette;
        active = theme;
        foreach (Window window in app.Windows) ColorTitleBar(window);
    }

    private static void ColorTitleBar(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int dark = active.Dark ? 1 : 0;
        SetAttribute(handle, 20, ref dark, sizeof(int));
        void SetColor(int property, string key)
        {
            var color = ((SolidColorBrush)Palette(active)[key]).Color;
            int rgb = color.R | (color.G << 8) | (color.B << 16);
            SetAttribute(handle, property, ref rgb, sizeof(int));
        }
        SetColor(35, "SurfaceAlt");
        SetColor(36, "Ink");
    }

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int SetAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
