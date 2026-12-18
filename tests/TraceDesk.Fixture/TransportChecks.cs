using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using TraceDesk.Core;

internal static class TransportChecks
{
    private const string PreviewHost = "events.example.test";

    private sealed class LocalhostProxy(int port) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri GetProxy(Uri destination) => new($"http://localhost:{port}");
        public bool IsBypassed(Uri host) => false;
    }

    private sealed class DelayedBodyHandler(Func<Stream> openBody) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(openBody()) });
    }

    private static async Task CheckDelayedBody(Certificates certificates, bool cancelFromCaller)
    {
        var pipe = new System.IO.Pipelines.Pipe();
        using var caller = new CancellationTokenSource();
        await using var transport = new ProxyTransport(certificates, _ => true,
            (_, _) => throw new NotSupportedException(), (_, _, _) => _ => { },
            () => new DelayedBodyHandler(() => pipe.Reader.AsStream()), TimeSpan.FromMilliseconds(cancelFromCaller ? 10000 : 100));
        try
        {
            var pending = transport.ForwardAsync(new Packet { Url = "http://example.test/slow",
                BeforeUpstreamResponse = _ => throw new InvalidOperationException("An incomplete buffered response entered the delay.") }, caller.Token);
            if (cancelFromCaller) caller.Cancel();
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            throw new Exception("An incomplete response unexpectedly completed");
        }
        catch (HttpRequestException ex) when (!cancelFromCaller && ex.StatusCode == HttpStatusCode.GatewayTimeout) { }
        catch (OperationCanceledException) when (cancelFromCaller && caller.IsCancellationRequested) { }
        finally
        {
            caller.Cancel();
            await pipe.Writer.CompleteAsync();
        }
    }

    private static async Task CheckDelayDeadline(Certificates certificates, RuleEngine rules)
    {
        await using var proxy = new ProxyTransport(certificates, _ => false, (_, _) => throw new NotSupportedException(),
            (_, _, _) => _ => { }, () => new DelayedBodyHandler(() => new MemoryStream([1, 2, 3])), TimeSpan.FromMilliseconds(150));
        var config = new RuleSet { Delays = [new() { Pattern = "http://example.test/slow", DelayMs = 350 }] };
        rules.Save(config);
        var reply = await rules.ProcessAsync(new Packet { Url = config.Delays[0].Pattern! }, proxy.ForwardAsync, _ => { }, default);
        Check(reply.Status == 200 && reply.Body.SequenceEqual(new byte[] { 1, 2, 3 }), "artificial latency does not exhaust the upstream timeout");
        config.Delays[0].DelayMs = 60000;
        rules.Save(config);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var pending = rules.ProcessAsync(new Packet { Url = config.Delays[0].Pattern! }, proxy.ForwardAsync,
            _ => started.TrySetResult(), cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancel.Cancel();
        try { await pending.WaitAsync(TimeSpan.FromSeconds(2)); throw new InvalidOperationException("The delay ignored cancellation."); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    public static async Task RunAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tracedesk-transport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            JournalFeatureChecks.Run();
            await CheckDeviceOrigins();
            await CheckSocketCapture();
            WindowsRecovery(directory);
            await CheckClientTlsFailure();
            await TlsAndTunnels(directory);
        }
        finally
        {
            // Clean up the profiles and recovery file owned by this test.
            foreach (var name in new[] { "client", "origin" })
            {
                var child = Path.Combine(directory, name);
                if (Directory.Exists(child))
                {
                    File.Delete(Path.Combine(child, "authority.dpapi"));
                    File.Delete(Path.Combine(child, "authority-encrypted.json"));
                    Directory.Delete(child);
                }
            }
            var liveJournal = Path.Combine(directory, "live-websocket-journal");
            if (Directory.Exists(liveJournal)) Directory.Delete(liveJournal, recursive: true);
            File.Delete(Path.Combine(directory, "proxy-recovery.json"));
            File.Delete(Path.Combine(directory, "rules.json"));
            Directory.Delete(directory);
        }
    }

    private static void CheckSocketJsonPreview()
    {
        const string source = """[{"То поле":[1.2300e+10,null,false],"T\u006fKeN":{"nested":["secret"]},"tokenCount":42,"TOKEN":123,"TOKEN":[]}]""";
        const string expected = """[{"То поле":[1.2300e+10,null,false],"T\u006fKeN":"[скрыто]","tokenCount":42,"TOKEN":"[скрыто]","TOKEN":"[скрыто]"}]""";
        var input = Encoding.UTF8.GetBytes(source);
        var preview = SocketJsonPreview.ForText(input, (ulong)input.Length, out _);
        Check(Encoding.UTF8.GetString(preview) == expected, "only Token values are replaced, including duplicate and escaped keys");
        Check(SocketJsonPreview.ForText(input, (ulong)input.Length + 1, out _).Length == 0,
            "truncated JSON has no raw fallback");
        var invalid = """{"Token":"secret","""u8.ToArray();
        Check(SocketJsonPreview.ForText(invalid, (ulong)invalid.Length, out _).Length == 0,
            "malformed JSON has no raw fallback");
    }

    private static async Task CheckDeviceOrigins()
    {
        var dir = Directory.CreateTempSubdirectory("tracedesk-devices-");
        try
        {
            var proxy = IPAddress.Parse("192.168.1.10");
            Check(ClientOrigin.DeviceFor(proxy, proxy) == ClientOrigin.Local &&
                ClientOrigin.DeviceFor(IPAddress.IPv6Loopback, IPAddress.IPv6Loopback) == ClientOrigin.Local,
                "connections from this computer");
            string[] phones = ["192.168.1.15", "192.168.1.16"];
            await using (var session = new TraceSession(dir.FullName))
            {
                foreach (string phone in phones)
                {
                    var request = new Packet { Url = TraceSession.SampleUrl,
                        DeviceId = ClientOrigin.DeviceFor(IPAddress.Parse(phone), proxy) };
                    session.RecordSocket(request, new Packet { Status = 101 }, 1);
                }
                session.Import([new(new Packet { Url = TraceSession.SampleUrl }, new Packet { Status = 200 },
                    DateTimeOffset.UtcNow, 1)], "unknown.har");
                session.Start(0);
                var replay = await session.SendAsync(new Packet { Url = TraceSession.SampleUrl, DeviceId = phones[0] });
                Check(replay.DeviceId == ClientOrigin.Local, "replay comes from this computer");
                await session.StopAsync();
            }
            await using var reopened = new TraceSession(dir.FullName);
            Check(reopened.Snapshot().Select(row => row.DeviceId).SequenceEqual([.. phones, null, ClientOrigin.Local]),
                "two device IDs, HAR and replay survive reopening the journal");
            Console.WriteLine("PASS  Device origins and journal persistence");
        }
        finally { dir.Delete(true); }
    }

    internal static async Task CheckClientTlsFailure()
    {
        var dir = Directory.CreateTempSubdirectory("tracedesk-client-tls-");
        const string host = "phone.example.test";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        async Task<TcpClient> Connect(int port)
        {
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port, token);
                var stream = client.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {host}:8443 HTTP/1.1\r\nHost: {host}:8443\r\n\r\n"), token);
                using var reader = new StreamReader(stream, leaveOpen: true);
                Check((await reader.ReadLineAsync(token))?.Contains("200") == true, "TLS check CONNECT accepted");
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                return client;
            }
            catch { client.Dispose(); throw; }
        }
        try
        {
            await using (var session = new TraceSession(dir.FullName))
            {
                if (session.Certificates.RequiresPassphrase) session.UnlockCertificates(NewTestPassphrase());
                session.SetInspectHost(host, true);
                session.Start(0);
                using (var client = await Connect(session.Port))
                using (var tls = new SslStream(client.GetStream(), false, (_, _, _, _) => false))
                {
                    try
                    {
                        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                            { TargetHost = host, EnabledSslProtocols = SslProtocols.Tls12 }, token);
                        throw new InvalidOperationException("Client should reject the certificate.");
                    }
                    catch (AuthenticationException) { }
                }
                while (!session.Snapshot().Any(row => row.IsTlsFailure)) await Task.Delay(20, token);
                using var stillNegotiating = await Connect(session.Port);
                await session.StopAsync().WaitAsync(token);
            }
            await using var reopened = new TraceSession(dir.FullName);
            var row = reopened.Snapshot().Single();
            Check(row.DeviceId == ClientOrigin.Local && row.IsTlsFailure && !row.IsTunnel && row.Host == host && new Uri(row.Request.Url).Port == 8443 &&
                !string.IsNullOrEmpty(row.TlsError) && row.Request.Method.Length == 0 && row.Response.Status == 0,
                "client handshake failure persists without HTTP metadata; stopping capture adds no failure");
            using var har = new MemoryStream();
            Check(reopened.WriteHar(har) == 1, "HAR reports skipped TLS event");
            using var parsed = System.Text.Json.JsonDocument.Parse(har.ToArray());
            Check(parsed.RootElement.GetProperty("log").GetProperty("entries").GetArrayLength() == 0, "HAR omits TLS events");
            try { CaptureTools.Replay(row, false); }
            catch (InvalidOperationException) { Console.WriteLine("PASS  Client TLS rejection, stop, persistence, HAR and replay"); return; }
            throw new InvalidOperationException("TLS failures must not be replayed.");
        }
        finally { dir.Delete(true); }
    }

    internal static async Task CheckSocketCapture()
    {
        CheckSocketJsonPreview();
        byte[] binary = Enumerable.Range(0, SocketJsonPreview.Limit + 5).Select(i => (byte)i).ToArray();
        byte[] ping = [0x00, 0xFF, 0x01];
        byte[] close = [0x03, 0xE8];
        var directory = Directory.CreateTempSubdirectory("tracedesk-websocket-");
        try
        {
            const string wireUrl = "wss://events.example.test/socket";
            const string burstUrl = "wss://events.example.test/burst";
            const int burstCount = 140;
            await using (var session = new TraceSession(directory.FullName))
            {
                var record = session.RecordSocket(new Packet { Url = wireUrl }, new Packet { Status = 101 }, 0);
                Check(session.Snapshot().Single().Socket?.ConnectionState == SocketConnectionState.Open,
                    "a captured WebSocket starts open");
                foreach (var (direction, masked) in new[] { ("К серверу", true), ("От сервера", false) })
                {
                    using var input = new MemoryStream();
                    using var forwarded = new MemoryStream();
                    WriteFrame(0x81, "hello"u8, input, masked);
                    WriteFrame(0x02, binary.AsSpan(0, 3), input, masked);
                    WriteFrame(0x89, ping, input, masked);
                    WriteFrame(0x80, binary.AsSpan(3), input, masked);
                    WriteFrame(0x8A, ping, input, masked);
                    WriteFrame(0x88, close, input, masked);
                    input.Position = 0;
                    await ProxyTransport.RelayWebSocketFrames(input, forwarded, direction, record, CancellationToken.None);
                    Check(forwarded.ToArray().SequenceEqual(input.ToArray()), "capturing payloads preserves the wire bytes");
                }
                var burst = session.RecordSocket(new Packet { Url = burstUrl }, new Packet { Status = 101 }, 0);
                for (int i = 0; i < burstCount; i++)
                {
                    var body = new byte[SocketJsonPreview.Limit];
                    body[0] = (byte)i;
                    await burst(new(DateTimeOffset.Now, "От сервера", "binary", (ulong)body.Length, body));
                }
                await burst(new(DateTimeOffset.Now, "—", "disconnect", 0, [], "Соединение закрыто"));
                var socket = session.Snapshot().Single(row => row.Request.Url == burstUrl).Socket!;
                Check(socket.ConnectionState == SocketConnectionState.Closed, "the relay disconnect marks the WebSocket closed");
                Check(socket.ReadDelta(-1)!.Value.Total == burstCount + 1, "snapshot flushes queued WebSocket events");
            }
            await using var reopened = new TraceSession(directory.FullName);
            var stored = reopened.Snapshot();
            Check(stored.All(row => row.Socket?.ConnectionState == SocketConnectionState.Closed),
                "reopened journal shows previous live WebSockets as closed");
            var events = stored.Single(row => row.Request.Url == wireUrl).Socket!.ReadSince(-1)!.Value.Messages;
            foreach (string direction in new[] { "К серверу", "От сервера" })
            {
                var saved = events.Where(message => message.Direction == direction).ToArray();
                Check(saved.Select(message => message.Kind).SequenceEqual(["text", "ping", "binary", "pong", "close"]),
                    "control frames are stored separately from fragmented messages");
                Check(saved[0].Content == "hello" && saved[1].Content == "00FF01" && saved[3].Content == "00FF01"
                    && saved[4].Content == "03E8", "text and control frame content can be opened after restarting");
                Check(saved[2].Size == (ulong)binary.Length && saved[2].Detail == "Первые 32 КиБ"
                    && saved[2].Preview.SequenceEqual(binary.Take(SocketJsonPreview.Limit)),
                    "fragmented binary content keeps its original size and the first 32 KiB");
            }
            var retained = stored.Single(row => row.Request.Url == burstUrl).Socket!.ReadDelta(-1)!.Value;
            Check(retained.Total == burstCount + 1 && retained.Dropped == burstCount - 127 && retained.Messages[^1].Kind == "disconnect" &&
                retained.Messages[..^1].Select(message => message.Preview[0]).SequenceEqual(Enumerable.Range(burstCount - 127, 127).Select(i => (byte)i)),
                "batched events retain the byte limit, order and disconnect after reopening");
            Console.WriteLine("PASS WSS payloads: masked and unmasked frames, fragmentation, byte limit and journal reopen");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void WriteFrame(byte flagsAndOpcode, ReadOnlySpan<byte> payload, Stream wire, bool masked)
    {
        wire.WriteByte(flagsAndOpcode);
        int lengthCode = payload.Length <= 125 ? payload.Length : 126;
        wire.WriteByte((byte)(lengthCode | (masked ? 128 : 0)));
        if (lengthCode == 126)
        {
            wire.WriteByte((byte)(payload.Length >> 8));
            wire.WriteByte((byte)payload.Length);
        }
        if (!masked)
        {
            wire.Write(payload);
            return;
        }
        ReadOnlySpan<byte> mask = [0x12, 0x34, 0x56, 0x78];
        wire.Write(mask);
        for (int i = 0; i < payload.Length; i++) wire.WriteByte((byte)(payload[i] ^ mask[i % 4]));
    }

    private sealed class Settings(ProxyProfile value) : IUserProxySettings
    {
        public ProxyProfile Value = value;
        public ProxyProfile Read() => Value;
        public void Write(ProxyProfile state) => Value = state;
    }

    private static void WindowsRecovery(string directory)
    {
        var previous = new ProxyProfile(9, "previous.test:1234", "<local>");
        var settings = new Settings(previous);
        var owner = new WindowsProxy(directory, settings);
        owner.Enable(8888);
        Check(owner.HasRecovery && settings.Value.Server == "127.0.0.1:8888", "save current user proxy profile");
        Check(owner.Restore() && settings.Value == previous && !owner.HasRecovery, "restore on stop");
        owner.Enable(8888);
        var restarted = new WindowsProxy(directory, settings);
        Check(restarted.HasRecovery && restarted.Restore() && settings.Value == previous, "restore after restart");
        owner.Enable(8888);
        var changed = new ProxyProfile(3, "changed.test:2345", "");
        settings.Value = changed;
        Check(!restarted.Restore() && settings.Value == changed && !owner.HasRecovery, "retain externally changed settings");
    }

    private static async Task TlsAndTunnels(string directory)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        using var originCA = new Certificates(Path.Combine(directory, "origin"));
        if (originCA.RequiresPassphrase) originCA.Unlock(NewTestPassphrase());
        string clientDirectory = Path.Combine(directory, "client");
        string passphrase = NewTestPassphrase();
        using var clientCA = CheckPortableAuthority(clientDirectory, passphrase);
        await CheckLocalhostProxy(clientCA, token);
        await CheckNetworkListener(clientCA, token);
        await CheckDelayedBody(clientCA, false);
        await CheckDelayedBody(clientCA, true);
        Console.WriteLine("PASS HTTP response body deadline and caller cancellation");
        using var certificate = originCA.GetServerCertificate("localhost");
        using var externalCertificate = originCA.GetServerCertificate(PreviewHost);
        using var origin = new TcpListener(IPAddress.Loopback, 0);
        origin.Start();
        var originPort = ((IPEndPoint)origin.LocalEndpoint).Port;
        var originTask = RunOrigin(origin, certificate, externalCertificate, token);
        var tunneled = new TaskCompletionSource<(string Host, int Port)>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool inspect = true;
        int captured = 0;
        SocketsHttpHandler CreateUpstream() => new()
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ConnectCallback = async (context, ct) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    Check(context.DnsEndPoint.Host is "localhost" or PreviewHost, "expected test origin");
                    await socket.ConnectAsync(IPAddress.Loopback, context.DnsEndPoint.Port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            },
            SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = Trust(originCA.Root) }
        };
        using var diagnostics = new ConnectionDiagnostics();
        var rules = new RuleEngine(directory);
        await CheckDelayDeadline(clientCA, rules);
        rules.Save(new RuleSet { Delays = [new() { Pattern = $"https://localhost:{originPort}/*", MatchKind = "Mask", DelayMs = 75 }] });
        ProxyTransport? proxy = null;
        using var clientProcess = System.Diagnostics.Process.GetCurrentProcess();
        void CheckSource(string? name) => Check(!OperatingSystem.IsWindows() || name == clientProcess.ProcessName, "local client process");
        try
        {
            proxy = new ProxyTransport(clientCA, _ => inspect, async (packet, ct) =>
            {
                CheckSource(packet.ClientApplication);
                Check(packet.DeviceId == ClientOrigin.Local, "local HTTP origin");
                if (packet.Url == "http://fixture.test/chunk")
                {
                    var reply = new Packet { Status = 200 };
                    using var content = new MemoryStream(packet.Body);
                    await packet.DeliverStream!(reply, content, null, ct);
                    return reply;
                }
                if (packet.Url == "http://other.test/chunk") return new Packet { Status = 200, Body = packet.Body };
                Interlocked.Increment(ref captured);
                packet.Clock = new(diagnostics);
                var result = await rules.ProcessAsync(packet, proxy!.ForwardAsync, _ => { }, ct);
                var timings = packet.Clock.Finish();
                Check(timings.Connection is { TlsUs: > 0, TcpUs: not null } &&
                    timings.Phases.Any(phase => phase.Stage == TimingStage.Delay && phase.Microseconds >= 65000),
                    "TLS, TCP and response delay timings of the local HTTPS origin");
                return result;
            }, (host, port, origin) => _ =>
            {
                CheckSource(origin.Application);
                Check(origin.DeviceId == ClientOrigin.Local, "local CONNECT origin");
                tunneled.TrySetResult((host, port));
            }, CreateUpstream);
            proxy.Start(0);
            await CheckPlainConnections(proxy.Port, token);
            var inspected = await ViaConnect(proxy.Port, originPort, clientCA.Root, token, reuseConnection: true);
            Check(inspected.EndsWith("local-origin") && captured == 2, "two inspected HTTPS requests reach the origin through the same tunnel");
            Console.WriteLine("PASS inspected HTTPS reuses one TLS connection and honors Connection: close");
            var seen=new System.Collections.Concurrent.ConcurrentQueue<string>();
            int opened = 0;
            await using var liveJournal = new TraceSession(Path.Combine(directory, "live-websocket-journal"));
            proxy.SocketOpened += (request, response, elapsed) =>
            {
                Interlocked.Increment(ref opened);
                CheckSource(request.ClientApplication);
                Check(request.DeviceId == ClientOrigin.Local, "local WebSocket origin");
                Check(request.Url.StartsWith("wss://") && request.Method == "GET" && response.Status == 101, "WSS connection metadata");
                var record = liveJournal.RecordSocket(request, response, elapsed);
                return async message =>
                {
                    await record(message);
                    seen.Enqueue(message.Direction + " " + message.Kind + " " + message.Content);
                };
            };
            var echoed=await ViaConnect(proxy.Port,originPort,clientCA.Root,token,true);
            while (!seen.Any(x => x.Contains("disconnect"))) await Task.Delay(10, token);
            Check(opened == 1 && echoed=="ok" && seen.Contains("К серверу text ok") && seen.Contains("От сервера text ok"), "WSS duplex relay grouped under one connection");
            Console.WriteLine("PASS WSS: TLS Upgrade and frame in both directions at loopback origin");
            foreach (bool allowsPreview in new[] { true, false })
            {
                seen.Clear();
                string path = allowsPreview ? "/preview" : "/socket";
                var reply = await ViaConnect(proxy.Port, originPort, clientCA.Root, token, true, PreviewHost, path);
                while (!seen.Any(x => x.Contains("disconnect"))) await Task.Delay(10, token);
                Check(reply == "ok" && seen.Contains("К серверу text ok") && seen.Contains("От сервера text ok"),
                    "external WSS text is recorded with or without the preview response header");
                Check(seen.Count(x => x.Contains(" text ")) == 2, "both external WSS directions recorded");
            }
            Console.WriteLine("PASS external WSS: live outgoing and fragmented incoming messages");
            seen.Clear();
            const string json = """{"type":"custom-event","names":["ABC@XYZ","demo"],"v":0.12345678901234567890,"payload":{"Token":"fixture-only"}}""";
            Check(await ViaConnect(proxy.Port, originPort, clientCA.Root, token, true, PreviewHost, "/socket", json) == json,
                "original JSON is delivered intact to the client");
            while (!seen.Any(x => x.Contains("disconnect"))) await Task.Delay(10, token);
            foreach (var direction in new[] { "К серверу", "От сервера" })
            {
                var prefix = direction + " text ";
                Check(seen.Single(x => x.StartsWith(prefix))[prefix.Length..] == json.Replace("fixture-only", "[скрыто]"),
                    "external JSON without a response header retains original values except Token");
            }
            Check(!seen.Any(x => x.Contains("fixture-only")), "original private string is absent from the journal");
            var liveSockets = liveJournal.Snapshot();
            Check(liveSockets.Length == opened && liveSockets.All(row => row.Socket?.ReadSince(-1) is { } history &&
                history.Messages.Count(message => message.Kind == "text") == 2 && history.Messages[^1].Kind == "disconnect"),
                "the live relay drains both directions and the disconnect into the journal");
            Console.WriteLine("PASS proxy WSS: both live JSON directions on an external hostname without a preview header");
            inspect = false;
            var opaque = await ViaConnect(proxy.Port, originPort, originCA.Root, token);
            Check(opaque.EndsWith("local-origin") && captured == 2, "opaque CONNECT keeps origin identity and body private");
            var tunnel = await tunneled.Task.WaitAsync(token);
            Check(tunnel.Host == "localhost" && tunnel.Port == originPort, "opaque tunnel metadata");

            await using var defaults = new ProxyTransport(clientCA, _ => true, (_, _) => throw new InvalidOperationException(), (_, _, _) => { });
            try
            {
                await defaults.ForwardAsync(new Packet { Method = "GET", Url = $"https://localhost:{originPort}/" }, token);
                throw new InvalidOperationException("Unexpected trust of the test authority");
            }
            catch (HttpRequestException e) when (e.InnerException is AuthenticationException || e.HttpRequestError == HttpRequestError.SecureConnectionError) { }
        }
        finally
        {
            if (proxy is not null) await proxy.DisposeAsync();
            timeout.Cancel();
            origin.Stop();
            try { await originTask; } catch (Exception) when (token.IsCancellationRequested) { }
        }
    }

    private static async Task CheckLocalhostProxy(Certificates certificates, CancellationToken token)
    {
        using var clientProcess = System.Diagnostics.Process.GetCurrentProcess();
        ProxyTransport proxy = null!;
        await using var lifetime = proxy = new ProxyTransport(certificates, _ => false, async (packet, ct) =>
        {
            Check(!OperatingSystem.IsWindows() || packet.ClientApplication == clientProcess.ProcessName, "local proxy client process");
            return await proxy.ForwardAsync(packet, ct);
        }, (_, _, _) => { });
        proxy.Start(0);

        foreach (var address in Socket.OSSupportsIPv6 ? new[] { IPAddress.Loopback, IPAddress.IPv6Loopback } : [IPAddress.Loopback])
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server => server.Listen(address, 0));
            await using var origin = builder.Build();
            origin.MapGet("/", (HttpContext context) =>
            {
                context.Response.Headers.Connection = "close";
                return Results.Text(context.Request.Host.Value);
            });
            await origin.StartAsync(token);
            Uri target = new UriBuilder(origin.Urls.Single()) { Host = "localhost" }.Uri;

            var proxyAddress = new UriBuilder("http", address.ToString(), proxy.Port).Uri;
            using var explicitProxy = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy(proxyAddress) });
            Check(await explicitProxy.GetStringAsync(target, token) == target.Authority,
                $"proxy accepts {address} and forwards localhost to a server listening only on {address}, preserving Host");

            using var namedProxy = new HttpClient(new SocketsHttpHandler { Proxy = new LocalhostProxy(proxy.Port) });
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(1));
            Check(await namedProxy.GetStringAsync(target, deadline.Token) == target.Authority,
                $"a new connection through the named proxy reaches a {address}-only server without a two-second fallback");

            using var self = await namedProxy.GetAsync(proxyAddress, token);
            Check(self.StatusCode == HttpStatusCode.BadRequest, $"proxy rejects requests back to {address} on its own port");
        }
        Console.WriteLine("PASS localhost proxy: IPv4 and IPv6 loopback, hostname preservation and client attribution");
    }

    private static async Task CheckNetworkListener(Certificates certificates, CancellationToken token)
    {
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
            .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
            .Select(item => item.Address)
            .FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(candidate));
        if (address == null)
        {
            Console.WriteLine("SKIP network proxy listener: no non-loopback IPv4 address");
            return;
        }

        using var occupied = new TcpListener(address, 0) { ExclusiveAddressUse = true };
        occupied.Start();
        int port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        await using var proxy = new ProxyTransport(certificates, _ => false,
            (_, _) => Task.FromResult(new Packet { Status = 200 }), (_, _, _) => { });
        try
        {
            proxy.Start(port, address);
            throw new Exception("A proxy started on an occupied network endpoint");
        }
        catch (SocketException) { }
        Check(proxy.Port == 0 && proxy.NetworkAddress == null, "failed network bind leaves capture stopped");
        occupied.Stop();
        proxy.Start(port, address);
        Check(proxy.Port == port && Equals(proxy.NetworkAddress, address), "configured network endpoint");
        await CheckRequest(IPAddress.Loopback, "http://example.test/items", "200");
        await CheckRequest(address, "http://example.test/items", "200");
        await CheckRequest(address, $"http://{address}:{port}/", "400");
        await proxy.StopAsync();
        proxy.Start(port);
        Check(proxy.NetworkAddress == null, "restart in local-only mode");
        await CheckRequest(IPAddress.Loopback, "http://example.test/items", "200");
        Console.WriteLine("PASS network and loopback proxy listeners, startup rollback and local-only restart");

        async Task CheckRequest(IPAddress endpoint, string target, string status)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(endpoint, port, token);
            using var stream = client.GetStream();
            var request = $"GET {target} HTTP/1.1\r\nHost: {new Uri(target).Authority}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), token);
            using var reader = new StreamReader(stream);
            Check((await reader.ReadLineAsync(token))?.StartsWith($"HTTP/1.1 {status} ", StringComparison.Ordinal) == true,
                $"proxy reply from {endpoint}: expected HTTP {status}");
            await reader.ReadToEndAsync(token);
        }
    }

    internal static string NewTestPassphrase() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static Certificates CheckPortableAuthority(string directory, string passphrase)
    {
        string publicCertificate;
        using (var original = new Certificates(directory, requiresPassphrase: true))
        {
            Check(!original.IsReady && !original.HasStoredAuthority, "new portable authority starts locked");
            original.Unlock(passphrase);
            Check(original.IsReady && original.HasStoredAuthority, "portable authority is encrypted on disk");
            string thumbprint;
            using (var first = original.GetServerCertificate("fixture.test")) thumbprint = first.Thumbprint;
            using var cached = original.GetServerCertificate("FIXTURE.test");
            using var other = original.GetServerCertificate("another.test");
            Check(cached.HasPrivateKey && cached.Thumbprint == thumbprint && other.Thumbprint != thumbprint,
                "same host reuses its signing key and disposed caller handles are independent");
            publicCertificate = original.ExportPublicCertificate();
            using var exported = X509Certificate2.CreateFromPem(publicCertificate);
            Check(!exported.HasPrivateKey && exported.Thumbprint == original.Root.Thumbprint, "export only the public CA");
        }

        var reopened = new Certificates(directory, requiresPassphrase: true);
        try
        {
            try
            {
                reopened.Unlock("wrong-" + passphrase);
                throw new Exception("Wrong certificate password was accepted");
            }
            catch (CryptographicException) { }
            Check(!reopened.IsReady, "wrong passphrase leaves the authority locked");
            reopened.Unlock(passphrase);
            Check(reopened.ExportPublicCertificate() == publicCertificate, "same authority after restart");
            Console.WriteLine("PASS HTTPS: encrypted key, wrong passphrase rejected, only public certificate exported.");
            return reopened;
        }
        catch
        {
            reopened.Dispose();
            throw;
        }
    }

    private static async Task RunOrigin(TcpListener origin, X509Certificate2 certificate, X509Certificate2 externalCertificate, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            using var socket = await origin.AcceptTcpClientAsync(token);
            using var tls = new SslStream(socket.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificateSelectionCallback = (_, host) => host == PreviewHost ? externalCertificate : certificate
                }, token);
                var reader = new StreamReader(tls, leaveOpen: true);
                var first=await reader.ReadLineAsync(token);
                while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
                    Check(!line.StartsWith("Sec-WebSocket-Extensions:", StringComparison.OrdinalIgnoreCase), "upstream receives an uncompressed WebSocket offer");
                if(first is "GET /socket HTTP/1.1" or "GET /preview HTTP/1.1")
                {
                    string previewHeader = first == "GET /preview HTTP/1.1" ? "TraceDesk-WebSocket-Preview: allow\r\n" : "";
                    await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\r\n{previewHeader}\r\n"),token);
                    var header = new byte[6];
                    await tls.ReadExactlyAsync(header, token);
                    Check(header[0] == 129 && (header[1] & 128) != 0, "masked client frame");
                    var payload = new byte[header[1] & 127];
                    await tls.ReadExactlyAsync(payload, token);
                    for (int i = 0; i < payload.Length; i++) payload[i] ^= header[2 + i % 4];
                    await tls.WriteAsync(new byte[] { 1, 1, payload[0], 128, (byte)(payload.Length - 1) }, token);
                    await tls.WriteAsync(payload.AsMemory(1), token);
                    continue;
                }
                await tls.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 12\r\nConnection: close\r\n\r\nlocal-origin"u8.ToArray(), token);
                await tls.ShutdownAsync();
            }
            catch (AuthenticationException) { /* The production validation test rejects this private CA. */ }
            catch (IOException) { /* A peer may close after reading the framed response. */ }
        }
    }

    internal static X509ChainPolicy Trust(X509Certificate2 root)
    {
        var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        policy.CustomTrustStore.Add(root);
        return policy;
    }

    private static async Task<string> ViaConnect(int proxyPort, int originPort, X509Certificate2 root, CancellationToken token,
        bool webSocket = false, string host = "localhost", string path = "/socket", string message = "ok", bool reuseConnection = false)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxyPort, token);
        var stream = client.GetStream();
        var authority = $"{host}:{originPort}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n"), token);
        var reader = new StreamReader(stream, leaveOpen: true);
        var status = await reader.ReadLineAsync(token);
        Check(status?.Contains("200") == true, "CONNECT accepted: " + status);
        while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
        using var tls = new SslStream(stream, leaveInnerStreamOpen: true);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host, CertificateChainPolicy = Trust(root) }, token);
        if(webSocket)
        {
            await tls.WriteAsync(Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {authority}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Extensions: permessage-deflate\r\n\r\n"),token);
            var wire=new TransportWire(tls);
            Check((await wire.Line(token)).Contains("101"),"WSS upgrade status");await wire.Headers(token);
            var payload = Encoding.UTF8.GetBytes(message);
            Check(payload.Length is >= 2 and <= 125, "short fixture message");
            await tls.WriteAsync(new byte[] { 129, (byte)(128 + payload.Length), 1, 2, 3, 4 }, token);
            for (int i = 0; i < payload.Length; i++) payload[i] ^= (byte)(1 + i % 4);
            await tls.WriteAsync(payload, token);
            var reply = new byte[payload.Length + 4];
            await wire.ReadExactlyAsync(reply, token);
            return Encoding.UTF8.GetString([reply[2], .. reply.AsSpan(5)]);
        }
        string closeRequest = $"GET / HTTP/1.1\r\nHost: {authority}\r\nConnection: keep-alive, CLOSE\r\n\r\n";
        if (!reuseConnection)
        {
            await tls.WriteAsync(Encoding.ASCII.GetBytes(closeRequest), token);
            return await new StreamReader(tls, leaveOpen: true).ReadToEndAsync(token);
        }

        string firstRequest = $"GET / HTTP/1.1\r\nHost: {authority}\r\n\r\n";
        await tls.WriteAsync(Encoding.ASCII.GetBytes(firstRequest + closeRequest), token);
        var responseWire = new TransportWire(tls);
        Check((await responseWire.Line(token)).Contains("200 OK"), "first response on the inspected TLS connection");
        var firstHeaders = await responseWire.Headers(token);
        Check(TransportWire.Values(firstHeaders, "Connection").Length == 0 &&
            TransportWire.Values(firstHeaders, "Content-Length").SequenceEqual(["12"]), "first response allows reuse and has a framed body");
        var firstBody = new byte[12];
        await responseWire.ReadExactlyAsync(firstBody, token);
        Check(Encoding.ASCII.GetString(firstBody) == "local-origin", "first response body ends before the next response");
        Check((await responseWire.Line(token)).Contains("200 OK"), "second response on the same inspected TLS connection");
        var lastHeaders = await responseWire.Headers(token);
        Check(TransportWire.Values(lastHeaders, "Connection").SequenceEqual(["close"]), "explicit close is honored");
        return await new StreamReader(responseWire, leaveOpen: true).ReadToEndAsync(token);
    }

    private static async Task CheckPlainConnections(int port, CancellationToken token)
    {
        const string first = "POST http://fixture.test/chunk HTTP/1.1\r\nHost: fixture.test\r\nTransfer-Encoding: chunked\r\n\r\n3\r\nabc\r\n0\r\n\r\n";
        foreach (var (version, close) in new[] { ("1.1", "Connection: keep-alive, CLOSE\r\n"),
                     ("1.1", "Proxy-Connection: close\r\n"), ("1.0", "") })
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, token);
            var wire = new TransportWire(client.GetStream());
            var last = $"POST http://other.test/chunk HTTP/{version}\r\nHost: other.test\r\n{close}Content-Length: 3\r\n\r\nxyz";
            await wire.WriteAsync(Encoding.ASCII.GetBytes(first + last), token);
            foreach (string expected in new[] { "abc", "xyz" })
            {
                Check((await wire.Line(token)).Contains("200 OK"), "HTTP response on shared socket");
                var headers = await wire.Headers(token);
                Check(TransportWire.Values(headers, "Connection").Contains("close") == (expected == "xyz"),
                    "only the final response closes the client connection");
                if (expected == "abc")
                    Check(TransportWire.Values(headers, "Transfer-Encoding").SequenceEqual(["chunked"]),
                        "stream of unknown length has chunk framing on a persistent connection");
                Check(Encoding.ASCII.GetString(await wire.ReadBody(headers, token)) == expected, "HTTP body framing");
            }
            Check(await wire.ReadAsync(new byte[1], token) == 0, "client socket closes after final response");
        }
        Console.WriteLine("PASS plain HTTP reuses a socket across origins and honors close and HTTP/1.0");
    }

    private static void Check(bool ok, string feature)
    {
        if (!ok) throw new InvalidOperationException("Transport check failed: " + feature);
    }
}
