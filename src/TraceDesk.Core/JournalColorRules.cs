using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace TraceDesk.Core;

internal enum JournalColorField
{
    Host, Path, Url, Method, Status, Duration,
    RequestBody, ResponseBody, RequestHeaders, ResponseHeaders
}

internal enum JournalColorComparison
{
    Equals, Contains, DoesNotContain, DoesNotEqual, AtLeast, LessThan, GreaterThan
}

internal enum JournalColorMode
{
    RowAndMarker = 0,
    RowBackground = 1,
    LeftMarker = 2,
    CellBackground = 3,
    CellText = 4
}

internal sealed record JournalColorCondition(JournalColorField Field, JournalColorComparison Comparison, string Value)
{
    private static readonly JournalColorComparison[] Exact = [JournalColorComparison.Equals];
    private static readonly JournalColorComparison[] Text = [JournalColorComparison.Contains, JournalColorComparison.Equals];
    private static readonly JournalColorComparison[] PayloadText =
        [JournalColorComparison.Contains, JournalColorComparison.DoesNotContain, JournalColorComparison.Equals, JournalColorComparison.DoesNotEqual];
    private static readonly JournalColorComparison[] Duration =
        [JournalColorComparison.GreaterThan, JournalColorComparison.LessThan];

    internal bool ReadsPayload => Field is JournalColorField.RequestBody or JournalColorField.ResponseBody or
        JournalColorField.RequestHeaders or JournalColorField.ResponseHeaders;

    internal static IReadOnlyList<JournalColorComparison> Comparisons(JournalColorField field) => field switch
    {
        JournalColorField.Host or JournalColorField.Path or JournalColorField.Url => Text,
        JournalColorField.Method or JournalColorField.Status => Exact,
        JournalColorField.Duration => Duration,
        JournalColorField.RequestBody or JournalColorField.ResponseBody or
            JournalColorField.RequestHeaders or JournalColorField.ResponseHeaders => PayloadText,
        _ => []
    };

    internal bool IsValid => !string.IsNullOrWhiteSpace(Value) && Comparisons(Field).Contains(Comparison) && (Field switch
    {
        JournalColorField.Status => StatusCode(Value) != 0 || StatusClass(Value) != 0,
        JournalColorField.Duration => DurationThreshold(Value) >= 0,
        _ => true
    });

    internal static long DurationThreshold(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long threshold) ? threshold : -1;

    internal JournalColorCondition NormalizeDurationComparison()
    {
        if (Field != JournalColorField.Duration || Comparison != JournalColorComparison.AtLeast) return this;
        long threshold = DurationThreshold(Value);
        return threshold > 0
            ? this with { Comparison = JournalColorComparison.GreaterThan, Value = (threshold - 1).ToString(CultureInfo.InvariantCulture) }
            : this;
    }

    internal static int StatusCode(string value) =>
        value.Length == 3 && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int status)
        && status is >= 100 and <= 599 ? status : 0;

    internal static int StatusClass(string value) =>
        value.Length == 3 && value[0] is >= '1' and <= '5' && value.AsSpan(1).Equals("xx", StringComparison.OrdinalIgnoreCase)
            ? value[0] - '0' : 0;
}

internal sealed record JournalColorRule(Guid Id, string Name, string Color, bool Enabled, JournalColorCondition[] Conditions)
{
    public JournalColorMode Mode { get; init; } = JournalColorMode.RowAndMarker;
    internal JournalColorMode EffectiveMode => Enum.IsDefined(Mode) ? Mode : JournalColorMode.RowAndMarker;

    internal bool IsValid => Id != Guid.Empty && !string.IsNullOrWhiteSpace(Name) && Conditions is { Length: > 0 }
        && Conditions.All(condition => condition is { IsValid: true });

    internal JournalColorRule NormalizeDurationComparisons()
    {
        if (Conditions is not { Length: > 0 } || Conditions.Any(condition => condition is null)) return this;
        return this with { Conditions = Conditions.Select(condition => condition.NormalizeDurationComparison()).ToArray() };
    }

    internal static JournalColorRule FromEntry(Exchange entry, string color)
    {
        var conditions = entry.Host.Length != 0 && entry.Path.Length != 0
            ? new JournalColorCondition[]
            {
                new(JournalColorField.Host, JournalColorComparison.Equals, entry.Host),
                new(JournalColorField.Path, JournalColorComparison.Equals, entry.Path)
            }
            : [new(JournalColorField.Url, JournalColorComparison.Equals, entry.Request.Url)];
        return new(Guid.NewGuid(), string.IsNullOrWhiteSpace(entry.Path) ? "Новое правило" : entry.Path, color, true, conditions);
    }
}

internal sealed record JournalColorSettings
{
    public bool Enabled { get; init; } = true;
    public JournalColorRule[] Rules { get; init; } = [];
}

internal sealed class JournalColorMatcher
{
    private readonly (JournalColorRule Rule, JournalColorCondition[] Conditions)[] activeRules;

    internal JournalColorMatcher(IEnumerable<JournalColorRule> rules)
    {
        activeRules = rules.Where(rule => rule is { Enabled: true, IsValid: true })
            .Select(rule => (rule, rule.Conditions.OrderBy(condition => condition.ReadsPayload).ToArray()))
            .ToArray();
    }

    internal bool HasRules => activeRules.Length != 0;

    internal JournalColorRule? Find(Exchange row, CancellationToken token)
    {
        Dictionary<JournalColorField, string?>? payload = null;
        foreach (var (rule, conditions) in activeRules)
        {
            bool matches = true;
            foreach (var condition in conditions)
            {
                token.ThrowIfCancellationRequested();
                if (!Matches(row, condition, ref payload))
                {
                    matches = false;
                    break;
                }
            }
            if (matches) return rule;
        }
        return null;
    }

    private static bool Matches(Exchange row, JournalColorCondition condition, ref Dictionary<JournalColorField, string?>? payload)
    {
        switch (condition.Field)
        {
            case JournalColorField.Duration:
                long duration = row.DurationMs;
                // HAR entries without a time are also stored as zero milliseconds.
                if (duration < 0 || (duration == 0 && row.ImportedFileName != null)) return false;
                long threshold = JournalColorCondition.DurationThreshold(condition.Value);
                return condition.Comparison switch
                {
                    JournalColorComparison.LessThan => duration < threshold,
                    JournalColorComparison.GreaterThan => duration > threshold,
                    _ => false
                };
            case JournalColorField.Status:
                int status = JournalColorCondition.StatusCode(condition.Value);
                return status != 0
                    ? row.Response.Status == status
                    : row.Response.Status is >= 100 and <= 599 && row.StatusClass == JournalColorCondition.StatusClass(condition.Value);
            case JournalColorField.Url when condition.Comparison == JournalColorComparison.Contains:
                return row.UrlContains(condition.Value);
        }

        string? text;
        if (condition.ReadsPayload)
        {
            payload ??= [];
            if (!payload.TryGetValue(condition.Field, out text))
                payload[condition.Field] = text = ReadPayload(row, condition.Field);
        }
        else
        {
            text = condition.Field switch
            {
                JournalColorField.Host => row.Host,
                JournalColorField.Path => row.Path,
                JournalColorField.Url => row.Request.Url,
                JournalColorField.Method => row.Request.Method,
                _ => null
            };
        }

        if (text == null) return false;
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return condition.Comparison switch
        {
            JournalColorComparison.Contains => text.Contains(condition.Value, comparison),
            JournalColorComparison.DoesNotContain => !text.Contains(condition.Value, comparison),
            JournalColorComparison.Equals => text.Equals(condition.Value, comparison),
            JournalColorComparison.DoesNotEqual => !text.Equals(condition.Value, comparison),
            _ => false
        };
    }

    private static string? ReadPayload(Exchange row, JournalColorField field)
    {
        try
        {
            return field switch
            {
                JournalColorField.RequestHeaders => Headers(row.Request),
                JournalColorField.ResponseHeaders => Headers(row.Response),
                JournalColorField.RequestBody => Body(row.Request, row.RequestTruncated),
                JournalColorField.ResponseBody => Body(row.Response, row.ResponseTruncated || row.Response.TransferError != null),
                _ => null
            };
        }
        catch (JournalEntryExpiredException) { return null; }
    }

    private static string? Headers(Packet packet)
    {
        var headers = packet.Headers;
        return headers.Count == 0 ? null : string.Join('\n', headers.Select(header => $"{header.Name}: {header.Value}"));
    }

    private static string? Body(Packet packet, bool truncated)
    {
        if (truncated || packet.StoredLength == 0) return null;
        var body = packet.Body;
        if (body.Length == 0 || !Utf8.IsValid(body)) return null;
        var text = Encoding.UTF8.GetString(body);
        return text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')) ? null : text;
    }
}
