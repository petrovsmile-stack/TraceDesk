using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace TraceDesk.Core;

internal sealed partial class McpService(TraceSession session, CancellationToken stop)
{
    private const int BodyLimit = 1024 * 1024;
    private const string Mask = "[скрыто]";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal volatile bool AllowSensitive;
    internal volatile bool AllowLoopbackActions;

    internal McpReply Execute(McpRequest request, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var args = new Arguments(request.Arguments);
            var schema = McpTool.All.FirstOrDefault(tool => tool.Name == request.Name)?.InputSchema ??
                throw new ArgumentException("Неизвестный инструмент MCP.");
            foreach (var field in request.Arguments.EnumerateObject())
                if (!schema.Properties.ContainsKey(field.Name)) throw new ArgumentException($"Неизвестное поле {field.Name}.");
            foreach (string field in schema.Required)
                if (!args.Has(field)) throw new ArgumentException($"Укажите поле {field}.");
            return McpReply.Success(request.Name switch
            {
                "journal_summary" => JournalSummary(),
                "journal_find" => Find(args, token),
                "journal_get" => ExchangeData(Entry(args), Sensitive(args)),
                "journal_body" => BodyData(Entry(args), args, raw: false),
                "journal_raw" => BodyData(Entry(args), args, raw: true),
                "journal_websocket" => SocketData(Entry(args), args),
                "draft_list" => new { drafts = drafts.Values.Select(draft => DraftData(draft, false)).ToArray() },
                "draft_create" => CreateDraft(args),
                "draft_get" => DraftData(GetDraft(args), Sensitive(args)),
                "draft_body" => Page(GetDraft(args).Request.Body, args),
                "draft_update" => UpdateDraft(args),
                "draft_delete" => DeleteDraft(args),
                "draft_send" => StartSend(args),
                "draft_send_status" => SendStatus(args),
                "rules_list" or "rule_get" or "rule_map_body" or "rule_create" or "rule_update" or "rule_enable" or "rule_delete" => RuleOperation(request.Name, args),
                "script_validate" => CheckScript(args),
                "pause_list" => new { pauses = session.Rules.Pending.Select(PauseSummary).ToArray() },
                "pause_get" => GetPause(args),
                "pause_continue" or "pause_cancel" => FinishPause(args, request.Name == "pause_continue"),
                _ => throw new ArgumentException("Неизвестный инструмент MCP.")
            });
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or FormatException or InvalidOperationException
                                  or JsonException or UnauthorizedAccessException or KeyNotFoundException)
        { return McpReply.Error(ex.Message); }
    }

    private object JournalSummary()
    {
        var (count, rows) = session.Recent(100);
        return JsonSerializer.SerializeToElement(new { total = count, entries = rows.Select(x => new
        {
            x.Id, x.Host, method = x.Request.Method, status = x.Response.Status, x.DurationMs, x.Encrypted
        }).ToArray() });
    }

    private object Find(Arguments args, CancellationToken token)
    {
        string? text = args.Text("url"), host = args.Text("host"), method = args.Text("method");
        long status = args.Int("status", 0, 0, 599), before = args.Int("beforeId", long.MaxValue, 1, long.MaxValue);
        var since = args.Timestamp("since");
        var until = args.Timestamp("until");
        if (since > until) throw new ArgumentException("Дата since должна предшествовать until.");
        int limit = (int)args.Int("limit", 25, 1, 200);
        var found = new List<Exchange>();
        foreach (var row in Pages())
        {
            token.ThrowIfCancellationRequested();
            if (row.Id >= before || row.Started < since || row.Started > until ||
                status != 0 && row.Response.Status != status ||
                host != null && !string.Equals(row.Host, host, StringComparison.OrdinalIgnoreCase) ||
                method != null && !string.Equals(row.Request.Method, method, StringComparison.OrdinalIgnoreCase) ||
                text != null && !row.UrlContains(text)) continue;
            found.Add(row);
            if (found.Count > limit) break;
        }
        IEnumerable<Exchange> Pages()
        {
            long cursor = before;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var batch = session.IdPage(cursor, 256);
                if (batch.Length == 0) yield break;
                foreach (var row in batch) yield return row;
                cursor = batch[^1].Id;
            }
        }
        return new { entries = found.Take(limit).Select(row => EntrySummary(row, false)).ToArray(),
            nextBeforeId = found.Count > limit ? (long?)found[limit - 1].Id : null };
    }

    private Exchange Entry(Arguments args)
    {
        long id = args.Int("id", 0, 1, long.MaxValue);
        return session.FindEntry(id)
            ?? throw new KeyNotFoundException("Запись не найдена в журнале.");
    }

    private bool Sensitive(Arguments args)
    {
        bool requested = args.Flag("includeSensitive");
        if (requested && !AllowSensitive) throw new InvalidOperationException("Разрешите передачу чувствительных заголовков в «Настройки → Доступ MCP».");
        return requested;
    }

    private static bool SensitiveName(string name) => name.StartsWith("Authorization", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) || name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("X-Api-Key", StringComparison.OrdinalIgnoreCase) || name.Equals("X-Auth-Token", StringComparison.OrdinalIgnoreCase);

    private static Header[] Headers(Packet packet, bool sensitive) => packet.Headers
        .Select(header => !sensitive && SensitiveName(header.Name) ? header with { Value = Mask } : header).ToArray();

    private static string Url(string url, bool sensitive)
    {
        if (sensitive || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
        string[] fields = uri.Query.TrimStart('?').Split('&');
        bool masked = false;
        for (int i = 0; i < fields.Length; i++)
        {
            var pair = fields[i].Split('=', 2);
            if (pair.Length != 2) continue;
            var name = WebUtility.UrlDecode(pair[0]);
            if (!SensitiveName(name) && !name.Contains("token", StringComparison.OrdinalIgnoreCase) &&
                name.ToLowerInvariant() is not ("api_key" or "apikey" or "password" or "secret" or "code")) continue;
            masked = true;
            fields[i] = pair[0] + "=" + Mask;
        }
        if (!masked && uri.UserInfo.Length == 0) return url;
        return uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped) +
            (uri.Query.Length > 0 ? "?" + string.Join('&', fields) : "") + uri.Fragment;
    }

    private static object EntrySummary(Exchange row, bool sensitive) => new
    {
        row.Id, url = Url(row.Request.Url, sensitive), row.Host, row.Path, row.Started, row.DurationMs, row.Encrypted,
        method = row.IsTlsFailure ? null : row.Request.Method, status = row.IsTlsFailure ? (int?)null : row.Response.Status,
        row.IsTlsFailure, row.IsTunnel, webSocket = row.Socket != null,
        row.Alias, row.Comment, row.Note, row.ClientApplication, row.ParentId, row.RequestBytes, row.ResponseBytes
    };

    private static object PacketData(Packet packet, bool sensitive) => new
    {
        url = Url(packet.Url, sensitive), packet.Method, packet.Status, packet.StatusText, packet.HttpVersion,
        headers = Headers(packet, sensitive), storedBodyBytes = packet.StoredLength
    };

    private static object ExchangeData(Exchange row, bool sensitive)
    {
        if (row.IsTlsFailure) return new { exchange = EntrySummary(row, sensitive), tlsStage = row.TlsStage.ToString(), tlsError = row.TlsError };
        var result = new { exchange = EntrySummary(row, sensitive), request = PacketData(row.Request, sensitive),
            response = PacketData(row.Response, sensitive), row.RequestTruncated, row.ResponseTruncated };
        return result;
    }

    private static object Page(byte[] body, Arguments args)
    {
        int offset = (int)args.Int("offset", 0, 0, body.Length), limit = (int)args.Int("limitBytes", 64 * 1024, 1, 256 * 1024);
        var part = body.AsSpan(offset, Math.Min(limit, body.Length - offset));
        string format = args.Text("format") ?? "auto";
        if (format is not ("auto" or "base64")) throw new ArgumentException("Укажите формат auto или base64.");
        string? content = null;
        if (format == "auto")
        {
            try { content = StrictUtf8.GetString(part); }
            catch (DecoderFallbackException) { }
            if (content?.Contains('\0') == true) content = null;
        }
        return new { offset, totalBytes = body.Length, bytesRead = part.Length,
            nextOffset = offset + part.Length < body.Length ? (int?)(offset + part.Length) : null,
            encoding = content == null ? "base64" : "utf-8", content = content ?? Convert.ToBase64String(part) };
    }

    private object BodyData(Exchange row, Arguments args, bool raw)
    {
        bool response = (args.Text("side") ?? "response") switch
        {
            "response" => true, "request" => false, _ => throw new ArgumentException("Укажите сторону request или response.")
        };
        if (row.IsTlsFailure) throw new InvalidOperationException("HTTP-обмен отсутствует из-за ошибки TLS.");
        if (row.IsTunnel) throw new InvalidOperationException("Для этого TLS-туннеля сохранены только метаданные.");
        var packet = response ? row.Response : row.Request;
        var incoming = raw && !response ? row.IncomingRequest : null;
        byte[] body = incoming?.Body ?? packet.Body;
        long length = incoming?.Length ?? (response ? row.ResponseBytes : row.RequestBytes);
        string? head = null;
        bool capturedHead = false;
        if (raw)
        {
            bool sensitive = Sensitive(args);
            if (sensitive && incoming != null)
            {
                head = incoming.Head;
                capturedHead = true;
            }
            else
            {
                string url = Url(packet.Url, sensitive);
                string target = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.PathAndQuery : url;
                string start = response ? $"{packet.HttpVersion} {packet.Status} {packet.StatusText}".TrimEnd() :
                    $"{packet.Method} {target} {packet.HttpVersion}";
                head = start + "\r\n" + string.Concat(Headers(packet, sensitive).Select(header => $"{header.Name}: {header.Value}\r\n")) + "\r\n";
            }
        }
        var result = new { row.Id, side = response ? "response" : "request", capturedHead, head,
            originalBytes = length, truncated = body.LongLength < length, body = Page(body, args) };
        return result;
    }

    private static object SocketData(Exchange row, Arguments args)
    {
        var data = row.Socket?.ReadSince(-1) ?? throw new InvalidOperationException("Запись не содержит WebSocket-сообщений.");
        int offset = (int)args.Int("offset", 0, 0, data.Messages.Length), limit = (int)args.Int("limit", 20, 1, 100);
        var result = new List<object>();
        int bytes = 0;
        foreach (var message in data.Messages.Skip(offset).Take(limit))
        {
            if (bytes > 0 && bytes + message.Preview.Length > 256 * 1024) break;
            bytes += message.Preview.Length;
            result.Add(new { message.Time, message.Direction, message.Kind, message.Size, message.Detail,
                retainedBytes = message.Preview.Length, encoding = message.Kind == "text" ? "utf-8" : "base64",
                content = message.Kind == "text" ? message.Content : Convert.ToBase64String(message.Preview) });
        }
        return new { data.Total, retainedMessages = data.Messages.Length, messages = result,
            nextOffset = offset + result.Count < data.Messages.Length ? (int?)(offset + result.Count) : null };
    }

    private sealed class Arguments
    {
        private readonly JsonElement value;
        internal Arguments(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Аргументы MCP должны быть объектом JSON.");
            this.value = value;
        }

        internal bool Has(string name) => value.TryGetProperty(name, out _);
        internal string? Text(string name) => !value.TryGetProperty(name, out var field) ? null :
            field.ValueKind == JsonValueKind.String ? field.GetString() : throw new ArgumentException($"Поле {name} должно быть строкой.");
        internal string Required(string name) => Text(name) is { Length: > 0 } text ? text :
            throw new ArgumentException($"Укажите поле {name}.");
        internal long Int(string name, long fallback, long min, long max)
        {
            if (!value.TryGetProperty(name, out var field))
            {
                if (fallback >= min && fallback <= max) return fallback;
                throw new ArgumentException($"Укажите поле {name}.");
            }
            if (field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out long n) && n >= min && n <= max) return n;
            throw new ArgumentException($"Поле {name} должно быть целым числом от {min} до {max}.");
        }
        internal bool Flag(string name, bool required = false)
        {
            if (!value.TryGetProperty(name, out var field) && !required) return false;
            return field.ValueKind is JsonValueKind.True or JsonValueKind.False ? field.GetBoolean() :
                throw new ArgumentException($"Поле {name} должно быть логическим значением.");
        }
        internal DateTimeOffset? Timestamp(string name)
        {
            var text = Text(name);
            return text == null ? null : DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var time) ? time :
                throw new ArgumentException($"Укажите {name} в формате ISO 8601.");
        }
        internal List<Header> HeaderList()
        {
            if (!value.TryGetProperty("headers", out var field) || field.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("Укажите массив headers.");
            var headers = field.Deserialize<List<Header>>(McpReply.Json) ?? [];
            if (headers.Count > 200 || headers.Any(header => header == null || string.IsNullOrEmpty(header.Name) ||
                !Regex.IsMatch(header.Name, @"\A[!#$%&'*+.^_`|~0-9A-Za-z-]+\z") ||
                header.Value == null || header.Value.Any(c => (c < 32 && c != '\t') || c == 127)) ||
                headers.Sum(header => (long)header.Name.Length + header.Value.Length) > 65536)
                throw new ArgumentException("Некорректные или слишком большие заголовки.");
            return headers;
        }
        internal bool HasBody => Has("body") || Has("bodyBase64");
        internal byte[] Body()
        {
            if (Has("body") && Has("bodyBase64")) throw new ArgumentException("Укажите body или bodyBase64.");
            var bytes = Has("bodyBase64") ? Convert.FromBase64String(Text("bodyBase64")!) : Encoding.UTF8.GetBytes(Text("body") ?? "");
            if (bytes.Length > BodyLimit) throw new ArgumentException("Тело превышает лимит 1 МиБ.");
            return bytes;
        }
    }
}
