using System.Globalization;
using System.Net.Http.Headers;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed record ServerTiming(string Name, string? Description, double? Milliseconds)
{
    internal static IEnumerable<ServerTiming> Parse(IEnumerable<Header> headers)
    {
        foreach (var header in headers)
        {
            if (!header.Name.Equals("Server-Timing", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var item in Metrics(header.Value))
            {
                if (!NameValueWithParametersHeaderValue.TryParse(item, out var metric) || metric.Value != null)
                    continue;
                string? description = null;
                double? duration = null;
                foreach (var parameter in metric.Parameters)
                {
                    if (parameter.Value is not { } value) continue;
                    if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                        value = value[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
                    if (parameter.Name.Equals("desc", StringComparison.OrdinalIgnoreCase))
                        description ??= value;
                    if (parameter.Name.Equals("dur", StringComparison.OrdinalIgnoreCase) &&
                        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)
                        && ms >= 0 && double.IsFinite(ms))
                        duration ??= ms;
                }
                yield return new(metric.Name, description, duration);
            }
        }
    }

    private static IEnumerable<string> Metrics(string value)
    {
        int start = 0;
        bool quoted = false;
        for (int i = 0; i < value.Length; i++)
        {
            if (quoted && value[i] == '\\') { i++; continue; }
            if (value[i] == '"') quoted = !quoted;
            if (value[i] != ',' || quoted) continue;
            yield return value[start..i].Trim();
            start = i + 1;
        }
        yield return value[start..].Trim();
    }
}
