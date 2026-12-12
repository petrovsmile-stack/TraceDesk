using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class JournalColorRulesWindow
{
    private const int PaletteColumns = 5;

    private Button BuildColorPicker(string value, SolidColorBrush textColor, Action<string> change)
    {
        int selected = Array.FindIndex(palette, choice => choice.Value.Equals(value, StringComparison.OrdinalIgnoreCase));
        var chip = Swatch();
        chip.Name = "JournalColorSelectedSwatch";
        chip.Width = 22;
        chip.Height = 16;
        var picker = new Button
        {
            Name = "JournalColorRuleSwatch", Classes = { "tool" }, HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel
            {
                LastChildFill = false,
                Children = { chip, new IconGlyph { Kind = "ChevronDown", Width = 12, Height = 12, [DockPanel.DockProperty] = Dock.Right } }
            }
        };
        var swatches = new UniformGrid { Name = "JournalColorPalette", Columns = PaletteColumns, ColumnSpacing = 4, RowSpacing = 4 };
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight, Content = swatches };
        picker.Flyout = flyout;
        var samples = new List<(Border Swatch, IconGlyph Mark)>(palette.Length);
        for (int i = 0; i < palette.Length; i++)
        {
            int index = i;
            var (name, color) = palette[index];
            var sample = Swatch();
            sample.Width = 23;
            sample.Height = 20;
            var mark = new IconGlyph
            {
                Kind = "Check", Width = 14, Height = 14,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            samples.Add((sample, mark));
            sample.Child = mark;
            var option = new Button
            {
                Content = sample, Classes = { "tool" }, Width = 34, Height = 32, Padding = new(4),
                FocusAdorner = new FuncTemplate<Control>(() =>
                {
                    var outline = new Border { CornerRadius = new(5), BorderThickness = new(2), IsHitTestVisible = false };
                    outline.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Focus"));
                    return outline;
                })
            };
            AutomationProperties.SetName(option, name);
            ToolTip.SetTip(option, name);
            option.Click += (_, _) =>
            {
                if (selected != index)
                {
                    selected = index;
                    change(color);
                    UpdateSelection();
                }
                flyout.Hide();
                picker.Focus(NavigationMethod.Tab);
            };
            swatches.Children.Add(option);
        }

        flyout.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (flyout.IsOpen) swatches.Children[Math.Max(0, selected)].Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Input);
        swatches.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                flyout.Hide();
                picker.Focus(NavigationMethod.Tab);
                return;
            }

            int index = e.Source is Control source ? swatches.Children.IndexOf(source) : -1;
            if (index < 0) return;
            int next = e.Key switch
            {
                Key.Left when index % PaletteColumns > 0 => index - 1,
                Key.Right when index % PaletteColumns < PaletteColumns - 1 => index + 1,
                Key.Up => index - PaletteColumns,
                Key.Down => index + PaletteColumns,
                _ => index
            };
            if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
            e.Handled = true;
            if ((uint)next < (uint)swatches.Children.Count) swatches.Children[next].Focus(NavigationMethod.Tab);
        }, RoutingStrategies.Tunnel);
        refreshPalette = UpdateSelection;
        UpdateSelection();
        return picker;

        void UpdateSelection()
        {
            if (Selected is not { } rule) return;
            textColor.Color = JournalColorPaint.SwatchColor(rule.Color, JournalColorMode.CellText);
            for (int i = 0; i < samples.Count; i++)
            {
                var (sample, mark) = samples[i];
                var paint = JournalColorPaint.SwatchColor(palette[i].Value, rule.EffectiveMode);
                sample.Background = new SolidColorBrush(paint);
                mark.IsVisible = i == selected;
                mark.Foreground = JournalColorPaint.Contrast(paint, Colors.White) > JournalColorPaint.Contrast(paint, Colors.Black)
                    ? Brushes.White : Brushes.Black;
                AutomationProperties.SetItemStatus(swatches.Children[i], i == selected ? "Выбран" : null);
            }
            if (selected < 0) return;
            string name = palette[selected].Name;
            chip.Background = samples[selected].Swatch.Background;
            ruleControls[rule.Id].Swatch.Background = chip.Background;
            AutomationProperties.SetItemStatus(picker, name);
            ToolTip.SetTip(picker, name);
        }
    }
}
