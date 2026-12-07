using System.Diagnostics;
using System.Net;
using TraceDesk.Core;

internal static class TimingBenchmark
{
    private const int Parallelism = 16, Count = 256, Warmup = 48;
    private static readonly byte[] Payload = new byte[2048];

    private sealed class LocalProxy(Uri address) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri GetProxy(Uri destination) => address;
        public bool IsBypassed(Uri host) => false;
    }

    internal static async Task Run(bool forwardOnly, bool tls)
    {
        if (!tls) { await RunOrigin(forwardOnly, null); return; }
        var keys = Directory.CreateTempSubdirectory("TraceDesk-timing-tls-");
        try
        {
            using var ca = new Certificates(keys.FullName);
            if (ca.RequiresPassphrase) ca.Unlock(TransportChecks.NewTestPassphrase());
            await RunOrigin(forwardOnly, ca);
        }
        finally { keys.Delete(true); }
    }

    internal static Task CheckKeepAliveLoad() => RunOrigin(false, null, basicOnly: true);

    private static async Task RunOrigin(bool forwardOnly, Certificates? ca, bool basicOnly = false)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // Use the preferred loopback family of this host to avoid IPv6-to-IPv4 retries on cold connections.
        var loopback = (await Dns.GetHostAddressesAsync("localhost")).First(IPAddress.IsLoopback);
        using var cert = ca?.GetServerCertificate("localhost");
        builder.WebHost.ConfigureKestrel(k => k.Listen(loopback, 0, ep => { if (cert != null) ep.UseHttps(cert); }));
        await using var app = builder.Build();
        app.MapGet("/{kind}", (HttpContext context, string kind) =>
        {
            if (context.Request.Headers.ContainsKey("traceparent")) return Results.BadRequest();
            if (kind == "cold") context.Response.Headers.Connection = "close";
            return Results.Bytes(Payload);
        });
        await app.StartAsync();
        var origin = new UriBuilder(app.Urls.Single()) { Host = "localhost" }.Uri;
        foreach (string kind in new[] { "warm", "cold" })
        {
            if (basicOnly)
            {
                await Measure(new(origin, kind), TimingMode.Basic, 0, false, null);
                continue;
            }
            for (int round = 0; round < 3; round++)
                for (int index = 0; index < 3; index++)
                    await Measure(new(origin, kind), (TimingMode)((round + index) % 3), round, forwardOnly, ca);
        }
        if (basicOnly) await CheckJournalBurst(new(origin, "warm"));
    }

    private static async Task CheckJournalBurst(Uri origin)
    {
        var profile = Directory.CreateTempSubdirectory("TraceDesk-journal-burst-");
        try
        {
            await using var session = new TraceSession(profile.FullName);
            session.Start(0);
            int connections = 0;
            using var client = new HttpClient(new SocketsHttpHandler
            {
                Proxy = new LocalProxy(new Uri($"http://127.0.0.1:{session.Port}")),
                MaxConnectionsPerServer = 1,
                ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator(),
                PlaintextStreamFilter = (context, _) =>
                {
                    Interlocked.Increment(ref connections);
                    return ValueTask.FromResult(context.PlaintextStream);
                }
            });
            var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var resume = new ManualResetEventSlim();
            session.Recorded += _ =>
            {
                if (paused.TrySetResult()) resume.Wait();
            };

            const int burstCount = 32;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                for (int i = 0; i < burstCount; i++)
                {
                    var body = await client.GetByteArrayAsync(origin, deadline.Token);
                    if (body.Length != Payload.Length) throw new Exception("Incomplete proxy response during the journal burst.");
                    if (i == 0) await paused.Task.WaitAsync(deadline.Token);
                }
                if (connections != 1) throw new Exception("The journal burst did not reuse one client connection.");
            }
            finally { resume.Set(); }

            await session.StopAsync();
            if (session.Snapshot().Length != burstCount) throw new Exception("Missing proxy records after the journal burst.");
            Console.WriteLine($"PASS journal burst: {burstCount} responses on one connection while the journal writer was paused, all records saved.");
        }
        finally { profile.Delete(true); }
    }

    private static async Task Measure(Uri uri, TimingMode mode, int round, bool forwardOnly, Certificates? ca)
    {
        var profile = Directory.CreateTempSubdirectory("TraceDesk-timing-");
        try
        {
            await using (var session = new TraceSession(profile.FullName))
            {
                if (session.Timings != TimingMode.Basic) throw new Exception("Unexpected default timing mode.");
                session.Timings = ca == null ? mode : TimingMode.Off;
                using var diagnostics = ca != null && mode == TimingMode.Diagnostic ? new ConnectionDiagnostics() : null;
                await using var secure = ca == null ? null : new ProxyTransport(ca, _ => false,
                    (_, _) => throw new NotSupportedException(), (_, _, _) => throw new NotSupportedException(),
                    new SocketsHttpHandler { UseProxy = false, SslOptions = new() { CertificateChainPolicy = TransportChecks.Trust(ca.Root) },
                        ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator() });
                session.Start(0);
                int connections = 0;
                using var client = new HttpClient(new SocketsHttpHandler
                {
                    Proxy = new LocalProxy(new Uri($"http://127.0.0.1:{session.Port}")),
                    MaxConnectionsPerServer = Parallelism,
                    PlaintextStreamFilter = (context, _) =>
                    {
                        Interlocked.Increment(ref connections);
                        return ValueTask.FromResult(context.PlaintextStream);
                    },
                    ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator()
                });
                var latencies = new double[Count];
                async Task Batch(int count, bool measured)
                {
                    await Parallel.ForAsync(0, count, new ParallelOptions { MaxDegreeOfParallelism = Parallelism }, async (i, ct) =>
                    {
                        long start = Stopwatch.GetTimestamp();
                        byte[] result;
                        if (secure != null)
                        {
                            var packet = new Packet { Url = uri.AbsoluteUri, Method = "GET",
                                Clock = mode == TimingMode.Off ? null : new(diagnostics) };
                            result = (await secure.ForwardAsync(packet, ct)).Body;
                            var connection = packet.Clock?.Finish().Connection;
                            if (mode == TimingMode.Diagnostic && connection is not ({ AlreadyOpen: true } or { TlsUs: > 0 }))
                                throw new Exception("Missing TLS connection timing.");
                        }
                        else if (forwardOnly)
                            result = (await session.SendAsync(new Packet { Method = "GET", Url = uri.AbsoluteUri }, token: ct)).Response.Body;
                        else result = await client.GetByteArrayAsync(uri, ct);
                        if (measured) latencies[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        if (result.Length != Payload.Length) throw new Exception("Incomplete proxy response.");
                    });
                }
                await Batch(Warmup, false);
                session.Snapshot();
                int warmed = connections;
                var wall = Stopwatch.StartNew();
                await Batch(Count, true);
                wall.Stop();
                Array.Sort(latencies);
                Console.WriteLine(FormattableString.Invariant(
                    $"{uri.AbsolutePath} {mode} round={round+1} requests/s={Count/wall.Elapsed.TotalSeconds:F1} p50={latencies[Count/2]:F2} p95={latencies[(int)Math.Ceiling(Count*.95)-1]:F2}"));
                if (!forwardOnly && secure == null)
                    Console.WriteLine($"Client-proxy connections: {warmed} during warmup, {connections - warmed} opened for {Count} measured requests.");
                if (secure != null) return;
                Validate(session.Snapshot(), mode, uri.AbsolutePath);
            }
            await using var reopened = new TraceSession(profile.FullName);
            Validate(reopened.Snapshot(), mode, uri.AbsolutePath);
        }
        finally { profile.Delete(true); }
    }

    private static void Validate(Exchange[] rows, TimingMode mode, string path)
    {
        if (rows.Length != Count + Warmup) throw new Exception($"Missing proxy records: {rows.Length}.");
        foreach (var row in rows)
        {
            if (row.Response.Status != 200) throw new Exception("Failed proxy exchange.");
            if (mode == TimingMode.Off && row.Timings != null) throw new Exception("Disabled timings were recorded.");
            if (mode == TimingMode.Off) continue;
            var timing = row.Timings ?? throw new Exception("Missing timing record.");
            if (!timing.Phases.Any(p => p.Stage == TimingStage.Headers) || !timing.Phases.Any(p => p.Stage == TimingStage.Body))
                throw new Exception("Missing HTTP phases.");
            if (timing.Diagnostic != (mode == TimingMode.Diagnostic) || (mode == TimingMode.Basic && timing.Connection != null))
                throw new Exception("Wrong diagnostic mode.");
        }
        if (mode != TimingMode.Diagnostic) return;
        var connections = rows.Select(r => r.Timings!.Connection).ToArray();
        if (connections.Any(c => c == null || c.TlsUs != null) ||
            !connections.Any(c => c is { AlreadyOpen: false, TcpUs: not null, DnsUs: not null }) ||
            (path == "/warm" && !connections.Any(c => c!.AlreadyOpen)) ||
            (path == "/cold" && connections.Any(c => c!.AlreadyOpen)))
            throw new Exception($"Incorrect connection attribution. linked={connections.Count(c=>c!=null)}, fresh={connections.Count(c=>c is {AlreadyOpen:false})}, tcp={connections.Count(c=>c?.TcpUs!=null)}, dns={connections.Count(c=>c?.DnsUs!=null)}.");
    }
}
