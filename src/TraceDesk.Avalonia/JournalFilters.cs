using System.Globalization;
using System.Text.Json.Serialization;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal static class JournalFilters
{
    private static readonly string[] SearchFields = ["URL", "Хост", "Путь", "Метод", "Статус", "Алиас",
        "Тело запроса", "Тело ответа", "Заголовки запроса", "Заголовки ответа", "Комментарий", "Примечание"];
    internal static readonly string[] FilterFields = [.. SearchFields, DurationFilterField, "Параметры запроса",
        "Приложение", "Инструменты", "TLS", ResponseSizeField, RequestSizeField, TimeFilterField, RequestNumberField, "Всё"];
    internal static readonly string[] FilterOperators = ["содержит", "не содержит", "равно", "не равно"];
    internal const string DurationFilterField = "Длительность";
    internal const string TimeFilterField = "Время";
    internal const string RequestNumberField = "№";
    internal const string RequestSizeField = "Размер запроса";
    internal const string ResponseSizeField = "Размер ответа";
    internal const string RangeOperator = "диапазон";
    private static readonly (string Symbol, string Operator)[] Comparisons =
        [(">", "больше"), ("≥", "не меньше"), ("<", "меньше"), ("≤", "не больше"), ("=", "равно"), ("≠", "не равно")];
    internal static readonly string[] DurationFilterOperators = [">", RangeOperator, "≥", "<", "≤", "="];
    internal static readonly string[] SizeFilterOperators = [.. DurationFilterOperators, "≠"];
    internal static readonly string[] EqualityFirstOperators = ["=", RangeOperator, "≠", "≥", ">", "≤", "<"];
    internal static bool IsSizeField(string field) => field is RequestSizeField or ResponseSizeField;
    internal static string ComparisonOperator(string field, string symbol)
    {
        // Older size and request number presets compare the displayed text with "равно" and "не равно".
        if ((field == RequestNumberField || IsSizeField(field)) && symbol is "=" or "≠") return symbol;
        return Comparisons.FirstOrDefault(option => option.Symbol == symbol).Operator ?? symbol;
    }
    internal static readonly string[] FilterMethods = ["Все методы", "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "CONNECT", "WSS"];
    internal static readonly string[] FilterStatuses = ["Все статусы", "1xx", "2xx", "3xx", "4xx", "5xx"];
    internal static readonly Dictionary<JournalResourceType, (string Caption, string Hint)> FilterResourceTypes = new()
    {
        [JournalResourceType.FetchXhr] = ("Fetch/XHR", "Запросы fetch и XMLHttpRequest"),
        [JournalResourceType.JavaScript] = ("JS", "Скрипты JavaScript"),
        [JournalResourceType.Image] = ("Img", "Изображения")
    };
    internal static readonly string[] FilterProtocols = ["HTTP", "HTTPS", "WS"];

    internal static string CellValue(Exchange row, string? column) => column switch
    {
        TimeFilterField => JournalFormat.FormatTime(row.Started),
        "Метод" => row.Request.Method,
        "Статус" => row.JournalStatus,
        "Хост" => row.Host,
        "Алиас" => row.Alias.Length == 0 ? row.Path : row.Alias,
        "Параметры запроса" => row.RequestParameters,
        "Инструменты" => row.AppliedTools,
        "◷" => JournalFormat.FormatDuration(row.DurationMs),
        ResponseSizeField => JournalFormat.FormatBytes(row.ResponseBytes),
        RequestSizeField => JournalFormat.FormatBytes(row.RequestBytes),
        RequestNumberField => row.Id.ToString(CultureInfo.InvariantCulture),
        "Путь" => row.Path,
        "TLS" => row.Encrypted ? "TLS" : "—",
        "Приложение" => row.Source.DisplayName,
        "Примечание" => row.Note,
        "Комментарий" => row.Comment,
        "URL" or "Обзор" or null => row.JournalAddress,
        _ => ""
    };

    internal static JournalCondition? CellCondition(Exchange row, string column, string selection)
    {
        string value = CellValue(row, column);
        bool fragment = selection.Length > 0 && selection != value;
        if (column == "◷")
            return row.DurationMs < 0 || fragment ? null :
                new("", DurationFilterField, "равно", row.DurationMs.ToString(CultureInfo.InvariantCulture), true);
        if (column == RequestNumberField)
            return row.Id <= 0 || fragment ? null : new("", column, "=", value, true);
        if (IsSizeField(column))
        {
            long bytes = column == RequestSizeField ? row.RequestBytes : row.ResponseBytes;
            return bytes < 0 || fragment ? null : new("", column, "=", bytes.ToString(CultureInfo.InvariantCulture), true);
        }
        if (column == TimeFilterField && fragment)
            return selection.Length is 5 or 8 && value.StartsWith(selection, StringComparison.Ordinal)
                ? new("", column, "равно", selection, true) : null;

        string field = column == "Алиас" && row.Alias.Length == 0 ? "Путь" : column;
        string text = fragment ? selection : value;
        return string.IsNullOrWhiteSpace(text) || !FilterFields.Contains(field) ? null :
            new("", field, fragment ? "содержит" : "равно", text, true);
    }

    private static string ProtocolOf(Exchange entry)
    {
        string url = entry.Request.Url;
        if (entry.Socket != null || url.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) return "WS";
        if (entry.IsTunnel || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "HTTPS";
        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "HTTP" : "";
    }

    private readonly record struct TimeValue(long Start, long End)
    {
        private static readonly string[] Formats = ["H:mm", "H:mm:ss", "H:mm:ss.fff"];

        internal static TimeValue? Parse(string value)
        {
            string text = value.Trim();
            if (!TimeOnly.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                return null;
            long unit = text.Contains('.') ? TimeSpan.TicksPerMillisecond :
                text.Length <= 5 ? TimeSpan.TicksPerMinute : TimeSpan.TicksPerSecond;
            return new(time.Ticks, time.Ticks + unit);
        }

        internal int Compare(long ticks) => ticks < Start ? -1 : ticks >= End ? 1 : 0;
    }

    private static long ParseThreshold(string field, string? value)
    {
        if (value == null) return -1;
        if (field == RequestNumberField)
            return long.TryParse(value.AsSpan().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0
                ? id : -1;
        if (field == DurationFilterField)
            return JournalDuration.TryParseThreshold(value, out long ms) ? ms : -1;
        return IsSizeField(field) ? JournalSize.ParseBytes(value) : -1;
    }

    internal sealed record JournalCondition(string Name, string Field, string Operator, string Value, bool Enabled,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EndValue = null)
    {
        private readonly long threshold = ParseThreshold(Field, Value);
        private readonly long upper = Operator == RangeOperator ? ParseThreshold(Field, EndValue) : -1;
        private readonly TimeValue? time = Field == TimeFilterField ? TimeValue.Parse(Value) : null;
        private readonly TimeValue? endTime = Field == TimeFilterField && Operator == RangeOperator && EndValue != null
            ? TimeValue.Parse(EndValue) : null;

        internal bool IsRange => Operator == RangeOperator && (Numeric || IsTimeComparison);
        internal bool HasValue => !string.IsNullOrWhiteSpace(Value) || IsRange && !string.IsNullOrWhiteSpace(EndValue);
        internal bool Active => Enabled && HasValue;
        internal bool LegacyTextSearch => Field == TimeFilterField && Operator is "содержит" or "не содержит" ||
            (Field == RequestNumberField || IsSizeField(Field)) && Operator is "содержит" or "не содержит" or "равно" or "не равно";
        internal bool IsTimeComparison => Field == TimeFilterField && !LegacyTextSearch;
        internal bool IsSizeComparison => IsSizeField(Field) && !LegacyTextSearch;
        private bool Numeric => Field == DurationFilterField || IsSizeComparison || Field == RequestNumberField && !LegacyTextSearch;
        internal bool InvalidStart => Active && (Numeric && threshold < 0 ||
            IsTimeComparison && time == null);
        internal bool ReversedRange => IsRange && Numeric && upper >= 0 && upper < threshold;
        internal bool InvalidEnd => Active && IsRange && (Field == TimeFilterField ? endTime == null : upper < 0 || ReversedRange);
        internal bool HasInvalidValue => InvalidStart || InvalidEnd;
        private string ConditionValue => Field switch
        {
            _ when Numeric => FormatNumber(threshold, Value),
            _ when IsTimeComparison => Value.Trim(),
            _ => $"«{Value}»"
        };
        private string FormatNumber(long number, string? text, bool compact = false)
        {
            if (number < 0) return text?.Trim() ?? "";
            if (Field == RequestNumberField) return number.ToString(CultureInfo.InvariantCulture);
            if (IsSizeComparison) return compact ? JournalSize.Caption(number) : $"{number} Б";
            if (!compact || number <= 1000) return $"{number} мс";
            return (number / 1000m).ToString(IsRange ? "0.###" : "0.##", CultureInfo.GetCultureInfo("ru-RU")) + "с";
        }
        internal string OperatorLabel => Numeric || IsTimeComparison
            ? Comparisons.FirstOrDefault(option => option.Operator == Operator).Symbol ?? Operator
            : Operator;
        private string RangeCaption(bool compact) => Numeric
            ? $"с {FormatNumber(threshold, Value, compact)} по {FormatNumber(upper, EndValue, compact)}"
            : $"с {Value.Trim()} по {EndValue?.Trim()}";
        internal string Description => IsRange ? $"{Field} {RangeCaption(false)}" : $"{Field} {OperatorLabel} {ConditionValue}";
        private string ComparisonCaption =>
            IsRange ? RangeCaption(true) :
            Numeric ? $"{OperatorLabel} {FormatNumber(threshold, Value, true)}" :
            IsTimeComparison ? $"{OperatorLabel} {ConditionValue}" : Value;
        internal string TagCaption => !string.IsNullOrWhiteSpace(Name) ? Name :
            Field == RequestNumberField && Numeric ? $"№ {ComparisonCaption}" :
            IsSizeComparison ? $"{(Field == RequestSizeField ? "Запрос" : "Ответ")} {ComparisonCaption}" : ComparisonCaption;
        internal bool ReadsPayload => Active && Field is "Тело запроса" or "Тело ответа" or
            "Заголовки запроса" or "Заголовки ответа" or "Параметры запроса" or "Всё";
        private bool MatchesOrder(int order) => Operator switch
        {
            "больше" => order > 0,
            "не меньше" => order >= 0,
            "меньше" => order < 0,
            "не больше" => order <= 0,
            "равно" or "=" => order == 0,
            "не равно" or "≠" => order != 0,
            _ => false
        };

        internal bool Matches(Exchange row)
        {
            if (IsTimeComparison)
            {
                if (time is not { } start) return false;
                long ticks = row.Started.LocalDateTime.TimeOfDay.Ticks;
                if (!IsRange) return MatchesOrder(start.Compare(ticks));
                if (endTime is not { } end) return false;
                // End is exclusive at the precision the user entered. An earlier end crosses midnight.
                return start.Start < end.End ? ticks >= start.Start && ticks < end.End :
                    ticks >= start.Start || ticks < end.End;
            }
            if (Numeric)
            {
                long number = Field switch
                {
                    RequestNumberField => row.Id,
                    RequestSizeField => row.RequestBytes,
                    ResponseSizeField => row.ResponseBytes,
                    _ => row.DurationMs
                };
                if (number < 0 || threshold < 0 || Field == RequestNumberField && number == 0) return false;
                return IsRange ? number >= threshold && number <= upper : MatchesOrder(number.CompareTo(threshold));
            }

            bool exact = Operator is "равно" or "не равно";
            bool Test(string value) => exact ? value.Equals(Value, StringComparison.OrdinalIgnoreCase)
                : value.Contains(Value, StringComparison.OrdinalIgnoreCase);
            bool FieldMatches(string field) => field switch
            {
                "URL" => (exact ? Test(row.Request.Url) : row.UrlContains(Value)) || row.IsTlsFailure && Test(row.JournalAddress),
                "Алиас" => Test(row.Alias),
                "Тело запроса" => Test(row.Request.Text), "Тело ответа" => Test(row.Response.Text),
                "Заголовки запроса" => Test(Headers(row.Request)), "Заголовки ответа" => Test(Headers(row.Response)),
                _ => Test(CellValue(row, field))
            };
            static string Headers(Packet packet) => string.Join("\n", packet.Headers.Select(h => $"{h.Name}: {h.Value}"));
            bool match = Field == "Всё" ? SearchFields.Any(FieldMatches) : FieldMatches(Field);
            return Operator is "не равно" or "не содержит" ? !match : match;
        }
    }
    internal sealed record FilterGroup(string Name, bool RequireAll, JournalCondition[] Conditions)
    {
        internal bool Matches(Exchange row)
        {
            var active = Conditions.Where(condition => condition.Active);
            return RequireAll ? active.All(condition => condition.Matches(row))
                : !active.Any() || active.Any(condition => condition.Matches(row));
        }
    }
    internal sealed record JournalFilterSet(int Method, int Status, FilterGroup[] Groups, string[]? Protocols = null,
        int[]? StatusClasses = null, bool MatchAnyGroup = false, string[]? DisabledQuickFilters = null,
        JournalResourceType[]? ResourceTypes = null)
    {
        internal bool HasInvalidValue => Groups.Any(group => group.Conditions.Any(condition => condition.HasInvalidValue));
        internal int[] ReadStatuses() => (StatusClasses ?? [Status]).Where(s => s is >= 1 and <= 5).Distinct().Order().ToArray();
        internal int ActiveMethod => Method > 0 && Method < FilterMethods.Length && QuickEnabled(FilterMethods[Method]) ? Method : 0;
        internal int[] ReadActiveStatuses() => ReadStatuses().Where(status => QuickEnabled(FilterStatuses[status])).ToArray();
        internal string[] ReadActiveProtocols() => (Protocols ?? []).Where(QuickEnabled).ToArray();
        internal JournalResourceType[] ReadActiveResourceTypes() => (ResourceTypes ?? [])
            .Where(type => QuickEnabled(FilterResourceTypes[type].Caption)).ToArray();

        private bool QuickEnabled(string caption) => DisabledQuickFilters?.Contains(caption, StringComparer.Ordinal) != true;

        internal JournalFilterSet WithDisabledQuickFilters(string[]? disabled)
        {
            if (disabled is not { Length: > 0 }) return this with { DisabledQuickFilters = null };
            var captions = (Protocols ?? []).Concat(ReadStatuses().Select(status => FilterStatuses[status]))
                .Concat((ResourceTypes ?? []).Select(type => FilterResourceTypes[type].Caption));
            if (Method > 0 && Method < FilterMethods.Length) captions = captions.Append(FilterMethods[Method]);
            var valid = disabled.Intersect(captions, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            return this with { DisabledQuickFilters = valid.Length == 0 ? null : valid };
        }
    }

    internal static Func<Exchange, bool> CreatePredicate(JournalFilterSet filter, HashSet<string> hostNames,
        (string Host, string Path)[] paths, HashSet<JournalSource> apps, string search, bool throwOnExpired)
    {
        var groups = filter.Groups.Where(group => group.Conditions.Any(condition => condition.Active)).ToArray();
        bool anyGroup = filter.MatchAnyGroup;
        int method = filter.ActiveMethod;
        var statuses = filter.ReadActiveStatuses();
        var protocols = filter.ReadActiveProtocols();
        var resourceTypes = filter.ReadActiveResourceTypes();
        int searchStatus = search.Length == 3 && int.TryParse(search, out int code) && code is >= 100 and <= 599 ? code : 0;
        int searchStatusClass = Array.FindIndex(FilterStatuses, 1, status => status.Equals(search, StringComparison.OrdinalIgnoreCase));
        return item =>
        {
            try
            {
                return (hostNames.Count == 0 && paths.Length == 0 || hostNames.Contains(item.Host) ||
                    paths.Any(path => path.Host.Equals(item.Host, StringComparison.OrdinalIgnoreCase) &&
                        (item.Path == path.Path || item.Path.StartsWith(path.Path + "/", StringComparison.Ordinal)))) &&
                    (apps.Count == 0 || apps.Contains(item.Source)) &&
                    (method == 0 || FilterMethods[method] == item.Request.Method ||
                        FilterMethods[method] == "WSS" && item.Socket != null) &&
                    (protocols.Length == 0 || protocols.Contains(ProtocolOf(item))) &&
                    (statuses.Length == 0 || statuses.Contains(item.StatusClass)) &&
                    (search.Length == 0 || item.UrlContains(search) ||
                        item.Request.Method.Equals(search, StringComparison.OrdinalIgnoreCase) ||
                        searchStatus != 0 && item.Response.Status == searchStatus ||
                        searchStatusClass > 0 && item.StatusClass == searchStatusClass) &&
                    (resourceTypes.Length == 0 || resourceTypes.Contains(item.ResourceType)) &&
                    (groups.Length == 0 || (anyGroup ? groups.Any(group => group.Matches(item)) : groups.All(group => group.Matches(item))));
            }
            catch (JournalEntryExpiredException) when (!throwOnExpired) { return false; }
        };
    }
}
