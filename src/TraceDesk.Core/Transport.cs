using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("TraceDesk.Fixture")]

namespace TraceDesk.Core;

internal readonly record struct ClientOrigin(string? Application, string DeviceId)
{
    internal const string Local = "local";

    internal static string DeviceFor(IPAddress client, IPAddress proxy) =>
        IPAddress.IsLoopback(client) || client.Equals(proxy) ? Local : client.ToString();
}

public sealed partial class ProxyTransport : IAsyncDisposable
{
    private readonly Certificates certificates;
    private readonly Func<string, bool> inspectHost;
    private readonly Func<Packet, CancellationToken, Task<Packet>> handle;
    private readonly Func<string, int, ClientOrigin, Action<long>> beginTunnel;
    private readonly HttpClient upstream;
    private readonly HttpClient diagnosticUpstream;
    private readonly TimeSpan responseTimeout;
    private readonly ConcurrentDictionary<long, Task> clients = new();
    // Independent pools keep long HTTP replies from preventing WebSocket frame delivery.
    // An HTTP exchange can retain separate incoming, forwarded and response bodies.
    private readonly JournalProducerBudget httpProducers = new(16);
    private readonly JournalProducerBudget socketProducers = new(32);
    internal event Action<Uri, ClientOrigin, DateTimeOffset, long, ClientTlsStage, string>? ClientTlsFailed;
    internal Func<string, bool>? RecordsHost { get; set; }
    private readonly Dictionary<TcpClient, (string Host, bool Inspected)> tunnels = new();
    private readonly object tunnelGate = new();
    private long sequence;
    private CancellationTokenSource? lifetime;
    private TcpListener? listener;
    private TcpListener? ipv6Listener;
    private TcpListener? networkListener;
    private Task? accepting;
    public int Port { get; private set; }
    public IPAddress? NetworkAddress { get; private set; }

    public ProxyTransport(Certificates certificates, Func<string, bool> inspectHost,
        Func<Packet, CancellationToken, Task<Packet>> handle, Action<string, int, long> tunnelFinished)
        : this(certificates, inspectHost, handle, (host, port, _) => elapsed => tunnelFinished(host, port, elapsed)) { }

    internal ProxyTransport(Certificates certificates, Func<string, bool> inspectHost,
        Func<Packet, CancellationToken, Task<Packet>> handle, Func<string, int, ClientOrigin, Action<long>> beginTunnel)
        : this(certificates, inspectHost, handle, beginTunnel, static () => new SocketsHttpHandler
        {
            ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator(),
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectCallback = ConnectUpstreamAsync,
            ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { }

    internal ProxyTransport(Certificates certificates, Func<string, bool> inspectHost,
        Func<Packet, CancellationToken, Task<Packet>> handle, Func<string, int, ClientOrigin, Action<long>> beginTunnel,
        Func<HttpMessageHandler> createHandler, TimeSpan? responseTimeout = null)
    {
        this.certificates = certificates;
        this.inspectHost = inspectHost;
        this.handle = handle;
        this.beginTunnel = beginTunnel;
        this.responseTimeout = responseTimeout ?? TimeSpan.FromMinutes(3);
        // PlaintextStreamFilter is fixed for the lifetime of a pooled connection.
        // Keep Off/Basic on native streams even when switching modes mid-flight.
        upstream = new HttpClient(createHandler()) { Timeout = TimeSpan.FromMinutes(3) };
        var diagnosticHandler = createHandler();
        if (diagnosticHandler is SocketsHttpHandler { PlaintextStreamFilter: null } sockets)
            sockets.PlaintextStreamFilter = static (context, _) =>
                ValueTask.FromResult<Stream>(new HttpTimingStream(context.PlaintextStream));
        diagnosticUpstream = new HttpClient(diagnosticHandler) { Timeout = upstream.Timeout };
    }

    public void Start(int port) => Start(port, null);

    public void Start(int port, IPAddress? networkAddress)
    {
        if (listener is not null) throw new InvalidOperationException("Захват уже запущен.");
        if (networkAddress != null && (networkAddress.AddressFamily != AddressFamily.InterNetwork ||
            IPAddress.IsLoopback(networkAddress) || networkAddress.GetAddressBytes()[0] is 0 or >= 224))
            throw new ArgumentException("Укажите IPv4 сетевого интерфейса.", nameof(networkAddress));

        var socket = new TcpListener(IPAddress.Loopback, port);
        TcpListener? ipv6Socket = null;
        TcpListener? networkSocket = null;
        int boundPort;
        try
        {
            socket.Start();
            boundPort = ((IPEndPoint)socket.LocalEndpoint).Port;
            ipv6Socket = StartIPv6Loopback(boundPort);
            if (networkAddress != null)
            {
                networkSocket = new TcpListener(networkAddress, boundPort);
                networkSocket.Start();
            }
        }
        catch (Exception ex)
        {
            networkSocket?.Stop();
            ipv6Socket?.Stop();
            socket.Stop();
            AppDiagnostics.Error("Не удалось запустить прокси", ex);
            throw;
        }
        listener = socket;
        ipv6Listener = ipv6Socket;
        networkListener = networkSocket;
        Port = boundPort;
        NetworkAddress = networkAddress;
        lifetime = new CancellationTokenSource();
        List<Task> acceptors = [Accept(socket, lifetime.Token)];
        if (ipv6Socket != null) acceptors.Add(Accept(ipv6Socket, lifetime.Token));
        if (networkSocket != null) acceptors.Add(Accept(networkSocket, lifetime.Token));
        accepting = Task.WhenAll(acceptors);
    }

    public async Task StopAsync()
    {
        if (listener is null) return;
        lifetime!.Cancel();
        listener.Stop();
        ipv6Listener?.Stop();
        networkListener?.Stop();
        await accepting!.ConfigureAwait(false);
        await Task.WhenAll(clients.Values).ConfigureAwait(false);
        lifetime.Dispose();
        listener = null;
        ipv6Listener = null;
        networkListener = null;
        NetworkAddress = null;
        Port = 0;
    }

    private async Task Accept(TcpListener socket, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await socket.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                var id = Interlocked.Increment(ref sequence);
                var task = Serve(client, stop);
                clients[id] = task;
                _ = task.ContinueWith(done => clients.TryRemove(id, out var ignored), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppDiagnostics.Error("Ошибка приёма соединений прокси", ex);
            throw;
        }
    }

    private async Task Serve(TcpClient client, CancellationToken stop)
    {
        using (client)
        {
            client.NoDelay = true;
            using var abort = stop.Register(client.Dispose);
            try
            {
                using var network = client.GetStream();
                var wire = new TransportWire(network);
                // Requests on this socket are processed sequentially, including requests inside CONNECT.
                Task<ClientOrigin>? owner = null;
                async Task<ClientOrigin> ResolveOrigin(CancellationToken ct)
                {
                    var socket = client.Client;
                    var device = ClientOrigin.DeviceFor(((IPEndPoint)socket.RemoteEndPoint!).Address,
                        ((IPEndPoint)socket.LocalEndPoint!).Address);
                    return new(await ClientApplication.Resolve(socket, ct).ConfigureAwait(false), device);
                }
                Task<ClientOrigin> Origin(CancellationToken ct) => owner ??= ResolveOrigin(ct);
                while (await ServeMessage(client, wire, null, Origin, stop).ConfigureAwait(false)) { }
            }
            catch (Exception) { /* Client sockets can close at any point, including during TLS negotiation. */ }
            finally { lock (tunnelGate) tunnels.Remove(client); }
        }
    }

    private bool ShouldInspect(TcpClient client, string host)
    {
        lock (tunnelGate)
        {
            bool inspected = inspectHost(host);
            tunnels.Add(client, (host, inspected));
            return inspected;
        }
    }

    internal void RefreshHostPolicy()
    {
        // A CONNECT can serve several requests. Reopen it if the host's inspection mode changes.
        TcpClient[] stale;
        lock (tunnelGate)
            stale = tunnels.Where(tunnel => inspectHost(tunnel.Value.Host) != tunnel.Value.Inspected)
                .Select(tunnel => tunnel.Key).ToArray();

        foreach (var client in stale) client.Dispose();
    }

    private async Task<bool> ServeMessage(TcpClient client, TransportWire wire, Uri? tlsPeer,
        Func<CancellationToken, Task<ClientOrigin>> resolveOrigin, CancellationToken token, Action<Exception>? firstRequestFailed = null)
    {
        bool committed = false;
        JournalProducerBudget.Lease? producer = null;
        async ValueTask Admit(CancellationToken ct)
        {
            if (producer == null) producer = await httpProducers.EnterAsync(ct).ConfigureAwait(false);
        }
        try
        {
            using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            readDeadline.CancelAfter(TimeSpan.FromSeconds(30));
            string requestLine;
            try { requestLine = await wire.Line(readDeadline.Token); }
            catch (OperationCanceledException) when (readDeadline.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex) when (firstRequestFailed != null && !token.IsCancellationRequested &&
                ex is AuthenticationException or IOException or SocketException)
            {
                firstRequestFailed(ex);
                return false;
            }
            var words = requestLine.Split(' ');
            if (words.Length != 3 || !TransportWire.IsToken(words[0]) || words[2] is not ("HTTP/1.0" or "HTTP/1.1"))
                throw new InvalidDataException("Требуется запрос HTTP/1.1.");
            var originalHead = new StringBuilder(requestLine).Append("\r\n");
            var headers = await wire.Headers(readDeadline.Token, originalHead);
            var origin = await resolveOrigin(readDeadline.Token).ConfigureAwait(false);
            if (words[0] == "CONNECT")
            {
                if (tlsPeer is not null) throw new InvalidDataException("Вложенный CONNECT недопустим.");
                var peer = ParseAuthority(words[1], "https");
                if (TransportWire.Values(headers, "Transfer-Encoding").Length > 0 ||
                    TransportWire.Values(headers, "Content-Length").Any(v => v != "0")) throw new InvalidDataException("CONNECT содержит тело.");
                RejectListener(peer);
                if (ShouldInspect(client, peer.IdnHost.Trim('[', ']')))
                {
                    using var leaf = certificates.GetServerCertificate(peer.IdnHost.Trim('[', ']'));
                    await Established(wire, token);
                    committed = true;
                    using var secured = new SslStream(wire, leaveInnerStreamOpen: true);
                    var started = DateTimeOffset.Now;
                    long tlsStart = Stopwatch.GetTimestamp();
                    void RecordFailure(ClientTlsStage stage, Exception ex)
                    {
                        string detail = ex switch
                        {
                            OperationCanceledException => "Истекло время согласования TLS.",
                            EndOfStreamException => "Клиент закрыл соединение до отправки HTTP-запроса.",
                            _ => ex.Message
                        };
                        if (ex.InnerException is { } cause && cause.Message != detail) detail += " " + cause.Message;
                        ClientTlsFailed?.Invoke(peer, origin, started,
                            (long)Stopwatch.GetElapsedTime(tlsStart).TotalMilliseconds, stage, detail);
                    }
                    try
                    {
                        await secured.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                        {
                            ServerCertificate = leaf,
                            ApplicationProtocols = [SslApplicationProtocol.Http11],
                            EnabledSslProtocols = SslProtocols.None
                        }, readDeadline.Token);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested &&
                        ex is AuthenticationException or IOException or SocketException or OperationCanceledException)
                    {
                        RecordFailure(ClientTlsStage.Handshake, ex);
                        return false;
                    }
                    var tlsWire = new TransportWire(secured);
                    Action<Exception>? firstRequest = ex => RecordFailure(ClientTlsStage.FirstRequest, ex);
                    while (await ServeMessage(client, tlsWire, peer, resolveOrigin, token, firstRequest).ConfigureAwait(false))
                        firstRequest = null;
                    return false;
                }
                using var remote = await ConnectToHostAsync(new DnsEndPoint(peer.IdnHost.Trim('[', ']'), peer.Port), readDeadline.Token);
                await Established(wire, token);
                committed = true;
                var elapsed = Stopwatch.StartNew();
                var finish = beginTunnel(peer.IdnHost, peer.Port, origin);
                try { await Tunnel(wire, remote, token); }
                finally { finish(elapsed.ElapsedMilliseconds); }
                return false;
            }

            var url = ResolveUrl(words[1], headers, tlsPeer);
            RejectListener(url);
            if(tlsPeer != null && words[0]=="GET" && TransportWire.Values(headers,"Upgrade").Any(v=>v.Equals("websocket",StringComparison.OrdinalIgnoreCase)))
            {
                await WebSocketUpgrade(wire,url,headers,origin,()=>committed=true,token);
                return false;
            }
            bool capture = RecordsHost?.Invoke(url.Host) == true;
            if (capture && (TransportWire.Values(headers, "Transfer-Encoding").Length != 0 ||
                TransportWire.Values(headers, "Content-Length").Any(value => value != "0")))
            {
                readDeadline.CancelAfter(Timeout.InfiniteTimeSpan);
                await Admit(readDeadline.Token);
            }
            if (TransportWire.Values(headers, "Expect").Any(v => v.Equals("100-continue", StringComparison.OrdinalIgnoreCase)))
                await wire.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), token);
            readDeadline.CancelAfter(TimeSpan.FromMinutes(5));
            var body = await wire.ReadBody(headers, readDeadline.Token);
            var request = new Packet { Method = words[0], Url = url.AbsoluteUri, Headers = TransportWire.EndToEnd(headers), Body = body, ClientApplication = origin.Application, DeviceId = origin.DeviceId };
            if (capture) request.AdmitCapture = Admit;
            bool keepAlive = words[2] == "HTTP/1.1" && !headers.Any(header =>
                (header.Name.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                 (tlsPeer == null && header.Name.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase))) &&
                header.Value.Split(',').Any(option => option.Trim().Equals("close", StringComparison.OrdinalIgnoreCase)));
            request.Incoming = new IncomingHttpRequest(originalHead.ToString(), body, body.LongLength,
                TransportWire.Values(headers, "Content-Type").FirstOrDefault() ?? "", keepAlive);
            bool completedStream = false;
            request.DeliverStream = async (reply, source, length, ct) =>
            {
                committed = true;
                await DeliverResponseBody(wire, source, reply, request.Method, length, keepAlive,
                    request.JournalBodyLimit ?? JournalLimits.Default.BodyLimitBytes, ct);
                completedStream = reply.TransferError == null;
            };
            var response = await handle(request, token);
            if (committed) return completedStream && keepAlive;
            committed = true;
            await SendResponse(wire, response, request.Method, token, keepAlive);
            return keepAlive;
        }
        catch (Exception e) when (!committed && !token.IsCancellationRequested && e is not EndOfStreamException)
        {
            int status = e is InvalidDataException or UriFormatException ? 400 : 502;
            var error = new Packet { Status = status, Body = Encoding.UTF8.GetBytes(e.Message), Headers = [new("Content-Type", "text/plain; charset=utf-8")] };
            await SendResponse(wire, error, "GET", token);
            return false;
        }
        finally { producer?.Dispose(); }
    }

    private static Task Established(Stream stream, CancellationToken token) =>
        stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), token).AsTask();

    private static async Task Tunnel(Stream client, Socket remote, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var network = new NetworkStream(remote);
        var outbound = client.CopyToAsync(network, linked.Token);
        var inbound = network.CopyToAsync(client, linked.Token);
        try
        {
            if (await Task.WhenAny(outbound, inbound) == outbound && outbound.IsCompletedSuccessfully)
            {
                remote.Shutdown(SocketShutdown.Send);
                await inbound.WaitAsync(TimeSpan.FromSeconds(15), token);
            }
        }
        finally
        {
            await linked.CancelAsync();
            try { await Task.WhenAll(outbound, inbound); }
            catch (Exception) when (linked.IsCancellationRequested) { }
        }
    }

    private static Uri ParseAuthority(string authority, string scheme)
    {
        if (authority.Length == 0 || authority.Any(c => char.IsWhiteSpace(c) || "/?#@\\".Contains(c)) ||
            !Uri.TryCreate(scheme + "://" + authority, UriKind.Absolute, out var result) || result.Host.Length == 0)
            throw new InvalidDataException("Некорректный хост.");
        return result;
    }

    private static Uri ResolveUrl(string target, List<Header> headers, Uri? peer)
    {
        Uri result;
        if (target.StartsWith('/'))
        {
            var host = TransportWire.Values(headers, "Host");
            if (host.Length != 1) throw new InvalidDataException("Требуется единственный Host.");
            var basis = ParseAuthority(host[0], peer?.Scheme ?? "http");
            result = new Uri(basis.GetLeftPart(UriPartial.Authority) + target);
        }
        else if (!Uri.TryCreate(target, UriKind.Absolute, out result!))
            throw new InvalidDataException("Некорректный адрес.");
        if (result.Scheme != (peer?.Scheme ?? "http") || result.UserInfo.Length != 0 || result.Fragment.Length != 0)
            throw new InvalidDataException("Ожидается HTTP URL или HTTPS через CONNECT.");
        if (peer is not null && Uri.Compare(peer, result, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
            throw new InvalidDataException("Хост запроса отличается от хоста TLS-туннеля.");
        return result;
    }

    private void RejectListener(Uri uri)
    {
        if (Port == 0 || uri.Port != Port) return;
        string host = uri.IdnHost.Trim('[', ']');
        if (uri.IsLoopback || IsLocalhost(host) || host == NetworkAddress?.ToString() ||
            IPAddress.TryParse(host, out var address) && address.IsIPv4MappedToIPv6 &&
            (IPAddress.IsLoopback(address.MapToIPv4()) || address.MapToIPv4().Equals(NetworkAddress)))
            throw new InvalidDataException("Адрес указывает на сам прокси.");
    }

    public async Task<Packet> ForwardAsync(Packet request, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(responseTimeout);
        try
        {
            return await SendAndReadAsync(request, deadline).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested &&
            (deadline.IsCancellationRequested || ex.InnerException is TimeoutException))
        {
            throw new HttpRequestException("Истекло время ожидания ответа сервера.", ex, HttpStatusCode.GatewayTimeout);
        }
    }

    private async Task<Packet> SendAndReadAsync(Packet request, CancellationTokenSource deadline)
    {
        var token = deadline.Token;
        long started = Stopwatch.GetTimestamp();
        var url = new Uri(request.Url);
        if (url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0) throw new InvalidDataException("Ожидается URL HTTP или HTTPS.");
        RejectListener(url);
        using var outbound = new HttpRequestMessage(new HttpMethod(request.Method), url) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        var headers = TransportWire.EndToEnd(request.Headers);
        bool hasContent = request.Body.Length != 0 || headers.Any(h => h.Name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)) ||
                          request.Method is "POST" or "PUT" or "PATCH";
        if (hasContent) outbound.Content = new ByteArrayContent(request.Body);
        foreach (var h in headers)
        {
            TransportWire.ValidateHeader(h);
            if (h.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || h.Name.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
            if (!outbound.Headers.TryAddWithoutValidation(h.Name, h.Value))
                outbound.Content?.Headers.TryAddWithoutValidation(h.Name, h.Value);
        }
        outbound.Headers.Host = url.Authority;
        if (outbound.Content is not null) outbound.Content.Headers.ContentLength = request.Body.LongLength;

        HttpResponseMessage received;
        var clock = request.Clock;
        clock?.Switch(TimingStage.Headers);
        clock?.Diagnostics?.SetActive(clock);
        try
        {
            var client = clock?.Diagnostics == null ? upstream : diagnosticUpstream;
            received = await client.SendAsync(outbound, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        }
        finally
        {
            clock?.Diagnostics?.SetActive(null);
            clock?.Switch(TimingStage.Proxy);
            // HttpClient may add negotiated Accept-Encoding; capture after its handlers run.
            var sent = Flatten(outbound.Headers.NonValidated).ToList();
            if (outbound.Content is not null) sent.AddRange(Flatten(outbound.Content.Headers.NonValidated));
            request.Headers = sent;
        }
        using var response = received;
        var normalized = Flatten(response.Headers.NonValidated).Concat(Flatten(response.Content.Headers.NonValidated)).ToList();
        clock?.Switch(TimingStage.Body);
        using var content = await response.Content.ReadAsStreamAsync(token);
        var packet = new Packet { Status = (int)response.StatusCode, HttpVersion = $"HTTP/{response.Version}",
            StatusText = response.ReasonPhrase ?? "", Headers = TransportWire.EndToEnd(normalized) };
        var length = response.Content.Headers.ContentLength;
        if (ResponseHasBody(request.Method, packet.Status) && length > TransportWire.BodyLimit)
            throw new IOException("Ответ превышает лимит обработки 64 МиБ.");
        foreach (var header in packet.Headers) TransportWire.ValidateHeader(header);
        bool streaming = request.StreamAllowed && request.DeliverStream != null;
        if (streaming && request.BeforeUpstreamResponse is { } beforeStream)
            await WaitBeforeDelivery(beforeStream).ConfigureAwait(false);
        if (request.AdmitCapture != null && ResponseHasBody(request.Method, packet.Status) &&
            length != 0)
            await request.AdmitCapture(token).ConfigureAwait(false);
        if (streaming)
        {
            await request.DeliverStream!(packet, content, length, token).ConfigureAwait(false);
            return packet;
        }
        using var data = new MemoryStream();
        var buffer = CreateResponseBuffer(length);
        int n;
        while ((n = await content.ReadAsync(buffer, token)) != 0)
        {
            if (data.Length + n > TransportWire.BodyLimit) throw new IOException("Ответ превышает лимит обработки 64 МиБ.");
            data.Write(buffer, 0, n);
        }
        packet.Body = data.ToArray();
        if (request.BeforeUpstreamResponse is { } beforeBuffered)
            await WaitBeforeDelivery(beforeBuffered).ConfigureAwait(false);
        return packet;

        async Task WaitBeforeDelivery(Func<CancellationToken, Task> wait)
        {
            // Only upstream work consumes the response timeout; stopping capture still cancels the wait.
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            var remaining = responseTimeout - Stopwatch.GetElapsedTime(started);
            if (responseTimeout != Timeout.InfiniteTimeSpan && remaining <= TimeSpan.Zero) deadline.Cancel();
            token.ThrowIfCancellationRequested();
            await wait(token).ConfigureAwait(false);
            if (responseTimeout != Timeout.InfiniteTimeSpan) deadline.CancelAfter(remaining);
            clock?.Switch(TimingStage.Body);
        }
    }

    private static IEnumerable<Header> Flatten(System.Net.Http.Headers.HttpHeadersNonValidated headers) =>
        headers.SelectMany(pair => pair.Value.Select(value => new Header(pair.Key, value)));

    public static bool ResponseHasBody(string method, int status) => method != "HEAD" && status is not (204 or 205 or 304);

    // Keep a non-empty buffer for the EOF check, without allocating 32 KiB
    // for every small response. Unknown-length streams retain the full chunk.
    private static byte[] CreateResponseBuffer(long? length) =>
        new byte[Math.Clamp(length ?? 32768, 1, 32768)];

    private static async Task DeliverResponseBody(Stream destination, Stream content, Packet response, string method,
        long? length, bool keepAlive, int bodyLimit, CancellationToken token)
    {
        bool chunked = length == null && keepAlive && ResponseHasBody(method, response.Status);
        var head = ClientResponseHead(response, method, length, keepAlive);
        await destination.WriteAsync(Encoding.Latin1.GetBytes(head), token);
        response.ResponseHeadersSent = true;
        response.StreamedWithoutLength = length == null;
        long delivered = 0;
        using var preview = new MemoryStream();
        try
        {
            if (ResponseHasBody(method, response.Status))
            {
                var buffer = CreateResponseBuffer(length);
                int count;
                while ((count = await content.ReadAsync(buffer, token)) != 0)
                {
                    if (delivered + count > TransportWire.BodyLimit || delivered + count > length)
                        throw new IOException("Превышен допустимый размер ответа.");
                    if (chunked) await destination.WriteAsync(Encoding.ASCII.GetBytes($"{count:X}\r\n"), token);
                    await destination.WriteAsync(buffer.AsMemory(0, count), token);
                    delivered += count;
                    int retain = (int)Math.Min(count, bodyLimit - preview.Length);
                    // Avoid doubling past the configured limit on the last buffer growth.
                    if (preview.Length + retain > preview.Capacity && preview.Capacity > bodyLimit / 2)
                        preview.Capacity = bodyLimit;
                    preview.Write(buffer, 0, retain);
                    if (chunked) await destination.WriteAsync("\r\n"u8.ToArray(), token);
                }
                if (length.HasValue && delivered != length) throw new EndOfStreamException();
                if (chunked) await destination.WriteAsync("0\r\n\r\n"u8.ToArray(), token);
            }
            await destination.FlushAsync(token);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            response.TransferError = ex.Message;
        }
        response.DeliveredBytes = delivered;
        response.Body = preview.Length == preview.Capacity ? preview.GetBuffer() : preview.ToArray();
    }

    public static string ClientResponseHead(Packet response, string method, long? bodyLength, bool keepAlive = false)
    {
        int status = response.Status;
        var text = new StringBuilder($"HTTP/1.1 {status} {(HttpStatusCode)status}\r\n");
        var noBody = !ResponseHasBody(method, status);
        var headers = TransportWire.EndToEnd(response.Headers);
        foreach (var h in headers)
        {
            if (!h.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) text.Append(h.Name).Append(": ").Append(h.Value).Append("\r\n");
        }
        if (!noBody && bodyLength == null)
        {
            if (keepAlive) text.Append("Transfer-Encoding: chunked\r\n");
        }
        else if (!noBody || status == 205)
            text.Append("Content-Length: ").Append(noBody ? 0 : bodyLength).Append("\r\n");
        else if (method == "HEAD" || status == 304)
        {
            var originalLength = TransportWire.Values(headers, "Content-Length").FirstOrDefault();
            if (long.TryParse(originalLength, NumberStyles.None, CultureInfo.InvariantCulture, out long length))
                text.Append("Content-Length: ").Append(length).Append("\r\n");
        }
        if (!keepAlive) text.Append("Connection: close\r\n");
        text.Append("\r\n");
        return text.ToString();
    }

    private static async Task SendResponse(Stream stream, Packet response, string method, CancellationToken token, bool keepAlive = false)
    {
        if (response.Status is < 200 or > 599) throw new InvalidDataException("Недопустимый статус ответа.");
        foreach (var h in response.Headers) TransportWire.ValidateHeader(h);
        var head = ClientResponseHead(response, method, response.Body.LongLength, keepAlive);
        await stream.WriteAsync(Encoding.Latin1.GetBytes(head), token);
        if (ResponseHasBody(method, response.Status)) await stream.WriteAsync(response.Body, token);
        await stream.FlushAsync(token);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        upstream.Dispose();
        diagnosticUpstream.Dispose();
    }
}
