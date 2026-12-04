using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using System.Xml.Linq;

namespace TraceDesk.Avalonia;

public sealed partial class App : Application
{
    internal static string ProfileDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraceDesk.Avalonia");
    internal static string DataDirectory { get; private set; } = ProfileDirectory;
    internal static string? ResourceWarning { get; private set; }

    internal static readonly (string Key, string Label, bool Dark)[] Themes =
    [
        ("Paper", "Фарфор", false), ("Midnight", "Графит", true),
        ("Meadow", "Шалфей", false), ("Plum", "Слива", true),
        ("GrayLight", "Светло-серая", false), ("GrayMedium", "Серая", true),
        ("GrayDark", "Тёмно-серая", true)
    ];

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ApplyAppearance(new());
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => ScaleContent(window));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            DataDirectory = AvaloniaResourceLocation.Resolve(ProfileDirectory, apply: true, out var warning);
            ResourceWarning = warning;
            string themePath = Path.Combine(DataDirectory, "theme.txt");
            string theme = File.Exists(themePath)
                ? File.ReadAllText(themePath).Trim()
                : Themes[0].Key;
            ApplyTheme(theme);
            var window = new MainWindow();
            desktop.MainWindow = window;
            window.StartMcpJournal();
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal void ApplyTheme(string key)
    {
        var theme = Themes.FirstOrDefault(theme => theme.Key == key);
        if (theme.Key == null) theme = Themes[0];
        using var stream = typeof(App).Assembly.GetManifestResourceStream("TraceDesk.Palette." + theme.Key)
            ?? throw new InvalidOperationException($"Не найдена палитра {theme.Key}.");
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var brush in XDocument.Load(stream).Root!.Elements().Where(item => item.Name.LocalName == "SolidColorBrush"))
        {
            var color = Color.Parse((string)brush.Attribute("Color")!);
            string name = (string)brush.Attribute(xaml + "Key")!;
            Resources[name] = new SolidColorBrush(color);
            if (name == "Accent") Resources["SystemAccentColor"] = color;
        }
        RequestedThemeVariant = theme.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        JournalFormat.ApplyPalette(theme.Dark, ((ISolidColorBrush)Resources["Ink"]!).Color);
    }
}
