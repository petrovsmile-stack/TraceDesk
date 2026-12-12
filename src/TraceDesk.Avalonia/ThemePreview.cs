using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace TraceDesk.Avalonia;

internal sealed class ThemePreview : Control
{
    private readonly IBrush surface, side, accent, muted;
    private readonly IPen outline;

    public ThemePreview(string key)
    {
        var palette = App.Palettes[key];
        surface = new ImmutableSolidColorBrush(palette["Surface"]);
        side = new ImmutableSolidColorBrush(palette["Side"]);
        accent = new ImmutableSolidColorBrush(palette["Accent"]);
        muted = new ImmutableSolidColorBrush(palette["Muted"]);
        outline = new ImmutablePen(new ImmutableSolidColorBrush(palette["InputLine"]));
        Width = 36;
        Height = 22;
        IsHitTestVisible = false;
    }

    public override void Render(DrawingContext context)
    {
        var frame = new Rect(0, 0, Width, Height);
        context.FillRectangle(surface, frame, 4);
        using (context.PushClip(new Rect(0, 0, 10, Height)))
            context.FillRectangle(side, frame, 4);
        context.FillRectangle(accent, new Rect(0, 5, 10, 4));
        context.FillRectangle(accent, new Rect(14, 5, 13, 3), 1);
        context.FillRectangle(muted, new Rect(14, 11, 17, 2), 1);
        context.FillRectangle(muted, new Rect(14, 15, 11, 2), 1);
        context.DrawRectangle(null, outline, frame.Deflate(0.5), 3.5, 3.5);
    }
}
