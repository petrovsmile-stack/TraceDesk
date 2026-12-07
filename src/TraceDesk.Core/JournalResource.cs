namespace TraceDesk.Core;

internal enum JournalResourceType
{
    Other,
    FetchXhr,
    JavaScript,
    Image
}

internal static class JournalResource
{
    internal static JournalResourceType? FromHar(string type) => type.ToLowerInvariant() switch
    {
        "fetch" or "xhr" => JournalResourceType.FetchXhr,
        "script" => JournalResourceType.JavaScript,
        "image" => JournalResourceType.Image,
        "document" or "stylesheet" or "font" or "media" or "manifest" or "websocket" or
            "ping" or "preflight" or "eventsource" or "wasm" => JournalResourceType.Other,
        _ => null
    };

    internal static JournalResourceType Detect(Packet request, Packet response, string path, string? harMimeType = null)
    {
        var headers = request.Headers;
        string Header(string name) =>
            headers.FirstOrDefault(header => header.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";

        string destination = Header("Sec-Fetch-Dest").ToLowerInvariant();
        if (destination is "script" or "worker" or "sharedworker" or "serviceworker")
            return JournalResourceType.JavaScript;
        if (destination == "image") return JournalResourceType.Image;
        if (destination is not ("" or "empty")) return JournalResourceType.Other;
        if (Header("X-Requested-With").Equals("XMLHttpRequest", StringComparison.OrdinalIgnoreCase))
            return JournalResourceType.FetchXhr;
        if (destination == "empty")
        {
            string mode = Header("Sec-Fetch-Mode").ToLowerInvariant();
            return mode is "" or "cors" or "same-origin" ? JournalResourceType.FetchXhr : JournalResourceType.Other;
        }

        string contentType = HttpInspectorData.ContentType(response);
        if (string.IsNullOrWhiteSpace(contentType)) contentType = harMimeType ?? "";
        var mime = contentType.AsSpan();
        int separator = mime.IndexOf(';');
        if (separator >= 0) mime = mime[..separator];
        mime = mime.Trim();
        if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return JournalResourceType.Image;
        if (mime.Equals("text/javascript", StringComparison.OrdinalIgnoreCase) ||
            mime.Equals("application/javascript", StringComparison.OrdinalIgnoreCase) ||
            mime.Equals("text/ecmascript", StringComparison.OrdinalIgnoreCase) ||
            mime.Equals("application/ecmascript", StringComparison.OrdinalIgnoreCase) ||
            mime.Equals("application/x-javascript", StringComparison.OrdinalIgnoreCase))
            return JournalResourceType.JavaScript;
        if (!mime.IsEmpty && !mime.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return JournalResourceType.Other;

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".js" or ".mjs" or ".cjs" => JournalResourceType.JavaScript,
            ".apng" or ".avif" or ".bmp" or ".gif" or ".ico" or ".jpeg" or ".jpg" or ".png" or ".svg" or
                ".tif" or ".tiff" or ".webp" => JournalResourceType.Image,
            _ => JournalResourceType.Other
        };
    }
}
