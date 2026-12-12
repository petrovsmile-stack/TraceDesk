using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class JournalColorRulesWindow
{
    private sealed record ModeChoice(JournalColorMode Mode, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly ModeChoice[] HighlightModes =
    [
        new(JournalColorMode.RowAndMarker, "Фон и полоса"),
        new(JournalColorMode.RowBackground, "Фон строки"),
        new(JournalColorMode.LeftMarker, "Полоса слева"),
        new(JournalColorMode.CellBackground, "Фон ячеек"),
        new(JournalColorMode.CellText, "Цвет текста")
    ];

    private ComboBox BuildModePicker(JournalColorRule rule, SolidColorBrush swatch, SolidColorBrush textColor)
    {
        const string cellScope = "Фон ячеек и цвет текста применяются к видимым колонкам URL, Путь и Алиас. " +
            "Если они скрыты, включите нужную колонку в журнале.";
        var picker = new ComboBox
        {
            Name = "JournalColorMode", ItemsSource = HighlightModes,
            SelectedIndex = Array.FindIndex(HighlightModes, choice => choice.Mode == rule.EffectiveMode),
            ItemTemplate = new FuncDataTemplate<ModeChoice>((choice, _) =>
                choice != null ? Row(ModeSample(choice.Mode, choice.Mode == JournalColorMode.CellText ? textColor : swatch), Label(choice.Label)) : null)
        };
        var preview = new Border { Name = "JournalColorPreview", Padding = new Thickness(0, 3) };
        preview.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Surface"));
        preview.AttachedToVisualTree += (_, _) =>
        {
            if (picker.SelectedItem is ModeChoice choice)
                preview.Child = PreviewRow(choice.Mode, swatch.Color);
        };
        ToolTip.SetTip(picker, new StackPanel
        {
            MaxWidth = 320, Spacing = 6,
            Children = { preview, new TextBlock { Text = cellScope, TextWrapping = TextWrapping.Wrap } }
        });
        AutomationProperties.SetHelpText(picker, cellScope);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is not ModeChoice choice || Selected is not { } current || current.Id != rule.Id) return;
            rules[selectedIndex] = current with { Mode = choice.Mode };
            refreshPalette?.Invoke();
            UpdateSave();
        };
        return picker;
    }

    private Grid PreviewRow(JournalColorMode mode, Color color)
    {
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
        var tint = new SolidColorBrush(JournalColorPaint.Tint(color, ActualThemeVariant == ThemeVariant.Dark));
        if (mode is JournalColorMode.RowAndMarker or JournalColorMode.RowBackground)
            row.Background = tint;
        if (mode is JournalColorMode.RowAndMarker or JournalColorMode.LeftMarker)
            row.Children.Add(new Border { Background = new SolidColorBrush(color), Width = 3, HorizontalAlignment = HorizontalAlignment.Left });

        string[] columns = ["GET", "/api/orders/42", "200"];
        for (int i = 0; i < columns.Length; i++)
        {
            var text = Label(columns[i]);
            if (i == 1 && mode == JournalColorMode.CellText)
            {
                text.Foreground = new SolidColorBrush(JournalColorPaint.EndpointColor(color, ActualThemeVariant == ThemeVariant.Dark));
                text.FontWeight = JournalColorPaint.EndpointWeight;
            }
            else text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Ink"));
            Add(row, new Border
            {
                Padding = new Thickness(9, 4), Child = text,
                Background = i == 1 && mode == JournalColorMode.CellBackground ? tint : null
            }, 0, i);
        }
        return row;
    }

    private static Border ModeSample(JournalColorMode mode, IBrush swatch)
    {
        var sample = new Grid { ColumnDefinitions = new("*,*,*,*"), IsHitTestVisible = false };
        if (mode is JournalColorMode.RowAndMarker or JournalColorMode.RowBackground)
            sample.Children.Add(new Border { Background = swatch, Opacity = .38, [Grid.ColumnSpanProperty] = 4 });

        for (int i = 0; i < 4; i++)
        {
            bool endpoint = i < 3;
            if (endpoint && mode == JournalColorMode.CellBackground)
                Add(sample, new Border { Background = swatch, Opacity = .38 }, 0, i);
            if (endpoint && mode == JournalColorMode.CellText)
            {
                var letters = new TextBlock
                {
                    Text = "Aa", Foreground = swatch, FontSize = 9,
                    FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Add(sample, letters, 0, i);
            }
            else
            {
                var dash = new Border
                {
                    Width = 8, Height = 2, CornerRadius = new(1),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                dash.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Muted"));
                Add(sample, dash, 0, i);
            }
        }

        if (mode is JournalColorMode.RowAndMarker or JournalColorMode.LeftMarker)
            sample.Children.Add(new Border { Background = swatch, Width = 3, HorizontalAlignment = HorizontalAlignment.Left });

        var frame = new Border
        {
            Width = 72, Height = 18, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new(3), BorderThickness = new(1), Child = sample, ClipToBounds = true
        };
        frame.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Line"));
        AutomationProperties.SetAccessibilityView(frame, AccessibilityView.Raw);
        return frame;
    }
}
