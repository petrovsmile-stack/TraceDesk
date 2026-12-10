using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class DiffText : TextEditor
{
    internal IReadOnlyList<ComparedLine> Rows { get; private set; } = [];
    internal event Action<ComparedLine>? ToggleFold;
    internal event Action<ComparedLine>? InspectRow;
    public bool RightSide { get; set; }
    public bool Inline { get; set; }
    private ComparisonSyntax syntax = ComparisonSyntax.Empty;
    private ComparisonSyntax? rightSyntax;
    private IReadOnlyList<bool>? rowSides;
    private IReadOnlyDictionary<ComparedLine, InlineComparison.Change[]> changes =
        FrozenDictionary<ComparedLine, InlineComparison.Change[]>.Empty;
    private (int Row, int Start, int Length)? search;
    private readonly DiffGutter gutter;
    private ComparedLine? activeDifference;
    private bool softHighlight, inspectJsonFields;
    private (IPointer Pointer, Point Start, ComparedLine Row)? inspectPress;

    internal void MarkDifference(ComparedLine? row)
    {
        if (ReferenceEquals(row, activeDifference)) return;
        activeDifference = row;
        gutter.InvalidateVisual();
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    public DiffText()
    {
        IsReadOnly = true;
        Options.EnableRectangularSelection = false;
        // AvaloniaEdit replaces the diff colors when it renders an automatic link.
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        Bind(FontFamilyProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("CodeFont"));
        Bind(FontSizeProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("CodeFontSize"));
        Bind(WordWrapProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ToolWordWrap"));
        var view = TextArea.TextView;
        view.LineTransformers.Add(new LineColors(this));
        view.BackgroundRenderers.Add(new RowTint(this));
        gutter = new DiffGutter(this);
        TextArea.LeftMargins.Add(gutter);
        view.VisualLinesChanged += (_, _) => gutter.InvalidateVisual();
        view.ScrollOffsetChanged += (_, _) => gutter.InvalidateVisual();

        AddHandler(KeyDownEvent, OnEditorKey, RoutingStrategies.Tunnel);
        view.AddHandler(PointerPressedEvent, (_, e) => BeginRowClick(view, e), RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, e) => EndRowClick(view, e), RoutingStrategies.Bubble, handledEventsToo: true);
        var copy = new MenuItem { Header = "Копировать" };
        copy.Click += (_, _) => CopySelection();
        ContextMenu = new ContextMenu { ItemsSource = new[] { copy } };
        ContextMenu.Opening += (_, _) => copy.IsEnabled = SelectionLength > 0;
    }

    internal void SetAppearance(bool soft, bool inspect)
    {
        if (softHighlight == soft && inspectJsonFields == inspect) return;
        softHighlight = soft;
        inspectJsonFields = inspect;
        inspectPress = null;
        TextArea.TextView.Redraw();
        gutter.InvalidateVisual();
    }

    internal void UpdatePalette()
    {
        Background = BrushFor("Surface");
        Foreground = BrushFor("Ink");
        TextArea.SelectionBrush = BrushFor("Selection");
        TextArea.SelectionForeground = BrushFor("SelectionInk");
        TextArea.TextView.Redraw();
        gutter.InvalidateVisual();
    }

    private void OnEditorKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            e.Handled = true;
            CopySelection();
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && RowAt(TextArea.Caret.Line - 1) is { } row)
        {
            if (row.IsFold)
            {
                e.Handled = true;
                ToggleFold?.Invoke(row);
            }
            else if (SelectionLength == 0 && CanInspect(row))
            {
                e.Handled = true;
                InspectRow?.Invoke(row);
            }
        }
    }

    private async void CopySelection()
    {
        var content = SelectedComparedText();
        if (content.Length > 0 && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            try { await clipboard.SetTextAsync(content); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException) { }
        }
    }

    private ComparedLine? RowAt(int index) => (uint)index < (uint)Rows.Count ? Rows[index] : null;
    internal bool IsRightRow(int index) => rowSides?[index] ?? RightSide;
    private string? Content(ComparedLine row, int index) => IsRightRow(index) ? row.RightText : row.LeftText;

    internal void SetRows(IReadOnlyList<ComparedLine> rows, ComparisonSyntax tokens,
        IReadOnlyDictionary<ComparedLine, InlineComparison.Change[]> inlineChanges,
        IReadOnlyList<bool>? sides = null, ComparisonSyntax? rightTokens = null)
    {
        var previous = Rows;
        var previousSides = rowSides;
        Rows = rows;
        rowSides = sides;
        syntax = tokens;
        rightSyntax = rightTokens;
        changes = inlineChanges;
        search = null;
        string Line(ComparedLine row, int index) => row.IsFold ? row.FoldLabel(IsRightRow(index)) : row.GroupLabel ?? Content(row, index) ?? "";
        bool SameRow(int oldIndex, int index) => previous[oldIndex] == rows[index] &&
            (previousSides?[oldIndex] ?? RightSide) == IsRightRow(index);
        int prefix = 0, suffix = 0;
        int common = Math.Min(previous.Count, rows.Count);
        while (prefix < common && SameRow(prefix, prefix)) prefix++;
        while (suffix < common - prefix && SameRow(previous.Count - suffix - 1, rows.Count - suffix - 1)) suffix++;
        if (prefix == previous.Count && prefix == rows.Count) { TextArea.TextView.Redraw(); return; }
        if (prefix == 0 && suffix == 0 || Document == null)
        {
            Document = new TextDocument(string.Join("\n", rows.Select(Line)));
            Document.UndoStack.SizeLimit = 0;
            return;
        }
        // Include one common boundary line so delimiters are correct on both insertion and deletion.
        prefix = Math.Max(0, prefix - 1);
        suffix = Math.Max(0, suffix - 1);
        int start = Document.GetLineByNumber(prefix + 1).Offset;
        int end = suffix == 0 ? Document.TextLength : Document.GetLineByNumber(previous.Count - suffix + 1).Offset;
        var replacement = string.Join("\n", rows.Skip(prefix).Take(rows.Count - prefix - suffix).Select((row, index) => Line(row, prefix + index)));
        Document.Replace(start, end - start, suffix == 0 ? replacement : replacement + "\n");
    }

    internal string SelectedComparedText()
    {
        if (SelectionLength == 0) return "";
        int start = SelectionStart, end = start + SelectionLength;
        var result = new StringBuilder();
        DocumentLine? last = null;
        for (var line = Document.GetLineByOffset(start); line != null && line.Offset < end; line = line.NextLine)
        {
            int index = line.LineNumber - 1;
            if (RowAt(index) is not { } row || Content(row, index) is not { } text) continue;
            if (last != null) result.AppendLine();
            int from = Math.Clamp(start - line.Offset, 0, text.Length);
            int until = Math.Clamp(end - line.Offset, from, text.Length);
            result.Append(text.AsSpan(from, until - from));
            last = line;
        }
        if (last != null && end > last.EndOffset && Rows.Skip(last.LineNumber).Where((row, index) => Content(row, last.LineNumber + index) != null).Any())
            result.AppendLine();
        return result.ToString();
    }

    internal void MarkSearch(int row, int start, int length)
    {
        ClearSearch();
        search = (row, start, length);
        RedrawRow(row);
    }

    internal void ClearSearch()
    {
        var old = search;
        search = null;
        if (old is { } hit) RedrawRow(hit.Row);
    }

    private void RedrawRow(int row)
    {
        if (RowAt(row) == null) return;
        var line = Document.GetLineByNumber(row + 1);
        TextArea.TextView.Redraw(line.Offset, Math.Max(1, line.Length));
    }

    internal void GoToRow(int row, int column = 1)
    {
        if (RowAt(row) != null) ScrollTo(row + 1, column);
    }

    private ComparedLine? RowAtPoint(Control source, PointerEventArgs e)
    {
        var view = TextArea.TextView;
        if (!view.VisualLinesValid) return null;
        var line = view.GetVisualLineFromVisualTop(e.GetPosition(source).Y + view.VerticalOffset);
        return line == null ? null : RowAt(line.FirstDocumentLine.LineNumber - 1);
    }

    private bool CanInspect(ComparedLine row) => inspectJsonFields && JsonComparison.CanInspectFields(row);

    private void BeginRowClick(TextView view, PointerPressedEventArgs e)
    {
        inspectPress = null;
        if (!e.GetCurrentPoint(view).Properties.IsLeftButtonPressed || RowAtPoint(view, e) is not { } row) return;
        if (row.IsFold)
        {
            e.Handled = true;
            ToggleFold?.Invoke(row);
        }
        else if (e.ClickCount == 1 && e.KeyModifiers == KeyModifiers.None && CanInspect(row))
            inspectPress = (e.Pointer, e.GetPosition(view), row);
    }

    private void EndRowClick(TextView view, PointerReleasedEventArgs e)
    {
        var pressed = inspectPress;
        inspectPress = null;
        if (pressed is not { } click || e.Pointer != click.Pointer || e.InitialPressMouseButton != MouseButton.Left || SelectionLength != 0) return;
        var point = e.GetPosition(view);
        if (Math.Abs(point.X - click.Start.X) > 4 || Math.Abs(point.Y - click.Start.Y) > 4 ||
            !new Rect(view.Bounds.Size).Contains(point) || !ReferenceEquals(click.Row, RowAtPoint(view, e))) return;
        InspectRow?.Invoke(click.Row);
    }

    internal static IBrush BrushFor(string key) =>
        Application.Current?.Resources.TryGetResource(key, null, out object? value) == true && value is IBrush brush ? brush : Brushes.Transparent;

    private static string FragmentBrush(bool right) => right ? "ComparisonAddedFragment" : "ComparisonRemovedFragment";
    private static string ChangedRowBrush(bool right) => right ? "ComparisonAddedRow" : "ComparisonRemovedRow";
    private static string MarkerBrush(bool right) => right ? "SocketOutgoing" : "Error";

    private sealed class LineColors(DiffText owner) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            int index = line.LineNumber - 1;
            var row = owner.RowAt(index);
            if (row == null || line.Length == 0) return;

            void Style(int start, int end, Action<VisualLineElementTextRunProperties> action)
            {
                if (start < end && end <= line.Length)
                    ChangeLinePart(line.Offset + start, line.Offset + end, element => action(element.TextRunProperties));
            }

            if (row.IsAnnotation)
            {
                Style(0, line.Length, properties =>
                {
                    properties.SetForegroundBrush(BrushFor("Muted"));
                    properties.SetTypeface(new Typeface(FontFamily.Default, weight: FontWeight.SemiBold));
                });
                return;
            }

            bool right = owner.IsRightRow(index);
            var syntax = right ? owner.rightSyntax ?? owner.syntax : owner.syntax;
            if (syntax.Tokens.TryGetValue(row, out var tokens))
            {
                foreach (var token in tokens)
                    Style(token.Start, token.End, properties => properties.SetForegroundBrush(BrushFor(TokenColor(token.Kind))));
            }
            if (owner.changes.TryGetValue(row, out var changes))
            {
                foreach (var change in changes)
                {
                    int from = right ? change.RightStart : change.LeftStart;
                    int until = right ? change.RightEnd : change.LeftEnd;
                    Style(from, until, properties =>
                    {
                        properties.SetBackgroundBrush(BrushFor(FragmentBrush(right)));
                        properties.SetForegroundBrush(BrushFor("Ink"));
                        if (owner.softHighlight) return;
                        var font = properties.Typeface;
                        properties.SetTypeface(new Typeface(font.FontFamily, font.Style, FontWeight.Bold, font.Stretch));
                        properties.SetTextDecorations(TextDecorations.Underline);
                    });
                }
            }
            if (owner.search is { } hit && hit.Row == index)
                Style(hit.Start, hit.Start + hit.Length, properties =>
                {
                    properties.SetBackgroundBrush(BrushFor("Accent"));
                    properties.SetForegroundBrush(BrushFor("OnAccent"));
                });
        }

        private static string TokenColor(JsonTokenType kind) => kind switch
        {
            JsonTokenType.PropertyName => "JsonKey",
            JsonTokenType.String => "ComparisonJsonString",
            JsonTokenType.Number => "JsonNumber",
            JsonTokenType.True or JsonTokenType.False => "JsonLiteral",
            _ => "JsonNull"
        };
    }

    private sealed class RowTint(DiffText owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;
        public void Draw(TextView view, DrawingContext drawing)
        {
            if (!view.VisualLinesValid) return;
            foreach (var line in view.VisualLines)
            {
                int index = line.FirstDocumentLine.LineNumber - 1;
                var row = owner.RowAt(index);
                var bounds = new Rect(0, line.VisualTop - view.VerticalOffset, view.Bounds.Width, line.Height);
                if (row is { IsAnnotation: true }) drawing.DrawRectangle(BrushFor("Canvas"), null, bounds);
                else if (row is { Changed: true } && owner.Content(row, index) != null)
                    drawing.DrawRectangle(BrushFor(ChangedRowBrush(owner.IsRightRow(index))), null, bounds);
            }
        }
    }

    private sealed class DiffGutter(DiffText owner) : AbstractMargin
    {
        protected override Size MeasureOverride(Size availableSize) => new(owner.Inline ? 110 : 64, 0);
        public override void Render(DrawingContext drawing)
        {
            var view = TextView;
            if (view == null || !view.VisualLinesValid) return;
            drawing.DrawRectangle(BrushFor("Canvas"), null, new Rect(Bounds.Size));
            var face = new Typeface(owner.FontFamily);
            foreach (var line in view.VisualLines)
            {
                int index = line.FirstDocumentLine.LineNumber - 1;
                var row = owner.RowAt(index);
                if (row == null) continue;
                bool right = owner.IsRightRow(index);
                string marker = row.IsFold ? (row.FoldExpanded ? "▾" : "▸") : right ? row.RightMarker : row.LeftMarker;
                double y = line.VisualTop - view.VerticalOffset;
                if (ReferenceEquals(row, owner.activeDifference))
                    drawing.DrawRectangle(BrushFor("Accent"), null, new Rect(2, y + 1, 3, Math.Max(1, line.Height - 2)));
                if (owner.Inline)
                {
                    if (!row.Changed || !right) Draw(row.LeftNumber?.ToString(CultureInfo.InvariantCulture) ?? "", "Muted", 42, true);
                    if (!row.Changed || right) Draw(row.RightNumber?.ToString(CultureInfo.InvariantCulture) ?? "", "Muted", 88, true);
                }
                else Draw((right ? row.RightNumber : row.LeftNumber)?.ToString(CultureInfo.InvariantCulture) ?? "", "Muted", 42, true);
                Draw(marker, row.IsFold ? "Muted" : MarkerBrush(right), owner.Inline ? 94 : 48, false);
                if (owner.CanInspect(row)) Draw("›", "Muted", owner.Inline ? 103 : 57, false);

                void Draw(string value, string brush, double x, bool alignRight)
                {
                    if (value.Length == 0) return;
                    var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        face, owner.FontSize, BrushFor(brush));
                    drawing.DrawText(text, new Point(alignRight ? x - text.Width : x, y));
                }
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || owner.RowAtPoint(this, e) is not { } row) return;
            if (row.IsFold) owner.ToggleFold?.Invoke(row);
            else if (owner.CanInspect(row)) owner.InspectRow?.Invoke(row);
            else return;
            e.Handled = true;
        }
    }
}
