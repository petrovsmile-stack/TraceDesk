using System.Text;
using System.Text.Json;

namespace TraceDesk.Core;

internal static class HarWebSocket
{
    private const int ImportPreviewLimit = 1024 * 1024;

    internal static object WriteMessage(SocketMessage message)
    {
        var (preview, detail) = SafePreview(message.Kind, message.Preview, message.Detail);
        bool binary = message.Kind != "text" || !System.Text.Unicode.Utf8.IsValid(preview);
        return new
        {
            type = message.Kind == "disconnect" ? "disconnect" : message.Direction == "К серверу" ? "send" : "receive",
            time = (message.Time - DateTimeOffset.UnixEpoch).Ticks / (decimal)TimeSpan.TicksPerSecond,
            opcode = Opcode(message.Kind),
            data = binary ? Convert.ToBase64String(preview) : Encoding.UTF8.GetString(preview),
            _encoding = binary && message.Kind != "binary" && preview.Length > 0 ? "base64" : null,
            _size = message.Size,
            _detail = detail.Length > 0 ? detail : null
        };
    }

    private static int? Opcode(string kind) => kind switch
    {
        "continuation" => 0, "text" => 1, "binary" => 2, "close" => 8, "ping" => 9, "pong" => 10,
        _ when kind.StartsWith("opcode ", StringComparison.Ordinal) && int.TryParse(kind.AsSpan(7), out int code) => code,
        _ => null
    };

    // Imported journals from older releases can contain a text preview before Token masking.
    private static (byte[] Preview, string Detail) SafePreview(string kind, byte[] bytes, string detail)
    {
        if (kind != "text" || bytes.Length == 0) return (bytes, detail);
        var safe = SocketJsonPreview.ForText(bytes, (ulong)bytes.Length, out string redaction);
        return (safe, redaction.Length > 0 ? redaction : detail);
    }

    internal static SocketHistory? Read(JsonElement entry, JsonElement trace, DateTimeOffset started)
    {
        if (!entry.TryGetProperty("_webSocketMessages", out var messages) || messages.ValueKind != JsonValueKind.Array)
            return null;

        long dropped = trace.ValueKind == JsonValueKind.Object && trace.TryGetProperty("SocketDropped", out var count) &&
            count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out long n) &&
            n >= 0 && n <= long.MaxValue - messages.GetArrayLength() ? n : 0;
        var history = new SocketHistory(dropped);
        foreach (var item in messages.EnumerateArray())
        {
            string type = Text(item, "type");
            string direction = type switch { "disconnect" => "—", "send" => "К серверу", _ => "От сервера" };
            int opcode = item.TryGetProperty("opcode", out var code) && code.ValueKind == JsonValueKind.Number &&
                code.TryGetInt32(out int op) ? op : 1;
            string kind = type == "disconnect" ? "disconnect" : SocketMessage.KindOf(opcode);
            var timestamp = started;
            if (item.TryGetProperty("time", out var seconds) && seconds.ValueKind == JsonValueKind.Number &&
                seconds.TryGetDecimal(out var unix) && unix is >= -62135596800m and < 253402300800m)
                timestamp = DateTimeOffset.UnixEpoch.AddTicks((long)(unix * TimeSpan.TicksPerSecond));

            string data = Text(item, "data");
            string detail = Text(item, "_detail");
            byte[] preview;
            try
            {
                preview = opcode == 2 || Text(item, "_encoding") == "base64" ?
                    Convert.FromBase64String(data) : Encoding.UTF8.GetBytes(data);
            }
            catch (FormatException) { preview = []; detail = "Некорректные двоичные данные HAR"; }
            ulong size = item.TryGetProperty("_size", out var original) && original.ValueKind == JsonValueKind.Number &&
                original.TryGetUInt64(out ulong declared) ? declared : (ulong)preview.Length;
            if (preview.Length > ImportPreviewLimit)
            {
                int originalLength = preview.Length;
                Array.Resize(ref preview, ImportPreviewLimit);
                if (kind == "text") preview = SocketJsonPreview.ForText(preview, (ulong)originalLength, out _);
                detail = preview.Length == 0 ? "Сообщение превышает лимит просмотра JSON в HAR" : "Первый 1 МиБ";
            }
            (preview, detail) = SafePreview(kind, preview, detail);
            history.Append(new(timestamp, direction, kind, size, preview, detail));
        }
        return history;
    }

    private static string Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
}
