using System.Net.Http.Headers;
using System.Text;

namespace TraceDesk.Core;

internal static class HttpInspectorData
{
    internal static string ContentType(Packet packet) =>
        packet.Headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value ?? "";

    internal static bool IsImageResponse(Exchange row)
    {
        if (row.StoredImageResponse is bool image) return image;
        var packet = row.Response;
        if (ContentType(packet).StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return true;
        if (packet.Status == 304 && Path.GetExtension(row.Path).ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".tiff" or ".svg" or ".avif") return true;
        ReadOnlySpan<byte> body = packet.Body;
        return body.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            body.StartsWith(new byte[] { 0xff, 0xd8, 0xff }) || body.StartsWith("GIF87a"u8) || body.StartsWith("GIF89a"u8) ||
            (body.Length >= 12 && body.StartsWith("RIFF"u8) && body.Slice(8, 4).SequenceEqual("WEBP"u8));
    }

    internal static (string Message, string Note) RawMessage(Exchange row, bool response)
    {
        if (row.IsTlsFailure) return ("", "Согласование TLS завершилось до получения HTTP-запроса.");
        if (row.IsTunnel) return ("", "Для этого TLS-туннеля сохранены только метаданные.");
        var packet = response ? row.Response : row.Request;
        var incoming = response && row.ClientKeepAlive.HasValue ? null : row.IncomingRequest;
        bool? keepAlive = row.ClientKeepAlive ?? incoming?.KeepAlive;
        byte[] body = incoming != null && !response ? incoming.Body : packet.Body;
        long length = response ? row.ResponseBytes : row.RequestBytes;
        string type = ContentType(packet);
        string head;
        if (!response && incoming != null)
        {
            head = incoming.Head;
            length = incoming.Length;
            type = incoming.ContentType;
        }
        else if (response && keepAlive.HasValue)
        {
            long? headerLength = packet.StreamedWithoutLength ? null : length;
            if (headerLength.HasValue && packet.TransferError != null &&
                long.TryParse(TransportWire.Values(packet.Headers, "Content-Length").FirstOrDefault(), out long declared))
                headerLength = declared;
            head = ProxyTransport.ClientResponseHead(packet, row.Request.Method, headerLength, keepAlive.Value);
            if (!ProxyTransport.ResponseHasBody(row.Request.Method, packet.Status)) { body = []; length = 0; }
        }
        else
        {
            string target = Uri.TryCreate(packet.Url, UriKind.Absolute, out var uri) ? uri.PathAndQuery : packet.Url;
            string first = response ? $"{packet.HttpVersion} {packet.Status} {packet.StatusText}".TrimEnd() :
                $"{packet.Method} {target} {packet.HttpVersion}";
            head = first + "\r\n" + string.Concat(packet.Headers.Select(h => $"{h.Name}: {h.Value}\r\n")) + "\r\n";
        }
        var notes = new List<string>();
        if (response && packet.TransferError is { } error) notes.Add($"Передача прервана: {error}");
        if (keepAlive == null) notes.Add("HTTP-представление по данным журнала.");
        if (body.LongLength < length) notes.Add($"Тело усечено: {body.Length:N0} из {length:N0} байт.");
        string? decoded = DecodeText(body, type);
        if (decoded == null) notes.Add("Двоичное тело показано в Base64.");
        return (head + (decoded ?? Convert.ToBase64String(body, Base64FormattingOptions.InsertLineBreaks)), string.Join(" ", notes));
    }

    private static string? DecodeText(byte[] body, string type)
    {
        if (body.Length == 0) return "";
        MediaTypeHeaderValue.TryParse(type, out var mime);
        string media = mime?.MediaType?.ToLowerInvariant() ?? "";
        if ((media.StartsWith("image/") && media != "image/svg+xml") || media.StartsWith("audio/") ||
            media.StartsWith("video/") || media is "application/octet-stream" or "application/pdf") return null;
        try
        {
            Encoding encoding = new UTF8Encoding(false, true);
            if (mime?.CharSet?.Trim('"') is { Length: > 0 } charset)
                encoding = CodePagesEncodingProvider.Instance.GetEncoding(charset, EncoderFallback.ExceptionFallback,
                    DecoderFallback.ExceptionFallback) ?? Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            else if (body.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) encoding = Encoding.Unicode;
            else if (body.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) encoding = Encoding.BigEndianUnicode;
            string value = encoding.GetString(body);
            return value.Any(c => c < ' ' && c is not ('\t' or '\r' or '\n')) ? null : value;
        }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }
}
