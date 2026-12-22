using System.Text;

namespace TraceDesk.Core;

public sealed record Header(string Name, string Value);
public sealed record IncomingHttpRequest(string Head, byte[] Body, long Length, string ContentType, bool KeepAlive = false);

public sealed class Packet
{
    internal TimingRecorder? Clock { get; set; }
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public string HttpVersion { get; set; } = "HTTP/1.1";
    public string StatusText { get; set; } = "";
    internal IncomingHttpRequest? Incoming { get; set; }
    internal Func<Packet, Stream, long?, CancellationToken, Task>? DeliverStream { get; set; }
    internal bool StreamAllowed { get; set; }
    internal int? JournalBodyLimit { get; set; }
    internal Action<Uri>? ValidateDestination { get; set; }
    internal Func<CancellationToken, Task>? BeforeUpstreamResponse { get; set; }
    internal Func<CancellationToken, ValueTask>? AdmitCapture { get; set; }
    internal bool StreamedWithoutLength { get; set; }
    public bool? ResponseHeadersSent { get; internal set; }
    public string? TransferError { get; internal set; }
    internal long? DeliveredBytes { get; set; }
    internal string? ClientApplication { get; set; }
    internal string? DeviceId { get; set; }
    public int Status { get; set; }
    private List<Header>? headers;
    private byte[]? body;
    internal Func<List<Header>>? LoadHeaders { get; init; }
    internal int? CapturedBodyLength { get; init; }
    internal int StoredLength => CapturedBodyLength ?? Body.Length;
    internal Func<byte[]>? LoadBody { get; init; }
    public List<Header> Headers { get => headers ?? LoadHeaders?.Invoke() ?? (headers = []); set => headers = value; }
    public byte[] Body { get => body ?? LoadBody?.Invoke() ?? []; set => body = value; }
    public string Text { get => Encoding.UTF8.GetString(Body); set => Body = Encoding.UTF8.GetBytes(value); }

    public Packet Clone() => Copy(Body.Length);

    internal Packet Copy(int maxBody) => new()
    {
        ResponseHeadersSent = ResponseHeadersSent, TransferError = TransferError,
        StreamedWithoutLength = StreamedWithoutLength,
        Method = Method, Url = Url, Status = Status, HttpVersion = HttpVersion, StatusText = StatusText, Headers = [.. Headers],
        Body = Body.AsSpan(0, Math.Min(Body.Length, maxBody)).ToArray()
    };
}

internal readonly record struct JournalSource(string Name, bool IsFile = false)
{
    public static IEqualityComparer<JournalSource> Comparer { get; } = EqualityComparer<JournalSource>.Create(
        (left, right) => left.IsFile == right.IsFile && NameComparer(left.IsFile).Equals(left.Name, right.Name),
        source => HashCode.Combine(source.IsFile, NameComparer(source.IsFile).GetHashCode(source.Name)));

    public string DisplayName => Name.Length == 0 ? "Источник неизвестен" : Name;

    private static StringComparer NameComparer(bool isFile) => isFile ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
}

public enum ClientTlsStage { Handshake, FirstRequest }

public sealed class Exchange
{
    private volatile Uri? cachedAddress;
    private Uri? Address
    {
        get
        {
            var url = Request.Url;
            var cached = cachedAddress;
            if (cached?.OriginalString == url) return cached;
            Uri.TryCreate(url, UriKind.Absolute, out var parsed);
            cachedAddress = parsed;
            return parsed;
        }
    }
    public string AppliedTools => string.Join(" · ",new[]{Note.Contains("Локальная подмена:")?"Подмена":null,
        Note.Contains("Скрипт (")?"Скрипт":null, Note.Contains("Брейкпоинт:")?"Брейкпоинт":null,
        Note.Contains("Задержка:")?"Задержка":null, Note.Contains("Кэш отключён")?"Без кэша":null,
        ParentId.HasValue?"Повтор":null}.Where(s=>s!=null));
    public string EndpointColor {get;set;} = "";
    public string Alias { get; set; } = "";
    public string? ClientApplication { get; init; }
    internal string? DeviceId { get; init; }
    public string? ImportedFileName { get; init; }
    public string? SourceName => ImportedFileName ?? ClientApplication;
    internal JournalSource Source => new(SourceName ?? "", ImportedFileName != null);
    public string Host => Address?.Host ?? "";
    public string Path => IsTlsFailure ? "" : Address?.AbsolutePath ?? "";
    public string JournalAddress => IsTlsFailure && Address is { } peer ? $"{peer.Host}:{peer.Port}" : Request.Url;
    public string ShortJournalStatus => IsTlsFailure
        ? (TlsStage == ClientTlsStage.Handshake ? "Сбой" : "Закрыт")
        : JournalStatus;
    public string Query => Address?.Query.TrimStart('?') ?? "";
    public bool UrlContains(string value) =>
        Request.Url.Contains(value, StringComparison.OrdinalIgnoreCase) ||
        Address?.AbsoluteUri.Contains(value, StringComparison.OrdinalIgnoreCase) == true;
    internal string? StoredBodyPreview { get; init; }
    public string RequestParameters
    {
        get
        {
            var query = Query;
            if (query.Length > 0) return query;
            if (StoredBodyPreview != null) return StoredBodyPreview;
            if (RequestBytes == 0 && Request.LoadBody != null) return "";
            try { return PreviewBody(Request.Body); }
            catch (JournalEntryExpiredException) { return ""; }
        }
    }

    internal static string PreviewBody(byte[] body)
    {
        const int limit = 512;
        int length = Math.Min(body.Length, limit);
        if (body.Length > limit)
            while (length > limit - 3 && (body[length] & 0xC0) == 0x80) length--;
        var sample = body.AsSpan(0, length);
        if (sample.IsEmpty) return "";
        var text = Encoding.UTF8.GetString(sample);
        if (!System.Text.Unicode.Utf8.IsValid(sample) || text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            return "Base64: " + Convert.ToBase64String(sample[..Math.Min(sample.Length, 48)]) + (body.Length > 48 ? "…" : "");
        return text.ReplaceLineEndings(" ").Replace('\t', ' ') + (body.Length > limit ? "…" : "");
    }
    public bool Encrypted => Address?.Scheme is "https" or "wss";
    public int StatusClass => Response.Status / 100;
    public string EndpointKey => Request.Method + " " + Address?.GetLeftPart(UriPartial.Path);
    public long Id { get; init; }
    public long? ParentId { get; init; }
    public DateTimeOffset Started { get; init; }
    public long DurationMs { get; init; }
    public ExchangeTimings? Timings { get; init; }
    public long RequestBytes { get; init; }
    public long ResponseBytes { get; init; }
    public Packet Request { get; init; } = new();
    private readonly IncomingHttpRequest? incoming;
    internal Func<IncomingHttpRequest?>? LoadIncoming { get; init; }
    internal Func<object>? LoadDetails { get; init; }
    public object? RetainDetails() => LoadDetails?.Invoke();
    public IncomingHttpRequest? IncomingRequest { get => incoming ?? LoadIncoming?.Invoke(); init => incoming = value; }
    public Packet Response { get; init; } = new();
    internal bool? ClientKeepAlive { get; init; }
    internal bool? StoredImageResponse { get; init; }
    internal JournalResourceType? StoredResourceType { get; init; }
    internal bool IsWebSocket => Socket != null || Address?.Scheme is "ws" or "wss";
    internal JournalResourceType ResourceType => IsTlsFailure || IsTunnel || IsWebSocket
        ? JournalResourceType.Other : StoredResourceType ?? JournalResource.Detect(Request, Response, Path);
    public bool RequestTruncated => RequestBytes > Request.StoredLength;
    public bool ResponseTruncated => ResponseBytes > Response.StoredLength;
    public ClientTlsStage TlsStage { get; init; }
    public string? TlsError { get; init; }
    public bool IsTlsFailure => TlsError != null;
    public string JournalStatus => IsTlsFailure
        ? (TlsStage == ClientTlsStage.Handshake ? "Ошибка TLS" : "TLS без HTTP")
        : Response.Status.ToString();
    public bool IsTunnel { get; init; }
    public SocketHistory? Socket { get; init; }
    public string Note { get; init; } = "";
    public bool Pinned { get; set; }
    public string Comment { get; set; } = "";
    public string Color { get; set; } = "";
}
