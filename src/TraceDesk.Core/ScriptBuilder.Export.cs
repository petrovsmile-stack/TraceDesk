using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TraceDesk.Core;

public static partial class ScriptBuilder
{
    public static ScriptRule Export(ScriptRule rule)
    {
        ValidateRule(rule);
        var draft = new ScriptRule
        {
            Name = rule.Name + " · JavaScript", Enabled = false, Method = rule.Method,
            MatchKind = rule.MatchKind, Pattern = rule.Pattern,
            RequestCode = new JavaScriptWriter().Write(rule.RequestSteps),
            ResponseCode = new JavaScriptWriter().Write(rule.ResponseSteps)
        };
        RuleEngine.CheckScript(draft);
        return draft;
    }

    // The exported handlers own their logic. Emit only the plain JS utilities used by this stage.
    private sealed partial class JavaScriptWriter
    {
        private readonly StringBuilder code = new();
        private readonly HashSet<string> helpers = [];
        private int depth;
        private static readonly JsonSerializerOptions Literals = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private static string Quote(string text) => JsonSerializer.Serialize(text, Literals);
        private void Line(string text) => code.Append(' ', depth * 2).AppendLine(text);
        private void Open(string text) { Line(text + " {"); depth++; }
        private void Close(string suffix = "") { depth--; Line("}" + suffix); }

        public string Write(List<BuilderStep> steps)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];
                Line($"// {i + 1}. {s.Target} · {s.Operation}" + (s.Enabled ? "" : " (отключено)"));
                if (!s.Enabled) Open("if (false)");
                Open("try");
                switch (s.Target)
                {
                    case BuilderTarget.Json: JsonEdit(s); break;
                    case BuilderTarget.Header or BuilderTarget.Query or BuilderTarget.Form: PairEdit(s); break;
                    default: SingleEdit(s); break;
                }
                Close($" catch (error) {{ console.warn(\"Изменение {i + 1}:\", error.message); }}");
                if (!s.Enabled) Close();
                code.AppendLine();
            }
            if (helpers.Count > 0) Line("// Вспомогательные функции");
            foreach (var helper in helpers) code.AppendLine(helper).AppendLine();
            return code.ToString().ReplaceLineEndings("\n");
        }

        private string Typed(string text, string type)
        {
            if (type == "String") return Quote(text);
            if (type == "Null") return "null";
            if (type is "Object" or "Array") return ParseJson(Quote(text));
            if (type == "Number" && text.Length >= 16 &&
                BigInteger.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) &&
                BigInteger.Abs(n) > 9007199254740991) return n.ToString(CultureInfo.InvariantCulture) + "n";
            // Validate before inserting anything as a JS expression, including manually edited rules.
            return new Scalar(text, type).Node()!.ToJsonString();
        }

        private static string RegExp(string pattern, bool global)
        {
            var prefix = Regex.Match(pattern, @"^\(\?([ims]+)\)");
            var flags = string.Concat(prefix.Groups[1].Value.Distinct()) + (global ? "g" : "");
            var source = pattern[prefix.Length..].Replace(@"\A", "^").Replace(@"\z", "$");
            return $"new RegExp({Quote(source)}, {Quote(flags)})";
        }

        private string Replacement(BuilderStep s)
        {
            var literal = Quote(s.Value);
            return s.Operation switch
            {
                BuilderOperation.ReplaceFirst => $"current.replace({Quote(s.Find)}, () => {literal})",
                BuilderOperation.ReplaceAll => $"current.split({Quote(s.Find)}).join({literal})",
                BuilderOperation.RegexReplace => $"current.replace({RegExp(s.Find, true)}, {Quote(Regex.Replace(s.Value, @"\$\{(\w+)\}", "$$<$1>"))})",
                BuilderOperation.Remove => "\"\"",
                _ => s.Target == BuilderTarget.Json ? Typed(s.Value, s.ValueType) : literal
            };
        }

        private string Test(BuilderCondition c, string value)
        {
            if (c.Operator == BuilderOperator.Exists) return $"{value} !== undefined";
            if (c.Operator == BuilderOperator.Missing) return $"{value} === undefined";
            if (c.Operator is BuilderOperator.Equal or BuilderOperator.NotEqual)
            {
                string expected = Typed(c.Value, c.ValueType);
                bool equal = c.Operator == BuilderOperator.Equal;
                if (c.ValueType is "Object" or "Array")
                {
                    helpers.Add(DeepEqual);
                    return equal ? $"sameJson({value}, {expected})" : $"({value} !== undefined && !sameJson({value}, {expected}))";
                }
                return equal ? $"{value} === {expected}" : $"({value} !== undefined && {value} !== {expected})";
            }
            if (c.Operator is BuilderOperator.Contains or BuilderOperator.Regex)
            {
                helpers.Add(AsText);
                var test = c.Operator == BuilderOperator.Contains
                    ? $"asText({value}).includes({Quote(c.Value)})" : $"{RegExp(c.Value, false)}.test(asText({value}))";
                return $"({value} !== undefined && {test})";
            }
            string op = c.Operator switch
            {
                BuilderOperator.Greater => ">", BuilderOperator.GreaterOrEqual => ">=",
                BuilderOperator.Less => "<", BuilderOperator.LessOrEqual => "<=",
                _ => throw new ArgumentOutOfRangeException()
            };
            helpers.Add(Numeric);
            return $"numeric({value}) {op} {Number(c.Value).ToString(CultureInfo.InvariantCulture)}";
        }

        private string Condition(BuilderCondition c, string? element = null)
        {
            if (c.Source == BuilderSource.Current) return Test(c, element ?? "current");
            string msg = c.Source == BuilderSource.Request ? "message.request" : "message";
            string? many = null;
            if (c.Target == BuilderTarget.Json)
            {
                var root = element ?? (c.Source == BuilderSource.Item ? "item" : ParseJson(msg + ".body"));
                var parts = PathParts(c.Name);
                if (!parts.Any(p => p.Wildcard)) return Test(c, Access(root, parts));
                helpers.Add(SelectValues);
                var path = string.Join(", ", parts.Select(p => p.Wildcard ? "null" : Key(p)));
                many = $"jsonValues({root}, [{path}])";
            }
            else if (c.Target is BuilderTarget.Header or BuilderTarget.Form or BuilderTarget.Query)
            {
                var pairs = Pairs(c.Target, msg);
                if (c.Target == BuilderTarget.Form) pairs = $"(isForm({msg}) ? {pairs} : [])";
                many = $"{pairs}.filter(pair => {PairMatch(c.Target, c.Name)})";
                if (c.Occurrence != 0) many += $".slice({c.Occurrence - 1}, {c.Occurrence})";
                many += ".map(pair => pair.value)";
            }
            if (many != null)
                return c.Operator switch
                {
                    BuilderOperator.Missing => many + ".length === 0",
                    BuilderOperator.Exists => many + ".length > 0",
                    _ => $"{many}.some(value => {Test(c, "value")})"
                };
            return Test(c, Single(c.Target, msg));
        }

        private void When(BuilderStep s, Action action)
        {
            if (s.Mode == BuilderMode.Always) { action(); return; }
            var op = s.Mode == BuilderMode.All ? " &&" : " ||";
            var tests = s.Conditions.Select(c => Condition(c)).ToArray();
            var expr = string.Join(op + " ", tests);
            if (tests.Length == 1 || expr.Length <= 86) Open($"if ({expr})");
            else
            {
                Line("if (");
                for (int i = 0; i < tests.Length; i++)
                    Line("  " + tests[i] + (i == tests.Length - 1 ? "" : op));
                Open(")");
            }
            action();
            Close();
        }

        private static string Single(BuilderTarget t, string msg) => t switch
        {
            BuilderTarget.Body => msg + ".body",
            BuilderTarget.Host => msg + ".host",
            BuilderTarget.Path => msg + ".path.split('?')[0]",
            _ => throw new ArgumentOutOfRangeException(nameof(t))
        };

        private void SingleEdit(BuilderStep s)
        {
            Line($"const current = {Single(s.Target, "message")};");
            When(s, () =>
            {
                string value = Replacement(s);
                if (s.Target == BuilderTarget.Body) Line($"message.body = {value};");
                else if (s.Target == BuilderTarget.Host) Line($"message.host = {value};");
                else
                {
                    Line($"const path = {value};");
                    Line(@"if (!path.startsWith('/') || /[?#\\\x00-\x1f]/.test(path)) throw Error('Недопустимый путь');");
                    Line("message.path = path + message.path.slice(current.length);");
                }
            });
        }
    }
}
