using System.Net;
using System.Security.Cryptography.X509Certificates;
using TraceDesk.Core;

if (args.Contains("--benchmark-timings")) { await TimingBenchmark.Run(args.Contains("--forward-only"), args.Contains("--tls")); return; }
if (args.Contains("--verify-timings")) { await TimingBenchmark.CheckRequestTimings(); return; }
if (args.Contains("--benchmark-http-keepalive")) { await TimingBenchmark.CheckKeepAliveLoad(); return; }
if (args.Contains("--verify-repeat-intervals")) { await RequestRepeatChecks.Run(); return; }
if (args.Contains("--verify-journal")) { await DiskJournalChecks.Run(); return; }
if (args.Contains("--verify-har-curl")) { await HarCurlChecks.Run(); return; }
if (args.Contains("--verify-websocket")) { await TransportChecks.CheckSocketCapture(); return; }
if (args.Contains("--verify-client-tls")) { await TransportChecks.CheckClientTlsFailure(); return; }
if (args.Contains("--verify-https")) { await TransportChecks.RunAsync(); return; }
if (args.Contains("--verify-phone-certificate")) { await SessionChecks.CheckPhoneCertificate(); return; }
if (args.Contains("--verify-system-proxy")) { SystemProxyChecks.Run(); return; }
if (args.Contains("--verify-mcp")) { await McpChecks.RunAsync(); return; }
if (args.Contains("--verify-builder")) { await ScriptBuilderChecks.RunAsync(); return; }
if (args.Contains("--verify-cache")) { await CacheBypassChecks.RunAsync(); return; }
bool verify = args.Contains("--verify");
if (verify)
{
    await HarCurlChecks.Run();
    await RequestRepeatChecks.Run();
    await TimingBenchmark.CheckRequestTimings();
    await RulesChecks.RunAsync();
    await CacheBypassChecks.RunAsync();
    await ScriptBuilderChecks.RunAsync();
    await McpChecks.RunAsync();
    await TransportChecks.RunAsync();
    await SessionChecks.CheckPhoneCertificate();
    SystemProxyChecks.Run();
    Console.WriteLine("PASS  HTTP/1.1, CONNECT, selected-host TLS, upstream trust and proxy recovery");
}

bool temporary = verify || !OperatingSystem.IsWindows();
string dataDir = temporary
    ? Path.Combine(Path.GetTempPath(), "TraceDesk-fixture-" + Guid.NewGuid().ToString("N"))
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraceDesk-Fixture");
Directory.CreateDirectory(dataDir);
using var fixtureCa = new Certificates(Path.Combine(dataDir,"certs"));
if (fixtureCa.RequiresPassphrase) fixtureCa.Unlock(TransportChecks.NewTestPassphrase());
using var cert = fixtureCa.GetServerCertificate("localhost");
string caPath = Path.Combine(dataDir, "fixture-root.cer");
File.WriteAllBytes(caPath, fixtureCa.Root.Export(X509ContentType.Cert));
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(IPAddress.Loopback, verify ? 0 : 18761);
    k.Listen(IPAddress.Loopback, verify ? 0 : 18762, endpoint => endpoint.UseHttps(cert));
    if (verify) k.Listen(IPAddress.Loopback, 0);
});
await using var app = builder.Build();
app.MapGet("/items", () => Results.Json(new { items = new[] { new { id = 1, status = "ok" }, new { id = 2, status = "error" } } }));
app.MapGet("/private", (HttpContext c) =>
{
    c.Response.Headers.Append("Set-Cookie", "demo=fixture-response; Path=/; HttpOnly");
    return c.Request.Headers.Authorization == "Bearer fixture" && c.Request.Cookies["sid"] == "fixture"
        ? Results.Json(new { ok = true }) : Results.Unauthorized();
});
app.MapGet("/redirect", (HttpContext c) => Results.Redirect($"http://localhost:{c.Connection.LocalPort}/private"));
if (verify)
    app.MapGet("/connection-id", (HttpContext c) => c.Connection.Id);
if (verify)
    app.MapGet("/redirect-port", (HttpContext c) => Results.Redirect(
        app.Urls.Single(u => u.StartsWith("http://") && new Uri(u).Port != c.Connection.LocalPort) + "/private"));
app.MapMethods("/echo", ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD"], async (HttpContext c) =>
{
    using var reader = new StreamReader(c.Request.Body);
    return Results.Json(new { method = c.Request.Method, query = c.Request.QueryString.Value,
        field = c.Request.Headers["X-Trace-Test"].ToString(), body = await reader.ReadToEndAsync() });
});
var allowRemainingBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
if (verify)
    app.MapGet("/stream-check", async (HttpContext context) =>
    {
        context.Response.ContentLength = 2 * JournalLimits.MiB;
        await context.Response.Body.WriteAsync("stream"u8.ToArray());
        await context.Response.Body.FlushAsync();
        await allowRemainingBody.Task.WaitAsync(TimeSpan.FromSeconds(10), context.RequestAborted);
        await context.Response.Body.WriteAsync(new byte[2 * JournalLimits.MiB - 6]);
    });
var interruptBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var delayResponseSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
if (verify)
    app.MapGet("/delay-stop", async (HttpContext context) =>
    {
        await context.Response.WriteAsync("origin");
        await context.Response.CompleteAsync();
        delayResponseSent.TrySetResult();
    });
if (verify)
    app.MapGet("/partial-stream", async (HttpContext context) =>
    {
        context.Response.ContentLength = 12;
        await context.Response.Body.WriteAsync("part"u8.ToArray());
        await context.Response.Body.FlushAsync();
        await interruptBody.Task.WaitAsync(TimeSpan.FromSeconds(10), context.RequestAborted);
        context.Abort();
    });
await app.StartAsync();
Console.WriteLine("Fixture " + string.Join("  ",app.Urls));
if (verify)
{
    try
    {
        await SessionChecks.CheckHostFilterAsync(app.Urls.Single(u => u.StartsWith("https://")), fixtureCa.Root, dataDir);
        await SessionChecks.RunAsync(app.Urls.First(u => u.StartsWith("http://")), dataDir, allowRemainingBody, interruptBody);
        await SessionChecks.CheckDelayMatching(app.Urls.First(u => u.StartsWith("http://")), dataDir, delayResponseSent.Task);
    }
    finally
    {
        await app.StopAsync();
        Directory.Delete(dataDir, true);
    }
}
else
{
    Console.WriteLine("Тестовый сертификат для проверки HTTPS вручную: " + caPath);
    try { await app.WaitForShutdownAsync(); }
    finally { if (temporary) Directory.Delete(dataDir, true); }
}
