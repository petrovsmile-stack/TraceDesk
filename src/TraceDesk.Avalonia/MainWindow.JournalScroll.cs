using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private readonly record struct JournalTop(DataGridRowsPresenter Viewport, Exchange First, Exchange Last, bool AtTop);
    private readonly HashSet<long> unseenJournalRows = [];
    private DataGridRowsPresenter? trackedViewport;
    private int displayedNewCount;

    private JournalTop? CaptureJournalTop()
    {
        if (AutoScroll.IsChecked == true || !Journal.IsEffectivelyVisible || visibleEntries.Count == 0) return null;
        var viewport = Journal.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        if (viewport == null) return null;
        DataGridRow? first = null, last = null;
        foreach (var child in viewport.Children)
        {
            if (child is not DataGridRow { IsVisible: true } row ||
                row.TranslatePoint(default, viewport) is not { } p ||
                p.Y >= viewport.Bounds.Height || p.Y + row.Bounds.Height <= 0) continue;
            if (first == null || row.Index < first.Index) first = row;
            if (last == null || row.Index > last.Index) last = row;
        }
        return first?.DataContext is Exchange start && last?.DataContext is Exchange end
            ? new(viewport, start, end, first.Index == 0) : null;
    }

    private void RestoreJournalTop(JournalTop top)
    {
        if (Journal.CollectionView is not DataGridCollectionView { Count: > 0 } view || view.GetItemAt(0) == top.First) return;
        // Keep the new first row fully visible while the old last row still fits, even
        // partially. Aligning the bottom too early would leave row zero clipped at the top.
        Journal.UpdateLayout();
        foreach (var child in top.Viewport.Children)
            if (child is DataGridRow { IsVisible: true } row && row.DataContext == top.Last &&
                row.TranslatePoint(default, top.Viewport) is { } p && p.Y < top.Viewport.Bounds.Height) return;

        // A large batch can fill the spare space and overflow in the same refresh.
        Journal.ScrollIntoView(top.Last, null);
        Journal.UpdateLayout();
        Journal.ScrollIntoView(top.First, null);
    }

    private void TrackNewJournalRow(JournalTop top, Exchange row)
    {
        if (Journal.CollectionView is not DataGridCollectionView view) return;
        bool above = view.SortDescriptions.Count == 0
            ? JournalView.Order.Compare(row, top.First) < 0
            : view.IndexOf(row) < view.IndexOf(top.First);
        if (!above) return;
        unseenJournalRows.Add(row.Id);
        if (trackedViewport != null) return;
        trackedViewport = top.Viewport;
        trackedViewport.LayoutUpdated += UpdateNewJournalRows;
    }

    private void UpdateNewJournalRows(object? sender, EventArgs e)
    {
        if (preservingJournalSelection || trackedViewport is not { } viewport || !viewport.IsEffectivelyVisible) return;
        foreach (var child in viewport.Children)
        {
            if (child is not DataGridRow { IsVisible: true, DataContext: Exchange row } control ||
                control.TranslatePoint(default, viewport) is not { } p ||
                p.Y >= viewport.Bounds.Height || p.Y + control.Bounds.Height <= 0) continue;
            if (control.Index == 0 && p.Y >= 0)
            {
                ClearNewJournalRows();
                return;
            }
            unseenJournalRows.Remove(row.Id);
        }

        int count = unseenJournalRows.Count;
        if (count == 0)
        {
            ClearNewJournalRows();
            return;
        }
        if (viewport.TranslatePoint(default, Journal) is { } origin)
            NewJournalRows.Margin = new Thickness(4, origin.Y + 6, 4, 0);
        if (count == displayedNewCount) return;
        string label = (count % 100, count % 10) switch
        {
            (not 11, 1) => "новая запись",
            (not (>= 12 and <= 14), >= 2 and <= 4) => "новые записи",
            _ => "новых записей"
        };
        NewJournalRows.Content = $"↑  {count:N0} {label}";
        const double restingOpacity = 0.88;
        if (displayedNewCount == 0)
        {
            NewJournalRows.Opacity = restingOpacity;
            NewJournalRows.IsVisible = true;
        }
        else if (count > displayedNewCount && NewJournalRows.Opacity == restingOpacity)
        {
            NewJournalRows.Opacity = 1;
            DispatcherTimer.RunOnce(() => NewJournalRows.Opacity = restingOpacity, TimeSpan.FromMilliseconds(150));
        }
        displayedNewCount = count;
    }

    private void ClearNewJournalRows()
    {
        if (trackedViewport != null) trackedViewport.LayoutUpdated -= UpdateNewJournalRows;
        trackedViewport = null;
        unseenJournalRows.Clear();
        displayedNewCount = 0;
        NewJournalRows.IsVisible = false;
    }

    private void ShowNewJournalRows(object? sender, RoutedEventArgs e)
    {
        if (Journal.CollectionView is DataGridCollectionView { Count: > 0 } view)
            Journal.ScrollIntoView(view.GetItemAt(0), null);
        ClearNewJournalRows();
        Journal.Focus();
    }
}
