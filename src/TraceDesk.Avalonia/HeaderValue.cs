using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Media;

namespace TraceDesk.Avalonia;

public sealed class HeaderValue : SelectableTextBlock
{
    public static FuncValueConverter<string, bool> SensitiveName { get; } = new(name =>
        string.Equals(name, "authorization", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "proxy-authorization", StringComparison.OrdinalIgnoreCase));

    public HeaderValue()
    {
        Focusable = true;
        TextTrimming = TextTrimming.CharacterEllipsis;
        DataContextChanged += (_, _) => TextWrapping = TextWrapping.NoWrap;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left && SelectionStart == SelectionEnd)
            ToggleWrapping();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            ToggleWrapping();
            e.Handled = true;
        }
        else base.OnKeyDown(e);
    }

    private void ToggleWrapping()
    {
        if (TextWrapping == TextWrapping.Wrap) TextWrapping = TextWrapping.NoWrap;
        else if (TextLayout.TextLines.Any(line => line.HasCollapsed)) TextWrapping = TextWrapping.Wrap;
    }
}
