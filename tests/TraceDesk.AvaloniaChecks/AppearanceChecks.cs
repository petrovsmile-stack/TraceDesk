using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using static SettingsChecks;

internal static class AppearanceChecks
{
    internal static void ToggleCompact(MainWindow owner, Action<Func<bool>> wait)
    {
        var dialog = Open(owner, "SettingsAppearance");
        var compact = Get<ToggleSwitch>(dialog, "AppearanceCompact");
        compact.IsChecked = compact.IsChecked != true;
        Press(dialog, "Сохранить");
        wait(() => !dialog.IsVisible && owner.IsEnabled);
    }

    internal static void Run(MainWindow owner, string profile, Action<Func<bool>> wait, string? shots)
    {
        string themePath = Path.Combine(profile, "theme.txt");
        string journalPath = Path.Combine(profile, "journal-ui.json");
        AppearanceSettings ReadAppearance()
        {
            if (!File.Exists(journalPath)) return new();
            using var config = JsonDocument.Parse(File.ReadAllText(journalPath));
            return config.RootElement.GetProperty("Appearance").Deserialize<AppearanceSettings>()!;
        }
        void Capture(Window window, string name)
        {
            if (shots == null) return;
            Directory.CreateDirectory(shots);
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, $"appearance-{name}.png"));
        }

        var app = (App)Application.Current!;
        var icon = owner.FindControl<IconGlyph>("HostToggleIcon")!;
        var grid = owner.FindControl<DataGrid>("Journal")!;
        var themes = owner.FindControl<MenuItem>("ThemeMenu")!.Items.OfType<MenuItem>().ToArray();
        int studio = Array.FindIndex(App.Themes, theme => theme.Key == "Studio");
        int harbor = Array.FindIndex(App.Themes, theme => theme.Key == "Harbor");
        themes[studio].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var dialog = Open(owner, "SettingsAppearance");
        ComboBox Choice(string name) => Get<ComboBox>(dialog, "Appearance" + name);
        RadioButton Style(IconStyle style) => Get<RadioButton>(dialog, "IconStyle" + style);
        ToggleSwitch Compact() => Get<ToggleSwitch>(dialog, "AppearanceCompact");
        var pages = Get<ComboBox>(dialog, "SettingsPagePicker");
        SettingsChecks.Check(pages.SelectedIndex == 2 && pages.SelectedItem is ComboBoxItem { Content: "Оформление" } &&
            pages.Items[1] is ComboBoxItem { Content: "Журнал" }, "Appearance follows Journal in Settings");
        SettingsChecks.Check(Choice("Theme").SelectedIndex == studio && Style(IconStyle.Outline).IsChecked == true &&
            Compact().IsChecked == false && !ButtonByLabel(dialog, "Сохранить").IsEnabled,
            "Appearance starts with the View theme and outline icons without a pending change");
        var original = ReadAppearance();
        var styles = Enum.GetValues<IconStyle>();
        SettingsChecks.Check(styles.SequenceEqual(new[] { IconStyle.Outline, IconStyle.Color }) &&
            dialog.GetVisualDescendants().OfType<RadioButton>().Count(r => r.Name?.StartsWith("IconStyle") == true) == 2,
            "Only outline and color styles are available");
        foreach (var style in styles)
        {
            Style(style).IsChecked = true;
            dialog.UpdateLayout();
            SettingsChecks.Check(icon.IconStyle == style && styles.All(option =>
                Style(option).IsChecked == (option == style)), $"{style} is the only selected style and updates existing icons");
            double? firstColumn = null;
            foreach (var option in styles)
            {
                var samples = Style(option).GetVisualDescendants().OfType<IconGlyph>().ToArray();
                SettingsChecks.Check(samples.Length == 8 && samples.All(sample => sample.IconStyle == option) &&
                    samples.All(sample => sample.IsEffectivelyVisible && sample.Bounds.Width > 0),
                    $"The {option} preview keeps its own icons when {style} is selected");
                double x = samples[0].TranslatePoint(default, dialog)!.Value.X;
                firstColumn ??= x;
                SettingsChecks.Check(Math.Abs(firstColumn.Value - x) <= 1, "The preview columns line up across styles");
            }
            Capture(dialog, style.ToString());
        }
        Choice("Theme").SelectedIndex = harbor;
        Compact().IsChecked = true;
        Choice("FontSize").SelectedIndex = Array.IndexOf(AppearanceSettings.FontSizes, 15);
        Choice("Scale").SelectedIndex = Array.IndexOf(AppearanceSettings.Scales, 110);
        Choice("Font").SelectedItem = "DejaVu Sans Mono";
        Choice("CodeFont").SelectedItem = "Monaco";
        SettingsChecks.Check(app.CurrentThemeKey == "Harbor" && grid.FontSize == 15 && grid.RowHeight == 26 &&
            ReadAppearance() == original && File.ReadAllText(themePath) == "Studio",
            "The live preview changes theme and journal metrics without writing the profile");
        Capture(dialog, "preview");
        Capture(owner, "preview-journal");
        Click(Get<Button>(dialog, "SettingsJournal"));
        SettingsChecks.Check(icon.IconStyle == IconStyle.Color && app.CurrentThemeKey == "Harbor", "Navigation keeps the draft active");
        dialog.Width = 560;
        dialog.Height = 420;
        wait(() => pages.IsVisible);
        pages.SelectedIndex = 2;
        dialog.UpdateLayout();
        SettingsChecks.Check(Style(IconStyle.Color).IsChecked == true && Compact().IsChecked == true &&
            Equals(Choice("CodeFont").SelectedItem, "Monaco") && ButtonByLabel(dialog, "Сохранить").IsEnabled,
            "Narrow navigation restores the pending choices");
        Capture(dialog, "narrow");
        Press(dialog, "Отмена");
        wait(() => !dialog.IsVisible && owner.IsEnabled);
        SettingsChecks.Check(icon.IconStyle == IconStyle.Outline && app.CurrentThemeKey == "Studio" && grid.FontSize == 13 &&
            grid.RowHeight == 31 && ReadAppearance() == original && File.ReadAllText(themePath) == "Studio",
            "Cancel restores the original palette, icons, metrics and profile");

        dialog = Open(owner);
        SettingsChecks.Check(Choice("Theme").SelectedIndex == studio && Style(IconStyle.Outline).IsChecked == true &&
            !ButtonByLabel(dialog, "Сохранить").IsEnabled, "Reopening returns to the last page without the canceled draft");
        Style(IconStyle.Color).IsChecked = true;
        Choice("Theme").SelectedIndex = harbor;
        Compact().IsChecked = true;
        Choice("Font").SelectedItem = "Monaco";
        Choice("CodeFont").SelectedItem = "DejaVu Sans Mono";
        Choice("FontSize").SelectedIndex = Array.IndexOf(AppearanceSettings.FontSizes, 14);
        Choice("Scale").SelectedIndex = Array.IndexOf(AppearanceSettings.Scales, 125);
        Press(dialog, "Сохранить");
        wait(() => !dialog.IsVisible && owner.IsEnabled);
        var saved = new AppearanceSettings("Monaco", "DejaVu Sans Mono", 14, 125, true, IconStyle.Color);
        SettingsChecks.Check(ReadAppearance() == saved && File.ReadAllText(themePath) == "Harbor" && icon.IconStyle == IconStyle.Color &&
            grid.RowHeight == 25 && Equals(themes[harbor].Header, "Ночная гавань (текущая)"),
            "Saving persists every setting, leaves the preview applied and updates View");
        dialog = Open(owner);
        SettingsChecks.Check(Choice("Theme").SelectedIndex == harbor && Compact().IsChecked == true &&
            Style(IconStyle.Color).IsChecked == true && !ButtonByLabel(dialog, "Сохранить").IsEnabled,
            "Settings reopens with the saved appearance");
        Style(IconStyle.Outline).IsChecked = true;
        Choice("Theme").SelectedIndex = studio;
        dialog.Close();
        wait(() => !dialog.IsVisible && owner.IsEnabled);
        SettingsChecks.Check(icon.IconStyle == IconStyle.Color && app.CurrentThemeKey == "Harbor" && ReadAppearance() == saved &&
            File.ReadAllText(themePath) == "Harbor", "Closing discards the preview and restores the last saved appearance");
        dialog = Open(owner);
        dialog.Width = dialog.MinWidth;
        dialog.Height = 520;
        wait(() => dialog.ClientSize.Width == dialog.MinWidth && Get<ComboBox>(dialog, "SettingsPagePicker").IsVisible);
        Style(IconStyle.Outline).IsChecked = true;
        Capture(dialog, "minimum");
        dialog.Activate();
        Style(IconStyle.Outline).Focus();
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        wait(() => !dialog.IsVisible && owner.IsEnabled);
        SettingsChecks.Check(icon.IconStyle == IconStyle.Color && ReadAppearance() == saved,
            "Escape discards the preview at minimum window width");
        CheckProfile("legacy", """{"Appearance":{"FontSize":16,"Compact":true,"Scale":90}}""",
            new AppearanceSettings(FontSize: 16, Scale: 90, Compact: true));
        CheckProfile("classic", """{"Appearance":{"IconStyle":0,"Scale":110}}""", new AppearanceSettings(Scale: 110));
        CheckProfile("solid", """{"Appearance":{"IconStyle":2,"Compact":true}}""", new AppearanceSettings(Compact: true));
        CheckProfile("color", """{"Appearance":{"IconStyle":3}}""", new AppearanceSettings(IconStyle: IconStyle.Color));
        CheckProfile("reloaded", File.ReadAllText(journalPath), saved);
        Console.WriteLine("PASS appearance preview, navigation, cancel, save, reopen, close and profile compatibility");

        void CheckProfile(string name, string json, AppearanceSettings expected)
        {
            var directory = Directory.CreateDirectory(Path.Combine(profile, name));
            File.WriteAllText(Path.Combine(directory.FullName, "journal-ui.json"), json);
            var window = new MainWindow(directory.FullName, null);
            window.Show();
            try
            {
                var journal = window.FindControl<DataGrid>("Journal")!;
                var layout = window.Content is WindowChrome chrome ? chrome.Body : (LayoutTransformControl)window.Content!;
                SettingsChecks.Check(window.FindControl<IconGlyph>("HostToggleIcon")!.IconStyle == expected.IconStyle &&
                    layout.LayoutTransform is ScaleTransform scale && scale.ScaleX == expected.Scale / 100d &&
                    journal.FontSize == expected.FontSize && journal.RowHeight == expected.FontSize + (expected.Compact ? 11 : 18),
                    $"A new window restores icons, scale, size and compact rows from the {name} profile");
            }
            finally
            {
                window.Close();
                wait(() => !window.IsVisible);
            }
        }
    }
}
