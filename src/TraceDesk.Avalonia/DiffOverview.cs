using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class DiffOverview : Control
{
    private int[] changes = [];
    private int[] groups = [];
    private IReadOnlyList<ComparedLine> lines = [];
    private int active = -1;

    internal event Action<int>? Jump;
    internal bool HasChanges => changes.Length != 0;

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
        return scope != lines[previous].ElementScope || (scope < 0 && next != previous + 1);
    }

    internal void MoveGroup(int delta)
    {
        if (groups.Length == 0) return;
        int position = Array.BinarySearch(groups, active);
        if (position < 0) position = delta > 0 ? ~position - 1 : ~position;
        Select(groups[(position + delta + groups.Length) % groups.Length]);
    }

    internal void SetActive(int index)
    {
        active = index;
        InvalidateVisual();
    }

    public override void Render(DrawingContext drawing)
    {
        drawing.DrawRectangle(DiffText.BrushFor("SurfaceAlt"), null, new Rect(Bounds.Size));
        if (changes.Length == 0 || Bounds.Height < 3 || Bounds.Width < 4) return;
        var removed = DiffText.BrushFor("Error");
        var added = DiffText.BrushFor("SocketOutgoing");
        double half = (Bounds.Width - 4) / 2;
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
            drawing.DrawRectangle(DiffText.BrushFor("Accent"), null, new Rect(0, Position(active), Bounds.Width, 2));
    }

    private double Position(int index) => (Bounds.Height - 2) * index / Math.Max(1, lines.Count - 1);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || changes.Length == 0 || Bounds.Height < 3) return;
        int target = (int)Math.Round(e.GetPosition(this).Y / (Bounds.Height - 2) * (lines.Count - 1));
        int i = Array.BinarySearch(changes, target);
        if (i < 0)
        {
            i = Math.Min(~i, changes.Length - 1);
            if (i > 0 && target - changes[i - 1] < changes[i] - target) i--;
        }
        Focus();
        Select(changes[i]);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (changes.Length == 0 || e.Key is not (Key.Up or Key.Down)) return;
        int index = Array.BinarySearch(changes, active);
        bool previous = e.Key == Key.Up;
        int next = index >= 0 ? index + (previous ? -1 : 1) : ~index - (previous ? 1 : 0);
        Select(changes[(next + changes.Length) % changes.Length]);
        e.Handled = true;
    }

    private void Select(int index)
    {
        SetActive(index);
        Jump?.Invoke(index);
    }
}
