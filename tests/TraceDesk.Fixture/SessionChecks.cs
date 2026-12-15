using System.Diagnostics;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using TraceDesk.Core;

internal static class SessionChecks
{
    public static async Task CheckPhoneCertificate()
    {
        var directory = Directory.CreateTempSubdirectory("tracedesk-phone-certificate-");
        try
        {
            await using var session = new TraceSession(directory.FullName);
            session.Start(0);
            using var phone = new HttpClient(new SocketsHttpHandler { Proxy = new AlwaysProxy(session.Port) })
                { Timeout = TimeSpan.FromSeconds(10) };
            const string page = TraceSession.PhoneCertificateUrl;
            const string certificate = page + "/TraceDesk-HTTPS.crt";
            const string profile = page + "/TraceDesk-HTTPS.mobileconfig";
            using var unavailable = await phone.GetAsync(page);
            Require(unavailable.StatusCode == HttpStatusCode.ServiceUnavailable && !session.Certificates.HasStoredAuthority,
                "the phone URL cannot create a certificate authority");
            if (session.Certificates.RequiresPassphrase) session.UnlockCertificates(TransportChecks.NewTestPassphrase());
            byte[] expected = session.Certificates.Root.RawData;
            session.Rules.SaveMap(new MapRule { Method = "GET", Host = "tracedesk.test", Path = "/certificate", Status = 422 },
                "not the certificate page"u8.ToArray());
            using var landing = await phone.GetAsync(page);
            string html = await landing.Content.ReadAsStringAsync();
            Require(landing.IsSuccessStatusCode && landing.Headers.CacheControl?.NoStore == true &&
                html.Contains("TraceDesk-HTTPS.crt") && html.Contains("TraceDesk-HTTPS.mobileconfig"),
                "the local page offers both downloads and is independent of override rules");
            using var android = await phone.GetAsync(certificate);
            using var root = X509CertificateLoader.LoadCertificate(await android.Content.ReadAsByteArrayAsync());
            Require(android.Content.Headers.ContentType?.MediaType == "application/x-x509-ca-cert" &&
                root.RawData.SequenceEqual(expected) && !root.HasPrivateKey, "Android receives the public root certificate");
            using var apple = await phone.GetAsync(profile);
            var plist = XDocument.Parse(await apple.Content.ReadAsStringAsync());
            var payload = plist.Root?.Element("dict")?.Element("array")?.Elements("dict").Single();
            Require(apple.Content.Headers.ContentType?.MediaType == "application/x-apple-aspen-config" &&
                payload?.Elements("string").Any(item => item.Value == "com.apple.security.root") == true &&
                Convert.FromBase64String(payload.Element("data")!.Value).SequenceEqual(expected),
                "iPhone gets a profile containing only the public root certificate payload");
            using var head = new HttpRequestMessage(HttpMethod.Head, certificate);
            using var headers = await phone.SendAsync(head);
            Require(headers.IsSuccessStatusCode && headers.Content.Headers.ContentLength == expected.Length &&
                (await headers.Content.ReadAsByteArrayAsync()).Length == 0, "HEAD provides download headers without a body");
            using var post = await phone.PostAsync(page, null);
            Require(post.StatusCode == HttpStatusCode.MethodNotAllowed, "other methods cannot use the certificate route");
            Console.WriteLine("PASS phone certificate page, Android CRT and iPhone configuration profile via the proxy");
        }
        finally { directory.Delete(recursive: true); }
    }

    public static async Task CheckHostFilterAsync(string origin, X509Certificate2 originRoot, string directory)
    {
        string hostDirectory = Path.Combine(directory, "host-filter");
        Directory.CreateDirectory(hostDirectory);
        File.WriteAllText(Path.Combine(hostDirectory, "https-hosts.json"), """["тест.example"]""");
        await using var session = new TraceSession(hostDirectory);
        Require(session.InspectHosts.Contains("xn--e1aybc.example"), "normalize saved HTTPS host names");
        session.IncludeInJournal = _ => false;
        session.SetInspectHosts(["localhost", "LOCALHOST", "тест.example"]);
        Require(session.InspectHosts.SetEquals(["localhost", "xn--e1aybc.example"]), "HTTPS hosts are normalized and deduplicated");
        try
        {
            session.SetInspectHosts(["other.test", "https://localhost/path"]);
            throw new InvalidOperationException("An invalid HTTPS host was accepted");
        }
        catch (ArgumentException) { }
        Require(session.InspectHosts.Contains("localhost") && !session.InspectHosts.Contains("other.test"), "invalid host list is rejected as a whole");
        session.SetInspectHosts(["localhost"]);
        session.Rules.SaveMap(new MapRule { Method = "GET", Host = "localhost", Path = "/connection-id", Status = 200 },
            "inspected"u8.ToArray());
        session.Start(0);
        if (session.Certificates.RequiresPassphrase) session.UnlockCertificates(TransportChecks.NewTestPassphrase());
        var trust = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        trust.CustomTrustStore.Add(originRoot);
        trust.CustomTrustStore.Add(session.Certificates.Root);
        using var http = new HttpClient(new SocketsHttpHandler
        {
            Proxy = new AlwaysProxy(session.Port), SslOptions = new() { CertificateChainPolicy = trust }
        }) { Timeout = TimeSpan.FromSeconds(10) };
        var url = new UriBuilder(origin) { Host = "localhost", Path = "/connection-id" }.Uri;
        string before = await http.GetStringAsync(url);
        session.IncludeInJournal = host => host == "other.test";
        Require(await http.GetStringAsync(url) == before && session.Snapshot().Length == 0,
            "unchanged capture mode preserves the existing HTTPS connection");
        session.IncludeInJournal = host => host == "localhost";
        Require(await http.GetStringAsync(url) == "inspected" && session.Snapshot().Count(x => x.Request.Method == "GET") == 1,
            "same client reconnects and records first HTTPS GET after host filter change");
        Console.WriteLine("PASS  HTTPS keep-alive, selective filter change and reconnect");
    }

    public static async Task RunAsync(string origin, string directory, TaskCompletionSource releaseBody, TaskCompletionSource interruptBody)
    {
        await CheckClientAndSaveRules(origin, directory, releaseBody, interruptBody);
        await CheckRestoredRules(origin, directory);
    }

    internal static async Task CheckDelayMatching(string origin, string directory, Task originReplied)
    {
        await using var session = new TraceSession(Path.Combine(directory, "delays"));
        session.Start(0);
        var rules = new RuleSet { Delays = [
            new() { Method = "POST", Pattern = origin + "/*", MatchKind = "Mask", DelayMs = 60000 },
            new() { Pattern = origin + "/private", Enabled = false, DelayMs = 60000 },
            new() { Pattern = origin + "/private", Method = "GET", Name = "selected", DelayMs = 100 },
            new() { Pattern = ".*", MatchKind = "Regex", DelayMs = 60000 }
        ] };
        session.Rules.Save(rules);
        async Task<Exchange> Get(string url) => await session.SendAsync(new Packet { Url = url }).WaitAsync(TimeSpan.FromSeconds(4));
        var first = await Get(origin + "/private");
        Require(first.Response.Status == 401 && first.Response.Headers.Any(h => h.Name == "Set-Cookie") &&
            first.Note.Contains("selected") && first.Timings!.Phases.Single(p => p.Stage == TimingStage.Delay).Microseconds >= 90000,
            "first enabled matching delay retains the real server error and its headers");
        var example = await Get(TraceSession.SampleUrl);
        var cert = await Get(TraceSession.PhoneCertificateUrl);
        var failed = await Get("http://127.0.0.1:0/unreachable");
        Require(failed.Response.Status == 502 && new[] { example, cert, failed }.All(row => !row.AppliedTools.Contains("Задержка")),
            "local diagnostics, certificate downloads and proxy-generated failures skip delay");
        session.Rules.SaveMap(new MapRule { Pattern = origin + "/mock", Status = 203 }, [0, 255, 13]);
        var mapped = await Get(origin + "/mock");
        Require(mapped.Response.Status == 203 && mapped.Response.Body.AsSpan().SequenceEqual(new byte[] { 0, 255, 13 }) &&
            !mapped.AppliedTools.Contains("Задержка"), "Map Local skips matching response delays");

        rules = session.Rules.Read();
        rules.Delays[2].DelayMs = 0;
        session.Rules.Save(rules);
        Require(!(await Get(origin + "/private")).AppliedTools.Contains("Задержка"), "a zero first match has no delay");
        rules.DelaysEnabled = false;
        session.Rules.Save(rules);
        Require(!(await Get(origin + "/items")).AppliedTools.Contains("Задержка"), "the global delay switch bypasses all rules");

        rules.DelaysEnabled = true;
        session.Rules.Save(rules);
        using var client = new HttpClient(new SocketsHttpHandler { Proxy = new AlwaysProxy(session.Port) });
        var pending = client.GetAsync(origin + "/delay-stop", HttpCompletionOption.ResponseHeadersRead);
        await originReplied.WaitAsync(TimeSpan.FromSeconds(4));
        using var other = await client.GetAsync(origin + "/private").WaitAsync(TimeSpan.FromSeconds(4));
        Require(other.StatusCode == HttpStatusCode.Unauthorized && !pending.IsCompleted,
            "a separate connection completes while the matched response waits after the origin replies");
        await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(4));
        try { using var unexpected = await pending; throw new InvalidOperationException("The stopped proxy delivered the delayed response."); }
        catch (HttpRequestException) { }
        var stopped = session.Snapshot().Single(row => row.Request.Url == origin + "/delay-stop");
        Require(stopped.Response.Status == 499 && stopped.AppliedTools.Contains("Задержка"), "stopping capture cancels the 60-second pause");
        Console.WriteLine("PASS  Real response delays, first matching URL/method, synthetic bypass, independent requests and capture stop");
    }

    private static async Task CheckClientAndSaveRules(string origin, string directory, TaskCompletionSource releaseBody, TaskCompletionSource interruptBody)
    {
        await using var session = new TraceSession(directory);
        session.Start(0);
        int originalPort = session.Port;
        using var http = new HttpClient(new SocketsHttpHandler {
            UseProxy = true, Proxy = new AlwaysProxy(session.Port), UseCookies = false, AllowAutoRedirect = false
        }) { Timeout = TimeSpan.FromSeconds(12) };
        session.Rules.Save(new RuleSet
        {
            Delays = [new() { Pattern = origin + "/stream-check", DelayMs = 200 }],
            Scripts =
            [
                new() { Name = "native request", Pattern = origin + "/stream-check", RequestCode = "return message;", ResponseCode = " \n" },
                new() { Name = "Proxyman request", Pattern = origin + "/partial-stream", Format = ScriptRule.ProxymanFormat,
                    ProxymanResponse = false, ProxymanCode = "function onRequest(context, url, request) { return request; }" },
                new() { Pattern = origin + "/items?script=native", ResponseCode = "message.body = 'native response';" },
                new() { Pattern = origin + "/items?script=proxyman", Format = ScriptRule.ProxymanFormat, ProxymanRequest = false,
                    ProxymanCode = "function onResponse(context, url, request, response) { response.statusCode = 202; return response; }" }
            ]
        });
        var headersTimer = Stopwatch.StartNew();
        using (var streamed = await http.GetAsync(origin + "/stream-check", HttpCompletionOption.ResponseHeadersRead))
        {
            Require(headersTimer.ElapsedMilliseconds >= 180 && streamed.StatusCode == HttpStatusCode.OK &&
                streamed.Content.Headers.ContentLength == 2 * JournalLimits.MiB, "response headers reach the client after the delay");
            using var stream = await streamed.Content.ReadAsStreamAsync();
            var firstBytes = new byte[6];
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await stream.ReadExactlyAsync(firstBytes, deadline.Token);
                Require(firstBytes.SequenceEqual("stream"u8.ToArray()), "first bytes before upstream completes");
                session.ConfigureJournal(session.JournalLimits with { BodyMebibytes = 2 });
            }
            finally { releaseBody.TrySetResult(); }
            using var rest = new MemoryStream();
            await stream.CopyToAsync(rest);
            Require(rest.Length + 6 == 2 * JournalLimits.MiB, "full response delivered");
        }
        string largeText = new string('a', JournalLimits.MiB) + "tail";
        using var content = new StringContent(largeText, Encoding.UTF8, "text/plain");
        using var echoed = await http.PostAsync(origin + "/echo?large", content);
        string largeEcho = await echoed.Content.ReadAsStringAsync();
        Require(largeEcho.Contains(largeText), "large request and response reach their destinations");
        using (var partial = await http.GetAsync(origin + "/partial-stream", HttpCompletionOption.ResponseHeadersRead))
        {
            using var stream = await partial.Content.ReadAsStreamAsync();
            var prefix = new byte[4];
            try { await stream.ReadExactlyAsync(prefix); }
            finally { interruptBody.TrySetResult(); }
            Require(partial.StatusCode == HttpStatusCode.OK && prefix.SequenceEqual("part"u8.ToArray()), "partial response reached client");
            try { await stream.CopyToAsync(Stream.Null); }
            catch (IOException) { }
        }
        using (var native = await http.GetAsync(origin + "/items?script=native"))
            Require(await native.Content.ReadAsStringAsync() == "native response", "native response script edits what the client receives");
        using (var proxyman = await http.GetAsync(origin + "/items?script=proxyman"))
            Require(proxyman.StatusCode == HttpStatusCode.Accepted, "Proxyman response script edits the client status");
        await session.StopAsync();
        var interrupted = session.Snapshot().Single(row => row.Path == "/partial-stream");
        Require(interrupted.Response.Status == 200 && interrupted.Response.ResponseHeadersSent == true &&
            interrupted.Response.TransferError != null && interrupted.ResponseBytes == 4 && interrupted.Response.Text == "part",
            "journal preserves delivered status, bytes and error after interruption");
        var raw = HttpInspectorData.RawMessage(interrupted, response: true);
        Require(raw.Message.Contains("Content-Length: 12\r\n") && raw.Note.Contains("Передача прервана"),
            "raw view preserves the header sent before interruption");
        var captured = session.Snapshot().Single(row => row.Path == "/stream-check");
        Require(captured.AppliedTools.Contains("Задержка") && captured.Timings!.Phases.Single(p => p.Stage == TimingStage.Delay).Microseconds >= 180000,
            "response delay is recorded separately while preserving streaming");
        Require(captured.ResponseBytes == 2 * JournalLimits.MiB && captured.Response.Body.Length == JournalLimits.MiB &&
            captured.ResponseTruncated, "streaming capture keeps the original limit when settings change during delivery");
        var large = session.Snapshot().Single(row => row.Request.Url == origin + "/echo?large");
        Require(!large.RequestTruncated && !large.ResponseTruncated && large.Request.Text == largeText &&
            large.IncomingRequest!.Body.AsSpan().SequenceEqual(large.Request.Body) && large.Response.Text == largeEcho,
            "new limit applies independently to both sides of the next exchange without restarting capture");
        session.ConfigureJournal(session.JournalLimits with { BodyMebibytes = 1 });
        Require(captured.Note.Contains("Скрипт (Request): native request") && interrupted.Note.Contains("Скрипт (Request): Proxyman request"),
            "both request handlers ran before proxying the streamed responses");
        Console.WriteLine("PASS  Native and Proxyman request-only scripts stream responses, response handlers still edit them");
        session.Start(originalPort);
        var original = new Packet { Url = origin + "/private", Headers = [new("Authorization","Bearer fixture"),new("Cookie","sid=fixture")] };
        var authorized = await session.SendAsync(original);
        Require(authorized.Response.Status == 200, "исходная авторизация");
        var plain = await session.SendAsync(CaptureTools.Replay(authorized,false),authorized.Id);
        var replay = await session.SendAsync(CaptureTools.Replay(authorized,true),authorized.Id);
        Require(plain.Response.Status == 401 && replay.Response.Status == 200 && replay.ParentId == authorized.Id, "повтор с авторизацией");
        string exported = CaptureTools.Har([authorized]);
        using var har = JsonDocument.Parse(exported);
        var entry = har.RootElement.GetProperty("log").GetProperty("entries")[0];
        Require(!exported.Contains("Bearer fixture") && !exported.Contains("sid=fixture") && !exported.Contains("fixture-response")
            && entry.GetProperty("request").GetProperty("cookies")[0].GetProperty("value").GetString() == "[REDACTED]"
            && entry.GetProperty("response").GetProperty("cookies")[0].GetProperty("value").GetString() == "[REDACTED]"
            && authorized.Request.Headers.Any(h=>h.Value=="Bearer fixture"), "HAR и исходные значения");
        var redirect = original.Clone();
        redirect.Url = origin + "/redirect";
        var redirected = await session.SendAsync(redirect);
        Require(redirected.Response.Status == 401 && !redirected.Request.Headers.Any(h=>CaptureTools.IsCredential(h.Name)), "перенаправление на другой хост");
        redirect.Url = origin + "/redirect-port";
        var otherPort = await session.SendAsync(redirect);
        Require(otherPort.Response.Status == 401 && !otherPort.Request.Headers.Any(h=>CaptureTools.IsCredential(h.Name)), "перенаправление на другой порт");
        foreach (var other in new[] { origin.Replace("http:","https:"), "http://localhost:1", "http://127.0.0.1:1" })
            Require(!CaptureTools.SameOrigin(origin,other), "изменение origin");
        Console.WriteLine("PASS  Replay, credential opt-in, redirect and HAR");

        var rules = session.Rules.Read();
        rules.Breakpoints = [new() { Method="POST", Host="127.0.0.1", Path="/echo", Stage="Both" }];
        session.Rules.Save(rules);
        var wire = http.PostAsync(origin + "/echo?q=1", new StringContent("original",Encoding.UTF8,"text/plain"));
        var pause = await AwaitPause(session,"Request");
        Require((await http.GetAsync(origin + "/items")).StatusCode == HttpStatusCode.OK,"очередь блокирует другой запрос");
        var change = pause.Message;
        change.Method = "PATCH";
        change.Url = origin + "/echo?q=2";
        change.Headers.Add(new("X-Trace-Test","changed"));
        change.Text = "edited ' UTF-8 тест";
        // Match the response breakpoint after the request mutation.
        rules.Breakpoints[0].Method = "ANY";
        // The active request uses a snapshot, so register subsequent passes separately below.
        pause.Continue(change);
        using var first = await wire;
        Require((await first.Content.ReadAsStringAsync()).Contains("PATCH"), "изменённый метод дошёл до сервера");
        session.Rules.Save(rules);
        var actual = session.Snapshot().Last(x => x.Request.Method=="PATCH");
        var overtaking = session.Snapshot().Last(x => x.Request.Url == origin + "/items");
        var latest = session.IdPage(long.MaxValue, 1).Single();
        Require(latest.Id == overtaking.Id && session.IdPage(latest.Id, 1).Single().Id == actual.Id,
            "descending cursor preserves requests that finished out of order");
        Require(actual.Id < overtaking.Id && actual.Started <= overtaking.Started, "номер присваивается при начале обмена, в том числе при паузе");
        Require(actual.Request.Url.EndsWith("?q=2") && actual.Request.Text == change.Text, "фактическая версия в журнале");
        var again = session.SendAsync(CaptureTools.Replay(actual,false),actual.Id);
        (await AwaitPause(session,"Request")).Continue();
        var response = await AwaitPause(session,"Response");
        using var echo = JsonDocument.Parse(response.Message.Text);
        Require(echo.RootElement.GetProperty("field").GetString()=="changed" && echo.RootElement.GetProperty("body").GetString()==change.Text, "заголовок и тело дошли");
        var newResponse = response.Message;
        newResponse.Status = 202;
        newResponse.Text = "edited response";
        response.Continue(newResponse);
        var edited = await again;
        Require(edited.Response.Status == 202 && edited.Response.Text=="edited response", "ответ после брейкпоинта");
        await CheckCurl(actual, directory);
        await CheckBashCurl(origin);
        Console.WriteLine("PASS  Network client, concurrent breakpoints, edits, replay and generated PowerShell cURL");

        rules.Breakpoints.Clear();
        session.Rules.Save(rules);
        var map = new MapRule { Name = "fixture-map", Host = "127.0.0.1", Path="/items", Method="GET", Status=201, Headers=[new("Content-Type","application/json")] };
        session.Rules.SaveMap(map,Encoding.UTF8.GetBytes("{\"flag\":0}"));
    }

    private static async Task CheckRestoredRules(string origin, string directory)
    {
        await using var restored = new TraceSession(directory);
        restored.Start(0);
        var settings = restored.Rules.Read();
        settings.Scripts = [ new() { Name="first", Pattern=origin+"/items", ResponseCode="message.body = JSON.stringify({flag:true});" },
                             new() { Name="second", Pattern=origin+"/items", ResponseCode="message.body = JSON.stringify({flag:false});" } ];
        settings.Breakpoints.Add(new() { Host="127.0.0.1",Path="/items",Stage="Response" });
        for (int i=0; i<2; i++)
        {
            settings.Scripts[0].Enabled = i == 0;
            restored.Rules.Save(settings);
            using var proxyClient = new HttpClient(new SocketsHttpHandler { Proxy = new AlwaysProxy(restored.Port) });
            var sent = proxyClient.GetAsync(origin + "/items");
            var held = await AwaitPause(restored,"Response");
            Require(held.Message.Text == (i==0 ? "{\"flag\":true}" : "{\"flag\":false}"), "скрипт перед брейкпоинтом");
            held.Continue();
            using var reply = await sent;
            Require((int)reply.StatusCode==201 && await reply.Content.ReadAsStringAsync()==held.Message.Text, "подмена дошла до клиента");
        }
        Console.WriteLine("PASS  Persisted disk response, first matching JavaScript, breakpoint and actual client");
    }

    private static async Task CheckCurl(Exchange row,string dir)
    {
        string path = Path.Combine(dir,"curl-test.ps1");
        await File.WriteAllTextAsync(path,CaptureTools.Curl(row,false),new UTF8Encoding(true));
        var start = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput=true, RedirectStandardError=true, UseShellExecute=false, CreateNoWindow=true };
        foreach (var a in new[] {"-NoProfile","-ExecutionPolicy","Bypass","-File",path}) start.ArgumentList.Add(a);
        using var proc = Process.Start(start)!;
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var result = await stdout;
        if (proc.ExitCode!=0) throw new Exception(await stderr);
        using var echo = JsonDocument.Parse(result);
        Require(echo.RootElement.GetProperty("method").GetString()==row.Request.Method &&
            echo.RootElement.GetProperty("body").GetString()==row.Request.Text, "cURL из буфера обмена");
    }
    private static async Task CheckBashCurl(string origin)
    {
        var bash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe");
        if (!File.Exists(bash)) { Console.WriteLine("SKIP Bash execution: Git Bash is not installed."); return; }
        const string header = "a'b & $HOME";
        foreach (var body in new[] { "@a'b\nтест & $HOME", "a\0b\r\n" })
        {
            var request = new Packet { Method = "PATCH", Url = origin + "/echo?q=one&x=two", Text = body,
                Headers = [new("X-Trace-Test", header), new("Authorization", "Bearer fixture"), new("Cookie", "sid=fixture")] };
            var row = new Exchange { Request = request, RequestBytes = request.Body.Length };
            var command = CaptureTools.CurlBash(row, false);
            var withAuth = CaptureTools.CurlBash(row, true);
            Require(!command.Contains("Bearer fixture") && !command.Contains("sid=fixture") &&
                withAuth.Contains("Bearer fixture") && withAuth.Contains("sid=fixture"), "Bash cURL credential toggle");
            var start = new ProcessStartInfo(bash) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false),
                RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, RedirectStandardError = true };
            start.ArgumentList.Add("-s");
            start.Environment["NO_PROXY"] = "127.0.0.1";
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(command + "\n");
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (process.ExitCode != 0) throw new Exception(await error);
            using var echo = JsonDocument.Parse(await output);
            Require(echo.RootElement.GetProperty("body").GetString() == body &&
                echo.RootElement.GetProperty("method").GetString() == "PATCH" &&
                echo.RootElement.GetProperty("field").GetString() == header &&
                echo.RootElement.GetProperty("query").GetString() == "?q=one&x=two",
                $"Bash cURL request round trip for {body.Length} characters: {echo.RootElement.GetRawText()} ({await error})");
        }
        Console.WriteLine("PASS Bash cURL: text and binary stdin, headers, query, method and credential option.");
    }
    private static async Task<PendingPause> AwaitPause(TraceSession s, string stage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var pause=s.Rules.Pending.FirstOrDefault(p=>p.Stage==stage);
            if (pause!=null) return pause;
            await Task.Delay(10,timeout.Token);
        }
    }
    private sealed class AlwaysProxy(int port) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri GetProxy(Uri target) => new($"http://127.0.0.1:{port}");
        public bool IsBypassed(Uri host) => false;
    }
    private static void Require(bool ok,string name)
    { if (!ok) throw new InvalidOperationException(name); }
}
