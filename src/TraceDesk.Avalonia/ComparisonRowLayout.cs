using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace TraceDesk.Avalonia;

internal sealed class ComparisonRowLayout
{
    private readonly Pane left, right;
    private bool redrawPending;

    internal ComparisonRowLayout(DiffText leftEditor, DiffText rightEditor)
    {
        left = new(leftEditor);
        right = new(rightEditor);
        left.View.LineTransformers.Add(new Padding(left, right));
        right.View.LineTransformers.Add(new Padding(right, left));
        left.View.SizeChanged += ViewSizeChanged;
        right.View.SizeChanged += ViewSizeChanged;
    }

    private void ViewSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (redrawPending || !args.WidthChanged || !left.Editor.WordWrap) return;
        redrawPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            redrawPending = false;
            left.View.Redraw();
            right.View.Redraw();
        }, DispatcherPriority.Render);
    }

    private sealed class Pane : IVisualLineTransformer
    {
        private readonly TextView measure;
        private double probeDescent;
        internal DiffText Editor { get; }
        internal TextView View => Editor.TextArea.TextView;
        internal double Width => View.Bounds.Width;

        internal Pane(DiffText editor)
        {
            Editor = editor;
            measure = new() { Options = editor.Options, UseLayoutRounding = false };
            measure.LineTransformers.Add(this);
            ((ILogicalScrollable)measure).CanHorizontallyScroll = false;
        }

        internal double Measure(string text, double spacerDescent = 0)
        {
            if (spacerDescent == 0 && text.Length * View.WideSpaceWidth < Width &&
                text.AsSpan().IndexOfAnyExceptInRange(' ', '~') < 0)
                return View.DefaultLineHeight;

            // Use the editor's formatter and wrapping options to measure just this row.
            measure.SetValue(TemplatedControl.FontFamilyProperty, Editor.FontFamily);
            measure.SetValue(TemplatedControl.FontSizeProperty, Editor.FontSize);
            probeDescent = spacerDescent;
            measure.Document = new TextDocument(text);
            measure.Measure(new Size(Width, 0));
            double height = measure.GetOrConstructVisualLine(measure.Document.GetLineByNumber(1)).Height;
            measure.Document = null;
            return height;
        }

        public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
        {
            if (probeDescent > 0) context.VisualLine.ReplaceElement(elements.Count, 0, new Spacer(probeDescent));
        }
    }

    private sealed class Padding(Pane pane, Pane peer) : IVisualLineTransformer
    {
        public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
        {
            int index = context.VisualLine.FirstDocumentLine.LineNumber - 1;
            if (!pane.Editor.WordWrap || !peer.Editor.WordWrap || pane.Width <= 0 || peer.Width <= 0 ||
                (uint)index >= (uint)pane.Editor.Rows.Count) return;

            var row = pane.Editor.Rows[index];
            string leftText = row.IsFold ? row.FoldLabel(false) : row.GroupLabel ?? row.LeftText ?? "";
            string rightText = row.IsFold ? row.FoldLabel(true) : row.GroupLabel ?? row.RightText ?? "";
            if (leftText == rightText && pane.Width == peer.Width) return;

            string text = pane.Editor.RightSide ? rightText : leftText;
            double own = pane.Measure(text);
            double other = peer.Measure(pane.Editor.RightSide ? leftText : rightText);
            if (other <= own + .01) return;

            // The formatter adds the text above the final baseline to the spacer's descent.
            double descent = other - (pane.Measure(text, other) - other);
            if (descent > 0) context.VisualLine.ReplaceElement(elements.Count, 0, new Spacer(descent));
        }
    }

    // Reserve room below the final wrapped segment while keeping the document and its offsets intact.
    private sealed class Spacer(double descent) : VisualLineElement(1, 0)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
            new SpacerRun(descent, context.GlobalTextRunProperties);
    }

    private sealed class SpacerRun(double descent, TextRunProperties properties) : DrawableTextRun
    {
        public override Size Size => new(0, descent);
        public override double Baseline => 0;
        public override TextRunProperties Properties => properties;
        public override void Draw(DrawingContext drawingContext, Point origin) { }
    }
}
