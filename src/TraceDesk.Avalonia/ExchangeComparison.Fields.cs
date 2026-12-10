using Avalonia.Interactivity;
using Avalonia.Threading;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class ExchangeComparison
{
    private CancellationTokenSource? pendingFields;
    private ComparedLine? inspectedRow;
    private DiffText? fieldOrigin;

    private async void OpenFieldInspector(DiffText source, ComparedLine row)
    {
        if (comparison == null || InspectJsonFields.IsChecked != true || Section.SelectedIndex != 2) return;
        if (ReferenceEquals(inspectedRow, row))
        {
            ResetFieldInspector();
            return;
        }

        ResetFieldInspector();
        inspectedRow = row;
        fieldOrigin = source;
        bool ignoreOrder = comparison.IgnoreOrderApplied;
        bool ignoreWhitespace = IgnoreWhitespace.IsChecked == true;
        using var work = new CancellationTokenSource();
        pendingFields = work;
        try
        {
            var result = await Task.Run(() => JsonComparison.InspectFields(row, ignoreOrder, ignoreWhitespace, work.Token), work.Token);
            work.Token.ThrowIfCancellationRequested();
            if (result == null)
            {
                ResetFieldInspector();
                return;
            }

            FieldInspectorTitle.Text = result.Name + (result.Fields.Count == 0 ? " · Поля совпадают" : " · Изменённые поля");
            FieldColumns.IsVisible = result.Fields.Count != 0;
            FieldChanges.ItemsSource = result.Fields;
            FieldInspector.IsVisible = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(inspectedRow, row)) return;
                var editor = fieldOrigin is { IsEffectivelyVisible: true } origin ? origin : VisibleEditor;
                int visible = VisibleIndex(row, editor.RightSide || row.LeftText == null);
                editor.GoToRow(visible >= 0 ? visible : VisibleIndex(row));
            }, DispatcherPriority.Loaded);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        finally { if (pendingFields == work) pendingFields = null; }
    }

    private void CloseFieldInspector(object? sender, RoutedEventArgs args)
    {
        var origin = fieldOrigin;
        ResetFieldInspector();
        (origin is { IsEffectivelyVisible: true } ? origin : VisibleEditor).Focus();
    }

    private void ResetFieldInspector()
    {
        pendingFields?.Cancel();
        inspectedRow = null;
        fieldOrigin = null;
        FieldInspector.IsVisible = false;
        FieldChanges.ItemsSource = null;
    }
}
