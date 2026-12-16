using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    private const int LevelIndent = 20;

    private static IconGlyph Chevron(bool expanded) => new()
    {
        Kind = "ChevronDown", Width = 15, Height = 15, StrokeThickness = 2,
        RenderTransform = new RotateTransform(expanded ? 0 : -90)
    };

    private static Button SectionAction(string icon, string label, string hint, Action run, string? text = null)
    {
        var glyph = new IconGlyph { Kind = icon, Width = 14, Height = 14, StrokeThickness = 2 };
        var button = Button(label, run);
        button.Content = text == null ? glyph : Row(glyph, Label(text));
        button.MinHeight = button.MinWidth = 24;
        button.Padding = new Thickness(text == null ? 4 : 7, 2);
        button.BorderThickness = new Thickness(0);
        button.CornerRadius = new CornerRadius(6);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Cursor = new Cursor(StandardCursorType.Hand);
        button.Bind(global::Avalonia.Controls.Button.ForegroundProperty, new DynamicResourceExtension("Accent"));
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, hint);
        return button;
    }

    private static StackPanel SectionTitle(string label, int count, bool expanded, Action<bool> toggle, Button? action)
    {
        var chevron = Chevron(expanded);
        chevron.Opacity = count == 0 ? 0 : 1;
        var title = Row(chevron, Heading(label), Line($"({count})", "Muted"));
        var button = TreeButton(title, label);
        button.MinHeight = 28;
        button.Focusable = button.IsHitTestVisible = count > 0;
        AutomationProperties.SetName(button, label);
        UpdateHint();
        button.Click += (_, _) =>
        {
            expanded = !expanded;
            chevron.RenderTransform = new RotateTransform(expanded ? 0 : -90);
            UpdateHint();
            toggle(expanded);
        };
        var row = Row(button);
        if (action != null) row.Children.Add(action);
        return row;

        void UpdateHint()
        {
            string hint = (expanded ? "Свернуть" : "Раскрыть") + $" · {label} ({count})";
            AutomationProperties.SetHelpText(button, hint);
            ToolTip.SetTip(button, hint);
        }
    }
}
