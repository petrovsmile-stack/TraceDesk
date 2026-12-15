using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TraceDesk.Core;

public static class CaptureTools
{
    private const string Mask = "[REDACTED]";
    private static bool Eq(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    public static bool IsCredential(string name) => Eq(name, "Authorization") || Eq(name, "Cookie");

    internal static bool IsLoopbackHost(string host) =>
        Eq(host, "localhost") || IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip);

    public static bool SameOrigin(string left, string right) =>
        Uri.TryCreate(left, UriKind.Absolute, out var a) && Uri.TryCreate(right, UriKind.Absolute, out var b)
        && a.Scheme == b.Scheme && Eq(a.IdnHost,b.IdnHost) && a.Port == b.Port;

    public static Packet Replay(Exchange row, bool keepAuth)
    {
        if (row.IsTlsFailure) throw new InvalidOperationException("Согласование TLS завершилось до получения HTTP-запроса.");
        if (row.IsTunnel) throw new InvalidOperationException("В журнале сохранены только метаданные туннеля.");
        if (row.RequestTruncated) throw new InvalidOperationException("Восстановите полное тело в редакторе.");
        var request = row.Request.Clone();
        if (!keepAuth) request.Headers.RemoveAll(h => IsCredential(h.Name));
        return request;
    }

    private static string ConfigValue(string raw)
    {
        if (raw.Any(char.IsControl)) throw new InvalidDataException("Управляющий символ в параметре cURL.");
        return "\"" + raw.Replace("\\","\\\\").Replace("\"","\\\"") + "\"";
    }

    public static string Curl(Exchange row, bool keepAuth)
    {
        var request = Replay(row, keepAuth);
        // Feeding curl a UTF-8 config avoids differences in native argument quoting across PowerShell versions.
        var config = new List<string> { "globoff", "request = " + ConfigValue(request.Method),
            "url = " + ConfigValue(request.Url) };
        foreach (var h in request.Headers)
            config.Add("header = " + ConfigValue(h.Name + (h.Value.Length == 0 ? ";" : ": " + h.Value)));
        if (request.Body.Length != 0 && !request.Headers.Any(h => Eq(h.Name, "Content-Type")))
            config.Add("header = " + ConfigValue("Content-Type:"));
        string script = "$tdConfig = [IO.Path]::GetTempFileName()\r\n$tdBody = [IO.Path]::GetTempFileName()\r\ntry {\r\n";
        string psQuoted = "'" + string.Join("\n",config).Replace("'","''") + "'";
        script += "  [IO.File]::WriteAllText($tdConfig, " + psQuoted + ", [Text.UTF8Encoding]::new($false))\r\n";
        if (request.Body.Length != 0)
        {
            script += "  [IO.File]::WriteAllBytes($tdBody, [Convert]::FromBase64String('" + Convert.ToBase64String(request.Body) + "'))\r\n";
            script += "  curl.exe --config $tdConfig --data-binary ('@' + $tdBody)\r\n";
        }
        else script += "  curl.exe --config $tdConfig\r\n";
        return script + "} finally {\r\n  [IO.File]::Delete($tdConfig)\r\n  [IO.File]::Delete($tdBody)\r\n}";
    }

    public static string CurlBash(Exchange row, bool keepAuth)
    {
        var request = Replay(row, keepAuth);
        static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
        if (!TransportWire.IsToken(request.Method) ||
            !Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            request.Url.Any(char.IsControl))
            throw new InvalidDataException("Для команды cURL нужны HTTP-метод и URL HTTP или HTTPS.");

        var command = new StringBuilder("curl --globoff --request ").Append(Quote(request.Method))
            .Append(" --url ").Append(Quote(request.Url));
        foreach (var header in request.Headers)
        {
            TransportWire.ValidateHeader(header);
            command.Append(" --header ").Append(Quote(header.Name + (header.Value.Length == 0 ? ";" : ": " + header.Value)));
        }
        if (request.Body.Length == 0) return command.ToString();
        if (!request.Headers.Any(h => Eq(h.Name, "Content-Type"))) command.Append(" --header 'Content-Type:'");

        if (request.Body.Length <= 16 * 1024)
        {
            var body = request.Text;
            if (!body.Any(c => char.IsControl(c) && c is not ('\n' or '\t')) &&
                Encoding.UTF8.GetBytes(body).AsSpan().SequenceEqual(request.Body))
                return "printf '%s' " + Quote(body) + " | " + command + " --data-binary @-";
        }
        // Bash's printf is a builtin, so even a large body stays out of the external command's argv.
        return "printf '%s' '" + Convert.ToBase64String(request.Body) + "' | base64 -d | " + command + " --data-binary @-";
    }

    private static string ContentType(Packet p) =>
        p.Headers.FirstOrDefault(h => Eq(h.Name,"Content-Type"))?.Value ?? "application/octet-stream";

    private static object[] Headers(Packet p) => p.Headers.Select(h => new
        { name = h.Name, value = IsCredential(h.Name) || Eq(h.Name,"Set-Cookie") ? Mask : h.Value }).ToArray();

    private static object[] Cookies(Packet p, bool response) => p.Headers
        .Where(h => Eq(h.Name, response ? "Set-Cookie" : "Cookie"))
        .SelectMany(h => response ? h.Value.Split(';').Take(1) : h.Value.Split(';').AsEnumerable())
        .Where(pair => pair.IndexOf('=') > 0)
        .Select(pair => new { name = pair[..pair.IndexOf('=')].Trim(), value = Mask }).ToArray();

    private static object Entry(Exchange row)
    {
        var lease = row.RetainDetails();
        var req = row.Request;
        var res = row.Response;
        var uri = new Uri(req.Url);
        var query = uri.Query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=',2)).Select(p => new { name = System.Net.WebUtility.UrlDecode(p[0]),
                value = p.Length == 1 ? "" : System.Net.WebUtility.UrlDecode(p[1]) });
        var requestBody = req.Body;
        bool requestText = System.Text.Unicode.Utf8.IsValid(requestBody) &&
            !requestBody.Contains((byte)0) && !req.Headers.Any(h => Eq(h.Name, "Content-Type") &&
                h.Value.StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase));
        var mime = ContentType(res);
        var text = mime.StartsWith("text/",StringComparison.OrdinalIgnoreCase) || mime.Contains("json",StringComparison.OrdinalIgnoreCase)
            || mime.Contains("xml",StringComparison.OrdinalIgnoreCase) || mime.Contains("javascript",StringComparison.OrdinalIgnoreCase);
        text &= System.Text.Unicode.Utf8.IsValid(res.Body);
        var socket = row.Socket?.ReadDelta(-1);
        var result = new {
            startedDateTime = row.Started, time = row.DurationMs,
            comment = row.Comment.Length > 0 ? row.Comment : null,
            request = new { method = req.Method, url = req.Url, httpVersion = req.HttpVersion, headers = Headers(req),
                cookies = Cookies(req,false), queryString = query, headersSize = -1, bodySize = row.RequestBytes,
                postData = requestBody.Length == 0 ? null : new { mimeType = ContentType(req),
                    text = requestText ? req.Text : Convert.ToBase64String(requestBody), _encoding = requestText ? null : "base64" } },
            response = new { status = res.Status, statusText = res.StatusText, httpVersion = res.HttpVersion, headers = Headers(res),
                cookies = Cookies(res,true), content = new { size = row.ResponseBytes, mimeType = mime,
                    text = text ? res.Text : Convert.ToBase64String(res.Body), encoding = text ? null : "base64" },
                redirectURL = res.Headers.FirstOrDefault(h => Eq(h.Name,"Location"))?.Value ?? "", headersSize = -1, bodySize = row.ResponseBytes },
            cache = new {}, timings = new { send = 0, wait = row.DurationMs, receive = 0 },
            _webSocketMessages = socket?.Messages.Select(HarWebSocket.WriteMessage),
            _traceDesk = new { row.Id, row.ParentId, row.IsTunnel, row.RequestTruncated, row.ResponseTruncated,
                res.ResponseHeadersSent, res.TransferError, row.Note, row.Comment, row.ResourceType,
                SocketDropped = socket?.Dropped > 0 ? socket.Value.Dropped : (long?)null }
        };
        GC.KeepAlive(lease);
        return result;
    }
    private static readonly JsonSerializerOptions HarOptions = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static object Archive(IEnumerable<Exchange> rows, Action? onSkipped = null)
    {
        IEnumerable<object> Entries()
        {
            foreach (var row in rows)
            {
                if (row.IsTlsFailure) onSkipped?.Invoke();
                else yield return Entry(row);
            }
        }
        return new { log = new { version = "1.2", creator = new { name = "TraceDesk", version = "1.0" }, entries = Entries() } };
    }

    public static string Har(IEnumerable<Exchange> rows) => JsonSerializer.Serialize(Archive(rows), HarOptions);
    public static void WriteHar(Stream output, IEnumerable<Exchange> rows) => WriteHar(output, rows, null);
    internal static void WriteHar(Stream output, IEnumerable<Exchange> rows, Action? onSkipped) =>
        JsonSerializer.Serialize(output, Archive(rows, onSkipped), HarOptions);
}
