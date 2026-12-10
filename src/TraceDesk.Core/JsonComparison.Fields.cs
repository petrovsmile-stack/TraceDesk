using System.Text.Json;

namespace TraceDesk.Core;

internal sealed record ComparedJsonValue(string Text, string? Expanded = null, bool IsMissing = false)
{
    public bool CanExpand => Expanded != null;
}

internal sealed record ComparedJsonField(string Name, ComparedJsonValue Before, ComparedJsonValue After);
internal sealed record JsonFieldDiff(string Name, IReadOnlyList<ComparedJsonField> Fields);

internal static partial class JsonComparison
{
    private readonly record struct FieldArrayItem(JsonElement Element, int Index, string MatchKey);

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

                if (a is { ValueKind: JsonValueKind.Array } oldArray && b is { ValueKind: JsonValueKind.Array } newArray)
                {
                    AppendArray(oldArray, newArray, path.Length == 0 ? "$" : path);
                    return;
                }

                if (a.HasValue && b.HasValue && (ignoreOrder
                        ? SortKey(a.Value, token, ignoreWhitespace) == SortKey(b.Value, token, ignoreWhitespace)
                        : SameNode(a.Value, b.Value, token, ignoreWhitespace))) return;
                fields.Add(new(path.Length == 0 ? "$" : path, DisplayValue(a, "Отсутствовало"), DisplayValue(b, "Удалено")));
            }

            void AppendArray(JsonElement a, JsonElement b, string path)
            {
                var leftValues = a.EnumerateArray().ToArray();
                var rightValues = b.EnumerateArray().ToArray();
                string? identity = FindIdentity(leftValues, rightValues, token);
                var oldItems = Prepare(leftValues);
                var newItems = Prepare(rightValues);
                var pairs = LineComparison.Align(string.Join('\n', oldItems.Select(item => item.MatchKey)),
                    string.Join('\n', newItems.Select(item => item.MatchKey)), token);
                foreach (var pair in pairs)
                {
                    if (identity == null && !pair.Changed) continue;
                    FieldArrayItem? oldItem = pair.LeftNumber is int x ? oldItems[x - 1] : null;
                    FieldArrayItem? newItem = pair.RightNumber is int y ? newItems[y - 1] : null;
                    if (identity != null && pair.Changed && oldItem is { } removed && newItem is { } added)
                    {
                        Append(removed.Element, null, ItemPath(removed));
                        Append(null, added.Element, ItemPath(added));
                        continue;
                    }
                    var item = newItem ?? oldItem;
                    if (item is { } present) Append(oldItem?.Element, newItem?.Element, ItemPath(present));
                }

                string ItemPath(FieldArrayItem item) => identity == null ? $"{path}[{item.Index}]" : $"{path}[{identity}={item.MatchKey}]";

                FieldArrayItem[] Prepare(JsonElement[] values)
                {
                    var items = new FieldArrayItem[values.Length];
                    for (int i = 0; i < items.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var value = values[i];
                        string key = identity != null ? SortKey(value.GetProperty(identity), token)
                            : SortKey(value, token, ignoreWhitespace, ignoreOrder);
                        items[i] = new(value, i, key);
                    }
                    if (ignoreOrder) items = items.OrderBy(item => item.MatchKey, StringComparer.Ordinal).ToArray();
                    return items;
                }
            }
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static string? FindIdentity(JsonElement[] left, JsonElement[] right, CancellationToken token)
    {
        foreach (string field in new[] { "key", "id" })
        {
            var oldKeys = UniqueKeys(left, field);
            if (oldKeys is { Count: > 0 } && UniqueKeys(right, field) is { } newKeys && oldKeys.Overlaps(newKeys))
                return field;
        }
        return null;

        HashSet<string>? UniqueKeys(JsonElement[] values, string name)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in values)
            {
                token.ThrowIfCancellationRequested();
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var key) ||
                    key.ValueKind is not (JsonValueKind.String or JsonValueKind.Number) || !keys.Add(SortKey(key, token))) return null;
            }
            return keys;
        }
    }

    private static ILookup<string, JsonElement> Properties(JsonElement? value) => (value?.EnumerateObject().ToArray() ?? [])
        .ToLookup(property => property.Name, property => property.Value, StringComparer.Ordinal);

    private static ComparedJsonValue DisplayValue(JsonElement? value, string missing)
    {
        if (value is not { } element) return new(missing, IsMissing: true);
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
