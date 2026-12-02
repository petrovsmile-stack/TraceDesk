using System.Text;
using System.Text.Json;

namespace TraceDesk.Core;

internal sealed record ComparisonSyntax(Dictionary<ComparedLine, ComparisonSyntax.Token[]> Tokens, Dictionary<int, string> FoldPaths)
{
    internal readonly record struct Token(int Start, int End, JsonTokenType Kind);
    internal static ComparisonSyntax Empty { get; } = new(new(ReferenceEqualityComparer.Instance), []);
    private const int ColorLimit = 4 * 1024 * 1024;
    private const int LineColorLimit = 16 * 1024;

    internal static ComparisonSyntax Scan(IReadOnlyList<ComparedLine> rows, bool right,
        IReadOnlyList<ComparisonFold> folds, CancellationToken token)
    {
        var source = new StringBuilder();
        var offsets = new List<(ComparedLine Row, int Start, int Length)>();
        var resume = new List<(int Row, int Offset)>(folds.Count);
        for (int i = 0, foldIndex = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            string? text = right ? row.RightText : row.LeftText;
            if (foldIndex < folds.Count && folds[foldIndex].End == i)
            {
                if (text != null) resume.Add((i, source.Length));
                foldIndex++;
            }
            if (text == null) continue;
            if (text.Length + 1 > ColorLimit - source.Length) return Empty;
            if (text.Length <= LineColorLimit) offsets.Add((row, source.Length, text.Length));
            source.Append(text).Append('\n');
        }

        string json = source.ToString();
        var tokens = ScanTokens(json, token);
        var result = new Dictionary<ComparedLine, Token[]>(ReferenceEqualityComparer.Instance);
        int index = 0;
        foreach (var (row, start, length) in offsets)
        {
            while (index < tokens.Length && tokens[index].Start < start) index++;
            int first = index;
            while (index < tokens.Length && tokens[index].Start < start + length)
            {
                var span = tokens[index];
                tokens[index++] = span with { Start = span.Start - start, End = span.End - start };
            }
            if (first < index) result.Add(row, tokens[first..index]);
        }
        return new(result, JsonComparison.FoldBreadcrumbs(json, resume, token));
    }

    private static Token[] ScanTokens(string json, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowMultipleValues = true, AllowTrailingCommas = true, MaxDepth = 256
        });
        var tokens = new List<Token>();
        int byteOffset = 0, charOffset = 0;
        try
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.EndObject or
                    JsonTokenType.StartArray or JsonTokenType.EndArray) continue;
                int start = (int)reader.TokenStartIndex;
                charOffset += Encoding.UTF8.GetCharCount(bytes.AsSpan(byteOffset, start - byteOffset));
                int length = reader.ValueSpan.Length + (reader.TokenType is JsonTokenType.PropertyName or JsonTokenType.String ? 2 : 0);
                int end = charOffset + Encoding.UTF8.GetCharCount(bytes.AsSpan(start, length));
                tokens.Add(new(charOffset, end, reader.TokenType));
                byteOffset = start + length;
                charOffset = end;
            }
        }
        catch (JsonException) { return []; }
        return tokens.ToArray();
    }

    internal static (int Start, int End) ChangeSpan(string text, string? other)
    {
        if (other == null || text == other) return (0, 0);
        int prefix = 0, suffix = 0, common = Math.Min(text.Length, other.Length);
        while (prefix < common && text[prefix] == other[prefix]) prefix++;
        while (suffix < common - prefix && text[^(suffix + 1)] == other[^(suffix + 1)]) suffix++;
        if (prefix > 0 && prefix < text.Length && char.IsLowSurrogate(text[prefix])) prefix--;
        if (suffix > 0 && char.IsLowSurrogate(text[^suffix])) suffix--;
        return (prefix, text.Length - suffix);
    }
}
