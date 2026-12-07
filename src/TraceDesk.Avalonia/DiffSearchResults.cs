using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed class DiffSearchResults(string query)
{
    // One anchor per matching line, plus one per 128 hits on long lines.
    private readonly List<(int Ordinal, int Row, int Offset, string Text)> anchors = [];
    internal int Count { get; private set; }

    internal static DiffSearchResults Find(IReadOnlyList<ComparedLine> rows, bool right, bool changesOnly,
        string query, CancellationToken token)
    {
        var result = new DiffSearchResults(query);
        if (query.Length == 0) return result;
        for (int i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            string? text = right ? row.RightText : row.LeftText;
            if (text == null || changesOnly && !row.Changed) continue;
            int offset = 0, hits = 0;
            while ((offset = text.IndexOf(query, offset, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                if (hits++ % 128 == 0)
                {
                    token.ThrowIfCancellationRequested();
                    result.anchors.Add((result.Count, i, offset, text));
                }
                result.Count++;
                offset += query.Length;
            }
        }
        return result;
    }

    internal (int Row, int Start, int Length) this[int index]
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
            var (ordinal, row, offset, text) = anchors[low];
            for (; ordinal < index; ordinal++)
                offset = text.IndexOf(query, offset + query.Length, StringComparison.OrdinalIgnoreCase);
            return (row, offset, query.Length);
        }
    }
}
