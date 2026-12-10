namespace TraceDesk.Core;

internal sealed record ComparedLine(int? LeftNumber, string? LeftText, int? RightNumber, string? RightText, bool? Difference = null)
{
    public bool Changed => Difference ?? !string.Equals(LeftText, RightText, StringComparison.Ordinal);
    public string? ElementKey { get; init; }
    public int ElementScope { get; init; } = -1;
    public string? GroupLabel { get; init; }
    public bool IsGroup => GroupLabel != null;
    public bool IsAnnotation => IsFold || IsGroup;
    public bool IsFold => FoldCount > 0;
    public int FoldStart { get; init; }
    public int FoldCount { get; init; }
    public bool FoldExpanded { get; init; }
    public string? LeftFoldPath { get; init; }
    public string? RightFoldPath { get; init; }
    public string FoldLabel(bool right)
    {
        string label = $"{(FoldExpanded ? "Свернуть строки" : "Скрытые строки")} ({FoldCount})";
        string? path = right ? RightFoldPath : LeftFoldPath;
        return path == null ? label : label + "  |  " + path;
    }
    public string LeftMarker => Changed && LeftNumber.HasValue ? "−" : "";
    public string RightMarker => Changed && RightNumber.HasValue ? "+" : "";
}

internal readonly record struct ComparisonFold(int Start, int End);

internal static class LineComparison
{
    internal static List<ComparisonFold> ContextFolds(IReadOnlyList<ComparedLine> lines)
    {
        const int context = 2;
        var folds = new List<ComparisonFold>();
        for (int i = 0; i < lines.Count;)
        {
            if (lines[i].Changed) { i++; continue; }
            int end = i + 1;
            while (end < lines.Count && !lines[end].Changed && lines[end].ElementScope == lines[i].ElementScope) end++;
            if (end - i - 2 * context >= 3) folds.Add(new(i + context, end - context));
            i = end;
        }
        return folds;
    }

    internal static string WithoutWhitespace(string text)
    {
        int length = 0;
        foreach (char character in text)
            if (!char.IsWhiteSpace(character)) length++;
        return length == text.Length ? text : string.Create(length, text, (output, input) =>
        {
            int index = 0;
            foreach (char character in input)
                if (!char.IsWhiteSpace(character)) output[index++] = character;
        });
    }

    internal static List<ComparedLine> Align(string left, string right, CancellationToken token = default, bool ignoreWhitespace = false)
    {
        static string[] Lines(string text) => text.Length == 0 ? [] : text.ReplaceLineEndings("\n").Split('\n');
        var leftLines = Lines(left);
        var rightLines = Lines(right);
        var a = Keys(leftLines, out int[]? leftIndexes);
        var b = Keys(rightLines, out int[]? rightIndexes);
        var rows = new List<ComparedLine>();
        int i = 0, j = 0, nextLeft = 0, nextRight = 0;

        string[] Keys(string[] lines, out int[]? indexes)
        {
            indexes = null;
            if (!ignoreWhitespace) return lines;
            var keys = new List<string>(lines.Length);
            var positions = new List<int>(lines.Length);
            for (int line = 0; line < lines.Length; line++)
            {
                token.ThrowIfCancellationRequested();
                string key = WithoutWhitespace(lines[line]);
                if (key.Length == 0) continue;
                keys.Add(key);
                positions.Add(line);
            }
            indexes = positions.ToArray();
            return keys.ToArray();
        }

        void BlanksUntil(int endA, int endB)
        {
            while (nextLeft < endA || nextRight < endB)
                rows.Add(new(nextLeft < endA ? nextLeft + 1 : null, nextLeft < endA ? leftLines[nextLeft++] : null,
                             nextRight < endB ? nextRight + 1 : null, nextRight < endB ? rightLines[nextRight++] : null, false));
        }

        void Add(bool takeLeft, bool takeRight, bool equal)
        {
            int leftIndex = takeLeft ? leftIndexes?[i] ?? i : nextLeft;
            int rightIndex = takeRight ? rightIndexes?[j] ?? j : nextRight;
            if (ignoreWhitespace) BlanksUntil(leftIndex, rightIndex);
            rows.Add(new(takeLeft ? leftIndex + 1 : null, takeLeft ? leftLines[leftIndex] : null,
                         takeRight ? rightIndex + 1 : null, takeRight ? rightLines[rightIndex] : null, equal && ignoreWhitespace ? false : null));
            if (takeLeft) { i++; nextLeft = leftIndex + 1; }
            if (takeRight) { j++; nextRight = rightIndex + 1; }
        }

        void Equal() => Add(true, true, true);
        void ChangedUntil(int endA, int endB)
        {
            while (i < endA || j < endB)
                Add(i < endA, j < endB, false);
        }

        while (i < a.Length && j < b.Length && a[i] == b[j]) Equal();
        int tailA = a.Length, tailB = b.Length;
        while (tailA > i && tailB > j && a[tailA - 1] == b[tailB - 1]) { tailA--; tailB--; }

        // Use exact alignment for small gaps. Anchor large inputs before allocating an LCS table.
        long budget = 4_000_000;
        void Gap(int endA, int endB)
        {
            token.ThrowIfCancellationRequested();
            int n = endA - i, m = endB - j;
            long cells = (n + 1L) * (m + 1L);
            if (n > 0 && m > 0 && cells <= Math.Min(budget, 1_000_000))
            {
                budget -= cells;
                var lengths = new int[n + 1, m + 1];
                for (int x = n - 1; x >= 0; x--)
                    for (int y = m - 1; y >= 0; y--)
                        lengths[x, y] = a[i + x] == b[j + y] ? 1 + lengths[x + 1, y + 1]
                            : Math.Max(lengths[x + 1, y], lengths[x, y + 1]);
                int startA = i, startB = j;
                for (int x = 0, y = 0; x < n && y < m;)
                {
                    if (a[startA + x] == b[startB + y]) { ChangedUntil(startA + x++, startB + y++); Equal(); }
                    else if (lengths[x + 1, y] >= lengths[x, y + 1]) x++;
                    else y++;
                }
            }
            ChangedUntil(endA, endB);
        }

        if ((tailA - i + 1L) * (tailB - j + 1L) > 1_000_000)
        {
            var anchors = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int y = j; y < tailB; y++)
                if (!anchors.TryAdd(b[y], y)) anchors[b[y]] = -1;
            for (int x = i; x < tailA; x++)
            {
                if (!anchors.TryGetValue(a[x], out int y) || y < j) continue;
                Gap(x, y);
                Equal();
            }
        }
        Gap(tailA, tailB);
        while (i < a.Length) Equal();
        if (ignoreWhitespace) BlanksUntil(leftLines.Length, rightLines.Length);
        return rows;
    }
}
