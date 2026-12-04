 using System.Net;
using System.Text.Json;
using Jint;

namespace TraceDesk.Core;

internal static class ProxymanScript
{
    internal static readonly TimeSpan ExecutionLimit = TimeSpan.FromSeconds(1);

    internal static bool IsTestOrigin(Uri uri) =>
        (uri.Scheme is "http" or "https" && uri.IsLoopback) || TraceSession.IsSampleOrigin(uri);

    internal static string Wrap(string code) =>
        "(async () => { 'use strict';\n" + ScriptRunner.ConsoleSource + """
        const input = JSON.parse(inputJson);
        const makeMessage = (data) => {
            const { raw, kind, ...message } = data;
            const rawBody = kind === "binary" ? Uint8Array.from(raw) : raw;
            Object.defineProperty(message, "rawBody", { value: rawBody, enumerable: true });
            message.body = kind === "binary" ? rawBody.slice() : raw;
            if (kind === "json") {
                try { message.body = JSON.parse(raw); } catch { }
            }
            if (kind === "form") {
                message.body = Object.create(null);
                for (const [key, value] of data.form) {
                    if (!(key in message.body)) message.body[key] = value;
                    else message.body[key] = [].concat(message.body[key], value);
                }
                delete message.form;
            }
            return message;
        };
        const request = makeMessage(input.request);
        const response = input.response ? makeMessage(input.response) : null;
        const original = response ?? request;
        const kind = (input.response ?? input.request).kind;
        const bodyFingerprint = body => (body instanceof Uint8Array ? "bytes:" : "") + JSON.stringify(body);
        const originalBody = bodyFingerprint(original.body);
        const originalHeaders = JSON.stringify(original.headers);
        const originalQueries = JSON.stringify(request.queries);
        try {
            const hooks = (() => {
        """ + "\n" + code + "\n" + """
                return {
                    request: typeof onRequest === "function" ? onRequest : null,
                    response: typeof onResponse === "function" ? onResponse : null
                };
            })();
            const hook = response ? hooks.response : hooks.request;
            if (!hook) return JSON.stringify({ lines });
            const context = Object.freeze({
                ...input.context,
                isEnableOnRequest: hooks.request !== null,
                isEnableOnResponse: hooks.response !== null
            });
            const result = response
                ? await hook(context, input.url, request, response)
                : await hook(context, input.url, request);
            if (!result || typeof result !== "object" || Array.isArray(result))
                throw new Error("Верните объект " + (response ? "response" : "request") + " из обработчика.");
            if (result.bodyFilePath != null || result.upstream != null)
                throw new Error("Поля bodyFilePath и upstream недоступны в TraceDesk.");
            if (result.body === undefined || !result.headers || typeof result.headers !== "object" || Array.isArray(result.headers))
                throw new Error("Результат обработчика должен содержать body и объект headers.");
            const updated = response ? { statusCode: result.statusCode } : {
                method: result.method, scheme: result.scheme, host: result.host, port: result.port, path: result.path
            };
            if (!response && JSON.stringify(result.queries) !== originalQueries) {
                if (!result.queries || typeof result.queries !== "object" || Array.isArray(result.queries))
                    throw new Error("Поле queries должно быть объектом.");
                updated.queries = result.queries;
            }
            if (JSON.stringify(result.headers) !== originalHeaders) updated.headers = result.headers;
            if (bodyFingerprint(result.body) !== originalBody) {
                if (result.body instanceof Uint8Array) updated.bytes = Array.from(result.body);
                else if (kind === "form" && result.body && typeof result.body === "object" && !Array.isArray(result.body))
                    updated.form = result.body;
                else if (kind === "json") updated.text = JSON.stringify(result.body);
                else updated.text = typeof result.body === "string" ? result.body : JSON.stringify(result.body);
                if (updated.text === undefined && updated.form === undefined && updated.bytes === undefined)
                    throw new Error("Тело сообщения не удалось преобразовать.");
            }
            return JSON.stringify({ updated, lines });
        } catch (error) {
            return JSON.stringify({ error: String(error), lines });
        }
        })()
        """;

    internal static async Task<Packet?> RunAsync(Engine engine, ScriptRule rule, Packet request, Packet? response,
        Action<string>? log, CancellationTokenSource deadline)
    {
        var uri = new Uri(request.Url);
        //if (!IsTestOrigin(uri)) return null;
        var originalQuery = uri.Query.Length == 0 ? "" : uri.Query[1..];
        engine.SetValue("inputJson", JsonSerializer.Serialize(new
        {
            url = request.Url,
            context = new { scriptName = rule.Name, matchingRule = rule.Pattern, matchingMethod = rule.Method },
            request = new Dictionary<string, object?>
            {
                ["method"] = request.Method, ["scheme"] = uri.Scheme, ["host"] = uri.IdnHost,
                ["port"] = uri.Port, ["path"] = uri.AbsolutePath,
                ["queries"] = Dictionary(ReadPairs(originalQuery))
            }.Concat(Describe(request)).ToDictionary(),
            response = response is null ? null : new Dictionary<string, object?>
            {
                ["statusCode"] = response.Status, ["httpVersion"] = response.HttpVersion, ["statusPhrase"] = response.StatusText
            }.Concat(Describe(response)).ToDictionary()
        }));
        deadline.CancelAfter(ExecutionLimit);
        var result = await engine.EvaluateAsync(Wrap(rule.ProxymanCode), cancellationToken: deadline.Token).ConfigureAwait(false);
        deadline.CancelAfter(Timeout.InfiniteTimeSpan);
        using var envelope = JsonDocument.Parse(result.AsString());
        var root = envelope.RootElement;
        ScriptRunner.ReadLogs(root, log);
        if (root.TryGetProperty("error", out var error)) throw new ArgumentException(error.GetString());
        if (!root.TryGetProperty("updated", out var updated)) return null;

        var next = (response ?? request).Clone();
        if (response is null)
        {
            next.Method = updated.GetProperty("method").GetString() ?? "";
            if (updated.GetProperty("scheme").GetString() != uri.Scheme ||
                updated.GetProperty("host").GetString() != uri.IdnHost ||
                updated.GetProperty("port").GetInt32() != uri.Port)
                throw new ArgumentException("Можно изменять путь и параметры исходного адреса.");
            var path = updated.GetProperty("path").GetString();
            if (path is null || !path.StartsWith('/') || path.Contains('?') || path.Contains('#'))
                throw new ArgumentException("Укажите путь в path, а параметры запроса в queries.");
            bool queriesChanged = updated.TryGetProperty("queries", out var queries);
            var query = queriesChanged ? EncodePairs(queries) : originalQuery;
            if (path != uri.AbsolutePath || queriesChanged)
                next.Url = uri.GetLeftPart(UriPartial.Authority) + path + (query.Length > 0 ? "?" + query : "");
        }
        else
        {
            next.Status = updated.GetProperty("statusCode").GetInt32();
            if (next.Status != response.Status) next.StatusText = "";
        }
        if (updated.TryGetProperty("headers", out var headers))
            next.Headers = [.. ReadDictionary(headers).Select(pair => new Header(pair.Key, pair.Value))];
        if (updated.TryGetProperty("bytes", out var bytes))
            next.Body = [.. bytes.EnumerateArray().Select(value => value.GetByte())];
        else if (updated.TryGetProperty("form", out var form)) next.Text = EncodePairs(form);
        else if (updated.TryGetProperty("text", out var text)) next.Text = text.GetString() ?? "";
        return next;
    }

    private static Dictionary<string, object?> Describe(Packet packet)
    {
        var mediaType = packet.Headers.FirstOrDefault(header => header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            ?.Value.Split(';', 2)[0].Trim().ToLowerInvariant() ?? "";
        var kind = mediaType switch
        {
            "application/json" => "json",
            _ when mediaType.EndsWith("+json", StringComparison.Ordinal) => "json",
            "application/x-www-form-urlencoded" => "form",
            "" or "application/xml" or "application/javascript" => "text",
            _ when mediaType.StartsWith("text/", StringComparison.Ordinal) || mediaType.EndsWith("+xml", StringComparison.Ordinal) => "text",
            _ => "binary"
        };
        var description = new Dictionary<string, object?>
        {
            ["headers"] = Dictionary(packet.Headers.Select(h => new KeyValuePair<string, string>(h.Name, h.Value)), StringComparer.OrdinalIgnoreCase),
            ["raw"] = kind == "binary" ? packet.Body.Select(value => (int)value).ToArray() : packet.Text,
            ["kind"] = kind
        };
        if (kind == "form") description["form"] = ReadPairs(packet.Text).Select(pair => new[] { pair.Key, pair.Value });
        return description;
    }

    private static Dictionary<string, object> Dictionary(IEnumerable<KeyValuePair<string, string>> pairs,
        StringComparer? comparer = null) =>
        pairs.GroupBy(pair => pair.Key, comparer).ToDictionary(group => group.Key, group =>
        {
            var values = group.Select(pair => pair.Value).ToArray();
            return values.Length == 1 ? (object)values[0] : values;
        });

    private static IEnumerable<KeyValuePair<string, string>> ReadPairs(string text)
    {
        foreach (var member in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = member.Split('=', 2);
            yield return new(WebUtility.UrlDecode(parts[0]), parts.Length == 2 ? WebUtility.UrlDecode(parts[1]) : "");
        }
    }

    private static IEnumerable<KeyValuePair<string, string>> ReadDictionary(JsonElement objectValue)
    {
        foreach (var property in objectValue.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Array)
                foreach (var value in property.Value.EnumerateArray())
                    yield return new(property.Name, Scalar(value));
            else yield return new(property.Name, Scalar(property.Value));
        }
    }

    private static string Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Null => "",
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => throw new ArgumentException("Значение поля должно быть строкой, числом или логическим значением.")
    };

    private static string EncodePairs(JsonElement value) => string.Join("&", ReadDictionary(value)
        .Select(pair => WebUtility.UrlEncode(pair.Key) + "=" + WebUtility.UrlEncode(pair.Value)));
}
