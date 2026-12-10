using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed class DiffSearchResults(string query)
{
    // One anchor per matching line, plus one per 128 hits on long lines.
    private readonly List<(int Ordinal, int Row, int Offset, string Text, bool Right)> anchors = [];
    internal int Count { get; private set; }

    internal static DiffSearchResults Find(IReadOnlyList<ComparedLine> rows, bool? right, bool changesOnly,
        string query, CancellationToken token)
    {
        var result = new DiffSearchResults(query);
        if (query.Length == 0) return result;
        for (int i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            if (changesOnly && !row.Changed) continue;
            if (right == false || right == null && (row.Changed || row.RightText == null)) FindIn(row.LeftText, i, false);
            if (right != false) FindIn(row.RightText, i, true);
        }
        return result;

        void FindIn(string? text, int row, bool side)
        {
            if (text == null) return;
            int offset = 0, hits = 0;
            while ((offset = text.IndexOf(query, offset, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                if (hits++ % 128 == 0)
                {
                    token.ThrowIfCancellationRequested();
                    result.anchors.Add((result.Count, row, offset, text, side));
                }
                result.Count++;
                offset += query.Length;
            }
        }
    }

    internal (int Row, int Start, int Length, bool Right) this[int index]
    {
        get
        {
            int low = 0, high = anchors.Count - 1;
            while (low < high)
            {
                int middle = low + (high - low + 1) / 2;
                if (anchors[middle].Ordinal <= index) low = middle;
                else high = middle - 1;
            }
            var (ordinal, row, offset, text, right) = anchors[low];
            for (; ordinal < index; ordinal++)
                offset = text.IndexOf(query, offset + query.Length, StringComparison.OrdinalIgnoreCase);
            return (row, offset, query.Length, right);
        }
    }
}
