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

    internal static (IReadOnlyList<ComparedLine> Rows, string? Warning) Align(string left, string right,
        IReadOnlyDictionary<string, string>? rules, CancellationToken token, bool ignoreWhitespace)
    {
        using var a = JsonDocument.Parse(left, ParseOptions);
        using var b = JsonDocument.Parse(right, ParseOptions);
        var comparison = new StructuralDiff(rules ?? new Dictionary<string, string>(), token, ignoreWhitespace);
        comparison.Append(a.RootElement, b.RootElement, "$", 0);
        return comparison.Result();
    }

    private sealed class StructuralDiff(IReadOnlyDictionary<string, string> rules, CancellationToken token, bool ignoreWhitespace)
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
            string prefix = name == null ? indent : indent + JsonSerializer.Serialize(name, ExchangeDiff.Pretty) + ": ";
            bool hasRule = rules.TryGetValue(path, out string? key);
            if (left is { ValueKind: JsonValueKind.Array } a && right is { ValueKind: JsonValueKind.Array } b &&
                (hasRule || a.GetArrayLength() > 0 || b.GetArrayLength() > 0))
            {
                if (hasRule) unused.Remove(path);
                AppendArray(a, b, path, depth, indent, prefix, key);
            }
            else if (left is { ValueKind: JsonValueKind.Object } l && right is { ValueKind: JsonValueKind.Object } r &&
                     (l.GetPropertyCount() > 0 || r.GetPropertyCount() > 0))
            {
                AppendObject(l, r, path, depth, indent, prefix);
            }
            else
            {
                if (hasRule && (left?.ValueKind == JsonValueKind.Array || right?.ValueKind == JsonValueKind.Array)) unused.Remove(path);
                AppendLeaf(left, right, indent, prefix);
            }
            if (leftComma) AddTrailingComma(start, left: true);
            if (rightComma) AddTrailingComma(start, left: false);
        }

        private void AppendObject(JsonElement left, JsonElement right, string path, int depth, string indent, string prefix)
        {
            var a = left.EnumerateObject().ToLookup(property => property.Name, property => property.Value, StringComparer.Ordinal);
            var b = right.EnumerateObject().ToLookup(property => property.Name, property => property.Value, StringComparer.Ordinal);
            AddSame(prefix + "{");
            int leftRemaining = left.GetPropertyCount(), rightRemaining = right.GetPropertyCount();
            foreach (string name in a.Select(group => group.Key).Union(b.Select(group => group.Key), StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var leftValues = a[name];
                var rightValues = b[name];
                string memberPath = MemberPath(path, name);
                if (leftValues.TryGetNonEnumeratedCount(out int leftCount) && leftCount <= 1 &&
                    rightValues.TryGetNonEnumeratedCount(out int rightCount) && rightCount <= 1)
                {
                    AppendMember(leftValues.Select(value => (JsonElement?)value).FirstOrDefault(),
                        rightValues.Select(value => (JsonElement?)value).FirstOrDefault());
                }
                else
                {
                    foreach (var (x, y) in PairSorted(leftValues, rightValues)) AppendMember(x, y);
                }

                void AppendMember(JsonElement? x, JsonElement? y) => Append(x, y, memberPath, depth + 1, name,
                    x.HasValue && --leftRemaining > 0, y.HasValue && --rightRemaining > 0);
            }
            AddSame(indent + "}");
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

            AppendUnkeyedArray(left, right, path, depth, indent, prefix);
        }

        private void AppendUnkeyedArray(JsonElement left, JsonElement right, string path, int depth, string indent, string prefix)
        {
            AddSame(prefix + "[");
            int leftRemaining = left.GetArrayLength(), rightRemaining = right.GetArrayLength();
            foreach (var (x, y) in PairSorted(left.EnumerateArray(), right.EnumerateArray()))
                Append(x, y, path + "[*]", depth + 1,
                    leftComma: x.HasValue && --leftRemaining > 0, rightComma: y.HasValue && --rightRemaining > 0);
            AddSame(indent + "]");
        }

        private IEnumerable<(JsonElement? Left, JsonElement? Right)> PairSorted(IEnumerable<JsonElement> left, IEnumerable<JsonElement> right)
        {
            string Key(JsonElement value) => SortKey(value, token, ignoreWhitespace);
            var a = left.Select(value => (Value: value, Key: Key(value))).OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
            var b = right.Select(value => (Value: value, Key: Key(value))).OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
            foreach (var row in LineComparison.Align(string.Join('\n', a.Select(item => item.Key)), string.Join('\n', b.Select(item => item.Key)), token))
                yield return (row.LeftNumber is int x ? a[x - 1].Value : null, row.RightNumber is int y ? b[y - 1].Value : null);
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

        private void AppendLeaf(JsonElement? left, JsonElement? right, string indent, string prefix)
        {
            string Render(JsonElement? value)
            {
                if (value == null) return "";
                var json = value.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array
                    ? ExchangeDiff.FormatJson(Serialize(value.Value, token))
                    : JsonSerializer.Serialize(value.Value, ExchangeDiff.Pretty);
                return prefix + json.ReplaceLineEndings("\n").Replace("\n", "\n" + indent, StringComparison.Ordinal);
            }
            rows.AddRange(LineComparison.Align(Render(left), Render(right), token, ignoreWhitespace));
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
