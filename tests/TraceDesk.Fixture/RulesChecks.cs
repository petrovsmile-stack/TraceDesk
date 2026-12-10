using System.Text;
using TraceDesk.Core;

internal static class RulesChecks
{
    public static async Task RunAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TraceDesk-rules-" + Guid.NewGuid().ToString("N"));
        try
        {
            await CheckQueries();
            await TransformChecks.RunAsync();
            await CheckScriptsAndMocks(directory);
            await CheckMapDelay(directory);
            await ProxymanScriptChecks.RunAsync(directory);
            await CheckPauses(directory);
            Console.WriteLine("PASS  Rules, Map Local, JavaScript, pause queue, JSONPath and jq");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static void Check(bool valid, string scenario)
    {
        if (!valid) throw new InvalidOperationException("Проверка не пройдена: " + scenario);
    }

    private static async Task CheckQueries()
    {
        const string body = """{"items":[{"id":1,"status":"ok"},{"id":2,"status":"error"}],"n":null,"f":false}""";
        Check((await JsonQueries.RunAsync(body, "JSONPath", "$.items[*].id")).Replace("\r", "") == "1\n2", "JSONPath wildcard");
        Check(await JsonQueries.RunAsync(body, "JSONPath", "$.items[0].status") == "\"ok\"", "строковый результат JSONPath");
        Check((await JsonQueries.RunAsync(body, "jq", """.items[] | select(.status == "error") | .id""")) == "2", "jq select");
        foreach (string mode in new[] { "jq", "JSONPath" })
        {
            string prefix = mode == "jq" ? "." : "$.";
            Check(await JsonQueries.RunAsync(body, mode, prefix + "n") == "null", "null");
            Check(await JsonQueries.RunAsync(body, mode, prefix + "f") == "false", "false");
            Check(await JsonQueries.RunAsync(body, mode, mode == "jq" ? "empty" : "$.absent") == "Нет совпадений", "пустой результат");
            try { await JsonQueries.RunAsync(body, mode, "["); throw new InvalidOperationException("Пропущена ошибка выражения"); }
            catch (FormatException) { }
            try { await JsonQueries.RunAsync("{", mode, prefix); throw new InvalidOperationException("Пропущена ошибка JSON"); }
            catch (FormatException e) { Check(e.Message.StartsWith("Тело"), "ошибка разбора тела"); }
        }
    }

    private static Task<Packet> Echo(Packet request, CancellationToken _) =>
        Task.FromResult(new Packet { Status = 200, Text = request.Text });

    private static Packet Request() => new() { Method = "POST", Url = "http://localhost/test", Text = "before" };

    private static async Task CheckMapDelay(string directory)
    {
        var engine = new RuleEngine(Path.Combine(directory, "delay"));
        var map = new MapRule { Path = "/test", DelayMs = 100 };
        byte[] expected = [0, 255, 13, 10];
        engine.SaveMap(map, expected);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var request = Request();
        request.Clock = new(null);
        var reply = await engine.ProcessAsync(request, Echo, _ => { }, default);
        Check(clock.ElapsedMilliseconds >= 85 && reply.Body.SequenceEqual(expected), "задержка до выдачи исходных байтов");
        Check(request.Clock.Finish().Phases.Any(phase => phase.Stage == TimingStage.Map && phase.Microseconds >= 85000),
            "задержка учтена в тайминге локальной подмены");
        map.DelayMs = 60000;
        engine.SaveMap(map, expected);
        using var cancel = new CancellationTokenSource();
        var pending = engine.ProcessAsync(Request(), Echo, _ => { }, cancel.Token);
        var other = Request();
        other.Url += "/other";
        Check((await engine.ProcessAsync(other, Echo, _ => { }, default)).Status == 200 && !pending.IsCompleted,
            "соседний запрос не ждёт подмену");
        cancel.Cancel();
        try { await pending; throw new InvalidOperationException("Пропущена отмена ожидающей подмены."); }
        catch (OperationCanceledException) { }
    }

    private static async Task CheckScriptsAndMocks(string directory)
    {
        var engine = new RuleEngine(directory);
        var map = new MapRule { Method = "POST", Path = "/test", Status = 207 };
        engine.SaveMap(map, Encoding.UTF8.GetBytes("""{"ok":false}"""));
        Check(File.ReadAllText(map.FilePath) == """{"ok":false}""", "файл подмены");
        engine = new RuleEngine(directory);
        var rules = engine.Read();
        rules.Scripts = [
            new() { Name = "first", Pattern = "http://localhost/*", MatchKind = "Mask",
                RequestCode = "message.body = 'edited';",
                ResponseCode = "message.body = JSON.stringify({ok:true});" },
            new() { Name = "second", Pattern = @"^http://localhost/test$", MatchKind = "Regex",
                ResponseCode = "message.body = JSON.stringify({ok:false});" }
        ];
        engine.Save(rules);
        var req = Request();
        var response = await engine.ProcessAsync(req, Echo, _ => { }, default);
        Check(req.Text == "edited" && response.Status == 207 && response.Text == """{"ok":true}""", "порядок и локальная подмена");
        rules.Scripts[0].Enabled = false;
        engine.Save(rules);
        response = await engine.ProcessAsync(Request(), Echo, _ => { }, default);
        Check(response.Text == """{"ok":false}""", "выключение первого правила");
        rules.Scripts[1].ResponseCode = "message.body = 'partial'; while (true) {}";
        engine.Save(rules);
        var notes = new List<string>();
        response = await engine.ProcessAsync(Request(), Echo, notes.Add, default);
        Check(response.Text == """{"ok":false}""" && notes.Any(n => n.Contains("Ошибка скрипта")), "откат ошибки скрипта");
        File.Delete(map.FilePath);
        response = await engine.ProcessAsync(Request(), Echo, _ => { }, default);
        Check(response.Status == 502 && response.Text.Contains("Ошибка локальной подмены"), "недоступный файл");
    }

    private static async Task CheckPauses(string directory)
    {
        var engine = new RuleEngine(directory);
        engine.Save(new RuleSet { Breakpoints = [new() { Path = "/test", Stage = "Both" }] });
        var notes = new List<string>();
        var pending = engine.ProcessAsync(Request(), Echo, notes.Add, default);
        var paused = engine.Pending.Single();
        var edit = paused.Message;
        edit.Text = "edited";
        paused.Continue(edit);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!engine.Pending.Any(p => p.Stage == "Response")) await Task.Delay(5, deadline.Token);
        var responsePause = engine.Pending.Single(p => p.Stage == "Response");
        Check(responsePause.Message.Text == "edited", "правка запроса до отправки");
        var responseEdit = responsePause.Message;
        responseEdit.Status = 202;
        responseEdit.Text = "approved";
        responsePause.Continue(responseEdit);
        var response = await pending;
        Check(response.Status == 202 && response.Text == "approved", "правка ответа");
        engine.PauseTimeout = TimeSpan.FromMilliseconds(30);
        response = await engine.ProcessAsync(Request(), Echo, notes.Add, default);
        Check(response.Text == "before" && notes.Count(n => n.Contains("Истекло время")) == 2, "тайм-аут");
        engine.PauseTimeout = TimeSpan.FromMinutes(2);
        using var stop = new CancellationTokenSource();
        var canceled = engine.ProcessAsync(Request(), Echo, notes.Add, stop.Token);
        stop.Cancel();
        try { await canceled; throw new InvalidOperationException("Остановка не завершила брейкпоинт."); }
        catch (OperationCanceledException) { }
        Check(engine.Pending.Count == 0, "очередь после остановки");
    }
}
