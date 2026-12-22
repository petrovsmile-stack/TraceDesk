using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private sealed record RepeatChanges(Exchange[] Added, long[] Removed);

    private static readonly (string Header, string Template)[] RepeatColumnPriority =
        [("Алиас", "JournalAliasWithRepeatInterval"), ("Путь", "JournalPathWithRepeatInterval"), ("URL", "JournalUrlWithRepeatInterval")];
    private readonly HashSet<RepeatIntervalBadge> repeatCells = [];
    private readonly List<RepeatChanges> repeatChanges = [];
    private Dictionary<long, RequestRepeatInterval> repeatValues = [];
    private Task? repeatTask;
    private CancellationTokenSource? repeatCancellation;
    private TaskCompletionSource? repeatWake;
    private int repeatChangeCount;
    private bool repeatReset;
    private bool repeatViewportChanged;
    private bool repeatFailed;
    private (DataGridTemplateColumn Column, IDataTemplate? OriginalTemplate)? repeatColumn;
    private string? RepeatBadgeColumn => repeatColumn?.Column.Header as string;

    private void ToggleRepeatIntervals(object? sender, RoutedEventArgs e)
    {
        journalConfig = journalConfig with { ShowRepeatIntervals = !journalConfig.ShowRepeatIntervals };
        ApplyRepeatIntervalVisibility();
        SaveJournalConfiguration();
    }

    private void ApplyRepeatIntervalVisibility(bool rebuild = false)
    {
        bool shown = journalConfig.ShowRepeatIntervals;
        RepeatIntervalsMenu.Header = shown ? "Скрыть интервалы повторов" : "Показать интервалы повторов";
        IconGlyph.SetMenuIcon(RepeatIntervalsMenu, shown ? "Clock" : "ClockOff");
        UpdateRepeatColumnTemplate();
        if (repeatColumn == null || rebuild)
        {
            repeatCancellation?.Cancel();
            repeatChanges.Clear();
            repeatValues.Clear();
            repeatChangeCount = 0;
            repeatReset = false;
        }
        if (repeatColumn != null)
        {
            repeatFailed = false;
            repeatViewportChanged = true;
            repeatWake?.TrySetResult();
            StartRepeatIntervals();
        }
        DisplayRepeatCells();
    }

    private void UpdateRepeatColumnTemplate()
    {
        DataGridTemplateColumn? target = null;
        string? template = null;
        if (journalConfig.ShowRepeatIntervals && presentationColumn != null)
            target = presentationColumn;
        else if (journalConfig.ShowRepeatIntervals)
        {
            foreach (var (header, resource) in RepeatColumnPriority)
            {
                target = Journal.Columns.OfType<DataGridTemplateColumn>()
                    .FirstOrDefault(column => column.IsVisible && Equals(column.Header, header));
                if (target == null) continue;
                template = resource;
                break;
            }
        }
        if (ReferenceEquals(target, repeatColumn?.Column)) return;

        var old = repeatColumn;
        repeatColumn = target == null ? null : (target, target.CellTemplate);
        if (old is { } prior && prior.Column != presentationColumn && Journal.Columns.Contains(prior.Column))
            SetRepeatTemplate(prior.Column, prior.OriginalTemplate);
        if (target != null && template != null) SetRepeatTemplate(target, (IDataTemplate)Resources[template]!);
    }

    private void SetRepeatTemplate(DataGridTemplateColumn column, IDataTemplate? template)
    {
        column.CellTemplate = template;
        // The column uses the new template when it creates a cell. Replace realized content in place.
        foreach (var row in Journal.GetVisualDescendants().OfType<DataGridRow>().ToArray())
            if (column.GetCellContent(row)?.FindAncestorOfType<DataGridCell>() is { } cell)
                cell.Content = template?.Build(row.DataContext);
    }

    private void StartRepeatIntervals()
    {
        if (repeatTask != null || repeatFailed || closing || repeatColumn == null) return;
        var cancellation = new CancellationTokenSource();
        repeatCancellation = cancellation;
        repeatTask = RunRepeatIntervals(cancellation);
    }

    private async Task StopRepeatIntervals()
    {
        repeatCancellation?.Cancel();
        if (repeatTask != null) await repeatTask;
    }

    private void ObserveRepeatChanges(bool reset, Exchange[] added, long[] removed)
    {
        if (repeatColumn == null || repeatFailed) return;
        if (reset || repeatChangeCount + (long)added.Length + removed.Length > RequestRepeatIndex.MaxPendingChanges)
        {
            repeatReset = true;
            repeatChangeCount = 0;
            repeatChanges.Clear();
            repeatValues.Clear();
            DisplayRepeatCells();
        }
        else if (!repeatReset)
        {
            repeatChanges.Add(new(added, removed));
            repeatChangeCount += added.Length + removed.Length;
        }
        repeatWake?.TrySetResult();
    }

    internal void TrackRepeatCell(RepeatIntervalBadge cell, bool attached)
    {
        if (attached)
        {
            repeatCells.Add(cell);
            DisplayRepeatCell(cell);
        }
        else repeatCells.Remove(cell);
        RepeatCellChanged(cell);
    }

    internal void RepeatCellChanged(RepeatIntervalBadge cell)
    {
        if (cell.ColumnName != RepeatBadgeColumn) return;
        repeatViewportChanged = true;
        repeatWake?.TrySetResult();
    }

    private void DisplayRepeatCells()
    {
        foreach (var cell in repeatCells) DisplayRepeatCell(cell);
    }

    private void DisplayRepeatCell(RepeatIntervalBadge cell)
    {
        var value = !repeatFailed && cell.ColumnName == RepeatBadgeColumn ? repeatValues.GetValueOrDefault(cell.Id) : default;
        long depth = journalConfig.RepeatDepthMinutes * TimeSpan.TicksPerMinute;
        cell.Display(value.Ticks <= depth ? value : default);
    }

    private async Task RunRepeatIntervals(CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var options = journalConfig.RepeatOptions;
        int windowMinutes = journalConfig.RepeatWindowMinutes;
        RequestRepeatIndex? index = null;
        int failures = 0;
        try
        {
            await Task.Yield();
            bool hasWork = true;
            bool covered = false;
            long displayedRevision = -1;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (!hasWork && !repeatReset && repeatChanges.Count == 0 && !repeatViewportChanged)
                {
                    repeatWake = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    // The oldest match can expire even if capture has stopped.
                    await Task.WhenAny(repeatWake.Task, Task.Delay(1000, token));
                    repeatWake = null;
                    token.ThrowIfCancellationRequested();
                }

                bool reset = repeatReset;
                var changes = repeatChanges.ToArray();
                repeatReset = false;
                repeatChanges.Clear();
                repeatChangeCount = 0;
                bool viewportChanged = repeatViewportChanged;
                repeatViewportChanged = false;
                long[] visible = covered && !reset ? repeatCells.Where(cell => cell.ColumnName == RepeatBadgeColumn)
                    .Select(cell => cell.Id).Where(id => id != 0).Distinct().ToArray() : [];
                try
                {
                    var state = await Task.Run(() =>
                    {
                        index ??= new(session, windowMinutes, options);
                        if (reset) index.Observe(true, [], []);
                        foreach (var change in changes) index.Observe(false, change.Added, change.Removed);
                        index.Advance(DateTimeOffset.UtcNow, token);
                        var values = index.IsCovered && visible.Length != 0 && (viewportChanged || index.Revision != displayedRevision)
                            ? visible.ToDictionary(id => id, index.Read) : null;
                        return (index.HasWork, index.IsCovered, index.Revision, Visible: values);
                    }, token);
                    token.ThrowIfCancellationRequested();
                    failures = 0;
                    hasWork = state.HasWork;
                    if (covered && !state.IsCovered)
                    {
                        repeatValues.Clear();
                        DisplayRepeatCells();
                    }
                    if (state.IsCovered && (!covered || reset)) repeatViewportChanged = true;
                    covered = state.IsCovered;
                    if (state.Visible is { } values)
                    {
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (repeatReset || token.IsCancellationRequested) return;
                            repeatValues = values;
                            displayedRevision = state.Revision;
                            DisplayRepeatCells();
                        }, DispatcherPriority.Background, token);
                    }
                }
                catch (IOException) when (!token.IsCancellationRequested && failures++ < 2)
                {
                    // A short-lived SQLite lock can interrupt a read during journal maintenance.
                    if (index != null) await Task.Run(index.Dispose);
                    index = null;
                    hasWork = true;
                    covered = false;
                    repeatValues.Clear();
                    DisplayRepeatCells();
                    displayedRevision = -1;
                    await Task.Delay(250, token);
                }
                await Task.Delay(50, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or FormatException or InvalidOperationException)
        {
            repeatFailed = !token.IsCancellationRequested;
            if (repeatFailed) DisplayRepeatCells();
        }
        finally
        {
            if (index != null) await Task.Run(index.Dispose);
            cancellation.Dispose();
            repeatCancellation = null;
            repeatWake = null;
            repeatTask = null;
            StartRepeatIntervals();
        }
    }
}
