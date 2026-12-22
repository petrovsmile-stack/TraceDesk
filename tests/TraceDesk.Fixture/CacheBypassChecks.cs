using System.Net;
using TraceDesk.Core;

internal static class CacheBypassChecks
{
    private sealed class Origin : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            bool conditional = request.Headers.Contains("If-None-Match") || request.Headers.Contains("If-Modified-Since");
            if (!conditional && request.Headers.CacheControl?.NoCache != true)
                throw new Exception("Missing cache revalidation directive");
            var reply = new HttpResponseMessage(conditional ? HttpStatusCode.NotModified : HttpStatusCode.OK)
                { Content = new StringContent(conditional ? "" : "script") };
            reply.Headers.TryAddWithoutValidation("Cache-Control", "public, max-age=600");
            return Task.FromResult(reply);
        }
    }

    internal static async Task RunAsync()
    {
        var directory = Directory.CreateTempSubdirectory("tracedesk-cache-");
        try
        {
            using var certificates = new Certificates(directory.FullName);
            await using var proxy = new ProxyTransport(certificates, _ => false,
                (_, _) => throw new NotSupportedException(), (_, _, _) => _ => { }, () => new Origin());
            const string script = "https://example.test/a.js?v=1";
            var engine = new RuleEngine(directory.FullName);
            await Test(script, false);
            var set = engine.Read();
            set.CacheBypass.Enabled = true;
            engine.Save(set);
            await Test(script, true);
            await Test(script, false, "PUT");
            File.WriteAllText(Path.Combine(directory.FullName, "rules.json"), """
                {"CacheBypass":{"Enabled":true,"AllHosts":false,"Hosts":["STATIC.test"],
                  "Requests":[{"Method":"GET","Url":"https://example.test/a.js?v=1"}]}}
                """);
            engine = new RuleEngine(directory.FullName);
            set = engine.Read();
            if (set.CacheBypass.Rules.Count != 2) throw new Exception("Cache migration failed");
            set.CacheBypass.Rules.Add(new() { Method = "GET", Pattern = "https://cdn.test/*.js", MatchKind = "Mask" });
            set.CacheBypass.Rules.Add(new() { Pattern = @"^https://cdn\.test/v\d+/items$", MatchKind = "Regex" });
            engine.Save(set);
            engine = new RuleEngine(directory.FullName);
            await Test("https://cdn.test/bundle.js", true);
            await Test("https://cdn.test/v3/items", true);
            await Test("https://cdn.test/v3/orders", false);
            await Test(script, true, stream: true);
            await Test(script, false, "HEAD");
            await Test(script + "0", false);
            await Test("https://static.test:8080/other", true);
            await Test("https://sub.static.test/other", false);
            foreach (var rule in set.CacheBypass.Rules) rule.Enabled = false;
            engine.Save(set);
            await Test(script, false);
            await Test("https://static.test/other", false);
            set.CacheBypass.AllHosts = true;
            engine.Save(set);
            await Test(script, true);
            set.CacheBypass.Enabled = false;
            engine.Save(set);
            await Test(script, false);
            Console.WriteLine("PASS Cache bypass, scope persistence, conditional requests and streamed response headers");

            async Task Test(string url, bool bypass, string method = "GET", bool stream = false)
            {
                var request = new Packet { Url = url, Method = method, Headers = [
                    new("if-none-match", "\"v1\""), new("IF-MODIFIED-SINCE", "Wed, 21 Oct 2015 07:28:00 GMT"),
                    new("Cache-Control", "max-age=0")] };
                bool sent = false;
                if (stream) request.DeliverStream = async (response, body, _, ct) =>
                {
                    if (!NoStore(response) || await new StreamReader(body).ReadToEndAsync(ct) != "script")
                        throw new Exception("Response did not bypass the cache before delivery");
                    sent = true;
                    response.ResponseHeadersSent = true;
                };
                var notes = new List<string>();
                var reply = await engine.ProcessAsync(request, proxy.ForwardAsync, notes.Add, default);
                if (sent != stream || reply.Status != (bypass ? 200 : 304) || NoStore(reply) != bypass ||
                    notes.Contains("Кэш отключён") != bypass || (bypass && !stream && reply.Text != "script"))
                    throw new Exception($"Cache bypass mismatch for {method} {url}");
            }

            static bool NoStore(Packet response) => response.Headers
                .Single(h => h.Name.Equals("Cache-Control", StringComparison.OrdinalIgnoreCase)).Value == "no-store";
        }
        finally { directory.Delete(true); }
    }
}
