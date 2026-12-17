using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;

namespace TraceDesk.Avalonia;

internal sealed record AppearanceSettings(string Font = "Системный", string CodeFont = "Системный",
    int FontSize = 13, int Scale = 100, bool Compact = false, IconStyle IconStyle = IconStyle.Outline)
{
    internal static readonly int[] FontSizes = [11, 12, 13, 14, 15, 16, 18, 20];
    internal static readonly int[] Scales = [80, 90, 100, 110, 125, 150];
    internal const string SystemFont = "Системный";

    internal AppearanceSettings Normalize() => this with
    {
        FontSize = FontSizes.Contains(FontSize) ? FontSize : 13,
        Scale = Scales.Contains(Scale) ? Scale : 100,
        IconStyle = Enum.IsDefined(IconStyle) ? IconStyle : IconStyle.Outline
    };

    internal static bool IsInstalled(string name) =>
        FontManager.Current.SystemFonts.Any(font => string.Equals(font.Name, name, StringComparison.OrdinalIgnoreCase));

    internal static string[] Fonts(bool code) => [SystemFont, "DejaVu Sans Mono", "Monaco", .. (code
        ? new[] { "Cascadia Mono", "Consolas", "Menlo", "Liberation Mono", "Courier New" }
        : new[] { "Inter", "Segoe UI", "Arial", "Tahoma", "Helvetica Neue", "Noto Sans", "DejaVu Sans", "Liberation Sans" })
        .Where(IsInstalled)];
}

public sealed partial class App
{
    private double interfaceScale = 1;

    private void SetJournalMetrics(int size, bool compact)
    {
        Resources["GridFontSize"] = (double)size;
        double rowHeight = size + (compact ? 11d : 18d);
        Resources["JournalRowHeight"] = rowHeight;
        Resources["JournalHeaderHeight"] = rowHeight + 2;
        Resources["FeedRowHeight"] = 2d * size + (compact ? 25 : 33);
        Resources["FeedInsets"] = new Thickness(10, compact ? 2 : 6);
        Resources["JournalToolbarHeight"] = compact ? 44d : 54d;
        Resources["JournalSearchHeight"] = compact ? 28d : 32d;
        Resources["BrandTitleSize"] = compact ? 14d : 18d;
        Resources["BrandMarkSize"] = compact ? 12d : 14d;
        Resources["BrandWaveSize"] = compact ? 10d : 12d;
        Resources["SourceHeadingSize"] = size + 1d;
        double caption = 35 + size * 4;
        Resources["PacketTabMargin"] = new Thickness(caption, 2, 34, 2);
        Resources["PacketTreeTabMargin"] = new Thickness(caption, 2, 62, 2);
        Resources["PacketSocketTabMargin"] = new Thickness(caption, 2, 152, 2);
    }

    internal void ApplyAppearance(AppearanceSettings settings)
    {
        settings = settings.Normalize();
        int size = settings.FontSize;
        Resources["IconStyle"] = settings.IconStyle;
        Resources["UiFont"] = ResolveFont(settings.Font, code: false);
        Resources["CodeFont"] = ResolveFont(settings.CodeFont, code: true);
        Resources["UiFontSize"] = (double)size;
        SetJournalMetrics(size, settings.Compact);
        Resources["SecondaryFontSize"] = Math.Max(11d, size - 1);
        Resources["CodeFontSize"] = (double)size;
        interfaceScale = settings.Scale / 100d;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (var window in desktop.Windows) ScaleContent(window);
    }

    private static FontFamily ResolveFont(string name, bool code)
    {
        if (name != AppearanceSettings.SystemFont && AppearanceSettings.IsInstalled(name))
            return new FontFamily(name);
        if (code) return new FontFamily("Consolas, Menlo, monospace");
        return OperatingSystem.IsWindows() ? new FontFamily("Segoe UI") : FontFamily.Default;
    }

    private void ScaleContent(Window window)
    {
        if (window.Content is not Control content) return;
        LayoutTransformControl layout;
        if (content is WindowChrome chrome) layout = chrome.Body;
        else if (content is LayoutTransformControl { Tag: "TraceDeskInterfaceScale" } existing) layout = existing;
        else
        {
            window.Content = null;
            layout = new LayoutTransformControl { Child = content, Tag = "TraceDeskInterfaceScale" };
            window.Content = layout;
        }
        layout.LayoutTransform = new ScaleTransform(interfaceScale, interfaceScale);
        if (OperatingSystem.IsWindows() && window is MainWindow main) main.UpdateCaptionHeightHint(interfaceScale);
    }
}
