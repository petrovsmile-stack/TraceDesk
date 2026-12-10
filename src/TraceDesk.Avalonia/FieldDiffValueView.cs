using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace TraceDesk.Avalonia;

public sealed class FieldDiffValueView : ContentControl
{
    protected override Type StyleKeyOverride => typeof(ContentControl);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not ComparedFieldValueDisplay value)
        {
            Content = null;
            return;
        }

        var block = new SelectableTextBlock { Focusable = true, TextWrapping = TextWrapping.Wrap };
        string text = value.Value.Expanded ?? value.Value.Text;
        if (value.Value.IsMissing || value.Changes.Length == 0) block.Text = text;
        else SetHighlightedText(block, text, value);

        if (value.Value.CanExpand)
        {
            block.Classes.Add("mono");
            Content = new Expander { Header = value.Value.Text, Content = block };
        }
        else Content = block;
    }

    private static void SetHighlightedText(SelectableTextBlock block, string text, ComparedFieldValueDisplay value)
    {
        var inlines = new InlineCollection();
        var background = block.GetResourceObservable(value.RightSide ? "ComparisonAddedFragment" : "ComparisonRemovedFragment");
        var foreground = block.GetResourceObservable("Ink");
        int offset = 0;
        foreach (var range in value.Changes)
        {
            int start = value.RightSide ? range.RightStart : range.LeftStart;
            int end = value.RightSide ? range.RightEnd : range.LeftEnd;
            if (start >= end) continue;
            if (offset < start) inlines.Add(new Run(text[offset..start]));
            var highlighted = new Run(text[start..end]);
            highlighted.Bind(Run.BackgroundProperty, background);
            highlighted.Bind(Run.ForegroundProperty, foreground);
            inlines.Add(highlighted);
            offset = end;
        }
        if (offset < text.Length) inlines.Add(new Run(text[offset..]));
        block.Inlines = inlines;
    }
}
