using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text.Json.Serialization;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private sealed record JournalToolbarButtons(bool Hosts, bool Steps, bool Palette, bool Colors, bool Layout, bool View)
    {
        internal static JournalToolbarButtons Default(bool separate) => new(true, true, separate, separate, separate, separate);
    }

    private sealed record JournalToolbarSettings
    {
        public bool SeparateRow { get; init; }
        public JournalToolbarButtons Inline { get; init; } = JournalToolbarButtons.Default(false);
        public JournalToolbarButtons Separate { get; init; } = JournalToolbarButtons.Default(true);

        [JsonIgnore]
        public JournalToolbarButtons Buttons => (SeparateRow ? Separate : Inline) ?? JournalToolbarButtons.Default(SeparateRow);

        internal JournalToolbarSettings WithButtons(JournalToolbarButtons buttons) =>
            SeparateRow ? this with { Separate = buttons } : this with { Inline = buttons };
    }

    // Keep the draft out of journal-ui.json even when other journal preferences are saved.
    private JournalToolbarSettings? toolbarPreview;
    private JournalToolbarSettings CurrentToolbarSettings => toolbarPreview ?? journalConfig.Toolbar;

    private void EndToolbarPreview()
    {
        if (toolbarPreview == null) return;
        toolbarPreview = null;
        ApplyJournalToolbarLayout();
    }

    private async Task OpenToolbarSettings()
    {
        var showing = ShowSettingsWindow(SettingsPage.Journal);
        if (settingsWindow is { } dialog)
            Dispatcher.UIThread.Post(() =>
            {
                if (!dialog.IsVisible) return;
                var toolbar = dialog.GetVisualDescendants().OfType<StackPanel>()
                    .FirstOrDefault(p => p.Name == "JournalToolbarSettings");
                toolbar?.GetVisualDescendants().OfType<RadioButton>().FirstOrDefault(b => b.IsChecked == true)?.Focus();
                toolbar?.BringIntoView();
            }, DispatcherPriority.Loaded);
        await showing;
    }

    private StackPanel CreateToolbarSettings(Action refreshDraft)
    {
        var panel = new StackPanel { Name = "JournalToolbarSettings", Spacing = 6 };
        var placement = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 8 };
        var inline = Mode("ToolbarInline", "В панели", false);
        var separate = Mode("ToolbarSeparate", "Отдельной строкой", true);
        Add(placement, inline, 0);
        Add(placement, separate, 0, 1);
        var reset = Button("По умолчанию", null);
        reset.Name = "ToolbarDefaults";
        ToolTip.SetTip(reset, "Восстановить кнопки выбранного режима");
        var heading = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        Add(heading, SettingsHeading("Панель инструментов"), 0);
        Add(heading, reset, 0, 1);
        panel.Children.Add(heading);
        panel.Children.Add(GroupHeading("Расположение фильтров"));
        panel.Children.Add(placement);
        panel.Children.Add(GroupHeading("Кнопки для выбранного режима"));

        var hosts = Switch("Hosts", "Кнопка панели хостов");
        var steps = Switch("Steps", "Шаги воспроизведения");
        var palette = Switch("Palette", "Цвет строк журнала");
        var colors = Switch("Colors", "Быстрые переключатели подсветки");
        var layout = Switch("Layout", "Расположение инспектора");
        var view = Switch("View", "Представление журнала");
        bool updating = false;
        Display(CurrentToolbarSettings);
        reset.Click += (_, _) => Preview(CurrentToolbarSettings.WithButtons(
            JournalToolbarButtons.Default(CurrentToolbarSettings.SeparateRow)));
        inline.IsCheckedChanged += (_, _) => SelectMode(inline, false);
        separate.IsCheckedChanged += (_, _) => SelectMode(separate, true);
        foreach (var toggle in new[] { hosts, steps, palette, colors, layout, view })
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (updating) return;
                Preview(CurrentToolbarSettings.WithButtons(new(hosts.IsChecked == true, steps.IsChecked == true,
                    palette.IsChecked == true, colors.IsChecked == true, layout.IsChecked == true, view.IsChecked == true)));
            };
        return panel;

        void SelectMode(RadioButton choice, bool secondRow)
        {
            if (!updating && choice.IsChecked == true) Preview(CurrentToolbarSettings with { SeparateRow = secondRow });
        }

        void Preview(JournalToolbarSettings value)
        {
            toolbarPreview = value;
            Display(value);
            ApplyJournalToolbarLayout();
            refreshDraft();
        }

        void Display(JournalToolbarSettings value)
        {
            updating = true;
            (value.SeparateRow ? separate : inline).IsChecked = true;
            var buttons = value.Buttons;
            hosts.IsChecked = buttons.Hosts;
            steps.IsChecked = buttons.Steps;
            palette.IsChecked = buttons.Palette;
            colors.IsChecked = buttons.Colors;
            layout.IsChecked = buttons.Layout;
            view.IsChecked = buttons.View;
            reset.IsEnabled = buttons != JournalToolbarButtons.Default(value.SeparateRow);
            updating = false;
        }

        static TextBlock GroupHeading(string title) => new()
        {
            Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        };

        ToggleSwitch Switch(string id, string title)
        {
            var toggle = new ToggleSwitch
            {
                Name = "ToolbarShow" + id, OnContent = null, OffContent = null,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(toggle, title);
            var line = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
            var label = Label(title);
            label.TextWrapping = TextWrapping.Wrap;
            Add(line, label, 0);
            Add(line, toggle, 0, 1);
            panel.Children.Add(line);
            return toggle;
        }

        static RadioButton Mode(string id, string title, bool separate)
        {
            var diagram = new PathIcon
            {
                Width = 27, Height = 18, Data = StreamGeometry.Parse(
                    "M0 0H30V20H0Z M1.5 1.5V18.5H28.5V1.5Z M4 15H20V16.5H4Z " +
                    (separate ? "M4 4H26V5.5H4Z M4 9H10V12H4Z M12 9H18V12H12Z M20 9H26V12H20Z" :
                        "M4 4H11V6H4Z M13 4H19V7H13Z M21 4H26V7H21Z M4 10H26V11.5H4Z"))
            };
            var text = Label(title);
            text.TextWrapping = TextWrapping.Wrap;
            var content = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            Add(content, diagram, 0);
            Add(content, text, 0, 1);
            var choice = new RadioButton
            {
                Name = id, GroupName = "JournalToolbarPlacement", Content = content, Classes = { "view" },
                Padding = new Thickness(6, 8), HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(choice, title);
            return choice;
        }
    }
}
