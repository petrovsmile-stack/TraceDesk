using System.Globalization;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal static class JournalFilters
{
    private static readonly string[] SearchFields = ["URL", "Хост", "Путь", "Метод", "Статус", "Алиас",
        "Тело запроса", "Тело ответа", "Заголовки запроса", "Заголовки ответа", "Комментарий", "Примечание"];
    internal static readonly string[] FilterFields = [.. SearchFields, DurationFilterField, "Параметры запроса",
        "Приложение", "Инструменты", "TLS", "Размер ответа", "Размер запроса", "Время", "№", "Всё"];
    internal static readonly string[] FilterOperators = ["содержит", "не содержит", "равно", "не равно"];
    internal const string DurationFilterField = "Длительность";
    internal static readonly (string Symbol, string Operator)[] DurationComparisons =
        [(">", "больше"), ("≥", "не меньше"), ("<", "меньше"), ("≤", "не больше"), ("=", "равно")];
    internal static readonly string[] DurationFilterOperators = DurationComparisons.Select(option => option.Symbol).ToArray();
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
        "Время" => JournalFormat.FormatTime(row.Started),
        "Метод" => row.Request.Method,
        "Статус" => row.JournalStatus,
        "Хост" => row.Host,
        "Алиас" => row.Alias.Length == 0 ? row.Path : row.Alias,
        "Параметры запроса" => row.RequestParameters,
        "Инструменты" => row.AppliedTools,
        "◷" => JournalFormat.FormatDuration(row.DurationMs),
        "Размер ответа" => JournalFormat.FormatBytes(row.ResponseBytes),
        "Размер запроса" => JournalFormat.FormatBytes(row.RequestBytes),
        "№" => row.Id.ToString(),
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
    internal sealed record JournalCondition(string Name, string Field, string Operator, string Value, bool Enabled)
    {
        private readonly long durationThreshold = Field == DurationFilterField &&
            JournalDuration.TryParseThreshold(Value, out long ms) ? ms : -1;

        internal bool Active => Enabled && !string.IsNullOrWhiteSpace(Value);
        internal bool HasInvalidDuration => Active && Field == DurationFilterField && durationThreshold < 0;
        private string ConditionValue => Field != DurationFilterField ? $"«{Value}»" :
            durationThreshold >= 0 ? $"{durationThreshold} мс" : Value.Trim();
        private string DurationTagValue => durationThreshold > 1000
            ? (durationThreshold / 1000m).ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + "с"
            : ConditionValue;
        internal string OperatorLabel => Field == DurationFilterField
            ? DurationComparisons.FirstOrDefault(option => option.Operator == Operator).Symbol ?? Operator
            : Operator;
        internal string Description => $"{Field} {OperatorLabel} {ConditionValue}";
        internal string TagCaption => !string.IsNullOrWhiteSpace(Name) ? Name :
            Field == DurationFilterField ? $"{OperatorLabel} {DurationTagValue}" : Value;
        internal bool ReadsPayload => Active && Field is "Тело запроса" or "Тело ответа" or
            "Заголовки запроса" or "Заголовки ответа" or "Параметры запроса" or "Всё";
        internal bool Matches(Exchange row)
        {
            if (Field == DurationFilterField)
            {
                if (!JournalDuration.TryCompare(row.DurationMs, durationThreshold, out int order)) return false;
                return Operator switch
                {
                    "больше" => order > 0,
                    "не меньше" => order >= 0,
                    "меньше" => order < 0,
                    "не больше" => order <= 0,
                    "равно" => order == 0,
                    _ => false
                };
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
        internal bool HasInvalidDuration => Groups.Any(group => group.Conditions.Any(condition => condition.HasInvalidDuration));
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
