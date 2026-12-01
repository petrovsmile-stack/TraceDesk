using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TraceDesk.Desktop;

internal readonly record struct DiffSearchHit(int RowIndex, bool RightSide, int Start, int Length);

public sealed class DiffText : RichTextBox
{
    public static readonly DependencyProperty MatchProperty = DependencyProperty.Register(nameof(Match), typeof(object), typeof(DiffText),
        new PropertyMetadata(null, MatchChanged));
    public static readonly DependencyProperty WrapLineProperty = DependencyProperty.Register(nameof(WrapLine), typeof(bool), typeof(DiffText),
        new PropertyMetadata(false, (sender, _) => ((DiffText)sender).SizePage()));
    public object? Match { get => GetValue(MatchProperty); set => SetValue(MatchProperty, value); }
    public bool WrapLine { get => (bool)GetValue(WrapLineProperty); set => SetValue(WrapLineProperty, value); }
    public bool RightSide { get; set; }

    private readonly Paragraph line = new() { Margin = new Thickness(0) };
    private string text = "";

    public DiffText()
    {
        Document = new FlowDocument(line) { PagePadding = new Thickness(0) };
        DataContextChanged += (_, _) => RenderLine();
        Loaded += (_, _) => SizePage();
    }

    private static void MatchChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var view = (DiffText)sender;
        if (view.VisibleMatch(e.OldValue) != null || view.VisibleMatch(e.NewValue) != null) view.RenderLine();
    }

    private DiffSearchHit? VisibleMatch(object? match) =>
        match is KeyValuePair<ComparedLine, DiffSearchHit> entry && ReferenceEquals(entry.Key, DataContext) &&
        entry.Value.RightSide == RightSide ? entry.Value : null;

    private void SizePage()
    {
        if (WrapLine || text.Length == 0) { Document.PageWidth = double.NaN; return; }
        var measured = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Brushes.Transparent,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        Document.PageWidth = Math.Min(1_000_000, Math.Ceiling(measured.WidthIncludingTrailingWhitespace) + 2);
    }

    private void RenderLine()
    {
        line.Inlines.Clear();
        var row = DataContext as ComparedLine;
        text = (RightSide ? row?.RightText : row?.LeftText) ?? "";
        var other = RightSide ? row?.LeftText : row?.RightText;
        int from = 0, until = 0;
        if (row?.Changed == true && other != null)
        {
            int suffix = 0, common = Math.Min(text.Length, other.Length);
            while (from < common && text[from] == other[from]) from++;
            while (suffix < common - from && text[^(suffix + 1)] == other[^(suffix + 1)]) suffix++;
            if (from > 0 && from < text.Length && char.IsLowSurrogate(text[from])) from--;
            if (suffix > 0 && char.IsLowSurrogate(text[^suffix])) suffix--;
            until = text.Length - suffix;
        }

        var match = VisibleMatch(Match);
        int matchStart = match?.Start ?? 0, matchEnd = Math.Min(text.Length, matchStart + (match?.Length ?? 0));
        if (matchStart > text.Length) matchStart = matchEnd;
        var cuts = new[] { 0, text.Length, from, until, matchStart, matchEnd }.Distinct().Order().ToArray();
        for (int i = 1; i < cuts.Length; i++)
        {
            int start = cuts[i - 1];
            var run = new Run(text[start..cuts[i]]);
            if (start >= matchStart && start < matchEnd)
            {
                run.SetResourceReference(TextElement.BackgroundProperty, "Accent");
                run.SetResourceReference(TextElement.ForegroundProperty, "OnAccent");
            }
            else if (start >= from && start < until)
            {
                run.FontWeight = FontWeights.SemiBold;
                run.SetResourceReference(TextElement.BackgroundProperty, "Selection");
                run.SetResourceReference(TextElement.ForegroundProperty, "SelectionInk");
            }
            line.Inlines.Add(run);
        }
        SizePage();
    }
}
