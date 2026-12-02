using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public sealed class DiffOverview : FrameworkElement
{
    private int[] changes = [];
    private int[] groups = [];
    private IReadOnlyList<ComparedLine> lines = [];
    private int active = -1;

    internal event Action<int>? Jump;
    internal bool HasChanges => changes.Length > 0;

    internal void Update(IReadOnlyList<ComparedLine> rows)
    {
        if (ReferenceEquals(rows, lines)) return;
        lines = rows;
        changes = Enumerable.Range(0, rows.Count).Where(i => rows[i].Changed).ToArray();
        groups = changes.Where((line, i) => i == 0 || StartsGroup(changes[i - 1], line)).ToArray();
        active = -1;
        InvalidateVisual();
    }

    private bool StartsGroup(int previous, int next)
    {
        int scope = lines[next].ElementScope;
        if (scope != lines[previous].ElementScope) return true;
        return scope < 0 && next != previous + 1;
    }

    internal void MoveGroup(int delta)
    {
        if (groups.Length == 0) return;
        int position = Array.BinarySearch(groups, active);
        if (position < 0) position = delta > 0 ? ~position - 1 : ~position;
        SetActive(groups[(position + delta + groups.Length) % groups.Length]);
        Jump?.Invoke(active);
    }

    internal void SetActive(int index)
    {
        active = index;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        drawing.DrawRectangle((Brush)FindResource("SurfaceAlt"), null, new Rect(RenderSize));
        if (changes.Length == 0 || ActualHeight < 3 || ActualWidth < 4) return;
        var removed = (Brush)FindResource("Error");
        var added = (Brush)FindResource("SocketOutgoing");
        double half = (ActualWidth - 4) / 2;
        int previousLeft = -1, previousRight = -1;
        foreach (int i in changes)
        {
            int y = (int)Math.Round(Position(i));
            if (lines[i].LeftText != null && y != previousLeft)
            {
                drawing.DrawRectangle(removed, null, new Rect(1, y, half, 2));
                previousLeft = y;
            }
            if (lines[i].RightText != null && y != previousRight)
            {
                drawing.DrawRectangle(added, null, new Rect(3 + half, y, half, 2));
                previousRight = y;
            }
        }
        if (active >= 0)
            drawing.DrawRectangle((Brush)FindResource("Accent"), null, new Rect(0, Position(active), ActualWidth, 2));
    }

    private double Position(int index) => (ActualHeight - 2) * index / Math.Max(1, lines.Count - 1);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (changes.Length == 0 || ActualHeight < 3) return;
        int target = (int)Math.Round(e.GetPosition(this).Y / (ActualHeight - 2) * (lines.Count - 1));
        int i = Array.BinarySearch(changes, target);
        if (i < 0)
        {
            i = Math.Min(~i, changes.Length - 1);
            if (i > 0 && target - changes[i - 1] < changes[i] - target) i--;
        }
        Focus();
        SelectChange(i);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (changes.Length == 0 || e.Key is not (Key.Up or Key.Down)) return;
        int i = Array.BinarySearch(changes, active);
        bool previous = e.Key == Key.Up;
        int next = i >= 0 ? i + (previous ? -1 : 1) : ~i - (previous ? 1 : 0);
        SelectChange((next + changes.Length) % changes.Length);
        e.Handled = true;
    }

    private void SelectChange(int index)
    {
        SetActive(changes[index]);
        Jump?.Invoke(active);
    }
}
