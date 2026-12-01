using System.Diagnostics;
using System.IO;
using System.Text.Json;
using TraceDesk.Core;
using TraceDesk.Desktop;

internal static partial class Program
{
    private static async Task CheckMcp(int serverPort)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var p=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"TraceDesk.exe"),"--mcp")
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
        using var child=Process.Start(p)!;
        try
        {
            await child.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"fixture","version":"1"}}}""");
            using var hello=JsonDocument.Parse((await child.StandardOutput.ReadLineAsync(timeout.Token))!);
            CheckThat(hello.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString()=="TraceDesk","MCP initialize");
            await child.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await child.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            using var tools=JsonDocument.Parse((await child.StandardOutput.ReadLineAsync(timeout.Token))!);
            var names = tools.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                .Select(tool => tool.GetProperty("name").GetString()).ToArray();
            CheckThat(names[0] == "journal_summary" && names.Contains("journal_body") && names.Contains("draft_send") &&
                names.Contains("rule_update") && names.Contains("pause_continue"), "MCP tools/list");
            child.StandardInput.Close();await child.WaitForExitAsync(timeout.Token);
        }
        finally {if(!child.HasExited)child.Kill();}
        var dir=Directory.CreateTempSubdirectory("TraceDesk-mcp-");
        try
        {
            await using var session=new TraceSession(dir.FullName,new TestProxySettings());
            session.Import([new(new Packet { Method = "GET", Url = "https://fixture.test/items?token=private",
                Headers = [new("Authorization", "Bearer fixture")] }, new Packet { Status = 200, Text = "fixture body" }, DateTimeOffset.Now, 12)]);
            var pipe="TraceDesk-test-"+Guid.NewGuid().ToString("N");
            using var stop=new CancellationTokenSource();
            var service = new McpService(session, stop.Token);
            var server = JournalMcp.Serve((request, token) => Task.FromResult(service.Execute(request, token)), stop.Token, pipe);
            try
            {
                async Task<JsonElement> Call(string name, object args, bool error = false)
                {
                    var result = await JournalMcp.Call(new(name, JsonSerializer.SerializeToElement(args)), timeout.Token, pipe);
                    CheckThat(result.IsError == error, $"MCP {name}: {result.Data.GetRawText()}");
                    return result.Data;
                }
                var journal = await Call("journal_summary", new { });
                CheckThat(journal.GetProperty("total").GetInt32() == 1 && !journal.GetRawText().Contains("private"), "MCP summary");
                var found = await Call("journal_find", new { url = "items", method = "GET", limit = 1 });
                long id = found.GetProperty("entries")[0].GetProperty("id").GetInt64();
                var details = await Call("journal_get", new { id });
                CheckThat(!details.GetRawText().Contains("Bearer fixture") && !details.GetRawText().Contains("private"), "MCP маскирует заголовки и URL");
                await Call("journal_get", new { id, includeSensitive = true }, error: true);
                service.AllowSensitive = true;
                CheckThat((await Call("journal_get", new { id, includeSensitive = true })).GetRawText().Contains("Bearer fixture"), "разрешение на заголовки");
                var page = await Call("journal_body", new { id, side = "response", offset = 8, limitBytes = 4 });
                CheckThat(page.GetProperty("body").GetProperty("content").GetString() == "body", "страница сохранённого тела");
                var raw = await Call("journal_raw", new { id, side = "request" });
                CheckThat(raw.GetProperty("head").GetString()!.Contains("GET /items") &&
                    !raw.GetRawText().Contains("Bearer fixture"), "MCP читает Raw с маскированием");

                static string RuleId(JsonElement item) => item.GetProperty("rule").GetProperty("id").GetString()!;
                static string Revision(JsonElement item) => item.GetProperty("revision").GetString()!;
                string url = $"http://127.0.0.1:{serverPort}/mcp-fixture";
                var script = await Call("rule_create", new { kind = "script", pattern = url, responseCode = "message.body += ' ';" });
                await Call("script_validate", new { requestCode = "}" }, error: true);
                var map = await Call("rule_create", new { kind = "map", pattern = url, status = 201, body = "{\"mapped\":true}" });
                var updated = await Call("rule_update", new { kind = "script", id = RuleId(script), revision = Revision(map),
                    responseCode = "message.body += ' ';", name = "Fixture" });
                await Call("rule_update", new { kind = "script", id = RuleId(script), revision = Revision(map), name = "Stale" }, error: true);
                var mapBody = await Call("rule_map_body", new { id = RuleId(map) });
                CheckThat(mapBody.GetProperty("content").GetString() == "{\"mapped\":true}", "тело подмены на диске");
                var point = await Call("rule_create", new { kind = "breakpoint", host = "127.0.0.1", path = "/mcp-fixture", stage = "Request" });
                await Call("rule_enable", new { kind = "breakpoint", id = RuleId(point), revision = Revision(point), enabled = true }, error: true);
                service.AllowLoopbackActions = true;
                var activePoint = await Call("rule_enable", new { kind = "breakpoint", id = RuleId(point), revision = Revision(point), enabled = true });
                var activeMap = await Call("rule_enable", new { kind = "map", id = RuleId(map), revision = Revision(activePoint), enabled = true });
                await Call("rule_enable", new { kind = "script", id = RuleId(updated), revision = Revision(activeMap), enabled = true });

                var draft = await Call("draft_create", new { url, method = "POST", body = "before" });
                string draftId = draft.GetProperty("id").GetString()!;
                await Call("draft_update", new { id = draftId, body = "draft" });
                session.Start(AvailablePort());
                var send = await Call("draft_send", new { id = draftId });
                string sendId = send.GetProperty("id").GetString()!;
                JsonElement list;
                do
                {
                    list = (await Call("pause_list", new { })).GetProperty("pauses");
                    if (list.GetArrayLength() == 0) await Task.Delay(20, timeout.Token);
                } while (list.GetArrayLength() == 0);
                string pauseId = list[0].GetProperty("id").GetString()!;
                var pause = await Call("pause_get", new { id = pauseId });
                CheckThat(pause.GetProperty("body").GetProperty("content").GetString() == "draft", "чтение приостановленного запроса");
                await Call("pause_continue", new { id = pauseId, url = "https://fixture.test/items" }, error: true);
                await Call("pause_continue", new { id = pauseId, body = "edited" });
                JsonElement status;
                do
                {
                    status = await Call("draft_send_status", new { id = sendId });
                    if (status.GetProperty("state").GetString() == "pending") await Task.Delay(20, timeout.Token);
                } while (status.GetProperty("state").GetString() == "pending");
                CheckThat(status.GetProperty("status").GetInt32() == 201, "отправка завершилась локальной подменой");
                long sentId = status.GetProperty("exchangeId").GetInt64();
                var result = await Call("journal_body", new { id = sentId, side = "response" });
                CheckThat(result.GetProperty("body").GetProperty("content").GetString() == "{\"mapped\":true} ", "скрипт изменил ответ тестового обмена");
                await Call("draft_delete", new { id = draftId });
            }finally{stop.Cancel();await server;}
        }finally{dir.Delete(true);}
        Console.WriteLine("PASS MCP: stdio, journal, rule revisions, managed files, drafts, scripts and loopback breakpoint flow.");
    }
}
