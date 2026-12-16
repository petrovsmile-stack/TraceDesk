using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private enum JournalPresentation { Table, Feed, Timeline }
    private DataGridTemplateColumn? presentationColumn;
    private DataGridColumn[] visibleTableColumns = [];
    private readonly Dictionary<JournalPresentation, (GridLength List, GridLength Details)> modeWidths = [];
    private readonly HashSet<TimelineBar> timelineBars = [];
    private bool timelinePending;

    private void FitPresentation()
    {
        double width = Journal.Bounds.Width;
        double em = Journal.FontSize;
        Journal.Classes.Set("wideTimeline", width >= 64 * em);
        Journal.Classes.Set("compactTimeline", width < 38 * em);
        Journal.Classes.Set("compactFeed", width < 17 * em);
        TimelineMiddle.IsVisible = width >= 53 * em;
        TimelineStart.IsVisible = width >= 38 * em;
        Grid.SetColumn(TimelineEnd, TimelineStart.IsVisible ? 2 : 0);
        Grid.SetColumnSpan(TimelineEnd, TimelineStart.IsVisible ? 1 : 3);
    }

    private (MenuItem Item, JournalPresentation Mode, string Title, string Icon)[] JournalModes =>
    [
        (TableModeMenu, JournalPresentation.Table, "Таблица", "Columns"),
        (FeedModeMenu, JournalPresentation.Feed, "Лента запросов", "Feed"),
        (TimelineModeMenu, JournalPresentation.Timeline, "Шкала времени", "Timeline")
    ];

    private void ChooseJournalMode(object? sender, RoutedEventArgs e) =>
        SetJournalMode(JournalModes.Single(option => option.Item == sender).Mode);

    private void OpenJournalModes(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        AddJournalModes(menu.Items);
        menu.ShowAt(JournalModeButton);
    }

    private void AddJournalModes(ItemCollection items)
    {
        foreach (var (item, mode, _, icon) in JournalModes)
            items.Add(Command((string)item.Header!, () => SetJournalMode(mode), icon));
    }

    private void SetJournalMode(JournalPresentation mode, bool save = true)
    {
        if (!Enum.IsDefined(mode)) mode = JournalPresentation.Table;
        if (save && mode == journalConfig.Presentation) return;
        var widths = Workspace.ColumnDefinitions;
        modeWidths[save ? journalConfig.Presentation : JournalPresentation.Table] = (widths[0].Width, widths[2].Width);
        var defaults = mode == JournalPresentation.Feed
            ? (new GridLength(42, GridUnitType.Star), new GridLength(58, GridUnitType.Star))
            : modeWidths[JournalPresentation.Table];
        (widths[0].Width, widths[2].Width) = modeWidths.GetValueOrDefault(mode, defaults);
        journalConfig = journalConfig with { Presentation = mode };
        foreach (var (item, choice, title, icon) in JournalModes)
        {
            bool active = mode == choice;
            item.Header = active ? title + " (текущая)" : title;
            if (!active) continue;
            JournalModeIcon.Kind = icon;
            string label = "Представление журнала · " + title;
            AutomationProperties.SetName(JournalModeButton, label);
            ToolTip.SetTip(JournalModeButton, label);
        }

        // Keep the original table columns (including user widths, order and sort) on the same virtualized grid.
        var old = presentationColumn;
        bool feed = mode == JournalPresentation.Feed;
        bool timeline = mode == JournalPresentation.Timeline;
        if (mode == JournalPresentation.Table)
        {
            foreach (var column in visibleTableColumns) column.IsVisible = true;
            visibleTableColumns = [];
            presentationColumn = null;
        }
        else
        {
            if (old == null) visibleTableColumns = Journal.Columns.Where(column => column.IsVisible).ToArray();
            presentationColumn = new DataGridTemplateColumn
            {
                Header = "Обзор", CanUserResize = false, CanUserReorder = false, CanUserSort = false,
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                MinWidth = 205,
                CellTemplate = (IDataTemplate)Resources[feed ? "FeedRow" : "TimelineRow"]!
            };
            Journal.Columns.Add(presentationColumn);
            if (old == null)
                foreach (var column in visibleTableColumns) column.IsVisible = false;
        }
        if (old != null) Journal.Columns.Remove(old);
        Journal.HeadersVisibility = mode == JournalPresentation.Table ? DataGridHeadersVisibility.Column : DataGridHeadersVisibility.None;
        Journal.Classes.Set("feed", feed);
        Journal.Classes.Set("timeline", timeline);
        TimelineHeading.IsVisible = timeline;
        FitPresentation();
        if (old != null || presentationColumn != null) ApplyRepeatIntervalVisibility();
        if (save)
        {
            ArrangeInspector();
            SaveJournalConfiguration();
            if (Journal.SelectedItem is Exchange row) Journal.ScrollIntoView(row, null);
        }
    }

    internal void TrackTimelineBar(TimelineBar bar, bool attached)
    {
        if (attached) timelineBars.Add(bar);
        else timelineBars.Remove(bar);
        ScheduleTimeline();
    }

    internal void ScheduleTimeline()
    {
        if (timelinePending || closing || journalConfig.Presentation != JournalPresentation.Timeline) return;
        timelinePending = true;
        Dispatcher.UIThread.Post(UpdateTimeline, DispatcherPriority.Loaded);
    }

    private void UpdateTimeline()
    {
        timelinePending = false;
        if (closing || !TimelineHeading.IsVisible) return;
        // Only realized rows in the viewport determine the common scale.
        var shown = timelineBars.Where(bar => bar.DataContext is Exchange && bar.IsEffectivelyVisible &&
            bar.TranslatePoint(default, Journal) is { } p && p.Y < Journal.Bounds.Height && p.Y + bar.Bounds.Height > 0).ToArray();
        if (shown.Length == 0)
        {
            TimelineStart.Text = TimelineMiddle.Text = TimelineEnd.Text = "";
            return;
        }
        var range = TimelineRange.From(shown.Select(bar => (Exchange)bar.DataContext!));
        var selection = Journal.SelectedItem as Exchange;
        foreach (var bar in shown) bar.SetRange(range, selection);
        TimelineStart.Text = JournalFormat.FormatTime(range.Start);
        TimelineMiddle.Text = "+" + JournalFormat.FormatDuration((long)(range.WidthMs / 2));
        TimelineEnd.Text = "+" + JournalFormat.FormatDuration((long)range.WidthMs);
    }
}
