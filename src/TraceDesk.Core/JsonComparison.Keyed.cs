using System.Text.Json;

namespace TraceDesk.Core;

internal static partial class JsonComparison
{
    internal static string[] KeyFields(string text) => text.Split([',', '+'], StringSplitOptions.TrimEntries);

    private static string MemberPath(string path, string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') &&
        name.All(c => char.IsLetterOrDigit(c) || c == '_')
            ? path + "." + name
            : path + "[" + JsonSerializer.Serialize(name) + "]";

    internal static (IReadOnlyList<ComparedLine> Rows, string? Warning) AlignByKeys(string left, string right,
        IReadOnlyDictionary<string, string> rules, CancellationToken token)
    {
        using var a = JsonDocument.Parse(left, ParseOptions);
        using var b = JsonDocument.Parse(right, ParseOptions);
        var comparison = new KeyedDiff(rules, token);
        comparison.Append(a.RootElement, b.RootElement, "$", 0);
        return comparison.Result();
    }

    private sealed class KeyedDiff(IReadOnlyDictionary<string, string> rules, CancellationToken token)
    {
        private readonly List<ComparedLine> rows = [];
        private readonly HashSet<string> unused = new(rules.Keys, StringComparer.Ordinal);
        private readonly SortedSet<string> ambiguous = new(StringComparer.Ordinal);

        internal (IReadOnlyList<ComparedLine>, string?) Result()
        {
            int left = 0, right = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                rows[i] = row with { LeftNumber = row.LeftText == null ? null : ++left, RightNumber = row.RightText == null ? null : ++right };
            }
            var messages = new List<string>();
            if (ambiguous.Count > 0) messages.Add("Ключи отсутствуют или повторяются в " + string.Join(", ", ambiguous));
            if (unused.Count > 0) messages.Add("Массивы для ключей не найдены: " + string.Join(", ", unused.Order(StringComparer.Ordinal)));
            return (rows, messages.Count == 0 ? null : string.Join(" · ", messages));
        }

        internal void Append(JsonElement? left, JsonElement? right, string path, int depth, string? name = null,
            bool leftComma = false, bool rightComma = false)
        {
            token.ThrowIfCancellationRequested();
            int start = rows.Count;
            string indent = new(' ', depth * 2);
            string prefix = name == null ? indent : indent + JsonSerializer.Serialize(name) + ": ";
            bool hasRule = rules.TryGetValue(path, out string? key);
            bool containsRules = rules.Keys.Any(p => p.StartsWith(path + ".", StringComparison.Ordinal) ||
                                                   p.StartsWith(path + "[", StringComparison.Ordinal));
            if ((hasRule || containsRules) && left is { ValueKind: JsonValueKind.Array } a && right is { ValueKind: JsonValueKind.Array } b)
            {
                if (hasRule) unused.Remove(path);
                AppendArray(a, b, path, depth, indent, prefix, key);
            }
            else if (containsRules && left is { ValueKind: JsonValueKind.Object } l && right is { ValueKind: JsonValueKind.Object } r &&
                     UniqueProperties(l) is { } leftProperties && UniqueProperties(r) is { } rightProperties)
            {
                AddSame(prefix + "{");
                int leftRemaining = leftProperties.Count, rightRemaining = rightProperties.Count;
                foreach (var property in leftProperties.Keys.Union(rightProperties.Keys).Order(StringComparer.Ordinal))
                {
                    JsonElement? x = leftProperties.TryGetValue(property, out var value) ? value : null;
                    JsonElement? y = rightProperties.TryGetValue(property, out value) ? value : null;
                    Append(x, y, MemberPath(path, property), depth + 1, property,
                        x.HasValue && --leftRemaining > 0, y.HasValue && --rightRemaining > 0);
                }
                AddSame(indent + "}");
            }
            else
            {
                if (hasRule && (left?.ValueKind == JsonValueKind.Array || right?.ValueKind == JsonValueKind.Array)) unused.Remove(path);
                AppendLeaf(left, right, indent, prefix);
            }
            if (leftComma) AddTrailingComma(start, left: true);
            if (rightComma) AddTrailingComma(start, left: false);
        }

        private void AppendArray(JsonElement left, JsonElement right, string path, int depth, string indent, string prefix, string? key)
        {
            if (key != null)
            {
                var fields = KeyFields(key).Select(field => field.Split('.')).ToArray();
                var a = Index(left, fields);
                var b = Index(right, fields);
                if (a == null || b == null)
                {
                    ambiguous.Add(path);
                    AppendLeaf(left, right, indent, prefix);
                    return;
                }

                AddSame(prefix + "[");
                int leftRemaining = a.Count, rightRemaining = b.Count;
                foreach (string id in a.Keys.Union(b.Keys).Order(StringComparer.Ordinal))
                {
                    JsonElement? x = a.TryGetValue(id, out var value) ? value : null;
                    JsonElement? y = b.TryGetValue(id, out value) ? value : null;
                    int start = rows.Count;
                    Append(x, y, path + "[*]", depth + 1,
                        leftComma: x.HasValue && --leftRemaining > 0, rightComma: y.HasValue && --rightRemaining > 0);
                    var parts = id.Split('\u001f');
                    string elementKey = (path == "$" ? "" : path + " · ") +
                        string.Join(" · ", fields.Select((field, i) => string.Join('.', field) + " = " + DisplayKeyPart(parts[i])));
                    string label = !x.HasValue ? "Добавлен · " : !y.HasValue ? "Удалён · " : "";
                    for (int i = start; i < rows.Count; i++)
                    {
                        var row = rows[i];
                        rows[i] = row with
                        {
                            ElementKey = label + elementKey + (row.ElementKey == null ? "" : " › " + row.ElementKey),
                            ElementScope = row.ElementScope < 0 ? start : row.ElementScope
                        };
                    }
                }
                AddSame(indent + "]");
                return;
            }

            var xItems = left.EnumerateArray().OrderBy(item => SortKey(item, token), StringComparer.Ordinal).ToArray();
            var yItems = right.EnumerateArray().OrderBy(item => SortKey(item, token), StringComparer.Ordinal).ToArray();
            AddSame(prefix + "[");
            for (int i = 0; i < Math.Max(xItems.Length, yItems.Length); i++)
                Append(i < xItems.Length ? xItems[i] : null, i < yItems.Length ? yItems[i] : null, path + "[*]", depth + 1,
                    leftComma: i + 1 < xItems.Length, rightComma: i + 1 < yItems.Length);
            AddSame(indent + "]");
        }

        private static string DisplayKeyPart(string part) => part.StartsWith('"')
            ? JsonSerializer.Serialize(JsonSerializer.Deserialize<string>(part), ExchangeDiff.Pretty)
            : part;

        private Dictionary<string, JsonElement>? Index(JsonElement array, string[][] fields)
        {
            var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var item in array.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                var parts = new string[fields.Length];
                for (int i = 0; i < fields.Length; i++)
                {
                    var value = item;
                    foreach (var segment in fields[i])
                        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(segment, out value)) return null;
                    if (value.ValueKind is JsonValueKind.Array or JsonValueKind.Object) return null;
                    // JSON encodes control characters inside strings, so the separator cannot occur inside a key part.
                    parts[i] = SortKey(value, token);
                }
                if (!result.TryAdd(string.Join('\u001f', parts), item)) return null;
            }
            return result;
        }

        private static Dictionary<string, JsonElement>? UniqueProperties(JsonElement element)
        {
            var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
                if (!result.TryAdd(property.Name, property.Value)) return null;
            return result;
        }

        private void AppendLeaf(JsonElement? left, JsonElement? right, string indent, string prefix)
        {
            string Render(JsonElement? value)
            {
                if (value == null) return "";
                var json = ExchangeDiff.FormatJson(Serialize(value.Value, token));
                return prefix + json.ReplaceLineEndings("\n").Replace("\n", "\n" + indent, StringComparison.Ordinal);
            }
            rows.AddRange(LineComparison.Align(Render(left), Render(right), token));
        }

        private void AddSame(string text) => rows.Add(new(null, text, null, text));

        private void AddTrailingComma(int start, bool left)
        {
            for (int i = rows.Count - 1; i >= start; i--)
            {
                var row = rows[i];
                string? text = left ? row.LeftText : row.RightText;
                if (text == null) continue;
                // Delimiters may differ if a following sibling exists on only one side.
                rows[i] = left
                    ? row with { LeftText = text + ",", Difference = row.Changed }
                    : row with { RightText = text + ",", Difference = row.Changed };
                return;
            }
        }
    }
}
