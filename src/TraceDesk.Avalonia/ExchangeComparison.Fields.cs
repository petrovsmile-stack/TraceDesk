using Avalonia.Interactivity;
using Avalonia.Threading;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed record ComparedFieldDisplay(string Name, ComparedFieldValueDisplay Before, ComparedFieldValueDisplay After);
internal sealed record ComparedFieldValueDisplay(ComparedJsonValue Value, bool RightSide, InlineComparison.Change[] Changes);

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
            var result = await Task.Run(() => BuildFieldDisplay(row, ignoreOrder, ignoreWhitespace, work.Token), work.Token);
            work.Token.ThrowIfCancellationRequested();
            if (result is not { } display)
            {
                ResetFieldInspector();
                return;
            }

            FieldInspectorTitle.Text = display.Name + (display.Fields.Length == 0 ? " · Поля совпадают" : " · Изменённые поля");
            FieldColumns.IsVisible = display.Fields.Length != 0;
            FieldChanges.ItemsSource = display.Fields;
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

    private static (string Name, ComparedFieldDisplay[] Fields)? BuildFieldDisplay(ComparedLine row, bool ignoreOrder,
        bool ignoreWhitespace, CancellationToken token)
    {
        var result = JsonComparison.InspectFields(row, ignoreOrder, ignoreWhitespace, token);
        if (result == null) return null;
        return (result.Name, result.Fields.Select(RenderField).ToArray());

        ComparedFieldDisplay RenderField(ComparedJsonField field)
        {
            token.ThrowIfCancellationRequested();
            string left = VisibleValue(field.Before);
            string right = VisibleValue(field.After);
            var changes = InlineComparison.Compare(left, right, token, ignoreWhitespace);
            // JSON values of different types can have the same visible text.
            if (changes.Length == 0 && left == right && left.Length > 0) changes = [new(0, left.Length, 0, right.Length)];
            return new(field.Name, new(field.Before, false, changes), new(field.After, true, changes));
        }

        static string VisibleValue(ComparedJsonValue value) => value.IsMissing ? "" : value.Expanded ?? value.Text;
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
