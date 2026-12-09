using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal static class InlineComparison
{
    internal readonly record struct Change(int LeftStart, int LeftEnd, int RightStart, int RightEnd);

    internal static Dictionary<ComparedLine, Change[]> Build(IReadOnlyList<ComparedLine> rows, CancellationToken token)
    {
        var changes = new Dictionary<ComparedLine, Change[]>(ReferenceEqualityComparer.Instance);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Changed && row.LeftText is { } left && row.RightText is { } right &&
                FindChanges(left, right, token) is { Length: > 0 } ranges)
                changes.Add(row, ranges);
        }
        return changes;
    }

    private static Change[] FindChanges(string left, string right, CancellationToken token)
    {
        int start = left.AsSpan().CommonPrefixLength(right);
        while (SplitsSurrogate(left, start) || SplitsSurrogate(right, start)) start--;
        int leftEnd = left.Length, rightEnd = right.Length;
        while (leftEnd > start && rightEnd > start && left[leftEnd - 1] == right[rightEnd - 1])
        {
            leftEnd--;
            rightEnd--;
        }
        if (SplitsSurrogate(left, leftEnd) || SplitsSurrogate(right, rightEnd))
        {
            leftEnd++;
            rightEnd++;
        }

        int leftLength = leftEnd - start, rightLength = rightEnd - start;
        if (leftLength == 0 || rightLength == 0)
            return leftLength == rightLength ? [] : [new(start, leftEnd, start, rightEnd)];

        // Myers search. Keep the furthest position on each diagonal so the matching runs
        // can be recovered without a table proportional to the product of the line lengths.
        const int maxDistance = 128;
        if (Math.Abs(leftLength - rightLength) > maxDistance) return [];
        List<int[]> trace = [[0]];
        int matchedBudget = Math.Max(1_000_000, Math.Min(leftLength, rightLength));
        for (int distance = 1; distance <= maxDistance; distance++)
        {
            token.ThrowIfCancellationRequested();
            var previous = trace[^1];
            var current = new int[distance + 1];
            for (int index = 0; index <= distance; index++)
            {
                int parent = PreviousDiagonal(previous, index, leftLength, rightLength);
                if (parent < 0)
                {
                    current[index] = -1;
                    continue;
                }
                int x = previous[parent] + (parent == index ? 0 : 1);
                int y = x - (2 * index - distance);

                int matched = left.AsSpan(start + x, leftLength - x)
                    .CommonPrefixLength(right.AsSpan(start + y, rightLength - y));
                matchedBudget -= matched;
                if (matchedBudget < 0) return [];
                if (x + matched == leftLength && y + matched == rightLength)
                    return RestoreChanges(left, right, start, leftLength, rightLength, trace);
                current[index] = x + matched;
            }
            trace.Add(current);
        }
        // For a large rewrite, the row itself still indicates the change.
        return [];
    }

    private static int PreviousDiagonal(int[] previous, int index, int leftLength, int rightLength)
    {
        int insertion = index < previous.Length ? previous[index] : -1;
        if (insertion >= 0 && insertion - (2 * index - (previous.Length - 1)) >= rightLength) insertion = -1;
        int deletion = index > 0 ? previous[index - 1] : -1;
        if (deletion >= leftLength) deletion = -1;
        if (insertion < 0 && deletion < 0) return -1;
        return insertion > deletion ? index : index - 1;
    }

    private static Change[] RestoreChanges(string left, string right, int start, int x, int y, List<int[]> trace)
    {
        var changes = new List<Change>();
        int leftLength = x, rightLength = y;
        for (int distance = trace.Count; distance > 0; distance--)
        {
            int index = (x - y + distance) / 2;
            int parent = PreviousDiagonal(trace[distance - 1], index, leftLength, rightLength);
            int previousX = trace[distance - 1][parent];
            int previousY = previousX - (2 * parent - (distance - 1));
            int editEndX = previousX + (parent == index ? 0 : 1);
            int editEndY = previousY + (parent == index ? 1 : 0);
            if (editEndX < x || changes.Count == 0)
                changes.Add(new(start + previousX, start + editEndX, start + previousY, start + editEndY));
            else
                changes[^1] = changes[^1] with { LeftStart = start + previousX, RightStart = start + previousY };
            x = previousX;
            y = previousY;
        }

        changes.Reverse();
        var result = new List<Change>(changes.Count);
        foreach (var change in changes)
        {
            int leading = SplitsSurrogate(left, change.LeftStart) || SplitsSurrogate(right, change.RightStart) ? 1 : 0;
            int trailing = SplitsSurrogate(left, change.LeftEnd) || SplitsSurrogate(right, change.RightEnd) ? 1 : 0;
            int leftEnd = change.LeftEnd + trailing, rightEnd = change.RightEnd + trailing;
            if (result.Count > 0 && change.LeftStart - leading <= result[^1].LeftEnd)
                result[^1] = result[^1] with { LeftEnd = leftEnd, RightEnd = rightEnd };
            else
                result.Add(new(change.LeftStart - leading, leftEnd, change.RightStart - leading, rightEnd));
        }
        return result.ToArray();
    }

    private static bool SplitsSurrogate(string text, int offset) => offset > 0 && offset < text.Length &&
        char.IsSurrogatePair(text[offset - 1], text[offset]);
}
