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
    public bool RightSide { get; set; }
    private ComparisonSyntax syntax = ComparisonSyntax.Empty;
    private IReadOnlyDictionary<ComparedLine, InlineComparison.Change[]> changes =
        FrozenDictionary<ComparedLine, InlineComparison.Change[]>.Empty;
    private (int Row, int Start, int Length)? search;
    private readonly DiffGutter gutter;
    private ComparedLine? activeDifference;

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
        view.AddHandler(PointerPressedEvent, (_, e) => InvokeFold(view, e), RoutingStrategies.Tunnel);
        var copy = new MenuItem { Header = "Копировать" };
        copy.Click += (_, _) => CopySelection();
        ContextMenu = new ContextMenu { ItemsSource = new[] { copy } };
        ContextMenu.Opening += (_, _) => copy.IsEnabled = SelectionLength > 0;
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
        else if (e.Key == Key.Enter && RowAt(TextArea.Caret.Line - 1) is { IsFold: true } fold)
        {
            e.Handled = true;
            ToggleFold?.Invoke(fold);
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
    private string? Content(ComparedLine row) => RightSide ? row.RightText : row.LeftText;

    internal void SetRows(IReadOnlyList<ComparedLine> rows, ComparisonSyntax tokens,
        IReadOnlyDictionary<ComparedLine, InlineComparison.Change[]> inlineChanges)
    {
        var previous = Rows;
        Rows = rows;
        syntax = tokens;
        changes = inlineChanges;
        search = null;
        string Line(ComparedLine row) => row.IsFold ? row.FoldLabel(RightSide) : row.GroupLabel ?? Content(row) ?? "";
        int prefix = 0, suffix = 0;
        int common = Math.Min(previous.Count, rows.Count);
        while (prefix < common && previous[prefix] == rows[prefix]) prefix++;
        while (suffix < common - prefix && previous[^(suffix + 1)] == rows[^(suffix + 1)]) suffix++;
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
        var replacement = string.Join("\n", rows.Skip(prefix).Take(rows.Count - prefix - suffix).Select(Line));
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
            if (RowAt(line.LineNumber - 1) is not { } row || Content(row) is not { } text) continue;
            if (last != null) result.AppendLine();
            int from = Math.Clamp(start - line.Offset, 0, text.Length);
            int until = Math.Clamp(end - line.Offset, from, text.Length);
            result.Append(text.AsSpan(from, until - from));
            last = line;
        }
        if (last != null && end > last.EndOffset && Rows.Skip(last.LineNumber).Any(row => Content(row) != null))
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

    private void InvokeFold(Control source, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(source).Properties.IsLeftButtonPressed) return;
        var view = TextArea.TextView;
        var line = view.GetVisualLineFromVisualTop(e.GetPosition(source).Y + view.VerticalOffset);
        if (line == null || RowAt(line.FirstDocumentLine.LineNumber - 1) is not { IsFold: true } fold) return;
        e.Handled = true;
        ToggleFold?.Invoke(fold);
    }

    internal static IBrush BrushFor(string key) =>
        Application.Current?.Resources.TryGetResource(key, null, out object? value) == true && value is IBrush brush ? brush : Brushes.Transparent;

    private string DiffBrush => RightSide ? "HighlightGreen" : "DiffRemoved";
    private string MarkerBrush => RightSide ? "SocketOutgoing" : "Error";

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

            if (owner.syntax.Tokens.TryGetValue(row, out var tokens))
            {
                foreach (var token in tokens)
                    Style(token.Start, token.End, properties => properties.SetForegroundBrush(BrushFor(TokenColor(token.Kind))));
            }
            if (owner.changes.TryGetValue(row, out var changes))
            {
                foreach (var change in changes)
                {
                    int from = owner.RightSide ? change.RightStart : change.LeftStart;
                    int until = owner.RightSide ? change.RightEnd : change.LeftEnd;
                    Style(from, until, properties =>
                    {
                        properties.SetBackgroundBrush(BrushFor(owner.DiffBrush));
                        properties.SetForegroundBrush(BrushFor("Ink"));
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
                var row = owner.RowAt(line.FirstDocumentLine.LineNumber - 1);
                var bounds = new Rect(0, line.VisualTop - view.VerticalOffset, view.Bounds.Width, line.Height);
                if (row is { IsAnnotation: true }) drawing.DrawRectangle(BrushFor("Canvas"), null, bounds);
                else if (row is { Changed: true } && owner.Content(row) != null)
                {
                    using var opacity = drawing.PushOpacity(.35);
                    drawing.DrawRectangle(BrushFor(owner.DiffBrush), null, bounds);
                }
            }
        }
    }

    private sealed class DiffGutter(DiffText owner) : AbstractMargin
    {
        protected override Size MeasureOverride(Size availableSize) => new(64, 0);
        public override void Render(DrawingContext drawing)
        {
            var view = TextView;
            if (view == null || !view.VisualLinesValid) return;
            drawing.DrawRectangle(BrushFor("Canvas"), null, new Rect(Bounds.Size));
            var face = new Typeface(owner.FontFamily);
            foreach (var line in view.VisualLines)
            {
                var row = owner.RowAt(line.FirstDocumentLine.LineNumber - 1);
                if (row == null) continue;
                int? number = owner.RightSide ? row.RightNumber : row.LeftNumber;
                string marker = row.IsFold ? (row.FoldExpanded ? "▾" : "▸") : owner.RightSide ? row.RightMarker : row.LeftMarker;
                double y = line.VisualTop - view.VerticalOffset;
                if (ReferenceEquals(row, owner.activeDifference))
                    drawing.DrawRectangle(BrushFor("Accent"), null, new Rect(2, y + 1, 3, Math.Max(1, line.Height - 2)));
                Draw(number?.ToString(CultureInfo.InvariantCulture) ?? "", "Muted", 42, true);
                Draw(marker, row.IsFold ? "Muted" : owner.MarkerBrush, 48, false);

                void Draw(string value, string brush, double x, bool alignRight)
                {
                    if (value.Length == 0) return;
                    var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        face, owner.FontSize, BrushFor(brush));
                    drawing.DrawText(text, new Point(alignRight ? x - text.Width : x, y));
                }
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e) => owner.InvokeFold(this, e);
    }
}
