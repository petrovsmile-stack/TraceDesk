using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal readonly record struct TimelineRange(DateTimeOffset Start, double WidthMs)
{
    internal static TimelineRange From(IEnumerable<Exchange> rows)
    {
        var start = rows.Min(row => row.Started);
        double width = rows.Max(row => (row.Started - start).TotalMilliseconds + Math.Max(0, row.DurationMs));
        return new(start, Math.Max(1, width));
    }

    internal (double Offset, double Length) Position(Exchange row) =>
        ((row.Started - Start).TotalMilliseconds / WidthMs, Math.Max(0, row.DurationMs) / WidthMs);
}

public sealed class TimelineBar : Control
{
    public static readonly StyledProperty<IBrush?> AccentProperty = AvaloniaProperty.Register<TimelineBar, IBrush?>(nameof(Accent));
    public static readonly StyledProperty<IBrush?> ErrorProperty = AvaloniaProperty.Register<TimelineBar, IBrush?>(nameof(Error));
    public static readonly StyledProperty<IBrush?> DividerProperty = AvaloniaProperty.Register<TimelineBar, IBrush?>(nameof(Divider));
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public IBrush? Error { get => GetValue(ErrorProperty); set => SetValue(ErrorProperty, value); }
    public IBrush? Divider { get => GetValue(DividerProperty); set => SetValue(DividerProperty, value); }
    private MainWindow? owner;
    private TimelineRange range;
    private Exchange? selection;

    static TimelineBar() => AffectsRender<TimelineBar>(AccentProperty, ErrorProperty, DividerProperty);

    public TimelineBar()
    {
        ClipToBounds = true;
        EffectiveViewportChanged += (_, _) => owner?.ScheduleTimeline();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        owner = this.FindAncestorOfType<MainWindow>();
        owner?.TrackTimelineBar(this, true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        owner?.TrackTimelineBar(this, false);
        owner = null;
        selection = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is Exchange row)
        {
            string text = $"{row.Started.ToLocalTime():dd.MM.yyyy HH:mm:ss.fff} · {JournalFormat.ExactDuration(row.DurationMs)}";
            ToolTip.SetTip(this, text);
            AutomationProperties.SetName(this, text);
        }
        InvalidateVisual();
        owner?.ScheduleTimeline();
    }

    internal void SetRange(TimelineRange scale, Exchange? selected)
    {
        if (range == scale && selection == selected) return;
        range = scale;
        selection = selected;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (DataContext is not Exchange row || w < 4 || h < 1 || range.WidthMs <= 0 ||
            Accent == null || Error == null || Divider == null) return;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        for (int i = 0; i < 4; i++)
            context.FillRectangle(Divider, new Rect(Math.Round(w * i / 4), 0, 1, h));
        if (selection != null)
        {
            var (offset, length) = range.Position(selection);
            using var opacity = context.PushOpacity(0.48);
            DrawGuide(offset);
            DrawGuide(offset + length);
            void DrawGuide(double x)
            {
                if (x >= 0 && x <= 1) context.FillRectangle(Accent, new Rect(Math.Round(x * (w - 1)), 0, 1, h));
            }
        }
        var span = range.Position(row);
        double left = Math.Clamp(span.Offset * w, 0, w - 3);
        var brush = row.IsTlsFailure || row.Response.Status >= 400 ? Error : Accent;
        double height = selection == row ? 11 : 8;
        if (row.DurationMs < 0)
            context.DrawEllipse(null, new Pen(brush, 1.5), new Point(Math.Min(w - 4, left + 4), h / 2), 3, 3);
        else
            context.DrawRectangle(brush, null, new Rect(left, (h - height) / 2,
                Math.Min(w - left, Math.Max(3, span.Length * w)), height), 2, 2);
    }
}
