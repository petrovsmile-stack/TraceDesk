using System.Text.Json;

namespace TraceDesk.Core;

internal sealed record ComparedJsonValue(string Text, string? Expanded = null)
{
    public bool CanExpand => Expanded != null;
}

internal sealed record ComparedJsonField(string Name, ComparedJsonValue Before, ComparedJsonValue After);
internal sealed record JsonFieldDiff(string Name, IReadOnlyList<ComparedJsonField> Fields);

internal static partial class JsonComparison
{
    internal static bool CanInspectFields(ComparedLine row) => row.Changed &&
        (row.LeftText == null || !EncodedLiteral(row.LeftText, out _).IsEmpty) &&
        (row.RightText == null || !EncodedLiteral(row.RightText, out _).IsEmpty) &&
        (row.LeftText != null || row.RightText != null);

    internal static JsonFieldDiff? InspectFields(ComparedLine row, bool ignoreOrder, bool ignoreWhitespace, CancellationToken token)
    {
        if (!CanInspectFields(row)) return null;
        try
        {
            using var left = ReadValue(row.LeftText, out string? leftName);
            using var right = ReadValue(row.RightText, out string? rightName);
            if (leftName != null && rightName != null && leftName != rightName ||
                row.LeftText != null && left == null || row.RightText != null && right == null) return null;

            var fields = new List<ComparedJsonField>();
            Append(left?.RootElement, right?.RootElement, "");
            return new(leftName ?? rightName ?? "JSON", fields);

            void Append(JsonElement? a, JsonElement? b, string path)
            {
                token.ThrowIfCancellationRequested();
                if ((a is null or { ValueKind: JsonValueKind.Object }) && (b is null or { ValueKind: JsonValueKind.Object }) &&
                    (a?.GetPropertyCount() > 0 || b?.GetPropertyCount() > 0) && (path.Length == 0 || a.HasValue && b.HasValue))
                {
                    var oldFields = Properties(a);
                    var newFields = Properties(b);
                    foreach (string name in oldFields.Select(group => group.Key).Union(newFields.Select(group => group.Key), StringComparer.Ordinal))
                    {
                        var oldValues = oldFields[name].ToArray();
                        var newValues = newFields[name].ToArray();
                        string member = MemberPath(path, name).TrimStart('.');
                        int count = Math.Max(oldValues.Length, newValues.Length);
                        for (int i = 0; i < count; i++)
                            Append(i < oldValues.Length ? oldValues[i] : null, i < newValues.Length ? newValues[i] : null,
                                count == 1 ? member : $"{member} [{i + 1}]");
                    }
                    return;
                }

                if (a.HasValue && b.HasValue && (ignoreOrder
                        ? SortKey(a.Value, token, ignoreWhitespace) == SortKey(b.Value, token, ignoreWhitespace)
                        : SameNode(a.Value, b.Value, token, ignoreWhitespace))) return;
                fields.Add(new(path.Length == 0 ? "$" : path, DisplayValue(a, "Отсутствовало"), DisplayValue(b, "Удалено")));
            }
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static ILookup<string, JsonElement> Properties(JsonElement? value) => (value?.EnumerateObject().ToArray() ?? [])
        .ToLookup(property => property.Name, property => property.Value, StringComparer.Ordinal);

    private static ComparedJsonValue DisplayValue(JsonElement? value, string missing)
    {
        if (value is not { } element) return new(missing);
        string text = element.ValueKind == JsonValueKind.String ? element.GetString()! : JsonSerializer.Serialize(element, ExchangeDiff.Pretty);
        if (element.ValueKind == JsonValueKind.Array) return new($"Элементов в массиве · {element.GetArrayLength()}", text);
        if (element.ValueKind == JsonValueKind.Object) return new($"Полей в объекте · {element.GetPropertyCount()}", text);
        return text.Length == 0 ? new("\"\"") : new(text);
    }

    private static JsonDocument? ReadValue(string? line, out string? name)
    {
        name = null;
        if (line == null) return null;
        var literal = EncodedLiteral(line, out var property);
        if (literal.IsEmpty) return null;
        if (!property.IsEmpty) name = JsonSerializer.Deserialize<string>(property.ToString());
        string? decoded = JsonSerializer.Deserialize<string>(literal.ToString());
        return decoded != null && decoded.AsSpan().TrimStart() is ['{' or '[', ..] ? JsonDocument.Parse(decoded, ParseOptions) : null;
    }

    private static ReadOnlySpan<char> EncodedLiteral(string line, out ReadOnlySpan<char> property)
    {
        property = default;
        var text = line.AsSpan().Trim();
        if (text is [.., ',']) text = text[..^1].TrimEnd();
        if (text is not ['"', ..]) return default;

        int end = 1;
        while (end < text.Length && text[end] != '"') end += text[end] == '\\' ? 2 : 1;
        if (end >= text.Length) return default;
        var tail = text[(end + 1)..].TrimStart();
        if (!tail.IsEmpty)
        {
            if (tail[0] != ':') return default;
            property = text[..(end + 1)];
            text = tail[1..].TrimStart();
        }
        if (text is not ['"', .., '"'] || text.Length < 4) return default;
        return text[1..].TrimStart() is ['{' or '[' or '\\', ..] ? text : default;
    }
}
