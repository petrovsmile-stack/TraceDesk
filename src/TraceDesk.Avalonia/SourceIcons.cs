using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class SourceIcons : AvaloniaObject
{
    public static readonly AttachedProperty<Control?> SymbolProperty =
        AvaloniaProperty.RegisterAttached<SourceIcons, CheckBox, Control?>("Symbol");

    public static Control? GetSymbol(CheckBox choice) => choice.GetValue(SymbolProperty);
    public static void SetSymbol(CheckBox choice, Control? symbol) => choice.SetValue(SymbolProperty, symbol);

    internal static Control? ForApplication(JournalSource source)
    {
        if (source.IsFile) return null;
        if (source.Name.Length == 0) return Glyph("Help");

        var name = source.Name[(source.Name.AsSpan().LastIndexOfAny('/', '\\') + 1)..].Trim().ToLowerInvariant();
        if (name.EndsWith(".exe", StringComparison.Ordinal)) name = name[..^4];
        return name switch
        {
            "brave" or "brave-browser" or "brave browser" or "brave browser helper" => Logo("brave"),
            "chrome" or "google-chrome" or "google-chrome-stable" or "google chrome" or "google chrome helper" => Logo("chrome"),
            "chromium" or "chromium-browser" or "chromium helper" => Logo("chromium"),
            "edge" or "msedge" or "microsoftedge" or "microsoft-edge" or "microsoft-edge-stable" or
                "microsoft edge" or "microsoft edge helper" => Logo("edge"),
            "firefox" or "firefox-bin" or "firefox-esr" or "mozilla firefox" => Logo("firefox"),
            "opera" or "opera helper" => Logo("opera"),
            "safari" => Logo("safari"),
            "tor browser" or "tor-browser" or "torbrowser" => Logo("tor"),
            "vivaldi" or "vivaldi-bin" or "vivaldi-stable" or "vivaldi helper" => Logo("vivaldi"),
            "browser" or "yandex" or "yandexbrowser" or "yandex-browser" or "yandex_browser" or
                "yandex browser" or "яндекс браузер" or "яндекс.браузер" => Logo("yandex"),
            "tracedesk" or "tracedesk.avalonia" => Logo("tracedesk"),
            "system" or "svchost" or "services" or "lsass" or "wininit" or "winlogon" or "csrss" or "smss" or
                "explorer" or "dwm" or "sihost" or "conhost" or "dllhost" or "rundll32" or "taskhostw" or
                "runtimebroker" or "backgroundtaskhost" or "spoolsv" or "wmiprvse" or "msmpeng" or "searchindexer" or
                "systemd" or "systemd-resolve" or "systemd-resolved" or "launchd" or "nsurlsessiond" or
                "mdnsresponder" => Glyph("SystemProcess"),
            "android" or "ios" => Glyph("Phone"),
            _ => Glyph("Applications")
        };
    }

    internal static IconGlyph Glyph(string kind, int size = 15)
    {
        var glyph = new IconGlyph { Kind = kind, Width = size, Height = size };
        glyph.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension("SideInk"));
        return glyph;
    }

    // The sidebar rebuilds rows on selection changes. Only the bitmaps can be shared.
    private static readonly Dictionary<string, Bitmap> Logos = [];

    private static Image Logo(string name)
    {
        if (!Logos.TryGetValue(name, out var bitmap))
        {
            var resource = name == "tracedesk" ? "TraceDesk.WindowIcon" : $"TraceDesk.Browser.{name}";
            using var stream = typeof(SourceIcons).Assembly.GetManifestResourceStream(resource)!;
            Logos[name] = bitmap = new Bitmap(stream);
        }
        var image = new Image { Width = 16, Height = 16, Source = bitmap };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }
}
