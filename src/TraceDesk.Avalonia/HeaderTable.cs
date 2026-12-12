using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class HeaderTable : ItemsControl
{
    private const string NameSeparator = ": ";
    public static FuncValueConverter<string, bool> SensitiveName { get; } = new(name =>
        string.Equals(name, "authorization", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "proxy-authorization", StringComparison.OrdinalIgnoreCase));

    // Offsets refer to the clipboard text, including the separators between cells and rows.
    private readonly record struct HeaderSpan(int Start, int ValueStart, int End);

    private HeaderSpan[] spans = [];
    private string? text;
    private int anchor;
    private int caret;
    private int menuRow;

    internal string Text => text ??= string.Join(Environment.NewLine,
        (ItemsSource as IEnumerable<Header> ?? []).Select(header => header.Name + NameSeparator + header.Value));

    private int TextLength => spans.Length == 0 ? 0 : spans[^1].End;
    protected override Type StyleKeyOverride => typeof(ItemsControl);

    public HeaderTable()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        AddHandler(PointerPressedEvent, Press, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, Release, RoutingStrategies.Tunnel);

        var copy = new MenuItem { Header = "Копировать" };
        var value = new MenuItem { Header = "Выделить значение" };
        var row = new MenuItem { Header = "Выделить строку" };
        var all = new MenuItem { Header = "Выделить все заголовки" };
        copy.Click += async (_, _) => await CopySelection();
        value.Click += (_, _) => Select(spans[menuRow].ValueStart, spans[menuRow].End);
        row.Click += (_, _) => Select(spans[menuRow].Start, spans[menuRow].End);
        all.Click += (_, _) => Select(0, TextLength);
        var menu = new ContextMenu { Items = { copy, new Separator(), value, row, all } };
        menu.Opening += (_, _) =>
        {
            copy.IsEnabled = anchor != caret;
            all.IsEnabled = spans.Length > 0;
            row.IsEnabled = menuRow < spans.Length;
            value.IsEnabled = row.IsEnabled && spans[menuRow].ValueStart < spans[menuRow].End;
        };
        ContextMenu = menu;
    }

    internal void SetHeaders(IReadOnlyList<Header>? headers)
    {
        ContextMenu?.Close();
        Select(0, 0);
        menuRow = 0;
        text = null;
        spans = new HeaderSpan[headers?.Count ?? 0];
        int start = 0;
        for (int i = 0; i < spans.Length; i++)
        {
            var header = headers![i];
            int valueStart = start + (header.Name?.Length ?? 0) + NameSeparator.Length;
            int end = valueStart + (header.Value?.Length ?? 0);
            spans[i] = new(start, valueStart, end);
            start = end + Environment.NewLine.Length;
        }
        ItemsSource = headers;
    }

    private void Press(object? sender, PointerPressedEventArgs e)
    {
        if (spans.Length == 0) return;
        var point = e.GetCurrentPoint(this);
        if (point.Properties.PointerUpdateKind is not (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.RightButtonPressed)) return;
        Focus(NavigationMethod.Pointer);
        menuRow = RowAt(point.Position.Y);
        e.Handled = true;
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed) return;

        int position = TextPosition(point.Position, menuRow);
        Select(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? anchor : position, position);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer.Captured != this || spans.Length == 0) return;
        var point = e.GetPosition(this);
        Select(anchor, TextPosition(point, RowAt(point.Y)));
        e.Handled = true;
    }

    private void Release(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Right && spans.Length > 0)
        {
            ContextMenu?.Open(this);
            e.Handled = true;
            return;
        }
        if (e.Pointer.Captured != this || e.InitialPressMouseButton != MouseButton.Left) return;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) return;
        switch (e.Key)
        {
            case Key.A:
                e.Handled = true;
                Select(0, TextLength);
                break;
            case Key.C:
                e.Handled = true;
                await CopySelection();
                break;
        }
    }

    private int RowAt(double y)
    {
        for (int i = 0; i < spans.Length - 1; i++)
            if (ContainerFromIndex(i) is { } row && row.TranslatePoint(new Point(0, row.Bounds.Height), this)?.Y > y)
                return i;
        return spans.Length - 1;
    }

    private int TextPosition(Point point, int index)
    {
        var span = spans[index];
        if (point.Y < 0) return 0;
        if (point.Y >= Bounds.Height) return TextLength;
        if (CellsAt(index) is not { } cells) return span.Start;
        var inValue = this.TranslatePoint(point, cells.Value)!.Value;
        var inName = this.TranslatePoint(point, cells.Name)!.Value;
        if (inValue.X >= 0 || inName.Y >= cells.Name.Bounds.Height)
            return span.ValueStart + Hit(cells.Value, inValue);
        return span.Start + Hit(cells.Name, inName);

        static int Hit(SelectableTextBlock cell, Point point)
        {
            var hit = cell.TextLayout.HitTestPoint(point).CharacterHit;
            return Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, 0, cell.Text?.Length ?? 0);
        }
    }

    private (SelectableTextBlock Name, SelectableTextBlock Value)? CellsAt(int index)
    {
        var cells = ContainerFromIndex(index)?.GetVisualDescendants().OfType<SelectableTextBlock>();
        var name = cells?.FirstOrDefault(cell => cell.Name == "HeaderName");
        var value = cells?.FirstOrDefault(cell => cell.Name == "HeaderValue");
        return name is not null && value is not null ? (name, value) : null;
    }

    private void Select(int start, int end)
    {
        if (anchor == start && caret == end) return;
        int updateFrom = Math.Min(Math.Min(anchor, caret), Math.Min(start, end));
        int updateTo = Math.Max(Math.Max(anchor, caret), Math.Max(start, end));
        anchor = start;
        caret = end;
        int first = Math.Min(start, end);
        int last = Math.Max(start, end);
        for (int i = 0; i < spans.Length; i++)
        {
            var span = spans[i];
            if (span.Start > updateTo) break;
            if (span.End < updateFrom || CellsAt(i) is not { } cells) continue;
            Paint(cells.Name, span.Start, span.ValueStart - NameSeparator.Length);
            Paint(cells.Value, span.ValueStart, span.End);
        }

        void Paint(SelectableTextBlock cell, int cellStart, int cellEnd)
        {
            cell.SelectionStart = Math.Clamp(first, cellStart, cellEnd) - cellStart;
            cell.SelectionEnd = Math.Clamp(last, cellStart, cellEnd) - cellStart;
        }
    }

    private async Task CopySelection()
    {
        if (anchor != caret && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(Text[Math.Min(anchor, caret)..Math.Max(anchor, caret)]);
    }
}
