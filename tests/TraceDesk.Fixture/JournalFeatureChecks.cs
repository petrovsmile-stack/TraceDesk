using System.Text;
using TraceDesk.Core;
internal static class JournalFeatureChecks
{
    internal static void Run()
    {
        CheckJournalAddresses();
        var packet=CurlImport.Parse("""curl 'https://local.test/v1?q=one&q=two' -X PATCH -H 'X-Demo: 7' --data-raw '{"a": "two words"}'""");
        if(packet.Method!="PATCH" || packet.Headers[0].Value!="7" || packet.Text!="{\"a\": \"two words\"}")throw new Exception("cURL import");
        var cmd=CurlImport.Parse("""curl ^"https://local.test/foo^" -H ^"X-Test: hello world^" """);
        if(cmd.Headers[0].Value!="hello world")throw new Exception("Windows cURL import");
        var exported = new Packet { Method = "GET", Url = "https://example.test/items?ids=123%2C456",
            Headers = [new("X-Test", "\"Demo\";v=\"1\""), new("Accept-Encoding","gzip"), new("Accept-Encoding","br"), new("X-Empty","")] };
        foreach (var bytes in new[] { Array.Empty<byte>(), Encoding.UTF8.GetBytes("a'b ^\" \\\n$HOME |\n"), new byte[] { 0, 255, 2, 10 } })
        {
            exported.Body = bytes;
            var script = CaptureTools.CurlBash(new Exchange { Request=exported, RequestBytes=bytes.Length }, false);
            var parsed = CurlImport.Parse(script);
            if(parsed.Url!=exported.Url || parsed.Method!=exported.Method || !parsed.Headers.SequenceEqual(exported.Headers) ||
                !parsed.Body.SequenceEqual(bytes)) throw new Exception("Bash cURL export/import round trip");
        }
        var entry=new Exchange{Request=packet,Started=DateTimeOffset.UtcNow,Response=new Packet{Status=202,Headers=[new("Content-Type","application/octet-stream")],Body=[0,255,1]}};
        using var har=new MemoryStream(Encoding.UTF8.GetBytes(CaptureTools.Har([entry])));
        var imported=JournalImport.ReadHar(har).Single();
        if(imported.Request.Url!=packet.Url || !entry.Response.Body.SequenceEqual(imported.Response.Body) || imported.Response.Status!=202 || imported.Request.Text!=packet.Text)
            throw new Exception("HAR round trip");
        var log=new List<string>();
        ScriptRunner.RunAsync(new ScriptRule{RequestCode="console.log('fixture', 42);"},packet,"Request",_=>{},default,log.Add)
            .GetAwaiter().GetResult();
        if(!log.SequenceEqual(["fixture 42"]))throw new Exception("Script console");
        Console.WriteLine("PASS cURL, HAR import, console.log");
    }

    private static void CheckJournalAddresses()
    {
        var rows = Enumerable.Range(0, 2000).Select(i => new Exchange
        {
            Request = new Packet { Url = $"https://example.test/items/{i}?q=1" }
        }).ToArray();
        foreach (var row in rows) _ = row.Host;
        long before = GC.GetAllocatedBytesForCurrentThread();
        int matches = 0;
        for (int pass = 0; pass < 20; pass++)
            foreach (var row in rows)
                if (row.Host == "example.test" && row.Encrypted) matches++;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"Journal address lookup: {matches} matches, {allocated} allocated bytes.");
        if (allocated > 1024 * 1024) throw new Exception("Repeated journal address parsing");
        var changed = rows[0];
        changed.Request.Url = "invalid";
        if (changed.Host != "" || changed.Encrypted) throw new Exception("Stale journal address");
        changed.Request.Url = "http://other.test/new?updated=1";
        if (matches != 40000 || changed.Host != "other.test" || changed.Path != "/new" ||
            changed.Query != "updated=1" || changed.Encrypted) throw new Exception("Updated journal address");
    }
}
