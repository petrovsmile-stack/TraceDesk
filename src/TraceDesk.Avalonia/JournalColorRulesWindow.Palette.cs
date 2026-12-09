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
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class JournalColorRulesWindow
{
    private const int PaletteColumns = 5;

    private Button BuildColorPicker(string value, Action<string> change)
    {
        int selected = Array.FindIndex(palette, choice => choice.Value.Equals(value, StringComparison.OrdinalIgnoreCase));
        var chip = Swatch(value);
        chip.Name = "JournalColorSelectedSwatch";
        chip.Width = 22;
        chip.Height = 16;
        var picker = new Button
        {
            Name = "JournalColorRuleSwatch", Classes = { "tool" }, HorizontalAlignment = HorizontalAlignment.Stretch,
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
        var marks = new List<IconGlyph>(palette.Length);
        for (int i = 0; i < palette.Length; i++)
        {
            int index = i;
            var (name, color) = palette[index];
            var sample = Swatch(color);
            sample.Width = 23;
            sample.Height = 20;
            var mark = new IconGlyph
            {
                Kind = "Check", Foreground = Brushes.Black, Width = 14, Height = 14,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            marks.Add(mark);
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
                    UpdateSelection();
                    change(color);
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
        UpdateSelection();
        return picker;

        void UpdateSelection()
        {
            for (int i = 0; i < marks.Count; i++)
            {
                marks[i].IsVisible = i == selected;
                AutomationProperties.SetItemStatus(swatches.Children[i], i == selected ? "Выбран" : null);
            }
            if (selected < 0) return;
            string name = palette[selected].Name;
            chip.Background = Brush.Parse(palette[selected].Value);
            AutomationProperties.SetItemStatus(picker, name);
            ToolTip.SetTip(picker, name);
        }
    }
}
