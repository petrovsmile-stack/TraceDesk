using System.Text.Json;
using System.Text.Json.Nodes;

namespace TraceDesk.Core;

public static partial class ScriptBuilder
{
    // Property names, array indices and wildcards are different path segments.
    // Bracketed JSON strings preserve punctuation, empty keys and literal '*'.
    private readonly record struct Segment(string? Property, int Index = -1)
    {
        public bool Wildcard => Property is null && Index == -1;
    }

    private static string ChildPath(string parent, string key) =>
        key.Length > 0 && key.All(c => char.IsLetterOrDigit(c) || c is '_' or '-')
            ? parent.Length == 0 ? key : parent + "." + key
            : parent + "[" + JsonSerializer.Serialize(key) + "]";

    private static List<Segment> PathParts(string path)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("Укажите путь к полю JSON.");
        var result = new List<Segment>();
        int i = 0;
        while (i < path.Length)
        {
            if (path[i] == '[')
            {
                int start = ++i;
                if (i < path.Length && path[i] == '"')
                {
                    i++;
                    while (i < path.Length && path[i] != '"') i += path[i] == '\\' ? 2 : 1;
                    if (++i >= path.Length || path[i] != ']') throw Invalid();
                    try { result.Add(new(JsonSerializer.Deserialize<string>(path[start..i])!)); }
                    catch (JsonException) { throw Invalid(); }
                }
                else
                {
                    i = path.IndexOf(']', start);
                    if (i < 0) throw Invalid();
                    string index = path[start..i];
                    if (index == "*") result.Add(new(null));
                    else if (index.Length != 0 && index.All(char.IsAsciiDigit) && int.TryParse(index, out int n))
                        result.Add(new(null, n));
                    else throw Invalid();
                }
                i++;
            }
            else
            {
                int start = i;
                while (i < path.Length && path[i] is not ('.' or '[' or ']')) i++;
                if (start == i) throw Invalid();
                result.Add(new(path[start..i]));
            }
            if (result.Count > 64) throw new ArgumentException("Слишком глубокий путь JSON.");
            if (i == path.Length || path[i] == '[') continue;
            if (path[i++] != '.' || i == path.Length || path[i] == '[') throw Invalid();
        }
        return result;

        static ArgumentException Invalid() => new("Некорректный путь JSON. Пример: data.accounts[0].balance");
    }

    internal sealed record ArrayField(string Collection, int? Index, string Field)
    {
        public string PathAt(int? index) => Collection + (index == null ? "[*]" : $"[{index}]") +
            (Field.StartsWith('[') ? "" : ".") + Field;
    }

    internal static string JsonFieldName(string path)
    {
        var part = PathParts(path)[^1];
        return part.Property ?? $"[{part.Index}]";
    }

    // Reuse the JSON path parser so a key like ["field[2]"] never looks like an array index.
    internal static ArrayField? ArrayMember(string path)
    {
        if (string.IsNullOrEmpty(path) || !path.Contains('[')) return null;
        List<Segment> parts;
        try { parts = PathParts(path); }
        catch (ArgumentException) { return null; }
        int at = parts.FindLastIndex(p => p.Property == null);
        if (at < 0 || at == parts.Count - 1 || parts.Take(at).Any(p => p.Wildcard)) return null;
        string collection = "", field = "";
        foreach (var p in parts.Take(at))
            collection = p.Property is { } key ? ChildPath(collection, key) : collection + $"[{p.Index}]";
        foreach (var p in parts.Skip(at + 1)) field = ChildPath(field, p.Property!);
        return new(collection, parts[at].Wildcard ? null : parts[at].Index, field);
    }

    private sealed record Slot(JsonNode Parent, string? Key, int Index, JsonNode? Node, bool Exists,
        JsonNode? Item = null, int? ItemIndex = null)
    {
        internal void Write(JsonNode? value)
        {
            if (Parent is JsonObject obj) obj[Key!] = value;
            else if (Index == Parent.AsArray().Count) Parent.AsArray().Add(value);
            else Parent[Index] = value;
        }

        internal void Remove()
        {
            if (Parent is JsonObject obj) obj.Remove(Key!);
            else Parent.AsArray().RemoveAt(Index);
        }
    }

    private static IEnumerable<Slot> Slots(JsonNode? root, List<Segment> parts,
        BuilderCondition? filter, CancellationToken token, int depth = 0, JsonNode? item = null, int? itemIndex = null)
    {
        var part = parts[depth];
        if (part.Wildcard)
        {
            if (root is not JsonArray list) yield break;
            for (int i = 0; i < list.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var child = list[i];
                if (filter != null)
                {
                    var fields = filter.Source == BuilderSource.Current ? [Scalar.From(child)] :
                        Slots(child, PathParts(filter.Name), null, token).Where(x => x.Exists).Select(x => Scalar.From(x.Node)).ToArray();
                    if (!Check(filter, fields).Passed.GetValueOrDefault()) continue;
                }
                if (depth == parts.Count - 1) yield return new(list, null, i, child, true, child, i);
                else foreach (var nested in Slots(child, parts, filter, token, depth + 1, child, i)) yield return nested;
            }
            yield break;
        }

        Slot slot;
        if (part.Property is { } name && root is JsonObject obj)
        {
            bool exists = obj.TryGetPropertyValue(name, out var value);
            slot = new(obj, name, -1, value, exists, item, itemIndex);
        }
        else if (part.Property == null && root is JsonArray array && part.Index <= array.Count)
            slot = new(array, null, part.Index, part.Index < array.Count ? array[part.Index] : null, part.Index < array.Count, item, itemIndex);
        else yield break;

        if (depth == parts.Count - 1) yield return slot;
        else foreach (var nested in Slots(slot.Node, parts, filter, token, depth + 1, item, itemIndex)) yield return nested;
    }

    private readonly record struct Scalar(string Text, string Type = "String")
    {
        public static Scalar From(JsonNode? node) => node?.GetValueKind() switch
        {
            JsonValueKind.String => new(node.GetValue<string>()),
            JsonValueKind.Number => new(node.ToJsonString(), "Number"),
            JsonValueKind.True or JsonValueKind.False => new(node.ToJsonString(), "Boolean"),
            JsonValueKind.Object => new(node.ToJsonString(), "Object"),
            JsonValueKind.Array => new(node.ToJsonString(), "Array"),
            _ => new("null", "Null")
        };

        public JsonNode? Node()
        {
            if (Type == "String") return JsonValue.Create(Text);
            if (Type == "Null") return null;
            try
            {
                var node = JsonNode.Parse(Text);
                if (From(node).Type == Type) return node;
            }
            catch (JsonException) { }
            throw new ArgumentException($"Значение не соответствует типу {Type}.");
        }
    }

    // Container rows display counts. Resolve the actual JSON only when the user asks to copy it.
    internal static string CopyJsonValue(string body, string path)
    {
        var value = Slots(JsonNode.Parse(body), PathParts(path), null, default).Single(s => s.Exists);
        return value.Node?.ToJsonString() ?? "null";
    }

    private static void JsonFields(List<BuilderField> fields, JsonNode? node, string path, int depth)
    {
        if (depth > 0)
        {
            var value = node switch
            {
                JsonObject o => new Scalar("{" + o.Count + "}", "Object"),
                JsonArray a => new Scalar("[" + a.Count + "]", "Array"),
                _ => Scalar.From(node)
            };
            fields.Add(new(BuilderTarget.Json, path, value.Text, value.Type, 0, depth - 1));
        }
        if (node is JsonObject obj)
            foreach (var pair in obj) JsonFields(fields, pair.Value, ChildPath(path, pair.Key), depth + 1);
        else if (node is JsonArray array)
            for (int i = 0; i < array.Count; i++) JsonFields(fields, array[i], path + $"[{i}]", depth + 1);
    }

    private static void EditJson(Message message, StepContext context, CancellationToken token)
    {
        var step = context.Step;
        var changes = new List<Action>();
        var parts = PathParts(step.Name);
        foreach (var slot in Slots(message.Json, parts, step.Filter, token))
        {
            var current = slot.Exists ? Scalar.From(slot.Node) : (Scalar?)null;
            if (!slot.Exists && step.Operation is not (BuilderOperation.Add or BuilderOperation.Upsert)) continue;
            if (!context.Matches(current, slot.Item)) continue;
            context.MatchedCount++;
            context.FirstItemIndex ??= slot.ItemIndex;
            if (slot.ItemIndex is int index) context.RecordPosition(index);
            if (slot.Exists && step.Operation == BuilderOperation.Add)
                throw new ArgumentException("Поле уже существует. Выберите «Добавить или изменить».");
            context.Found = true;
            switch (step.Operation)
            {
                case BuilderOperation.Remove:
                    changes.Add(slot.Remove);
                    context.After = null;
                    break;
                case BuilderOperation.Rename:
                    if (slot.Parent is not JsonObject obj) throw new ArgumentException("Переименовать можно только поле объекта.");
                    if (slot.Key == step.Value) continue;
                    if (obj.ContainsKey(step.Value)) throw new ArgumentException("Имя уже занято.");
                    changes.Add(() => { slot.Remove(); obj[step.Value] = slot.Node; });
                    context.After = step.Value;
                    break;
                case BuilderOperation.Append:
                    if (slot.Node is not JsonArray a) throw new ArgumentException("Укажите путь к массиву.");
                    var item = new Scalar(step.Value, step.ValueType).Node();
                    CheckDepth(slot.Node, item);
                    changes.Add(() => a.Add(item));
                    context.After = $"[{a.Count + 1}]";
                    break;
                default:
                    if (IsReplace(step.Operation) && current?.Type != "String")
                        throw new ArgumentException("Заменять фрагмент можно только в строке.");
                    var next = IsReplace(step.Operation)
                        ? new Scalar(Replace(step, current!.Value.Text))
                        : new Scalar(step.Value, step.ValueType);
                    context.After = next.Type == "Null" ? "null" : next.Text;
                    if (next == current) continue;
                    var value = next.Node();
                    if (slot.Exists && JsonNode.DeepEquals(value, slot.Node)) continue;
                    CheckDepth(slot.Parent, value);
                    changes.Add(() => slot.Write(value));
                    break;
            }
        }

        // All matches have been checked before any write. Reverse order keeps array indices stable.
        if (changes.Count == 0) return;
        for (int i = changes.Count - 1; i >= 0; i--) changes[i]();
        context.ChangedCount = changes.Count;
        message.JsonChanged = context.Changed = true;

        static void CheckDepth(JsonNode parent, JsonNode? value)
        {
            if (value is not (JsonArray or JsonObject)) return;
            int depth = 1;
            for (var p = parent.Parent; p != null; p = p.Parent) depth++;
            if (depth + Height(value) > 64) throw new ArgumentException("Превышена глубина JSON.");
            static int Height(JsonNode? node) => node switch
            {
                JsonObject obj => 1 + obj.Select(p => Height(p.Value)).DefaultIfEmpty().Max(),
                JsonArray array => 1 + array.Select(Height).DefaultIfEmpty().Max(),
                _ => 0
            };
        }
    }
}
