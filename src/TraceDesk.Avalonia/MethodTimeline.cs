using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

// The header and all visible rows use the same domain, including the first and last starts.
internal readonly record struct MethodAxis(long First, long Last)
{
    internal static MethodAxis From(IReadOnlyList<MethodSeries> rows) => rows.Count == 0 ? default :
        new(rows.Min(row => row.Calls[0].Started.UtcTicks), rows.Max(row => row.Calls[^1].Started.UtcTicks));

    internal string Label(double fraction)
    {
        long ticks = Math.Clamp(First + (long)((Last - First) * fraction), First, Last);
        var date = new DateTimeOffset(ticks, TimeSpan.Zero).ToLocalTime();
        long span = Last - First;
        return date.ToString(span switch
        {
            > TimeSpan.TicksPerDay * 10 => "dd.MM.yy",
            >= TimeSpan.TicksPerDay => "dd.MM HH:mm",
            < TimeSpan.TicksPerSecond * 5 => "HH:mm:ss.fff",
            _ => "HH:mm:ss"
        }, CultureInfo.InvariantCulture);
    }
}

internal sealed class MethodTimeline : TemplatedControl
{
    private static readonly StyledProperty<IBrush?> ErrorProperty = TimelineBar.ErrorProperty.AddOwner<MethodTimeline>();
    private static readonly StyledProperty<IBrush?> DividerProperty = TimelineBar.DividerProperty.AddOwner<MethodTimeline>();
    private readonly MethodAxis axis;
    private readonly MethodSeries? row;

    static MethodTimeline() => AffectsRender<MethodTimeline>(ErrorProperty, DividerProperty, ForegroundProperty, FontSizeProperty, FontFamilyProperty);

    internal MethodTimeline(MethodAxis axis, MethodSeries? row = null)
    {
        this.axis = axis;
        this.row = row;
        ClipToBounds = true;
        Bind(ForegroundProperty, new DynamicResourceExtension(row == null ? "Muted" : "Accent"));
        Bind(FontSizeProperty, new DynamicResourceExtension("SecondaryFontSize"));
        if (row == null)
        {
            ToolTip.SetTip(this, $"{axis.Label(0)} – {axis.Label(1)}");
            return;
        }
        Bind(DividerProperty, new DynamicResourceExtension("Line"));
        Bind(ErrorProperty, new DynamicResourceExtension("Error"));
    }

    public override void Render(DrawingContext context)
    {
        double width = Bounds.Width, y = Bounds.Height / 2;
        if (width < 10 || y <= 0 || Foreground is not { } ink) return;
        double inset = Math.Min(width * .25, FontSize * (axis.Label(0).Length > 8 ? 3.8 : 2.85));
        double span = width - 2 * inset;
        int ticks = axis.First == axis.Last || span < inset * 2 ? 0 : span >= inset * 8 ? 4 : span >= inset * 4 ? 2 : 1;
        var line = GetValue(DividerProperty);
        for (int i = 0; i <= ticks; i++)
        {
            double fraction = ticks == 0 ? .5 : (double)i / ticks;
            double x = inset + fraction * span;
            if (row == null)
            {
                var text = new FormattedText(axis.Label(fraction), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(FontFamily), FontSize, ink);
                context.DrawText(text, new Point(x - text.Width / 2, y - text.Height / 2));
            }
            else if (line != null)
                context.FillRectangle(line, new Rect(Math.Round(x), 0, 1, Bounds.Height));
        }
        if (row == null || line == null || GetValue(ErrorProperty) is not { } error) return;
        context.FillRectangle(line, new Rect(inset, Math.Floor(y), span, 1));

        double X(Exchange call) => axis.First == axis.Last ? width / 2 :
            inset + (call.Started.UtcTicks - axis.First) * span / (axis.Last - axis.First);

        // Skip over dense regions by time, keeping rendering bounded by pixel width. Draw
        // errors separately so that a single failed call cannot disappear under a burst.
        int Advance(IReadOnlyList<Exchange> calls, int next, double threshold)
        {
            int end = calls.Count;
            if (next == end || X(calls[next]) >= threshold) return next;
            while (next < end)
            {
                int mid = next + (end - next) / 2;
                if (X(calls[mid]) < threshold) next = mid + 1;
                else end = mid;
            }
            return next;
        }

        var starts = row.Calls;
        for (int i = 0; i < starts.Count;)
        {
            int end = i + 1;
            while (end < starts.Count && end - i < 5 && X(starts[end]) - X(starts[end - 1]) < 4) end++;
            if (end == i + 1)
                context.DrawRectangle(ink, null, new Rect(X(starts[i]) - 1.5, y - 7.5, 3, 15), 1, 1);
            else
                for (int j = i; j < end; j++)
                    context.FillRectangle(ink, new Rect(X(starts[j]) - 2, y - 2 + (j - (i + end - 1) / 2d) * 5, 4, 4));
            i = Advance(starts, end, X(starts[end - 1]) + 4);
        }
        var failures = row.ErrorCalls;
        for (int i = 0; i < failures.Count;)
        {
            var x = X(failures[i]);
            using (context.PushTransform(Matrix.CreateRotation(Math.PI / 4) * Matrix.CreateTranslation(x, y)))
                context.FillRectangle(error, new Rect(-4, -4, 8, 8));
            i = Advance(failures, i + 1, x + 5);
        }
    }
}
