using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Platform.Storage;
using TraceDesk.Core;
using System.Xml.Linq;

namespace TraceDesk.Avalonia;

public sealed partial class App : Application
{
    internal static string LocalDataDirectory { get; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static string SystemProxyDirectory { get; private set; } = ProfileLocation.Default(LocalDataDirectory);
    internal static string ProfileDirectory { get; private set; } = SystemProxyDirectory;
    internal static string DataDirectory { get; private set; } = ProfileDirectory;
    internal static ProfileStorage Storage { get; private set; } = new(ProfileDirectory, ProfileDirectory, null);
    internal static string? ResourceWarning { get; private set; }

    internal static readonly (string Key, string Label, bool Dark)[] Themes =
    [
        ("Signal", "Сигнал", true), ("Paper", "Фарфор", false), ("Midnight", "Графит", true), ("Harbor", "Ночная гавань", true),
        ("Meadow", "Шалфей", false), ("Plum", "Слива", true),
        ("GrayLight", "Светло-серая", false), ("GrayMedium", "Серая", true),
        ("GrayDark", "Тёмно-серая", true), ("Studio", "Студия", false),
        ("Sapphire", "Сапфир", true), ("Violet", "Фиолетовая", true)
    ];

    internal static readonly DirectProperty<App, string> CurrentThemeKeyProperty =
        AvaloniaProperty.RegisterDirect<App, string>(nameof(CurrentThemeKey), app => app.CurrentThemeKey);

    private string currentThemeKey = Themes[0].Key;
    internal string CurrentThemeKey => currentThemeKey;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        if (!OperatingSystem.IsMacOS())
        {
            using var icon = typeof(App).Assembly.GetManifestResourceStream("TraceDesk.WindowIcon")!;
            Styles.Add(new Style(selector => selector.Is<Window>())
            {
                Setters = { new Setter(Window.IconProperty, new WindowIcon(icon)) }
            });
        }
        ApplyAppearance(new());
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => ScaleContent(window));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string? requested = UpdateRestart.TakeProfile();
            ProfileDirectory = ProfileLocation.Resolve(LocalDataDirectory, requested, migrate: true, out var migrationWarning);
            SystemProxyDirectory = ProfileLocation.Resolve(LocalDataDirectory, requested: null, migrate: false, out _);
            try { OpenProfile(desktop, migrationWarning); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppDiagnostics.Error("Не удалось открыть профиль TraceDesk", ex);
                desktop.MainWindow = SelectOtherProfile(desktop, ex.Message);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private MainWindow OpenProfile(IClassicDesktopStyleApplicationLifetime desktop, string? migrationWarning)
    {
        Storage = ProfileStorage.Resolve(ProfileDirectory);
        DataDirectory = AvaloniaResourceLocation.Resolve(ProfileDirectory, apply: true, out var warning);
        ResourceWarning = string.Join(Environment.NewLine, new[] { warning, migrationWarning, Storage.Message }.Where(text => !string.IsNullOrEmpty(text)));
        return OpenJournal(desktop);
    }

    private void ShowNativeAbout(object? sender, EventArgs e)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
            { MainWindow: MainWindow { IsActive: true } window })
            window.ShowAbout(sender, new RoutedEventArgs());
    }

    private MainWindow OpenJournal(IClassicDesktopStyleApplicationLifetime desktop)
    {
        string themePath = Path.Combine(DataDirectory, "theme.txt");
        ApplyTheme(File.Exists(themePath) ? File.ReadAllText(themePath).Trim() : OperatingSystem.IsWindows() ? "Studio" : Themes[0].Key);
        var window = new MainWindow();
        window.Opened += async (_, _) =>
        {
            AppDiagnostics.Ready();
            if (UpdateRestart.TakeFailure() is { } failure)
            {
                await window.ShowUpdateFailureAsync(failure);
                return;
            }
            UpdateRestart.ConfirmStarted();
            await window.CheckForUpdatesOnStartupAsync();
        };
        desktop.MainWindow = window;
        if (OperatingSystem.IsMacOS())
        {
            var menu = NativeMenu.GetMenu(this)!;
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(window.CreateNativeSettingsItem());
        }
        window.StartMcpJournal();
        return window;
    }

    private Window SelectOtherProfile(IClassicDesktopStyleApplicationLifetime desktop, string message)
    {
        var status = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        var choose = new Button { Content = "Открыть другую папку профиля…" };
        var dialog = new Window
        {
            Title = "Открытие профиля · TraceDesk", Width = 470, SizeToContent = SizeToContent.Height,
            Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children = { status, choose } }
        };
        choose.Click += async (_, _) =>
        {
            var folders = await dialog.OpenFolderPickerAsync(new() { Title = "Папка отдельного профиля" });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            try
            {
                ProfileDirectory = path;
                OpenProfile(desktop, null).Show();
                dialog.Close();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppDiagnostics.Error("Не удалось открыть выбранный профиль TraceDesk", ex);
                status.Text = ex.Message;
            }
        };
        WindowChrome.Attach(dialog, "Folder");
        return dialog;
    }

    internal static readonly IReadOnlyDictionary<string, Dictionary<string, Color>> Palettes =
        Themes.ToDictionary(theme => theme.Key, theme => ReadPalette(theme.Key));

    private static Dictionary<string, Color> ReadPalette(string key)
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream("TraceDesk.Palette." + key)
            ?? throw new InvalidOperationException($"Не найдена палитра {key}.");
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        return XDocument.Load(stream).Root!.Elements().Where(item => item.Name.LocalName == "SolidColorBrush")
            .ToDictionary(item => (string)item.Attribute(xaml + "Key")!, item => Color.Parse((string)item.Attribute("Color")!));
    }

    internal void ApplyTheme(string key)
    {
        var theme = Themes.FirstOrDefault(theme => theme.Key == key);
        if (theme.Key == null) theme = Themes[0];
        var palette = Palettes[theme.Key];
        foreach (var (name, color) in palette)
        {
            Resources[name] = new SolidColorBrush(color);
            if (name == "Accent") Resources["SystemAccentColor"] = color;
        }
        RequestedThemeVariant = theme.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Resources["TextControlBackground"] = Resources["Surface"];
        Resources["TextControlBackgroundPointerOver"] = Resources["Surface"];
        Resources["TextControlBackgroundFocused"] = Resources["Surface"];
        Resources["TextControlForeground"] = Resources["Ink"];
        Resources["TextControlForegroundPointerOver"] = Resources["Ink"];
        Resources["TextControlForegroundFocused"] = Resources["Ink"];
        Resources["MenuFlyoutPresenterBackground"] = Resources["SurfaceAlt"];
        Resources["MenuFlyoutPresenterBorderBrush"] = Resources["Line"];
        Resources["MenuFlyoutItemForeground"] = Resources["Ink"];
        Resources["MenuFlyoutItemBackgroundPointerOver"] = Resources["Hover"];
        Resources["MenuFlyoutItemForegroundPointerOver"] = Resources["Ink"];
        Resources["MenuFlyoutItemKeyboardAcceleratorTextForeground"] = Resources["Muted"];
        Resources["MenuFlyoutSubItemChevron"] = Resources["Muted"];
        Resources["ExpanderHeaderBackground"] = Resources["SurfaceAlt"];
        Resources["ExpanderHeaderBackgroundPointerOver"] = Resources["Hover"];
        Resources["ExpanderHeaderBackgroundPressed"] = Resources["Selection"];
        Resources["ExpanderHeaderForeground"] = Resources["Ink"];
        Resources["ExpanderHeaderForegroundPointerOver"] = Resources["Ink"];
        Resources["ExpanderHeaderForegroundPressed"] = Resources["SelectionInk"];
        Resources["ExpanderHeaderBorderBrush"] = Resources["Line"];
        Resources["ExpanderHeaderBorderBrushPointerOver"] = Resources["InputLine"];
        Resources["ExpanderHeaderBorderBrushPressed"] = Resources["InputLine"];
        Resources["ExpanderContentBackground"] = Resources["Surface"];
        Resources["ExpanderContentBorderBrush"] = Resources["Line"];
        Resources["ComboBoxDropDownBackground"] = Resources["Surface"];
        Resources["ComboBoxDropDownBorderBrush"] = Resources["Line"];
        Resources["ComboBoxItemBackgroundPointerOver"] = Resources["Hover"];
        Resources["ComboBoxItemForegroundPointerOver"] = Resources["Ink"];
        Resources["ComboBoxItemBackgroundSelected"] = Resources["SurfaceAlt"];
        Resources["ComboBoxItemForegroundSelected"] = Resources["SelectionInk"];
        Resources["ComboBoxItemBackgroundSelectedPointerOver"] = Resources["Hover"];
        Resources["ComboBoxItemForegroundSelectedPointerOver"] = Resources["SelectionInk"];
        bool studio = theme.Key == "Studio";
        bool modern = theme.Key is "Sapphire" or "Violet";
        Resources["BrandForeground"] = Resources[modern ? "Ink" : "OnAccent"];
        Resources["CaptureActiveBackground"] = theme.Key == "Harbor" ? Brush.Parse("#403039") : Brushes.Transparent;
        Resources["CaptureActiveForeground"] = Resources[theme.Key == "Harbor" ? "Error" : "Ink"];
        bool signal = theme.Key == "Signal";
        Resources["SearchField"] = theme.Key switch
        {
            "Signal" => Brush.Parse("#0D1322"),
            "Harbor" => Brush.Parse("#303342"),
            "Violet" or "Sapphire" => Resources["SurfaceAlt"],
            _ => Resources["Surface"]
        };
        Resources["JournalToolbarSurface"] = Resources[signal ? "Side" : studio ? "Canvas" : "Surface"];
        Resources["JournalHeaderSurface"] = signal ? Brush.Parse("#141B2C") : Resources[studio ? "Canvas" : "SurfaceAlt"];
        Resources["WindowCaptionDivider"] = new SolidColorBrush(palette["Muted"], 0.7);
        Resources["ModalScrimBrush"] = Brush.Parse(theme.Dark ? "#9905080E" : "#80263044");
        Resources["PacketTreeHover"] = new SolidColorBrush(palette["Hover"], 0.6);
        Resources["PacketTreeSelection"] = new SolidColorBrush(palette["Selection"], 0.6);
        Resources["FilterGroupSurface"] = signal ? Resources["Canvas"] : Resources["Surface"];
        Resources["FilterInputSurface"] = signal ? Resources["SearchField"] : Resources["Surface"];
        Resources["FilterPrimary"] = signal ? new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new(Color.Parse("#2BD9EC"), 0), new(Color.Parse("#4D8DFF"), 1) }
        } : Resources["Accent"];
        Resources["BrandBackground"] = studio ? Brush.Parse("#233C63") : Resources[modern ? "LogoInk" : "FilterPrimary"];
        Resources["FilterStatus1"] = Resources["Muted"];
        Resources["FilterStatus3"] = signal ? Brush.Parse("#79AAFF") : Resources["Accent"];
        Resources["FilterGroupAccent"] = signal ? Brush.Parse("#A89AFF") : Resources["Accent"];
        Resources["InspectorSearchMatch"] = signal
            ? Resources["HighlightAmber"]
            : Brush.Parse(theme.Dark ? "#49371A" : "#FFE39B");
        Resources["ComparisonJsonString"] = theme.Key is "Harbor" or "Signal"
            ? Brush.Parse("#F7BF8B")
            : Resources["JsonString"];
        // Compose both shades against the editor surface so the fragment stays distinct from the row.
        byte rowStrength = theme.Key switch { "GrayMedium" => 23, "Meadow" => 38, _ => 42 };
        byte fragmentStrength = theme.Key == "GrayMedium" ? (byte)59 : (byte)84;
        SetComparisonColors("Removed", palette["Error"]);
        SetComparisonColors("Added", palette["SocketOutgoing"]);

        void SetComparisonColors(string side, Color hue)
        {
            SolidColorBrush Tint(byte strength) => new(JournalColorPaint.Blend(palette["Surface"],
                Color.FromArgb(strength, hue.R, hue.G, hue.B)));
            Resources[$"Comparison{side}Row"] = Tint(rowStrength);
            Resources[$"Comparison{side}Fragment"] = Tint(fragmentStrength);
        }
        var secondary = studio || modern ? palette["Ink"] : signal ? palette["Muted"] :
            theme.Dark ? Color.FromArgb(155, 255, 255, 255) : Color.Parse("#52555D");
        Resources["JournalText"] = new SolidColorBrush(secondary);
        Resources["JournalDivider"] = modern ? Resources["Line"] : Brush.Parse(signal ? "#80243049" : theme.Dark ? "#13FFFFFF" : "#18000000");
        Resources["JournalHighlight"] = modern ? Resources["Selection"] : Brush.Parse(studio ? "#CFE1FF" : signal ? "#244D8DFF" : theme.Dark ? "#300A84FF" : "#201272BC");
        Resources["JournalOutline"] = modern ? Resources["Accent"] : Brush.Parse(signal ? "#784D8DFF" : theme.Dark ? "#A30A84FF" : "#A31272BC");
        JournalFormat.ApplyPalette(theme.Dark, secondary, modern);
        SetAndRaise(CurrentThemeKeyProperty, ref currentThemeKey, theme.Key);
    }
}
