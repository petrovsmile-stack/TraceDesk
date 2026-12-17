using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private void ApplyTheme(string key)
    {
        ((App)Application.Current!).ApplyTheme(key);
        UpdateCaptureStatus();
        comparisonPage?.UpdatePalette();
    }

    private void WriteTheme(string key)
    {
        string path = Path.Combine(directory, "theme.txt");
        string temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, key);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private sealed partial class SettingsWindow
    {
        private SettingsSection CreateAppearanceSection()
        {
            var app = (App)Application.Current!;
            var saved = main.journalConfig.Appearance;
            var draft = saved;
            string savedTheme = app.CurrentThemeKey;
            string draftTheme = savedTheme;
            var theme = Choices(App.Themes.Select(t => t.Label).ToArray(),
                App.Themes.First(t => t.Key == savedTheme).Label, "Тема оформления");
            theme.Name = "AppearanceTheme";
            theme.ItemTemplate = new FuncDataTemplate<string>((label, _) =>
                Row(new ThemePreview(App.Themes.First(t => t.Label == label).Key), Label(label!)));

            var compact = new ToggleSwitch
            {
                Name = "AppearanceCompact", IsChecked = saved.Compact, OffContent = null, OnContent = null,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(compact, "Компактный режим");
            AutomationProperties.SetHelpText(compact, "Уменьшает высоту строк журнала, панели инструментов и заголовка.");
            var density = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Bottom };
            Add(density, new TextBlock { Text = "Компактный режим", VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap }, 0);
            Add(density, compact, 0, 1);

            var font = FontChoices(false, saved.Font, "Шрифт интерфейса");
            var codeFont = FontChoices(true, saved.CodeFont, "Шрифт текста запросов");
            var sizes = AppearanceSettings.FontSizes;
            var scales = AppearanceSettings.Scales;
            var size = Choices(sizes.Select(v => v.ToString()).ToArray(), saved.FontSize.ToString(), "Размер шрифта");
            var scale = Choices(scales.Select(v => $"{v} %").ToArray(), $"{saved.Scale} %", "Масштаб интерфейса");
            font.Name = "AppearanceFont";
            codeFont.Name = "AppearanceCodeFont";
            size.Name = "AppearanceFontSize";
            scale.Name = "AppearanceScale";
            var missingFont = Note();
            UpdateFontNote();
            var cards = new StackPanel { Spacing = 6 };
            foreach (var (style, title) in new[]
            {
                (IconStyle.Outline, "Контуры"), (IconStyle.Color, "Цветные")
            })
            {
                var radio = IconChoice(style, title);
                radio.IsChecked = style == saved.IconStyle;
                radio.IsCheckedChanged += (_, _) =>
                {
                    if (radio.IsChecked == true) Preview(draft with { IconStyle = style });
                };
                cards.Children.Add(radio);
            }

            var panel = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    AppearanceRow(Field("Тема оформления", theme), density),
                    SettingsHeading("Стиль иконок"), cards,
                    AppearanceRow(Field("Шрифт интерфейса", font), Field("Шрифт текста запросов", codeFont)),
                    missingFont,
                    AppearanceRow(Field("Размер шрифта", size), Field("Масштаб интерфейса", scale))
                }
            };
            theme.SelectionChanged += (_, _) =>
            {
                if (theme.SelectedIndex < 0) return;
                draftTheme = App.Themes[theme.SelectedIndex].Key;
                main.ApplyTheme(draftTheme);
            };
            compact.IsCheckedChanged += (_, _) => Preview(draft with { Compact = compact.IsChecked == true });
            font.SelectionChanged += (_, _) => UpdateFonts();
            codeFont.SelectionChanged += (_, _) => UpdateFonts();
            size.SelectionChanged += (_, _) =>
            {
                if (size.SelectedIndex >= 0) Preview(draft with { FontSize = sizes[size.SelectedIndex] });
            };
            scale.SelectionChanged += (_, _) =>
            {
                if (scale.SelectedIndex >= 0) Preview(draft with { Scale = scales[scale.SelectedIndex] });
            };
            Closed += (_, _) =>
            {
                if (draftTheme != savedTheme) main.ApplyTheme(savedTheme);
                if (draft != saved) app.ApplyAppearance(saved);
            };
            return new(panel, () => draft != saved || draftTheme != savedTheme, () => true, Save, theme);

            void Preview(AppearanceSettings next)
            {
                if (draft == next) return;
                draft = next;
                app.ApplyAppearance(draft);
            }

            static ComboBox FontChoices(bool code, string current, string title)
            {
                var choices = AppearanceSettings.Fonts(code);
                return Choices(choices.Contains(current) ? choices : [.. choices, current], current, title);
            }

            void UpdateFonts()
            {
                if (font.SelectedItem is not string ui || codeFont.SelectedItem is not string code) return;
                Preview(draft with { Font = ui, CodeFont = code });
                UpdateFontNote();
            }

            void UpdateFontNote()
            {
                var missing = new[] { draft.Font, draft.CodeFont }
                    .Where(name => name != AppearanceSettings.SystemFont && !AppearanceSettings.IsInstalled(name)).Distinct().ToArray();
                missingFont.IsVisible = missing.Length > 0;
                missingFont.Text = $"Установите {string.Join(", ", missing)} в системе. Пока используется шрифт по умолчанию.";
            }

            void Save()
            {
                // Merge into the latest configuration so edits on other pages survive.
                if (draftTheme != savedTheme) main.WriteTheme(draftTheme);
                try
                {
                    if (draft != saved)
                    {
                        var next = main.journalConfig with { Appearance = draft };
                        main.WriteJournalConfiguration(next);
                        main.journalConfig = next;
                    }
                }
                catch
                {
                    if (draftTheme != savedTheme) main.WriteTheme(savedTheme);
                    throw;
                }
                savedTheme = draftTheme;
                saved = draft;
            }
        }

        private static Grid AppearanceRow(Control left, Control right)
        {
            var grid = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 18 };
            Add(grid, left, 0);
            Add(grid, right, 0, 1);
            grid.SizeChanged += (_, e) =>
            {
                bool stacked = e.NewSize.Width < Math.Max(390, grid.GetValue(FontSizeProperty) * 24);
                Grid.SetColumnSpan(left, stacked ? 2 : 1);
                Grid.SetColumnSpan(right, stacked ? 2 : 1);
                Grid.SetRow(right, stacked ? 1 : 0);
                Grid.SetColumn(right, stacked ? 0 : 1);
                grid.RowSpacing = stacked ? 8 : 0;
            };
            return grid;
        }

        private static RadioButton IconChoice(IconStyle style, string title)
        {
            var row = new Grid { ColumnDefinitions = new("3*,7*"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 12 };
            var label = Label(title);
            label.TextWrapping = TextWrapping.Wrap;
            Add(row, label, 0);
            var samples = new UniformGrid { Columns = 8, MaxWidth = 376, HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var kind in new[] { "Play", "Clear", "Search", "Filter", "TwoColumns", "Folder", "Settings", "Lock" })
                samples.Children.Add(new IconGlyph { Kind = kind, IconStyle = style, Width = 20, Height = 20,
                    HorizontalAlignment = HorizontalAlignment.Center });
            Add(row, samples, 0, 1);
            row.SizeChanged += (_, e) =>
            {
                bool stacked = e.NewSize.Width < Math.Max(330, label.FontSize * 27);
                Grid.SetColumnSpan(label, stacked ? 2 : 1);
                Grid.SetColumnSpan(samples, stacked ? 2 : 1);
                Grid.SetRow(samples, stacked ? 1 : 0);
                Grid.SetColumn(samples, stacked ? 0 : 1);
                samples.Columns = e.NewSize.Width < 208 ? 4 : 8;
                row.RowSpacing = stacked ? 6 : 0;
            };
            var radio = new RadioButton
            {
                Name = "IconStyle" + style, GroupName = "AppearanceIconStyle",
                Classes = { "iconChoice" }, Content = row
            };
            AutomationProperties.SetName(radio, title);
            return radio;
        }
    }
}
