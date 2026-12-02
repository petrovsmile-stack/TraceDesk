using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace TraceDesk.Desktop;

internal readonly record struct DiffSearchHit(int RowIndex, bool RightSide, int Start, int Length);

public sealed class DiffText : TextEditor
{
    private const int ColorLimit = 4 * 1024 * 1024;
    private const int LineColorLimit = 16 * 1024;
    internal IReadOnlyList<ComparedLine> Rows { get; private set; } = [];
    internal event Action<ComparedLine>? ToggleFold;
    public bool RightSide { get; set; }
    private IReadOnlyDictionary<ComparedLine, JsonTextView.TokenSpan[]> syntax =
        new Dictionary<ComparedLine, JsonTextView.TokenSpan[]>();
    private (int Row, int Start, int Length)? search;

    public DiffText()
    {
        IsReadOnly = true;
        Options.EnableRectangularSelection = false;
        FontSize = 12.5;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Visible;
        SetResourceReference(FontFamilyProperty, "CodeFont");
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Ink");
        TextArea.SetResourceReference(TextArea.SelectionBrushProperty, "Selection");
        TextArea.SetResourceReference(TextArea.SelectionForegroundProperty, "SelectionInk");

        var view = TextArea.TextView;
        view.LineTransformers.Add(new LineColors(this));
        view.BackgroundRenderers.Add(new RowTint(this));
        var gutter = new DiffGutter(this);
        TextArea.LeftMargins.Add(gutter);
        view.VisualLinesChanged += (_, _) => gutter.InvalidateVisual();
        view.ScrollOffsetChanged += (_, _) => gutter.InvalidateVisual();

        CommandManager.AddPreviewExecutedHandler(TextArea, (_, e) =>
        {
            if (e.Command != ApplicationCommands.Copy) return;
            e.Handled = true;
            var content = SelectedComparedText();
            if (content.Length > 0) Clipboard.SetText(content);
        });
        ContextMenu = new ContextMenu();
        ContextMenu.Items.Add(new MenuItem
        {
            Header = "Копировать", Command = ApplicationCommands.Copy, CommandTarget = TextArea
        });
        TextArea.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || RowAt(TextArea.Caret.Line - 1) is not { IsFold: true } fold) return;
            e.Handled = true;
            ToggleFold?.Invoke(fold);
        };
        view.PreviewMouseLeftButtonDown += (_, e) =>
        {
            int index = LineAtY(view, e.GetPosition(view).Y);
            if (RowAt(index) is not { IsFold: true } fold) return;
            e.Handled = true;
            ToggleFold?.Invoke(fold);
        };
    }

    private ComparedLine? RowAt(int index) => (uint)index < (uint)Rows.Count ? Rows[index] : null;
    private static int LineAtY(TextView view, double y) =>
        view.GetVisualLineFromVisualTop(y + view.VerticalOffset)?.FirstDocumentLine.LineNumber - 1 ?? -1;

    private string? Content(ComparedLine row) => RightSide ? row.RightText : row.LeftText;

    internal void SetRows(IReadOnlyList<ComparedLine> rows, IReadOnlyDictionary<ComparedLine, JsonTextView.TokenSpan[]> tokens)
    {
        Rows = rows;
        syntax = tokens;
        search = null;
        Document = new TextDocument(string.Join("\n", rows.Select(row =>
            row.IsFold ? row.FoldLabel(RightSide) : row.GroupLabel ?? Content(row) ?? "")));
    }

    internal string SelectedComparedText()
    {
        if (SelectionLength == 0) return "";
        int start = SelectionStart, end = start + SelectionLength;
        var line = Document.GetLineByOffset(start);
        var result = new StringBuilder();
        DocumentLine? lastContentLine = null;
        for (; line != null && line.Offset < end; line = line.NextLine)
        {
            var row = RowAt(line.LineNumber - 1);
            if (row == null || Content(row) is not { } text) continue;
            if (lastContentLine != null) result.AppendLine();
            int from = Math.Clamp(start - line.Offset, 0, text.Length);
            int until = Math.Clamp(end - line.Offset, from, text.Length);
            result.Append(text.AsSpan(from, until - from));
            lastContentLine = line;
        }
        if (lastContentLine != null && end > lastContentLine.EndOffset &&
            Rows.Skip(lastContentLine.LineNumber).Any(row => Content(row) != null))
            result.AppendLine();
        return result.ToString();
    }

    internal void MarkSearch(int row, int start, int length)
    {
        RedrawSearch();
        search = (row, start, length);
        RedrawSearch();
    }

    internal void ClearSearch()
    {
        var old = search;
        search = null;
        if (old is { } hit) RedrawRow(hit.Row);
    }

    private void RedrawSearch()
    {
        if (search is { } hit) RedrawRow(hit.Row);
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

    internal sealed record Structure(Dictionary<ComparedLine, JsonTextView.TokenSpan[]> Tokens, Dictionary<int, string> FoldPaths);

    internal static Structure ScanRows(IReadOnlyList<ComparedLine> rows, bool right, bool enabled,
        IReadOnlyList<ComparisonFold> folds, CancellationToken cancellation)
    {
        var result = new Dictionary<ComparedLine, JsonTextView.TokenSpan[]>(ReferenceEqualityComparer.Instance);
        if (!enabled) return new(result, []);
        var source = new StringBuilder();
        var offsets = new List<(ComparedLine Row, int Start, int Length)>();
        var resumePoints = new List<(int Row, int Offset)>(folds.Count);
        for (int i = 0, foldIndex = 0; i < rows.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var row = rows[i];
            string? text = right ? row.RightText : row.LeftText;
            if (foldIndex < folds.Count && folds[foldIndex].End == i)
            {
                if (text != null) resumePoints.Add((i, source.Length));
                foldIndex++;
            }
            if (text == null) continue;
            if (text.Length + 1 > ColorLimit - source.Length) return new(result, []);
            if (text.Length <= LineColorLimit) offsets.Add((row, source.Length, text.Length));
            source.Append(text).Append('\n');
        }

        string json = source.ToString();
        var tokens = JsonTextView.Scan(json, multipleValues: true, allowTrailingCommas: true, colorLimit: ColorLimit);
        int index = 0;
        foreach (var (row, start, length) in offsets)
        {
            while (index < tokens.Length && tokens[index].Start < start) index++;
            int first = index;
            while (index < tokens.Length && tokens[index].Start < start + length)
            {
                var token = tokens[index];
                tokens[index++] = token with { Start = token.Start - start, End = token.End - start };
            }
            if (first < index) result.Add(row, tokens[first..index]);
        }
        return new(result, JsonComparison.FoldBreadcrumbs(json, resumePoints, cancellation));
    }

    internal static (int Start, int End) ChangeSpan(string text, string? other)
    {
        if (other == null || text == other) return (0, 0);
        int prefix = 0, suffix = 0, common = Math.Min(text.Length, other.Length);
        while (prefix < common && text[prefix] == other[prefix]) prefix++;
        while (suffix < common - prefix && text[^(suffix + 1)] == other[^(suffix + 1)]) suffix++;
        if (prefix > 0 && prefix < text.Length && char.IsLowSurrogate(text[prefix])) prefix--;
        if (suffix > 0 && char.IsLowSurrogate(text[^suffix])) suffix--;
        return (prefix, text.Length - suffix);
    }

    private static bool Touches(JsonTextView.TokenSpan token, int start, int end) =>
        start == end ? token.Start <= start && start <= token.End : token.Start < end && start < token.End;

    private Brush BrushFor(string key) => (Brush)FindResource(key);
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
                    properties.SetForegroundBrush(owner.BrushFor("Muted"));
                    properties.SetTypeface(new Typeface((FontFamily)owner.FindResource("UiFont"), FontStyles.Normal,
                        FontWeights.SemiBold, FontStretches.Normal));
                });
                return;
            }

            string? text = owner.Content(row);
            string? other = owner.RightSide ? row.LeftText : row.RightText;
            var (from, until) = row.Changed && text != null ? ChangeSpan(text, other) : (0, 0);
            if (owner.syntax.TryGetValue(row, out var tokens))
            {
                foreach (var token in tokens)
                {
                    bool changedNumber = token.Kind == JsonTokenType.Number && row.Changed && other != null &&
                        text != other && Touches(token, from, until);
                    Style(token.Start, token.End, properties =>
                    {
                        properties.SetForegroundBrush(owner.BrushFor(changedNumber ? "Ink" : JsonTextView.TokenBrushKey(token.Kind)));
                        if (changedNumber) properties.SetBackgroundBrush(owner.BrushFor(owner.DiffBrush));
                    });
                }
            }

            Style(from, until, properties =>
            {
                properties.SetBackgroundBrush(owner.BrushFor(owner.DiffBrush));
                properties.SetForegroundBrush(owner.BrushFor("Ink"));
                var font = properties.Typeface;
                properties.SetTypeface(new Typeface(font.FontFamily, font.Style, FontWeights.Bold, font.Stretch));
                properties.SetTextDecorations(TextDecorations.Underline);
            });

            if (owner.search is { } hit && hit.Row == index)
                Style(hit.Start, hit.Start + hit.Length, properties =>
                {
                    properties.SetBackgroundBrush(owner.BrushFor("Accent"));
                    properties.SetForegroundBrush(owner.BrushFor("OnAccent"));
                });
        }
    }

    private sealed class RowTint(DiffText owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView view, DrawingContext drawing)
        {
            if (!view.VisualLinesValid) return;
            var brush = owner.BrushFor(owner.DiffBrush);
            foreach (var line in view.VisualLines)
            {
                var row = owner.RowAt(line.FirstDocumentLine.LineNumber - 1);
                var bounds = new Rect(0, line.VisualTop - view.VerticalOffset, view.ActualWidth, line.Height);
                if (row is { IsAnnotation: true })
                {
                    drawing.DrawRectangle(owner.BrushFor("Canvas"), null, bounds);
                    continue;
                }
                if (row is { Changed: true } && owner.Content(row) != null)
                {
                    drawing.PushOpacity(.35);
                    drawing.DrawRectangle(brush, null, bounds);
                    drawing.Pop();
                }
            }
        }
    }

    private sealed class DiffGutter(DiffText owner) : AbstractMargin
    {
        protected override Size MeasureOverride(Size availableSize) => new(64, 0);

        protected override void OnRender(DrawingContext drawing)
        {
            var view = TextView;
            if (view == null || !view.VisualLinesValid) return;
            drawing.DrawRectangle(owner.BrushFor("Canvas"), null, new Rect(RenderSize));
            var face = new Typeface(owner.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (var line in view.VisualLines)
            {
                var row = owner.RowAt(line.FirstDocumentLine.LineNumber - 1);
                if (row == null) continue;
                int? number = owner.RightSide ? row.RightNumber : row.LeftNumber;
                string marker = row.IsFold ? (row.FoldExpanded ? "▾" : "▸") :
                    owner.RightSide ? row.RightMarker : row.LeftMarker;
                double y = line.VisualTop - view.VerticalOffset;
                Draw(number?.ToString(CultureInfo.InvariantCulture) ?? "", "Muted", 42, true);
                Draw(marker, row.IsFold ? "Muted" : owner.MarkerBrush, 48, false);

                void Draw(string value, string brush, double x, bool alignRight)
                {
                    if (value.Length == 0) return;
                    var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        face, owner.FontSize, owner.BrushFor(brush), dpi);
                    drawing.DrawText(text, new Point(alignRight ? x - text.Width : x, y));
                }
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (TextView == null || owner.RowAt(LineAtY(TextView, e.GetPosition(this).Y)) is not { IsFold: true } fold) return;
            e.Handled = true;
            owner.ToggleFold?.Invoke(fold);
        }
    }
}
