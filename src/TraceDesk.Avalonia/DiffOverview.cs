using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class DiffOverview : Control
{
    private int[] changes = [];
    private IReadOnlyList<ComparedLine> lines = [];
    private int active = -1;

    internal event Action<int>? Jump;
    internal bool HasChanges => changes.Length != 0;
    internal int Count => changes.Length;
    internal int ActiveOrdinal => Math.Max(0, Array.BinarySearch(changes, active) + 1);

    internal void Update(IReadOnlyList<ComparedLine> rows)
    {
        if (ReferenceEquals(rows, lines)) return;
        lines = rows;
        changes = Enumerable.Range(0, rows.Count).Where(i => rows[i].Changed).ToArray();
        active = -1;
        InvalidateVisual();
    }

    internal int Active => active;

    internal void MoveChange(int delta, int? visibleAnchor = null)
    {
        int next = Target(delta, visibleAnchor);
        if (next >= 0) Select(changes[next]);
    }

    internal int Target(int delta, int? visibleAnchor)
    {
        if (changes.Length == 0) return -1;
        int position = Array.BinarySearch(changes, visibleAnchor ?? active);
        int next = position >= 0 ? position + (visibleAnchor.HasValue && delta > 0 ? 0 : delta)
            : ~position - (delta < 0 ? 1 : 0);
        if (active < 0 && !visibleAnchor.HasValue && delta < 0) next = changes.Length - 1;
        return (uint)next < (uint)changes.Length ? next : -1;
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
        MoveChange(e.Key == Key.Up ? -1 : 1);
        e.Handled = true;
    }

    private void Select(int index)
    {
        SetActive(index);
        Jump?.Invoke(index);
    }
}
