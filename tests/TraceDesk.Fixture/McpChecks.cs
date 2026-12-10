using System.Text.Json;
using TraceDesk.Core;

internal static class McpChecks
{
    internal static async Task RunAsync()
    {
        var profile = Directory.CreateTempSubdirectory("tracedesk-mcp-");
        string pipe = JournalMcp.AvaloniaPipeName(profile.FullName);
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await using var session = new TraceSession(profile.FullName);
            session.Import([new(new Packet
            {
                Url = "https://fixture.test/items?token=fixture-only",
                Headers = [new("Authorization", "Bearer fixture-only")]
            }, new Packet { Status = 200, Text = "fixture body" }, DateTimeOffset.UtcNow, 15)]);
            var service = new McpService(session, stop.Token);
            var server = JournalMcp.ServeAvalonia(profile.FullName, Dispatch, stop.Token);
            try
            {
                Require(JournalMcp.AvaloniaPipeName(Path.Combine(profile.FullName, "other")) != pipe,
                    "Different profiles must use different pipes.");
                if (!OperatingSystem.IsWindows())
                {
                    var socketDirectory = Path.GetDirectoryName(pipe)!;
                    Require(File.GetUnixFileMode(socketDirectory) ==
                        (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute),
                        "The socket directory must be private.");
                }

                var duplicate = JournalMcp.ServeAvalonia(profile.FullName, Dispatch, timeout.Token);
                try
                {
                    await duplicate;
                    throw new InvalidOperationException("The same profile admitted a second MCP server.");
                }
                catch (IOException) { }

                var found = await Call("journal_find", new { url = "items", limit = 1 });
                long id = found.GetProperty("entries")[0].GetProperty("id").GetInt64();
                var masked = await Call("journal_get", new { id });
                Require(!masked.GetRawText().Contains("fixture-only", StringComparison.Ordinal), "Default data must be masked.");
                await Call("journal_get", new { id, includeSensitive = true }, error: true);
                service.AllowSensitive = true;
                var unmasked = await Call("journal_get", new { id, includeSensitive = true });
                Require(unmasked.GetRawText().Contains("Bearer fixture-only", StringComparison.Ordinal),
                    "Explicit permission and opt-in must allow the fixture header.");

                var rule = await Call("rule_create", new { kind = "map", pattern = "http://127.0.0.1/items", status = 200, delayMs = 450, body = "{}" });
                string ruleId = rule.GetProperty("rule").GetProperty("id").GetString()!;
                string revision = rule.GetProperty("revision").GetString()!;
                var saved = await Call("rule_get", new { kind = "map", id = ruleId });
                Require(saved.GetProperty("rule").GetProperty("delayMs").GetInt32() == 450, "Map delay survives MCP create/get.");
                await Call("rule_update", new { kind = "map", id = ruleId, revision, delayMs = -1 }, error: true);
                var changed = await Call("rule_update", new { kind = "map", id = ruleId, revision, delayMs = 20 });
                revision = changed.GetProperty("revision").GetString()!;
                Require(session.Rules.Read().Maps.Single().DelayMs == 20, "MCP patches the stored map delay.");
                await Call("rule_enable", new { kind = "map", id = ruleId, revision, enabled = true }, error: true);
                service.AllowLoopbackActions = true;
                await Call("rule_enable", new { kind = "map", id = ruleId, revision, enabled = true });
                await Call("rule_update", new { kind = "map", id = ruleId, revision, name = "stale" }, error: true);
                Require(session.Rules.Read().Maps.Single().Enabled, "An approved rule must be enabled.");
            }
            finally
            {
                await stop.CancelAsync();
                await server.WaitAsync(timeout.Token);
            }

            var restarted = new McpService(session, timeout.Token);
            var nextServer = JournalMcp.ServeAvalonia(profile.FullName,
                (request, token) => Task.FromResult(restarted.Execute(request, token)), timeout.Token);
            try
            {
                await Call("journal_summary", new { });
                Require(!restarted.AllowSensitive && !restarted.AllowLoopbackActions, "Permissions must reset after restart.");
            }
            finally
            {
                await timeout.CancelAsync();
                await nextServer;
            }

            Task<McpReply> Dispatch(McpRequest request, CancellationToken token) =>
                Task.FromResult(service.Execute(request, token));

            async Task<JsonElement> Call(string name, object arguments, bool error = false)
            {
                var reply = await JournalMcp.Call(new(name, JsonSerializer.SerializeToElement(arguments)), timeout.Token, pipe);
                Require(reply.IsError == error, name + " returned an unexpected result: " + reply.Data);
                return reply.Data;
            }
        }
        finally
        {
            profile.Delete(true);
            if (!OperatingSystem.IsWindows() && Directory.Exists(Path.GetDirectoryName(pipe)))
                Directory.Delete(Path.GetDirectoryName(pipe)!);
        }
        Console.WriteLine("PASS MCP: user-only IPC, profile isolation, shutdown/restart, masking, loopback permission and rule revisions.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
