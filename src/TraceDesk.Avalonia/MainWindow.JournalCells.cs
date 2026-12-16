using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private DataGridColumn? journalMenuColumn;
    private TextBox? journalValue;
    private sealed record CellPress(Exchange Row, DataGridColumn Column, DataGridCell Cell, Point Start, bool DoubleClick)
    {
        public TextPresenter? Presenter { get; set; }
    }
    private CellPress? cellPress;

    private MenuItem? CellFilterCommand(Exchange row, string field, string selection)
    {
        if (viewedReproductionStep != null || JournalFilters.CellCondition(row, field, selection) is not { } condition)
            return null;
        var item = Command("Добавить в фильтры", () => AddJournalCondition(condition), "Filter");
        ToolTip.SetTip(item, condition.Description);
        AutomationProperties.SetHelpText(item, condition.Description);
        return item;
    }

    private void StartJournalCellSelection()
    {
        Journal.CellPointerPressed += (_, args) =>
        {
            cellPress = null;
            journalMenuColumn = null;
            var e = args.PointerPressedEventArgs;
            if (presentationColumn != null || args.Row.DataContext is not Exchange row) return;
            var point = e.GetCurrentPoint(args.Cell);
            if (point.Properties.IsRightButtonPressed) journalMenuColumn = args.Column;
            if (point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed &&
                e.Pointer.Type == PointerType.Mouse && e.KeyModifiers == KeyModifiers.None &&
                e.Source is Visual source && source.FindAncestorOfType<TextBox>(includeSelf: true) == null)
                cellPress = new(row, args.Column, args.Cell, point.Position, e.ClickCount == 2);
        };
        Journal.AddHandler(PointerMovedEvent, DragJournalValue, RoutingStrategies.Tunnel);
        Journal.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || cellPress is not { } press) return;
            cellPress = null;
            if (press.Presenter != null && e.Pointer.Captured == Journal)
            {
                e.Pointer.Capture(null);
                e.Handled = true;
            }
            else if (press.DoubleClick) SelectJournalValue(press.Row, press.Column);
        }, RoutingStrategies.Tunnel);
        Journal.PointerCaptureLost += (_, e) =>
        {
            if (e.Source == Journal) cellPress = null;
        };
        Journal.CurrentCellChanged += (_, _) => CloseJournalValue();
        Journal.UnloadingRow += (_, e) =>
        {
            if (cellPress?.Row == e.Row.DataContext) cellPress = null;
            if (journalValue?.DataContext == e.Row.DataContext) CloseJournalValue();
        };
    }

    private void DragJournalValue(object? sender, PointerEventArgs e)
    {
        if (cellPress is not { } press) return;
        if (!e.GetCurrentPoint(Journal).Properties.IsLeftButtonPressed || press.Cell.DataContext != press.Row)
        {
            cellPress = null;
            return;
        }
        var point = e.GetPosition(press.Cell);
        if (press.Presenter == null)
        {
            if (Math.Abs(point.X - press.Start.X) < 4) return;
            if (!SelectJournalValue(press.Row, press.Column, selectAll: false))
            {
                cellPress = null;
                return;
            }
            e.Pointer.Capture(Journal);
            Journal.UpdateLayout();
            press.Presenter = journalValue?.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
            if (press.Presenter == null || journalValue == null) return;
            // The presenter can scroll inside a long cell. Keep the initial text offset fixed.
            journalValue.SelectionStart = Position(press.Presenter, press.Start);
        }
        if (journalValue == null) return;
        journalValue.SelectionEnd = Position(press.Presenter, point);
        e.Handled = true;

        int Position(TextPresenter text, Point p)
        {
            var position = press.Cell.TranslatePoint(p, text)!.Value;
            var hit = text.TextLayout.HitTestPoint(new Point(position.X, text.Bounds.Height / 2)).CharacterHit;
            return hit.FirstCharacterIndex + hit.TrailingLength;
        }
    }

    // Only the active cell needs a focusable control. Let the grid handle normal clicks and multi-selection.
    private bool SelectJournalValue(Exchange row, DataGridColumn column, bool selectAll = true)
    {
        if (presentationColumn != null || Journal.SelectedItems.Count != 1 || Journal.SelectedItem != row ||
            column.Header is not string field || column.GetCellContent(row) is not { } content ||
            content.FindAncestorOfType<DataGridCell>() is not { } cell ||
            cell.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.Name == "PART_CellRoot") is not { } root)
            return false;
        string value = JournalFilters.CellValue(row, field);
        if (value.Length == 0) return false;

        CloseJournalValue();
        Journal.CurrentColumn = column;
        var label = cell.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
        var left = label?.TranslatePoint(default, cell)?.X ?? 6;
        var input = new TextBox
        {
            Classes = { "journalValue" }, IsReadOnly = true, Text = value, ContextFlyout = null,
            ClearSelectionOnLostFocus = false, IsInactiveSelectionHighlightEnabled = true,
            FontSize = label?.FontSize ?? cell.FontSize, FontFamily = label?.FontFamily ?? cell.FontFamily,
            FontWeight = label?.FontWeight ?? cell.FontWeight, Padding = new Thickness(left, 0, 3, 0)
        };
        AutomationProperties.SetName(input, field == "◷" ? JournalFilters.DurationFilterField : field);
        var menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            string selection = input.SelectedText;
            var items = new List<Control>
            {
                Command("Копировать", () => CopyText(selection.Length > 0 ? selection : value), icon: "Copy"),
                Command("Выделить значение", input.SelectAll, "Text")
            };
            if (CellFilterCommand(row, field, selection) is { } filter) items.Add(filter);
            menu.ItemsSource = items;
        };
        input.ContextMenu = menu;
        input.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Escape or Key.Enter) || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            CloseJournalValue();
            Journal.Focus();
        };
        input.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (journalValue == input && !input.IsFocused && !menu.IsOpen) CloseJournalValue();
        });
        journalValue = input;
        root.Children.Add(input);
        input.Focus(NavigationMethod.Pointer);
        if (selectAll) input.SelectAll();
        return true;
    }

    private void CloseJournalValue()
    {
        if (journalValue is not { } input) return;
        journalValue = null;
        input.ContextMenu?.Close();
        if (input.Parent is Grid root) root.Children.Remove(input);
    }
}
