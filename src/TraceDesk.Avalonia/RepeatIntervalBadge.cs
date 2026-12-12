using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class RepeatIntervalBadge : Border
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private MainWindow? owner;
    private (long Id, RequestRepeatInterval Value)? displayed;
    internal long Id => (DataContext as Exchange)?.Id ?? 0;
    internal string? Text => (Child as TextBlock)?.Text;
    public string ColumnName { get; set; } = "";
    public IDataTemplate? LabelTemplate { get; set; }
    protected override Type StyleKeyOverride => typeof(Border);

    public RepeatIntervalBadge()
    {
        Classes.Add("repeatIntervalBadge");
        IsVisible = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        owner = this.FindAncestorOfType<MainWindow>();
        owner?.TrackRepeatCell(this, true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        owner?.TrackRepeatCell(this, false);
        owner = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Display(default);
        owner?.RepeatCellChanged(this);
    }

    internal void Display(RequestRepeatInterval value)
    {
        var current = (Id, value);
        if (displayed == current) return;
        bool show = current.Id != 0 && value.State == RequestRepeatState.Repeated;
        if (!show && displayed == null) return;
        displayed = show ? current : null;
        IsVisible = show;
        if (show)
        {
            if (Child is not TextBlock label) Child = label = (LabelTemplate?.Build(null) as TextBlock) ?? new();
            label.Text = Format(value.Ticks);
        }
        string? hint = show ? $"Интервал повторов: {TimeSpan.FromTicks(value.Ticks):c} · предыдущая запись №{value.PreviousId}" : null;
        ToolTip.SetTip(this, hint);
        AutomationProperties.SetHelpText(this, hint);
    }

    internal static string Format(long ticks)
    {
        var time = TimeSpan.FromTicks(ticks);
        if (time.Days > 0) return $"{time.Days}д{time.Hours}ч";
        if (time.Hours > 0) return $"{time.Hours}ч{time.Minutes:00}м";
        if (time.Minutes > 0) return $"{time.Minutes}м{time.Seconds:00}с";
        if (ticks >= 5 * TimeSpan.TicksPerSecond) return $"{time.Seconds}с";
        if (ticks >= TimeSpan.TicksPerSecond)
        {
            long tenths = ticks / (TimeSpan.TicksPerSecond / 10);
            return (tenths / 10m).ToString("0.0", Russian) + "с";
        }
        return $"{ticks / TimeSpan.TicksPerMillisecond}мс";
    }
}
