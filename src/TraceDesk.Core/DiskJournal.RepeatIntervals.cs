using System.Text.Json;

namespace TraceDesk.Core;

internal sealed partial class DiskJournal
{
    internal sealed record RepeatRequest(long Id, long Started, string Method, string Url,
        bool IsHttp, long BodyBytes, int? SavedBytes, bool SplitBodies);

    internal static RepeatRequest[] ReadRepeatPage(JournalDatabase reader, long after, long through, int count)
    {
        using var rows = reader.Query("SELECT meta FROM entries WHERE id>? AND id<=? ORDER BY id LIMIT ?", after, through, count);
        var result = new List<RepeatRequest>(count);
        while (rows.Next()) result.Add(ReadRepeatMetadata(rows));
        return result.ToArray();
    }

    internal static RepeatRequest? ReadRepeatRequest(JournalDatabase reader, long id)
    {
        using var row = reader.Query("SELECT meta FROM entries WHERE id=?", id);
        return row.Next() ? ReadRepeatMetadata(row) : null;
    }

    private static RepeatRequest ReadRepeatMetadata(JournalDatabase.Statement row)
    {
        var meta = JsonSerializer.Deserialize<Metadata>(row.Bytes(0))!;
        bool http = !meta.Tunnel && !meta.WebSocket && meta.TlsError == null && meta.Method != "CONNECT"
            && Uri.TryCreate(meta.Url, UriKind.Absolute, out var address) && address.Scheme is "http" or "https";
        return new(meta.Id, meta.Started.UtcTicks, meta.Method, meta.Url,
            http, meta.RequestBytes, meta.RequestLength, meta.SplitBodies);
    }

    internal static byte[]? ReadRepeatBody(JournalDatabase reader, RepeatRequest request, ref int bytesRead)
    {
        if (request.BodyBytes < 0 || request.BodyBytes > TraceSession.BodyLimit ||
            request.SavedBytes is { } saved && saved != request.BodyBytes) return null;
        if (request.BodyBytes == 0) return [];
        if (request.SplitBodies)
        {
            using var row = reader.Query("SELECT data FROM bodies WHERE id=? AND part=0", request.Id);
            if (!row.Next()) return null;
            var body = row.Bytes(0);
            bytesRead += body.Length;
            return body.LongLength == request.BodyBytes ? body : null;
        }

        // Older profiles store packet data together. Decode only the request body.
        using var legacy = reader.Query("SELECT data FROM payloads WHERE id=? AND length(data)<=?", request.Id, 5 * TraceSession.BodyLimit);
        if (!legacy.Next()) return null;
        var payload = legacy.Bytes(0);
        bytesRead += payload.Length;
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("Request", out var packet) && packet.ValueKind == JsonValueKind.Object
                && packet.TryGetProperty("Body", out var storedBody) && storedBody.ValueKind == JsonValueKind.String
                && storedBody.TryGetBytesFromBase64(out var legacyBody) && legacyBody.LongLength == request.BodyBytes ? legacyBody : null;
        }
        catch (JsonException) { return null; }
    }
}
