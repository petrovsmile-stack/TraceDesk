using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TraceDesk.Core;

internal enum ComparisonMode { FullText, Context, Differences }

internal sealed record ComparisonViewOptions(int Side = 1, int Section = 2,
    ComparisonMode Mode = ComparisonMode.Context, bool FormatJson = true, bool? IgnoreJsonOrder = null,
    bool Inline = false, bool IgnoreWhitespace = false, bool SoftHighlight = false, bool InspectJsonFields = false);

internal sealed record ComparisonArrays(string Left, string Right, IReadOnlyList<JsonArrayLocation> Locations);

internal sealed record ExchangeDiff(IReadOnlyList<ComparedLine> Rows, IReadOnlyList<ComparisonFold> Folds,
    ComparisonArrays? Arrays, bool Reordered, bool IgnoreOrderApplied, bool Truncated, string? KeyWarning)
{
    internal static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static ExchangeDiff Build(Exchange left, Exchange right, ComparisonViewOptions options,
        IReadOnlyDictionary<string, string>? keys, CancellationToken token)
    {
        bool response = options.Side == 1;
        bool body = options.Section == 2;
        bool truncated = body && (response ? left.ResponseTruncated || right.ResponseTruncated : left.RequestTruncated || right.RequestTruncated);
        string originalA = Content(left), originalB = Content(right);
        string a = originalA, b = originalB;
        ComparisonArrays? arrays = null;
        if (body)
        {
            try
            {
                var locations = JsonComparison.FindArrays(a, b, token);
                if (locations.Count != 0) arrays = new(a, b, locations);
            }
            catch (InvalidOperationException) { }
        }

        bool normalized = false;
        if (body && options.IgnoreJsonOrder == true && !truncated)
        {
            try
            {
                if (options.FormatJson || keys is { Count: > 0 })
                {
                    var (rows, warning) = JsonComparison.Align(a, b, keys, token, options.IgnoreWhitespace);
                    return Complete(rows, true, warning);
                }
                (a, b) = (JsonComparison.Normalize(a, token), JsonComparison.Normalize(b, token));
                if (options.IgnoreWhitespace)
                {
                    bool changed = JsonComparison.Normalize(a, token, true) != JsonComparison.Normalize(b, token, true);
                    return Complete([new(1, a, 1, b, changed)], true);
                }
                normalized = true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        }
        if (body && options.FormatJson) (a, b) = (Format(a), Format(b));
        return Complete(LineComparison.Align(a, b, token, options.IgnoreWhitespace), normalized);

        ExchangeDiff Complete(IReadOnlyList<ComparedLine> rows, bool ignoreOrder, string? warning = null) =>
            new(rows, LineComparison.ContextFolds(rows), arrays, ignoreOrder && rows.All(row => !row.Changed) &&
                !JsonComparison.MatchesInOrder(originalA, originalB, token, options.IgnoreWhitespace), ignoreOrder, truncated, warning);

        string Content(Exchange entry)
        {
            if (entry.IsTlsFailure)
                return options.Section == 0 ? (response ? entry.TlsError! : entry.Note + " · " + entry.Host) : "";
            var packet = response ? entry.Response : entry.Request;
            if (options.Section == 0) return response ? $"{packet.HttpVersion} {packet.Status} {packet.StatusText}".TrimEnd()
                : $"{packet.Method} {packet.Url} {packet.HttpVersion}";
            if (!body) return string.Join(Environment.NewLine, packet.Headers.Select(h => $"{h.Name}: {h.Value}"));
            byte[] bytes = packet.Body;
            try
            {
                string text = StrictUtf8.GetString(bytes);
                if (!text.Contains('\0')) return text;
            }
            catch (DecoderFallbackException) { }
            return Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks);
        }
    }

    private static string Format(string text)
    {
        if (text.AsSpan().TrimStart() is not ['{' or '[', ..]) return text;
        try { return FormatJson(text); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return text; }
    }

    internal static string FormatJson(string text)
    {
        using var document = JsonDocument.Parse(text);
        return JsonSerializer.Serialize(document.RootElement, Pretty);
    }
}
