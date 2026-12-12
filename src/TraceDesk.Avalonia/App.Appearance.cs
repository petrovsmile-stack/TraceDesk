using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;

namespace TraceDesk.Avalonia;

internal sealed record AppearanceSettings(string Font = "Системный", string CodeFont = "Системный",
    int FontSize = 13, int Scale = 100)
{
    internal static readonly int[] FontSizes = [11, 12, 13, 14, 15, 16, 18, 20];
    internal static readonly int[] Scales = [80, 90, 100, 110, 125, 150];
    internal const string SystemFont = "Системный";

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
    private int interfaceFontSize = 13;

    private void SetJournalMetrics(int size, bool studio)
    {
        Resources["GridFontSize"] = (double)(studio ? size : size - 1);
        Resources["JournalRowHeight"] = (double)size + (studio ? 18 : 11);
        Resources["JournalHeaderHeight"] = (double)size + (studio ? 20 : 13);
    }

    internal void ApplyAppearance(AppearanceSettings settings)
    {
        int size = AppearanceSettings.FontSizes.Contains(settings.FontSize) ? settings.FontSize : 13;
        Resources["UiFont"] = ResolveFont(settings.Font, code: false);
        Resources["CodeFont"] = ResolveFont(settings.CodeFont, code: true);
        Resources["UiFontSize"] = (double)size;
        Resources["SourceHeadingSize"] = size + 1d;
        interfaceFontSize = size;
        SetJournalMetrics(size, CurrentThemeKey == "Studio");
        Resources["SecondaryFontSize"] = Math.Max(11d, size - 1);
        Resources["CodeFontSize"] = (double)size;
        interfaceScale = AppearanceSettings.Scales.Contains(settings.Scale) ? settings.Scale / 100d : 1;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (var window in desktop.Windows) ScaleContent(window);
    }

    private static FontFamily ResolveFont(string name, bool code)
    {
        if (name != AppearanceSettings.SystemFont && AppearanceSettings.IsInstalled(name))
            return new FontFamily(name);
        return code ? new FontFamily("Consolas, Menlo, monospace") : FontFamily.Default;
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
