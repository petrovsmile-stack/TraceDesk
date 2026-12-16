using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TraceDesk.Core;

public static partial class ScriptBuilder
{
    private static bool IsReplace(BuilderOperation op) =>
        op is BuilderOperation.ReplaceFirst or BuilderOperation.ReplaceAll or BuilderOperation.RegexReplace;
    private static bool NeedsBody(BuilderTarget target) => target is BuilderTarget.Body or BuilderTarget.Form or BuilderTarget.Json;
    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static string Replace(BuilderStep step, string input)
    {
        if (step.Operation == BuilderOperation.ReplaceAll) return input.Replace(step.Find, step.Value, StringComparison.Ordinal);
        if (step.Operation == BuilderOperation.RegexReplace) return Pattern(step.Find).Replace(input, step.Value);
        if (step.Operation != BuilderOperation.ReplaceFirst) return step.Value;
        int i = input.IndexOf(step.Find, StringComparison.Ordinal);
        return i < 0 ? input : input[..i] + step.Value + input[(i + step.Find.Length)..];
    }

    private static void ValidatePath(string path)
    {
        if (!path.StartsWith('/') || path.IndexOfAny(['?', '#', '\\']) >= 0 || path.Any(char.IsControl))
            throw new ArgumentException("Укажите путь с / без параметров и фрагмента.");
    }

    private static void ValidateHost(string host)
    {
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Any(char.IsWhiteSpace))
            throw new ArgumentException("Укажите только имя хоста без схемы, порта и пути.");
    }

    internal static void ValidateRule(ScriptRule rule)
    {
        if (rule.BuilderVersion != 1) throw new ArgumentException("Неизвестная версия конструктора.");
        CheckSteps(rule.RequestSteps, false);
        CheckSteps(rule.ResponseSteps, true);

        static void CheckSteps(List<BuilderStep> steps, bool response)
        {
            if (steps == null) throw new ArgumentException("Не задан список изменений.");
            for (int i = 0; i < steps.Count; i++)
            {
                try { Validate(steps[i], response); }
                catch (ArgumentException ex)
                {
                    throw new ArgumentException($"{(response ? "Ответ" : "Запрос")}, изменение № {i + 1}. {ex.Message}", ex);
                }
            }
        }
    }

    public static void Validate(BuilderStep step, bool response)
    {
        if (step is null || step.Name == null || step.Value == null || step.Find == null || step.Conditions == null ||
            !Enum.IsDefined(step.Operation) || !Enum.IsDefined(step.Mode))
            throw new ArgumentException("Проверьте параметры изменения.");
        var op = step.Operation;
        ValidateTarget(step.Target, step.Name, step.Occurrence, response);
        if (op == BuilderOperation.Append && step.Target != BuilderTarget.Json ||
            step.Target == BuilderTarget.Host && op != BuilderOperation.Set ||
            step.Target == BuilderTarget.Path && op != BuilderOperation.Set && !IsReplace(op) ||
            step.Target == BuilderTarget.Body && op is not (BuilderOperation.Set or BuilderOperation.Remove) && !IsReplace(op))
            throw new ArgumentException("Операция недоступна для выбранного объекта.");
        if (IsReplace(op))
        {
            if (string.IsNullOrEmpty(step.Find)) throw new ArgumentException("Укажите искомый фрагмент.");
            if (op == BuilderOperation.RegexReplace) _ = Pattern(step.Find);
        }
        if (op == BuilderOperation.Rename && step.Value.Length == 0) throw new ArgumentException("Укажите новое имя.");
        switch (step.Target)
        {
            case BuilderTarget.Host: ValidateHost(step.Value); break;
            case BuilderTarget.Path when op == BuilderOperation.Set: ValidatePath(step.Value); break;
            case BuilderTarget.Header:
                ValidateHeaderName(step.Name, response);
                if (op == BuilderOperation.Rename) ValidateHeaderName(step.Value, response);
                if (op != BuilderOperation.Remove && step.Value.Any(c => c < 32 && c != '\t' || c == 127 || c > 255))
                    throw new ArgumentException("Недопустимое значение заголовка.");
                break;
            case BuilderTarget.Json when op is BuilderOperation.Set or BuilderOperation.Add or BuilderOperation.Upsert or BuilderOperation.Append:
                _ = new Scalar(step.Value, step.ValueType).Node();
                break;
        }
        if (step.Mode != BuilderMode.Always)
        {
            if (step.Conditions.Count == 0) throw new ArgumentException("Добавьте условие или выберите «Всегда».");
            foreach (var condition in step.Conditions)
            {
                ValidateCondition(condition, response);
                if (condition.Source == BuilderSource.Item && (condition.Target != BuilderTarget.Json ||
                    step.Target != BuilderTarget.Json || PathParts(step.Name).Count(p => p.Wildcard) != 1))
                    throw new ArgumentException("Для проверки поля этой же записи выберите один массив [*].");
            }
        }
        if (step.Filter is { } filter)
        {
            if (step.Target != BuilderTarget.Json || PathParts(step.Name).Count(p => p.Wildcard) != 1 ||
                filter.Source is BuilderSource.Request or BuilderSource.Item || (filter.Source == BuilderSource.Message && filter.Target != BuilderTarget.Json))
                throw new ArgumentException("Для отбора по элементу задайте один [*] и поле элемента JSON.");
            ValidateCondition(filter, response);
        }
    }

    private static void ValidateHeaderName(string name, bool response)
    {
        if (!TransportWire.IsToken(name)) throw new ArgumentException("Недопустимое имя заголовка.");
        if (!response && name.Equals("Host", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Меняйте Host в разделе «Адрес запроса».");
        if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Длина, сжатие и способ передачи зависят от тела сообщения.");
    }

    private static void ValidateTarget(BuilderTarget target, string name, int occurrence, bool response)
    {
        if (!Enum.IsDefined(target) || occurrence < 0) throw new ArgumentException("Проверьте объект и номер вхождения.");
        if (response && target is BuilderTarget.Host or BuilderTarget.Path or BuilderTarget.Query)
            throw new ArgumentException("Адрес доступен только в запросе.");
        if (target is BuilderTarget.Header or BuilderTarget.Query or BuilderTarget.Form && string.IsNullOrEmpty(name))
            throw new ArgumentException("Укажите имя поля.");
        if (target == BuilderTarget.Json) _ = PathParts(name);
    }

    private static void ValidateCondition(BuilderCondition c, bool response)
    {
        if (c == null || !Enum.IsDefined(c.Source) || !Enum.IsDefined(c.Operator) || c.Value == null)
            throw new ArgumentException("Некорректное условие.");
        if (c.Source == BuilderSource.Request && !response) throw new ArgumentException("Выберите поле текущего запроса.");
        if (c.Source != BuilderSource.Current) ValidateTarget(c.Target, c.Name, c.Occurrence, response && c.Source != BuilderSource.Request);
        if (c.Operator == BuilderOperator.Regex) _ = Pattern(c.Value);
        if (c.Operator is BuilderOperator.Greater or BuilderOperator.Less or BuilderOperator.GreaterOrEqual or BuilderOperator.LessOrEqual)
            _ = Number(c.Value);
        if (c.Operator is BuilderOperator.Equal or BuilderOperator.NotEqual) _ = new Scalar(c.Value, c.ValueType).Node();
    }

    private static decimal Number(string value) =>
        decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n :
        throw new ArgumentException("Введите число с десятичной точкой.");

    // The field list stores counts for JSON containers, not their serialized values.
    internal static BuilderCheck CheckSample(BuilderCondition condition, BuilderField? field)
    {
        if (field is { ValueType: "Object" or "Array" } && condition.Operator is not (BuilderOperator.Exists or BuilderOperator.Missing))
            return new(null, field.Value, "Для проверки нужно полное значение JSON");
        return Check(condition, field == null ? [] : [new Scalar(field.Value, field.ValueType)]);
    }

    private static BuilderCheck Check(BuilderCondition condition, Scalar[] values)
    {
        bool Compare(Scalar actual)
        {
            var c = condition;
            var expected = new Scalar(c.Value, c.ValueType);
            if (c.Operator is BuilderOperator.Greater or BuilderOperator.Less or BuilderOperator.GreaterOrEqual or BuilderOperator.LessOrEqual)
            {
                if (!decimal.TryParse(actual.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return false;
                var limit = Number(c.Value);
                return c.Operator switch
                {
                    BuilderOperator.Greater => number > limit,
                    BuilderOperator.Less => number < limit,
                    BuilderOperator.GreaterOrEqual => number >= limit,
                    _ => number <= limit
                };
            }
            return c.Operator switch
            {
                BuilderOperator.Equal => JsonNode.DeepEquals(actual.Node(), expected.Node()),
                BuilderOperator.NotEqual => !JsonNode.DeepEquals(actual.Node(), expected.Node()),
                BuilderOperator.Contains => actual.Text.Contains(c.Value, StringComparison.Ordinal),
                BuilderOperator.Regex => Pattern(c.Value).IsMatch(actual.Text),
                _ => false
            };
        }
        bool ok = condition.Operator switch
        {
            BuilderOperator.Missing => values.Length == 0,
            BuilderOperator.Exists => values.Length > 0,
            _ => values.Any(Compare)
        };
        string? actual = values.Length > 0 ? Short(values[0].Text) : null;
        return new(ok, actual, ok ? "Выполнено" : values.Length == 0 ? "Поле отсутствует" : "Не выполнено");
    }

    private static Scalar[] Read(Message message, BuilderCondition c, CancellationToken token)
    {
        switch (c.Target)
        {
            case BuilderTarget.Host: return [new(new Uri(message.Packet.Url).IdnHost)];
            case BuilderTarget.Path: return [new(new Uri(message.Packet.Url).AbsolutePath)];
            case BuilderTarget.Body: return [new(message.Text)];
            case BuilderTarget.Json:
                return Slots(message.Json, PathParts(c.Name), null, token).Where(x => x.Exists).Select(x => Scalar.From(x.Node)).ToArray();
            default:
                var pairs = Pairs(message, c.Target);
                return Matching(pairs, c.Target, c.Name, c.Occurrence).Select(i => new Scalar(pairs[i].Value)).ToArray();
        }
    }

    private static string Short(string value) => value.Length > 1024 ? value[..1024] + "…" : value;

    private sealed class StepContext(BuilderStep step, Message message, Message? request, CancellationToken token, bool preview)
    {
        public readonly BuilderStep Step = step;
        public bool Found, Changed;
        public int MatchedCount, ChangedCount;
        public int? FirstItemIndex;
        private List<int>? positions;
        public void RecordPosition(int position)
        {
            if (preview) (positions ??= []).Add(position);
        }
        public string? Before, After;
        private BuilderCheck[]? shared;
        private BuilderCheck[] checks = [];
        private int matches, attempts;

        public bool Matches(Scalar? current, JsonNode? item = null)
        {
            token.ThrowIfCancellationRequested();
            attempts++;
            if (attempts == 1) Before = After = current?.Text;
            if (Step.Mode == BuilderMode.Always) return true;
            shared ??= Step.Conditions.Select(c => c.Source switch
            {
                BuilderSource.Current or BuilderSource.Item => new BuilderCheck(null, null, ""),
                BuilderSource.Request => Check(c, Read(request!, c, token)),
                _ => Check(c, Read(message, c, token))
            }).ToArray();
            var row = (BuilderCheck[])shared.Clone();
            for (int i = 0; i < row.Length; i++)
                if (Step.Conditions[i].Source == BuilderSource.Current)
                    row[i] = Check(Step.Conditions[i], current.HasValue ? [current.Value] : []);
                else if (Step.Conditions[i].Source == BuilderSource.Item)
                {
                    var c = Step.Conditions[i];
                    row[i] = Check(c, Slots(item, PathParts(c.Name), null, token)
                        .Where(x => x.Exists).Select(x => Scalar.From(x.Node)).ToArray());
                }
            bool pass = Step.Mode == BuilderMode.All ? row.All(x => x.Passed == true) : row.Any(x => x.Passed == true);
            if (attempts == 1 || pass && matches == 0) checks = row;
            if (pass && matches++ == 0) Before = After = current?.Text;
            return pass;
        }

        public BuilderResult Report()
        {
            string status = Changed ? "Выполнено" : Found ? "Без изменений" : "Пропущено";
            string reason = Found ? Changed ? "" : "Значение уже совпадает" :
                Step.Mode != BuilderMode.Always && attempts > 0 && matches == 0
                    ? $"Не выполнено условие {Array.FindIndex(checks, c => c.Passed == false) + 1}"
                    : Step.Filter != null ? "Нет подходящих элементов" : "Поле отсутствует";
            if (Step.Mode != BuilderMode.Always && Step.Conditions.Any(c => c.Source == BuilderSource.Item) && matches == 0)
                return new(status, "Нет подходящих записей", null, null, []);
            return new(status, reason, Before == null ? null : Short(Before), After == null ? null : Short(After), checks)
                { MatchedCount = MatchedCount, ChangedCount = ChangedCount, FirstItemIndex = FirstItemIndex,
                    Positions = positions ?? [] };
        }
    }

    private static BuilderResult Execute(BuilderStep step, Message? msg, Message? request, bool response, CancellationToken token, bool preview)
    {
        BuilderResult NoResult(string status, string reason) => new(status, reason, null, null, []);
        try
        {
            if (step is { Enabled: false }) return NoResult("Отключено", "");
            Validate(step, response);
            if (msg == null) return NoResult("Без проверки", "Образец не выбран");
            if (msg.Partial && NeedsBody(step.Target)) return NoResult("Без проверки", "Тело показано частично");
            if (step.Target == BuilderTarget.Form && !IsForm(msg.Packet))
                return NoResult("Пропущено", "Тело не в формате application/x-www-form-urlencoded");
            if (step.Mode != BuilderMode.Always)
                foreach (var c in step.Conditions)
                {
                    var source = c.Source == BuilderSource.Request ? request : msg;
                    if (source == null || source.Partial && c.Source != BuilderSource.Current && NeedsBody(c.Target))
                        return NoResult("Без проверки", "Нет полных данных для проверки условия");
                }
            var context = new StepContext(step, msg, request, token, preview);
            switch (step.Target)
            {
                case BuilderTarget.Json: EditJson(msg, context, token); break;
                case BuilderTarget.Header or BuilderTarget.Query or BuilderTarget.Form: EditPairs(msg, context); break;
                default: EditSingle(msg, context); break;
            }
            return context.Report();
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            return NoResult("Ошибка", ex is JsonException ? "Проверьте формат JSON." : ex.Message);
        }
    }

    private static List<BuilderResult> ExecuteStage(List<BuilderStep> steps, Message? msg, Message? request, bool response,
        CancellationToken token, int? index, out Packet? before, Action<string>? log = null)
    {
        before = null;
        var results = new List<BuilderResult>(index.HasValue ? steps.Count : 0);
        for (int i = 0; i < steps.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (index == i) before = msg?.Snapshot();
            var result = Execute(steps[i], msg, request, response, token, index.HasValue);
            if (index.HasValue) results.Add(result);
            log?.Invoke($"{(response ? "Ответ" : "Запрос")} · изменение № {i + 1} · {result.Status} {result.Reason}".TrimEnd());
        }
        msg?.Flush();
        if (index.HasValue) before ??= msg?.Snapshot();
        return results;
    }

    public static BuilderPreview Preview(ScriptRule rule, Packet? request, Packet? response, bool requestPartial = false,
        bool responsePartial = false, int requestIndex = -1, int responseIndex = -1, CancellationToken token = default)
    {
        var req = request == null ? null : new Message(request.Clone(), requestPartial);
        var res = response == null ? null : new Message(response.Clone(), responsePartial);
        var first = ExecuteStage(rule.RequestSteps, req, null, false, token, requestIndex, out var beforeRequest);
        var second = ExecuteStage(rule.ResponseSteps, res, req, true, token, responseIndex, out var beforeResponse);
        return new(req?.Packet, res?.Packet, beforeRequest, beforeResponse, first, second);
    }

    internal static Packet Run(ScriptRule rule, Packet original, bool response, Packet? request, CancellationToken token, Action<string>? log)
    {
        if (rule.BuilderVersion != 1) throw new ArgumentException("Неизвестная версия конструктора.");
        var msg = new Message(ShallowCopy(original), false);
        var source = response && request != null ? new Message(request, false) : null;
        ExecuteStage(response ? rule.ResponseSteps : rule.RequestSteps, msg, source, response, token, null, out _, log);
        return msg.Packet;
    }
}
