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
            CheckDelayProfiles(directory);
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

    private static void CheckDelayProfiles(string directory)
    {
        string profile = Directory.CreateDirectory(Path.Combine(directory, "delay")).FullName;
        var path = Path.Combine(profile, "rules.json");
        File.WriteAllText(path, """
            {"Maps":[{"Id":"old","Name":"Медленно","Method":"POST","Host":"api.test","Path":"/items","DelayMs":450},
                {"Id":"plain","Pattern":"http://api.test/zero","DelayMs":0}]}
            """);
        var engine = new RuleEngine(profile);
        var rules = engine.Read();
        var legacy = rules.Delays.Single();
        Check(rules.Maps.Count == 2 && !legacy.Enabled && legacy.DelayMs == 450 && legacy.Method == "POST" &&
            legacy.Name == "Медленно" && legacy.MatchesUrl("https://api.test:4321/items?q=1"), "миграция старой задержки подмены");
        engine.Save(rules);
        var restored = new RuleEngine(profile);
        using var disk = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
        Check(restored.Read().Delays.Single().Id == legacy.Id &&
            disk.RootElement.GetProperty("Maps").EnumerateArray().All(map => !map.TryGetProperty("DelayMs", out _)),
            "повторное открытие профиля не дублирует задержку");
        rules.Delays.Clear();
        engine.Save(rules);
        Check(new RuleEngine(profile).Read().Delays.Count == 0, "удалённое правило задержки не создаётся повторно");

        Directory.CreateDirectory(Path.Combine(profile, "debugging-rules"));
        Directory.CreateDirectory(Path.Combine(profile, "map-local"));
        File.WriteAllText(Path.Combine(profile, "debugging-rules", "MapLocalFiles-RuleTree.json"), """
            {"nodes":[{"name":"import","entry":{"id":"m","method":{"matchingMode":"any"},"matcher":{"pattern":"items"},
                "localFile":{"path":"reply.json"},"advanceSettings":{"delayMs":450}}}]}
            """);
        File.WriteAllText(Path.Combine(profile, "map-local", "reply.json"), "{}");
        var imported = ProxymanProfile.Read(profile);
        Check(imported.Warnings.Any(w => w.Result == ProxymanProfile.Outcome.Adjusted && w.MapId == imported.Maps.Single().Rule.Id) &&
            engine.ImportRules(imported, false, false, true) == 1 && engine.ImportRules(imported, false, false, true) == 0 &&
            engine.Read().Delays.Count == 0, "импорт подмены предупреждает о задержке и не замедляет реальный ответ");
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
