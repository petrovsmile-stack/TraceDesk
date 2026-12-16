using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private readonly record struct JournalTop(DataGridRowsPresenter Viewport, Exchange First, Exchange Last, double Height);

    private JournalTop? CaptureJournalTop()
    {
        // DataGrid already compensates for insertions when scrolled away from the top.
        if (AutoScroll.IsChecked == true || !Journal.IsEffectivelyVisible || visibleEntries.Count == 0) return null;
        var viewport = Journal.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        if (viewport == null) return null;
        var rows = viewport.Children.OfType<DataGridRow>();
        var first = rows.FirstOrDefault(row => row.IsVisible && row.Index == 0);
        if (first?.DataContext is not Exchange anchor || first.TranslatePoint(default, viewport) is not { Y: 0 }) return null;
        var last = rows.Where(row => row.IsVisible && row.TranslatePoint(default, viewport) is { } p &&
            p.Y < viewport.Bounds.Height).MaxBy(row => row.Index);
        return last?.DataContext is Exchange end && last.Bounds.Height > 0
            ? new(viewport, anchor, end, last.Bounds.Bottom) : null;
    }

    private void RestoreJournalTop(JournalTop top)
    {
        if (Journal.CollectionView is not DataGridCollectionView { Count: > 0 } view || view.GetItemAt(0) == top.First) return;
        if (top.Height < top.Viewport.Bounds.Height) KeepJournalSpace(top);

        // Bring the previous bottom edge into view first, then align the old first row at the top.
        Journal.UpdateLayout();
        Journal.ScrollIntoView(top.Last, null);
        Journal.UpdateLayout();
        Journal.ScrollIntoView(top.First, null);
    }

    private void KeepJournalSpace(JournalTop top)
    {
        // A short journal needs its unused space below the rows to allow scrolling to the old first row.
        var viewport = top.Viewport;
        var source = visibleEntries;
        Journal.VerticalAlignment = VerticalAlignment.Top;
        Journal.MaxHeight = Journal.Bounds.Height - viewport.Bounds.Height + top.Height;
        viewport.LayoutUpdated += FitRemainingRows;

        void FitRemainingRows(object? sender, EventArgs args)
        {
            if (refreshing) return;
            if (AutoScroll.IsChecked != true && source == visibleEntries && Journal.Bounds.Height >= Journal.MaxHeight &&
                viewport.Children.OfType<DataGridRow>().FirstOrDefault(row => row.IsVisible &&
                    row.Bounds.Y <= 0 && row.Bounds.Bottom > 0) is { Index: > 0 } first)
            {
                // Grow by the distance scrolled up, so one wheel step doesn't jump a whole page.
                double height = (source.Count - first.Index) * first.Bounds.Height + first.Bounds.Y;
                if (height > viewport.Bounds.Height)
                    Journal.MaxHeight = Journal.Bounds.Height - viewport.Bounds.Height + height;
                return;
            }
            viewport.LayoutUpdated -= FitRemainingRows;
            Journal.ClearValue(MaxHeightProperty);
            Journal.ClearValue(VerticalAlignmentProperty);
        }
    }
}
