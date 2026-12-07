using System.Text;
using System.Text.Json;
namespace TraceDesk.Core;

public static class JournalImport
{
    public sealed record Entry(Packet Request, Packet Response, DateTimeOffset Started, long Milliseconds, SocketHistory? Socket = null,
        long? RequestBytes = null, long? ResponseBytes = null)
    {
        internal JournalResourceType? ResourceType { get; init; }
    }
    public static List<Entry> ReadHar(Stream input)
    {
        using var doc=JsonDocument.Parse(input);
        var result=new List<Entry>();
        static string Text(JsonElement obj,string key,string fallback="") => obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.String ? v.GetString()! : fallback;
        static List<Header> Headers(JsonElement obj) => obj.TryGetProperty("headers",out var h)
            ? h.EnumerateArray().Select(x=>new Header(Text(x,"name"),Text(x,"value"))).ToList() : [];
        static long? Size(JsonElement element, string key) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long size) && size >= 0 ? size : null;
        foreach(var entry in doc.RootElement.GetProperty("log").GetProperty("entries").EnumerateArray())
        {
            var req=entry.GetProperty("request"); var res=entry.GetProperty("response");
            var request=new Packet {Method=Text(req,"method"),Url=Text(req,"url"),HttpVersion=Text(req,"httpVersion","HTTP/1.1"),Headers=Headers(req)};
            if(!Uri.TryCreate(request.Url,UriKind.Absolute,out var address))throw new FormatException("Некорректный URL в HAR.");
            if (req.TryGetProperty("postData", out var post))
                request.Body = Text(post, "_encoding", Text(post, "encoding")) == "base64"
                    ? Convert.FromBase64String(Text(post, "text")) : Encoding.UTF8.GetBytes(Text(post, "text"));
            var response=new Packet {Status=res.GetProperty("status").GetInt32(),StatusText=Text(res,"statusText"),HttpVersion=Text(res,"httpVersion","HTTP/1.1"),Headers=Headers(res)};
            if(res.TryGetProperty("content",out var content))
                response.Body=Text(content,"encoding")=="base64" ? Convert.FromBase64String(Text(content,"text")) : Encoding.UTF8.GetBytes(Text(content,"text"));
            var resourceType = JournalResource.FromHar(Text(entry, "_resourceType"));
            if (entry.TryGetProperty("_traceDesk", out var trace) && trace.ValueKind == JsonValueKind.Object)
            {
                if (trace.TryGetProperty("ResponseHeadersSent", out var sent) && sent.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    response.ResponseHeadersSent = sent.GetBoolean();
                if (trace.TryGetProperty("TransferError", out var error) && error.ValueKind == JsonValueKind.String)
                    response.TransferError = error.GetString();
                if (resourceType == null && trace.TryGetProperty("ResourceType", out var type) &&
                    type.ValueKind == JsonValueKind.Number && type.TryGetInt32(out int code) &&
                    Enum.IsDefined((JournalResourceType)code))
                    resourceType = (JournalResourceType)code;
            }
            var started = DateTimeOffset.TryParse(Text(entry,"startedDateTime"),out var time) ? time : DateTimeOffset.Now;
            SocketHistory? socket = null;
            if (entry.TryGetProperty("_webSocketMessages", out var messages) && messages.ValueKind == JsonValueKind.Array)
            {
                socket = new();
                foreach (var message in messages.EnumerateArray())
                {
                    var sent = Text(message, "type") == "send";
                    int opcode = message.TryGetProperty("opcode", out var code) && code.TryGetInt32(out var op) ? op : 1;
                    string kind = SocketMessage.KindOf(opcode);
                    string data = Text(message, "data");
                    var timestamp = started;
                    if (message.TryGetProperty("time", out var seconds) && seconds.TryGetDouble(out var unix) && unix is >= 0 and < 253402300799)
                        timestamp = DateTimeOffset.FromUnixTimeMilliseconds((long)(unix * 1000));
                    byte[] payload;
                    string note = "";
                    try { payload = opcode == 2 ? Convert.FromBase64String(data) : Encoding.UTF8.GetBytes(data); }
                    catch (FormatException) { payload = []; note = "Некорректные двоичные данные HAR"; }
                    ulong size = (ulong)payload.Length;
                    if (payload.Length > 1024 * 1024) { Array.Resize(ref payload, 1024 * 1024); note = "Первый 1 МиБ"; }
                    socket.Append(new(timestamp, sent ? "К серверу" : "От сервера", kind, size, payload, note));
                }
            }
            result.Add(new(request,response,started,
                entry.TryGetProperty("time",out var ms)&&ms.TryGetDouble(out var duration)?(long)duration:0, socket,
                Math.Max(request.Body.LongLength, Size(req, "bodySize") ?? 0),
                Math.Max(response.Body.LongLength, Size(content, "size") ?? Size(res, "bodySize") ?? 0))
            {
                ResourceType = resourceType ??
                    JournalResource.Detect(request, response, address.AbsolutePath, Text(content, "mimeType"))
            });
        }
        return result;
    }
}
