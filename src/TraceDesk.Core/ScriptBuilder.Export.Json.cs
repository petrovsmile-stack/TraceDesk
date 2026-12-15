using System.Globalization;

namespace TraceDesk.Core;

public static partial class ScriptBuilder
{
    private sealed partial class JavaScriptWriter
    {
        private static string Key(Segment s) =>
            s.Property == null ? s.Index.ToString(CultureInfo.InvariantCulture) : Quote(s.Property);

        private static bool Identifier(string key) => key.Length > 0 && !char.IsAsciiDigit(key[0]) &&
            key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$');

        private static string Member(string parent, Segment s, bool optional = false)
        {
            if (s.Property is { } key && Identifier(key)) return parent + (optional ? "?." : ".") + key;
            return parent + (optional ? "?." : "") + "[" + Key(s) + "]";
        }

        private string Access(string root, List<Segment> parts)
        {
            // Use an own-property walk for indices and names which also occur on JS prototypes.
            if (parts.Any(p => p.Property is null or "__proto__" or "constructor" or "prototype" or "toString"
                or "valueOf" or "hasOwnProperty" or "isPrototypeOf" or "propertyIsEnumerable" or "toLocaleString" or "length"
                || !Identifier(p.Property)))
            {
                helpers.Add(SelectValues);
                return $"jsonValues({root}, [{string.Join(", ", parts.Select(Key))}])[0]";
            }
            return parts.Aggregate(root, (value, part) => Member(value, part, true));
        }

        private string ParseJson(string text)
        {
            helpers.Add(JsonReader);
            return $"readJson({text})";
        }

        private void JsonEdit(BuilderStep s)
        {
            var parts = PathParts(s.Name);
            Line($"const body = {ParseJson("message.body")};");
            helpers.Add(JsonWriter);
            Line("const before = writeJson(body);");
            Walk("body", 0);
            Line("const after = writeJson(body);");
            Line("if (after !== before) message.body = after;");

            void Walk(string parent, int level)
            {
                var part = parts[level];
                bool last = level == parts.Count - 1;
                if (part.Wildcard)
                {
                    // A final [*] may remove items, so walk its indices backwards.
                    string element = parts.Skip(level + 1).Any(p => p.Wildcard) ? "item" + level : "item";
                    Open($"if (Array.isArray({parent}))");
                    if (last)
                    {
                        Open($"for (let i = {parent}.length - 1; i >= 0; i--)");
                        Line($"const {element} = {parent}[i];");
                    }
                    else Open($"for (const {element} of {parent})");
                    if (s.Filter != null) Line($"if (!({Condition(s.Filter, element)})) continue;");
                    if (last) WriteField(s, parent, "i", $"{parent}[i]", array: true);
                    else Walk(element, level + 1);
                    Close();
                    Close();
                    return;
                }

                bool array = part.Property == null;
                string key = Key(part), field = Member(parent, part);
                bool insert = last && s.Operation is BuilderOperation.Add or BuilderOperation.Upsert;
                string guard = array ? $"Array.isArray({parent}) && {key} {(insert ? "<=" : "<")} {parent}.length" :
                    $"{parent} !== null && typeof {parent} === 'object' && !Array.isArray({parent})";
                if (!array && !insert) guard += $" && Object.hasOwn({parent}, {key})";
                Open($"if ({guard})");
                if (last) WriteField(s, parent, key, field, array);
                else Walk(field, level + 1);
                Close();
            }
        }

        private void WriteField(BuilderStep s, string parent, string key, string field, bool array)
        {
            string exists = $"Object.hasOwn({parent}, {key})";
            if (IsReplace(s.Operation) || s.Mode != BuilderMode.Always && s.Conditions.Any(c => c.Source == BuilderSource.Current))
                Line(s.Operation is BuilderOperation.Add or BuilderOperation.Upsert
                    ? $"const current = {exists} ? {field} : undefined;" : $"const current = {field};");
            When(s, () =>
            {
                switch (s.Operation)
                {
                    case BuilderOperation.Remove:
                        Line(array ? $"{parent}.splice({key}, 1);" : $"delete {field};");
                        break;
                    case BuilderOperation.Rename:
                        if (array) { Line("throw Error('Переименовать можно только поле объекта');"); break; }
                        var next = Quote(s.Value);
                        if (key == next) break;
                        Line($"if (Object.hasOwn({parent}, {next})) throw Error('Имя уже занято');");
                        Assign(parent, next, Member(parent, new Segment(s.Value)), field);
                        Line($"delete {field};");
                        break;
                    case BuilderOperation.Append:
                        Line($"if (!Array.isArray({field})) throw Error('Ожидался массив');");
                        Line($"{field}.push({Replacement(s)});");
                        break;
                    default:
                        if (s.Operation == BuilderOperation.Add)
                            Line($"if ({exists}) throw Error('Поле уже существует');");
                        if (IsReplace(s.Operation)) Line("if (typeof current !== 'string') throw Error('Ожидалась строка');");
                        Assign(parent, key, field, Replacement(s));
                        break;
                }
            });
        }

        private void Assign(string parent, string key, string field, string expression)
        {
            if (key == "\"__proto__\"")
                Line($"Object.defineProperty({parent}, {key}, {{ value: {expression}, enumerable: true, writable: true, configurable: true }});");
            else Line($"{field} = {expression};");
        }

        private const string JsonReader = """
            function readJson(text) {
              // Сохраняем точность длинных целочисленных идентификаторов.
              if (!/\d{16}/.test(text)) return JSON.parse(text);
              return JSON.parse(text, (key, value, context) =>
                typeof value === 'number' && !Number.isSafeInteger(value) && /^-?\d+$/.test(context?.source)
                  ? BigInt(context.source) : value);
            }
            """;

        private const string JsonWriter = """
            function writeJson(value) {
              const json = JSON.stringify(value, (k, v) => typeof v === 'bigint' ? JSON.rawJSON(String(v)) : v);
              return json.replace(/\\\\|\\"|[^\x20-\x7e]|[&'<>+\x60]/g, c =>
                c === '\\\\' ? c : '\\u' + c.charCodeAt(c.length - 1).toString(16).toUpperCase().padStart(4, '0'));
            }
            """;

        private const string SelectValues = """
            function jsonValues(root, path) {
              let values = [root];
              for (const key of path) {
                values = values.flatMap(obj => {
                  if (key === null) return Array.isArray(obj) ? obj : [];
                  if (!obj || typeof obj !== 'object' || Array.isArray(obj) !== (typeof key === 'number')) return [];
                  return Object.hasOwn(obj, key) ? [obj[key]] : [];
                });
              }
              return values;
            }
            """;

        private const string DeepEqual = """
            function sameJson(a, b) {
              if (a === b) return true;
              if (!a || !b || typeof a !== 'object' || typeof b !== 'object' || Array.isArray(a) !== Array.isArray(b)) return false;
              const keys = Object.keys(a);
              return keys.length === Object.keys(b).length && keys.every(k => Object.hasOwn(b, k) && sameJson(a[k], b[k]));
            }
            """;

        private const string AsText = """
            function asText(value) {
              return value && typeof value === 'object' ? JSON.stringify(value) : String(value);
            }
            """;

        private const string Numeric = """
            function numeric(value) {
              if (typeof value === 'number' || typeof value === 'bigint') return value;
              return typeof value === 'string' && value.trim() !== '' ? Number(value) : NaN;
            }
            """;
    }
}
