using System.Text;
using System.Text.Json;
using TraceDesk.Core;

internal static class HarCurlChecks
{
    internal static async Task Run()
    {
        CheckCurl();
        foreach (var (time, duration) in new (string, long)[]
        {
            ("", -1), ("\"time\":null,", -1), ("\"time\":\"n/a\",", -1), ("\"time\":-2,", -1),
            ("\"time\":1e40,", -1), ("\"time\":0,", 0), ("\"time\":0.6,", 0), ("\"time\":1.1,", 1)
        })
            Check(Read($$$"""{"log":{"entries":[{ {{{time}}} "request":{"url":"https://example.test/"},"response":{"status":200} }]}}""").Milliseconds == duration,
                "HAR duration " + time);

        var directory = Directory.CreateTempSubdirectory("tracedesk-har-roundtrip-");
        try
        {
            const string har = """
                {"log":{"entries":[{"request":{"method":"GET","url":"https://example.test/ws"},"response":{"status":101},
                "_traceDesk":{"Comment":"примечание","SocketDropped":3},
                "_webSocketMessages":[
                    {"type":"receive","time":1740000001.1234567,"opcode":1,"data":"{\"nested\":{\"tOkEn\":\"private-message\"}}"},
                    {"type":"send","opcode":2,"data":"AP8=","_size":200,"_detail":"частичное содержимое"},
                    {"type":"receive","opcode":8,"data":"A+g=","_encoding":"base64"},
                    {"type":"disconnect","data":"","_detail":"Соединение закрыто"}]}]}}
                """;
            string export;
            await using (var session = new TraceSession(directory.FullName))
            {
                session.Import([Read(har)], "source.har");
                var row = session.Snapshot().Single();
                Check(row.Comment == "примечание", "Imported comment is visible immediately");
                export = CaptureTools.Har([row]);
                using var document = JsonDocument.Parse(export);
                var messages = document.RootElement.GetProperty("log").GetProperty("entries")[0].GetProperty("_webSocketMessages");
                Check(messages.GetArrayLength() == 4 && !export.Contains("private-message", StringComparison.Ordinal) &&
                    messages[0].GetProperty("data").GetString()!.Contains("[скрыто]"), "HAR exports only masked WS text");
                session.Import([Read(export)], "roundtrip.har");
            }
            await using var reopened = new TraceSession(directory.FullName);
            var imported = reopened.Snapshot().Single(row => row.ImportedFileName == "roundtrip.har");
            var history = imported.Socket!.ReadDelta(-1)!.Value;
            Check(imported.Comment == "примечание" && imported.DurationMs == -1 && history.Total == 7 &&
                history.Dropped == 3 && history.Messages.Length == 4, "HAR annotations and event retention survive reopening");
            var frames = history.Messages;
            Check(frames[0].Time == DateTimeOffset.FromUnixTimeSeconds(1740000001).AddTicks(1234567) &&
                frames[0].Direction == "От сервера" && frames[1].Direction == "К серверу" && frames[1].Size == 200 &&
                frames[1].Detail == "частичное содержимое" && frames[1].Preview.SequenceEqual(new byte[] { 0, 255 }) &&
                frames[2].Kind == "close" && frames[2].Preview.SequenceEqual(new byte[] { 3, 232 }) &&
                frames[3].Kind == "disconnect" && frames[3].Detail == "Соединение закрыто", "HAR preserves saved event metadata and bytes");
        }
        finally { directory.Delete(recursive: true); }
        Console.WriteLine("PASS HAR/cURL: WebSocket messages, comments, duration, JSON fragments, Content-Type");
    }

    private static void CheckCurl()
    {
        var json = CurlImport.Parse("""curl https://example.test/ --json '{"a":' --json '42}'""");
        Check(json.Method == "POST" && json.Text == """{"a":42}""" &&
            json.Headers.SequenceEqual([new Header("Content-Type", "application/json"), new Header("Accept", "application/json")]),
            "Repeated --json preserves the body and adds headers once");
        var custom = CurlImport.Parse("""curl https://example.test/ --json '{}' -H 'Accept: custom' -H 'Content-Type: custom'""");
        Check(custom.Headers.Count == 2 && custom.Headers.All(h => h.Value == "custom"), "Explicit JSON headers");
        var row = new Exchange { Request = new Packet { Url = "https://example.test/", Method = "POST", Body = "data"u8.ToArray() } };
        Check(CaptureTools.Curl(row, false).Contains("header = \"Content-Type:\""), "PowerShell cURL omits absent Content-Type");
        row.Request.Headers.Add(new("Content-Type", "text/plain"));
        Check(!CaptureTools.Curl(row, false).Contains("header = \"Content-Type:\""), "PowerShell cURL preserves explicit Content-Type");
    }

    private static JournalImport.Entry Read(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return JournalImport.ReadHar(stream).Single();
    }

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
    }
}
