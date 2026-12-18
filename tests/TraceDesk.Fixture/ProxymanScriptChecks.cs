using System.Text.Json.Nodes;
using TraceDesk.Core;

internal static class ProxymanScriptChecks
{
    internal static async Task RunAsync(string directory)
    {
        var engine = new RuleEngine(directory);
        const string url = "http://localhost:12345/test?tag=one&tag=two";
        const string body = """[ { "id": 7, "name": "sample" } ]""";
        var request = new Packet { Url = url, Method = "POST", Text = "tag=one&tag=two",
            Headers = [new("Content-Type", "application/x-www-form-urlencoded")] };
        var response = new Packet { Status = 200, Text = body, Headers = [new("Content-Type", "application/example+json"),
            new("X-Sample", "one"), new("X-Sample", "two")] };
        var rule = new ScriptRule
        {
            Format = ScriptRule.HooksFormat, Pattern = "http://localhost:12345/test?tag=*",
            MatchKind = "Mask", ProxymanCode = """
                function onRequest(context, url, request) {
                    if (arguments.length !== 3 || context.matchingMethod !== "ANY" ||
                        !context.isEnableOnResponse || !url.includes("tag=one"))
                        throw new Error("context");
                    request.queries.limit = 3;
                    request.body.tag.push("three");
                    request.headers["X-Test"] = "local";
                    return request;
                }
                async function onResponse(context, url, request, response) {
                    await Promise.resolve();
                    if (arguments.length !== 4 || request.headers["X-Test"] !== "local" || !Array.isArray(response.body) ||
                        JSON.parse(response.rawBody)[0].name !== "sample")
                        throw new Error("packet");
                    response.body[0].name = "updated";
                    response.statusCode = 202;
                    response.headers["X-Result"] = "ok";
                    console.log("script", response.body.length);
                    return response;
                }
                """
        };
        engine.Save(new RuleSet { Scripts = [rule] });
        string rulesPath = Path.Combine(directory, "rules.json");
        var oldProfile = JsonNode.Parse(File.ReadAllText(rulesPath))!.AsObject();
        oldProfile["Scripts"]![0]!["Format"] = "Proxyman";
        oldProfile["ScriptHosts"] = new JsonArray("localhost");
        File.WriteAllText(rulesPath, oldProfile.ToJsonString());
        engine = new RuleEngine(directory);
        var loadedRules = engine.Read();
        var stored = loadedRules.Scripts.Single();
        Check(stored.Format == ScriptRule.HooksFormat && stored.ProxymanCode == rule.ProxymanCode,
            "скрипт Proxyman из старого профиля открывается в JavaScript Hooks");
        engine.Save(loadedRules);
        Check(JsonNode.Parse(File.ReadAllText(rulesPath))!["Scripts"]![0]!["Format"]!.GetValue<string>() == "JavaScriptHooks",
            "при сохранении записывается новый идентификатор формата");
        engine = new RuleEngine(directory);
        var preview = await RuleEngine.PreviewScriptAsync(stored, request, response);
        Check(preview.Request.Text == "tag=one&tag=two&tag=three" && preview.Request.Url == url + "&limit=3",
            "форма и повторяющиеся параметры" + Environment.NewLine + string.Join(Environment.NewLine, preview.Log));
        Check(preview.Response.Text == """[{"id":7,"name":"updated"}]""" && preview.Response.Status == 202 &&
            preview.Response.Headers.Count(h => h.Name == "X-Sample") == 2 &&
            preview.Log.Contains("Ответ · script 1"), "async, JSON, заголовки и консоль");
        var received = await engine.ProcessAsync(request.Clone(), (prepared, _) =>
        {
            Check(prepared.Url == preview.Request.Url, "запрос меняется в основном конвейере");
            return Task.FromResult(response);
        }, _ => { }, default);
        Check(received.Text == preview.Response.Text, "ответ меняется в основном конвейере");

        stored.ProxymanCode = "function onResponse(context, url, request, response) { return response; }";
        preview = await RuleEngine.PreviewScriptAsync(stored, request, response);
        Check(preview.Request.Url == url && preview.Response.Text == body &&
            preview.Log[0].Contains("нет обработчика"), "отсутствующий этап и исходные байты JSON");
        stored.ProxymanCode = """
            function onResponse(context, url, request, response) {
                console.log(response.rawBody instanceof Uint8Array);
                response.body[1] = 128;
                return response;
            }
            """;
        var binary = new Packet { Status = 200, Body = [0, 255], Headers = [new("Content-Type", "application/octet-stream")] };
        preview = await RuleEngine.PreviewScriptAsync(stored, request, binary);
        Check(preview.Response.Body.SequenceEqual(new byte[] { 0, 128 }) && preview.Log.Contains("Ответ · true"), "бинарное тело");

        stored.ProxymanCode = "async function onResponse() { await new Promise(() => {}); }";
        preview = await RuleEngine.PreviewScriptAsync(stored, request, response).WaitAsync(TimeSpan.FromSeconds(4));
        Check(preview.Response.Text == body && preview.Log.Any(l => l.Contains("Ошибка скрипта")), "ограничение ожидания Promise");
        stored.ProxymanCode = "function onResponse() { console.log('before error'); throw new Error('test'); }";
        preview = await RuleEngine.PreviewScriptAsync(stored, request, response);
        Check(preview.Response.Text == body && preview.Log.Contains("Ответ · before error") &&
            preview.Log.Any(l => l.Contains("Error: test")), "откат и сохранение журнала ошибок");

        stored.Pattern = "https://example.test/test";
        stored.MatchKind = "Exact";
        stored.Method = "GET";
        stored.ProxymanCode = """
            function onRequest(context, url, request) {
                request.headers["X-Proxyman-Test"] = "edited";
                return request;
            }
            function onResponse(context, url, request, response) {
                response.statusCode = 202;
                return response;
            }
            """;
        engine.Save(loadedRules);
        var savedProfile = JsonNode.Parse(File.ReadAllText(rulesPath))!.AsObject();
        Check(!savedProfile.ContainsKey("ScriptHosts"), "сохранение правил удаляет устаревшее поле ScriptHosts");
        var externalReply = await engine.ProcessAsync(new Packet { Method = "GET", Url = stored.Pattern }, (prepared, _) =>
        {
            Check(prepared.Url == stored.Pattern && prepared.Headers.Any(header =>
                header.Name.Equals("X-Proxyman-Test", StringComparison.OrdinalIgnoreCase) && header.Value == "edited"),
                "обработчик запроса выполняется для совпавшего внешнего URL");
            return Task.FromResult(response);
        }, _ => { }, default);
        Check(externalReply.Status == 202, "обработчик ответа выполняется для совпавшего внешнего URL");

        var unmatchedReply = await engine.ProcessAsync(new Packet { Method = "GET", Url = "https://example.test/other" }, (prepared, _) =>
        {
            Check(prepared.Headers.Count == 0, "обработчик запроса пропускает несовпавший URL того же хоста");
            return Task.FromResult(response);
        }, _ => { }, default);
        Check(ReferenceEquals(unmatchedReply, response), "обработчик ответа пропускает несовпавший URL того же хоста");

        var otherMethodReply = await engine.ProcessAsync(new Packet { Method = "POST", Url = stored.Pattern }, (prepared, _) =>
        {
            Check(prepared.Headers.Count == 0, "обработчик запроса пропускает несовпавший HTTP-метод");
            return Task.FromResult(response);
        }, _ => { }, default);
        Check(ReferenceEquals(otherMethodReply, response), "обработчик ответа пропускает несовпавший HTTP-метод");
        Console.WriteLine("PASS  Proxyman compatibility, matching external URLs, offline preview and execution limits");
    }

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException("Proxyman: " + scenario);
    }
}
