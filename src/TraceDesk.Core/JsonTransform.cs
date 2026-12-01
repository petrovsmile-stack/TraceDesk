using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevLab.JmesPath;
using Newtonsoft.Json.Linq;

namespace TraceDesk.Core;

public sealed record TransformFilter(string Field, string Comparison, string Value);

public static class JsonTransform
{
    private const int TextLimit = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions LiteralOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Regex Identifier = new(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant);

    public static string Evaluate(string json, string expression)
    {
        var result = Select(json, expression);
        string output = result.ToString(Newtonsoft.Json.Formatting.Indented);
        if (output.Length > TextLimit) throw new FormatException("Результат JMESPath превышает 4 млн символов.");
        return output;
    }

    private static JToken Select(string json, string expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) throw new FormatException("Введите выражение JMESPath.");
        if (expression.Length > 8192) throw new FormatException("Выражение JMESPath превышает 8192 символа.");
        using (Parse(json)) { }
        try
        {
            string transformed = new JmesPath().Transform(json, expression);
            if (transformed.Length > TextLimit) throw new FormatException("Результат превышает 4 млн символов.");
            using var source = new StringReader(transformed);
            using var reader = new Newtonsoft.Json.JsonTextReader(source) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None };
            return JToken.ReadFrom(reader);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new FormatException("Ошибка JMESPath: " + ex.Message, ex);
        }
    }

    private static JsonDocument Parse(string json)
    {
        if (json.Length > TextLimit) throw new FormatException("Размер JSON превышает 4 млн символов.");
        try { return JsonDocument.Parse(json); }
        catch (JsonException ex)
        { throw new FormatException($"Некорректный JSON в строке {(ex.LineNumber ?? 0) + 1}: {ex.Message}", ex); }
    }

    private static string Quote(string name) => Identifier.IsMatch(name) ? name : JsonSerializer.Serialize(name, LiteralOptions);
    private static string Child(string path, string name) => path == "@" ? Quote(name) : path + "." + Quote(name);

    public static IReadOnlyList<string> ArrayPaths(string json)
    {
        using var doc = Parse(json);
        var choices = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonElement node, string path)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in node.EnumerateObject())
                    Walk(field.Value, Child(path, field.Name));
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                choices.Add(path);
                int index = 0;
                foreach (var item in node.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        Walk(item, (path == "@" ? "" : path) + $"[{index}]");
                    index++;
                }
            }
        }
        Walk(doc.RootElement, "@");
        return choices.ToArray();
    }

    public static IReadOnlyList<string> Fields(string json, string arrayPath)
    {
        if (Select(json, arrayPath) is not JArray rows)
            throw new FormatException("Для конструктора выберите путь к массиву.");
        var fields = new HashSet<string>(StringComparer.Ordinal);
        void Collect(JObject obj, string path)
        {
            foreach (var property in obj.Properties())
            {
                string field = Child(path, property.Name);
                fields.Add(field);
                if (property.Value is JObject nested) Collect(nested, field);
            }
        }
        foreach (var row in rows)
        {
            if (row is JObject obj) Collect(obj, "@");
            else fields.Add("@");
        }
        return fields.ToArray();
    }

    public static string Build(string arrayPath, string? filterField, string? comparison, string? filterValue,
        string? sortField, bool descending, IReadOnlyList<string>? projection)
        => Build(arrayPath, string.IsNullOrWhiteSpace(filterField) ? [] : [new(filterField, comparison ?? "", filterValue ?? "")],
            sortField, descending, projection);

    public static string Build(string arrayPath, IReadOnlyList<TransformFilter> filters,
        string? sortField, bool descending, IReadOnlyList<string>? projection)
    {
        var steps = new List<string> { string.IsNullOrWhiteSpace(arrayPath) ? "@" : arrayPath };
        var conditions = new List<string>();
        foreach (var (filterField, comparison, filterValue) in filters)
        {
            if (string.IsNullOrWhiteSpace(filterField)) throw new FormatException("Выберите поле фильтра.");
            string literal = FilterLiteral(filterValue);
            var condition = comparison switch
            {
                "==" or "!=" or "<" or "<=" or ">" or ">=" => $"{filterField} {comparison} {literal}",
                "contains" => $"(type({filterField}) == 'string' || type({filterField}) == 'array') && contains({filterField}, {literal})",
                "starts_with" or "ends_with" => $"type({filterField}) == 'string' && {comparison}({filterField}, {literal})",
                _ => throw new FormatException("Выберите оператор фильтра.")
            };
            conditions.Add($"({condition})");
        }
        if (conditions.Count > 0) steps.Add("[?" + string.Join(" && ", conditions) + "]");
        if (!string.IsNullOrWhiteSpace(sortField))
        {
            string sorted = $"sort_by(@, &{sortField})";
            steps.Add(descending ? $"reverse({sorted})" : sorted);
        }
        if (projection is { Count: > 0 })
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            var members = new List<string>();
            foreach (string field in projection.Distinct(StringComparer.Ordinal))
            {
                // Preserve the full field path in projected keys, so metadata.id and id stay distinct.
                string label = field == "@" ? "value" : field;
                if (label.StartsWith('"'))
                {
                    try { label = JsonSerializer.Deserialize<string>(field) ?? field; }
                    catch (JsonException) { /* Nested path starting with a quoted identifier. */ }
                }
                string key = label;
                for (int suffix = 2; !used.Add(key); suffix++) key = label + "_" + suffix;
                members.Add($"{Quote(key)}: {field}");
            }
            steps.Add("[*].{" + string.Join(", ", members) + "}");
        }
        return string.Join(" | ", steps);
    }

    private static string FilterLiteral(string value)
    {
        string json;
        try
        {
            using var parsed = JsonDocument.Parse(value);
            json = JsonSerializer.Serialize(parsed.RootElement, LiteralOptions);
        }
        catch (JsonException) { json = JsonSerializer.Serialize(value, LiteralOptions); }
        // Backtick delimits a JMESPath literal. A JSON unicode escape keeps it inside the value.
        return "`" + json.Replace("`", @"\u0060") + "`";
    }
}
