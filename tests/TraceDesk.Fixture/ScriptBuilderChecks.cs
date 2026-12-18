using System.IO.Compression;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using TraceDesk.Core;
using static TraceDesk.Core.BuilderTarget;
using static TraceDesk.Core.BuilderOperation;

internal static class ScriptBuilderChecks
{
    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException("Конструктор · " + scenario);
    }

    private static BuilderStep Edit(BuilderTarget target, string name, string value,
        BuilderOperation op = Set, string type = "String") =>
        new() { Target = target, Name = name, Value = value, Operation = op, ValueType = type };

    private static ScriptRule Rule(params BuilderStep[] steps) =>
        new() { Format = ScriptRule.BuilderFormat, RequestSteps = [.. steps], Pattern = "http://localhost/test" };

    internal static async Task RunAsync()
    {
        var dir = Directory.CreateTempSubdirectory("tracedesk-builder-");
        try
        {
            await Conditions(dir.FullName);
            await PairsAndBodies();
            await JsonArrays();
            await ExportedChanges(dir.FullName);
            await Accounts(dir.FullName);
            await LocalOrigins(dir.FullName);
            Console.WriteLine("PASS  Script builder · conditions, typed paths, duplicate fields, partial data, storage, JS export, HTTP and HTTPS");
        }
        finally { dir.Delete(true); }
    }

    private static async Task Conditions(string directory)
    {
        var request = new Packet { Url = "http://localhost/test" };
        var response = new Packet { Status = 200, Text = """{"data":{"balance":1500,"currency":"RUB","active":false}}""" };
        var first = Edit(Json, "data.balance", "100000", type: "Number");
        first.Mode = BuilderMode.All;
        first.Conditions =
        [
            new() { Operator = BuilderOperator.Greater, Value = "1000", ValueType = "Number" },
            new() { Source = BuilderSource.Message, Target = Json, Name = "data.currency", Value = "RUB" }
        ];
        var second = Edit(Json, "data.active", "true", type: "Boolean");
        second.Mode = BuilderMode.All;
        second.Conditions = [new() { ValueType = "Boolean", Value = "false" }];
        var third = Edit(Json, "data.balance", "200000", type: "Number");
        third.Mode = BuilderMode.All;
        third.Conditions = [new() { ValueType = "Number", Value = "100000" }];
        var rule = Rule();
        rule.ResponseSteps = [first, second, third];
        var preview = ScriptBuilder.Preview(rule, request, response, responseIndex: 2);
        Check(preview.ResponseSteps.All(x => x.Status == "Выполнено") &&
            preview.ResponseSteps[2].Before == "100000" && preview.BeforeResponse!.Text.Contains("100000") &&
            preview.Response!.Text.Contains("200000") && response.Text.Contains("1500"), "state before the second balance edit");
        var exported = ScriptBuilder.Export(rule);
        Check(exported.Id != rule.Id && !exported.Enabled && exported.Format == ScriptRule.NativeFormat, "separate JS draft");
        var js = await RuleEngine.PreviewScriptAsync(exported, request, response);
        Check(JsonNode.DeepEquals(JsonNode.Parse(js.Response.Text), JsonNode.Parse(preview.Response!.Text)),
            "JS export did not reproduce supported conditions: " + string.Join(", ", js.Log));
        var engine = new RuleEngine(directory);
        engine.Save(new() { Scripts = [rule, new() { Pattern = "unrelated" }] });
        var restored = new RuleEngine(directory);
        Check(restored.Read().Scripts[0].ResponseSteps[0].Conditions.Count == 2 &&
            restored.Read().Scripts[1].Format == ScriptRule.NativeFormat &&
            !File.ReadAllText(System.IO.Path.Combine(directory, "rules.json")).Contains("1500"), "persist steps without sample");
        var wire = await restored.ProcessAsync(request, (p, _) =>
        {
            Check(!p.StreamAllowed, "response steps require buffering");
            return Task.FromResult(response.Clone());
        }, _ => { }, default);
        Check(wire.Text == preview.Response.Text, "runtime and preview disagree");
        response.Text = response.Text.Replace("1500", "960");
        var low = ScriptBuilder.Preview(rule, request, response);
        Check(low.ResponseSteps.Select(x => x.Status).SequenceEqual(["Пропущено", "Выполнено", "Пропущено"]) &&
            low.Response!.Text.Contains("960") && low.Response.Text.Contains("true"), "independent conditional replacements");
        first.Mode = BuilderMode.Any;
        Check(ScriptBuilder.Preview(rule, request, response).ResponseSteps[0].Status == "Выполнено", "OR");
        first.Enabled = false;
        Check(ScriptBuilder.Preview(rule, request, response, responsePartial: true).ResponseSteps[1].Status == "Без проверки" &&
            ScriptBuilder.Fields(response, true, true).All(f => f.Target == BuilderTarget.Header), "partial sample");
        Check(ScriptBuilder.Preview(rule, null, null).ResponseSteps[0].Status == "Отключено", "disabled without sample");
        Check(!ScriptRunner.HandlesResponse(Rule()) && !ScriptRunner.HandlesResponse(new ScriptRule
            { Format = ScriptRule.BuilderFormat, ResponseSteps = [first] }), "no unnecessary response buffering");
        var same = Edit(BuilderTarget.Header, "X-Test", "a", Upsert);
        request.Headers = [new("X-Test", "a")];
        Check(ScriptBuilder.Preview(Rule(same), request, null).RequestSteps[0].Status == "Без изменений", "no-op status");
    }

    private static async Task CheckExport(ScriptRule rule, Packet request, Packet? response = null)
    {
        response ??= new Packet { Status = 200 };
        var expected = ScriptBuilder.Preview(rule, request, response);
        var draft = ScriptBuilder.Export(rule);
        Check(!(draft.RequestCode + draft.ResponseCode).Contains("applyChanges"), "export must contain plain JavaScript");
        var actual = await RuleEngine.PreviewScriptAsync(draft, request, response);
        static bool Same(Packet a, Packet b) => a.Method == b.Method && a.Url == b.Url && a.Status == b.Status &&
            a.Headers.SequenceEqual(b.Headers) && a.Body.SequenceEqual(b.Body);
        Check(Same(actual.Request, expected.Request!) && Same(actual.Response, expected.Response!) &&
            !actual.Log.Any(line => line.Contains("Ошибка скрипта")), "export parity: " + string.Join(", ", actual.Log));
    }

    private static async Task ExportedChanges(string directory)
    {
        var request = new Packet { Url = "https://example.test/items?mode=1&mode=2&key=%2f" };
        var response = new Packet { Status = 200, Text = """
            [{"AssetType":1,"Instrument":{"Ticker":"OTHER"},"MarketValue":1},
             {"AssetType":7,"Instrument":{"Ticker":"CNYM"},"MarketValue":2},
             {"AssetType":1,"Instrument":{"Ticker":"CNYM"},"MarketValue":282.12}]
            """ };
        var query = Edit(Query, "mode", "4"); query.Occurrence = 2;
        var market = Edit(Json, "[*].MarketValue", "555", type: "Number");
        market.Mode = BuilderMode.All;
        market.Conditions =
        [
            new() { Source = BuilderSource.Item, Name = "AssetType", ValueType = "Number", Value = "1" },
            new() { Source = BuilderSource.Item, Name = "Instrument.Ticker", Value = "CNYM" },
            new() { Source = BuilderSource.Request, Target = Query, Name = "mode", Occurrence = 2, Value = "4" }
        ];
        var rule = Rule(query);
        rule.Pattern = request.Url;
        rule.Method = "GET";
        var disabled = Edit(Body, "", "must not run"); disabled.Enabled = false;
        rule.ResponseSteps = [market, disabled];
        await CheckExport(rule, request, response);
        var js = ScriptBuilder.Export(rule);
        Check(js.Method == rule.Method && js.Pattern == request.Url && js.RequestSteps.Count == 0 &&
            js.ResponseSteps.Count == 0 && js.ResponseCode.Contains("for (const item of body)") &&
            js.ResponseCode.Contains("Instrument?.Ticker === \"CNYM\"") && js.ResponseCode.Contains("item.MarketValue = 555;"),
            "standalone editable JS draft");
        string handler = js.ResponseCode;
        js.ResponseCode += "\nconsole.log(JSON.parse(message.body)[2].MarketValue);";
        new RuleEngine(directory).Save(new() { Scripts = [js] });
        var restored = new RuleEngine(directory).Read().Scripts.Single();
        var preview = await RuleEngine.PreviewScriptAsync(restored, request, response);
        var values = JsonNode.Parse(preview.Response.Text)!.AsArray().Select(n => n!["MarketValue"]!.GetValue<int>());
        Check(preview.Request.Url.EndsWith("?mode=1&mode=4&key=%2f") && values.SequenceEqual([1, 2, 555]) &&
            preview.Log.Any(l => l.EndsWith("555")), "query and nested same-record conditions on PLByInstrument");
        restored.ResponseCode = restored.ResponseCode.Replace("555", "777");
        preview = await RuleEngine.PreviewScriptAsync(restored, request, response);
        Check(preview.Log.Any(l => l.EndsWith("777")), "edited JS value must control the result");
        restored.ResponseCode = restored.ResponseCode.Replace("\"CNYM\"", "\"OTHER\"");
        preview = await RuleEngine.PreviewScriptAsync(restored, request, response);
        Check(JsonNode.Parse(preview.Response.Text)![0]!["MarketValue"]!.GetValue<int>() == 777,
            "changing a ticker in JS must change which record matches");
        restored.ResponseCode = js.ResponseCode.Replace("AssetType === 1", "AssetType === 7");
        preview = await RuleEngine.PreviewScriptAsync(restored, request, response);
        Check(JsonNode.Parse(preview.Response.Text)![1]!["MarketValue"]!.GetValue<int>() == 555,
            "changing a numeric condition in JS must change which record matches");
        // The script must also run on an ordinary object, without the TraceDesk API.
        using (var vm = new Jint.Engine())
        {
            vm.SetValue("bodyJson", response.Text);
            var result = vm.Evaluate("const message = { body: bodyJson, request: { path: '/items?mode=1&mode=4' } };\n" +
                handler + "\nmessage.body;").ToString();
            Check(JsonNode.Parse(result)![2]!["MarketValue"]!.GetValue<int>() == 555, "run without TraceDesk helpers");
        }
        var old = new ScriptRule { RequestCode = """
            message.applyChanges([{ target: "Query", operation: "Set", name: "mode", value: "9" }]);
            """ };
        var legacy = await RuleEngine.PreviewScriptAsync(old, request, response);
        Check(legacy.Request.Url.EndsWith("?mode=9&mode=9&key=%2f"), "previously saved JS exports remain executable");

        var tag = Edit(BuilderTarget.Header, "X-Back", "done", Upsert);
        tag.Mode = BuilderMode.All;
        tag.Conditions =
        [
            new() { Source = BuilderSource.Request, Target = Query, Name = "flag", Value = "abc", Operator = BuilderOperator.Contains },
            new() { Source = BuilderSource.Message, Target = Json, Name = "missing", Operator = BuilderOperator.Missing },
            new() { Source = BuilderSource.Message, Target = Json, Name = "obj", Value = """{"v":true}""", ValueType = "Object" },
            new() { Source = BuilderSource.Message, Target = Json, Name = "n", Value = "4", Operator = BuilderOperator.GreaterOrEqual },
            new() { Source = BuilderSource.Message, Target = Json, Name = "n", Value = "5", Operator = BuilderOperator.Less },
            new() { Source = BuilderSource.Message, Target = Json, Name = "n", Value = "4", Operator = BuilderOperator.LessOrEqual },
            new() { Source = BuilderSource.Message, Target = Json, Name = "n", Value = "5", ValueType = "Number", Operator = BuilderOperator.NotEqual },
            new() { Source = BuilderSource.Message, Target = Json, Name = "name", Value = @"(?i)^тест$", Operator = BuilderOperator.Regex }
        ];
        rule = Rule(Edit(Query, "mode", "flag", Rename), Edit(Query, "flag", "abc", Upsert));
        var text = Edit(Json, "name", "новый", ReplaceAll); text.Find = "ТЕСТ";
        rule.ResponseSteps = [tag, text, Edit(Json, "n", "x", Rename), Edit(Json, "empty", "", Add, "Null"),
            Edit(Json, "large", "9007199254740993", Add, "Number"), Edit(Json,"__proto__", "safe", Add),
            Edit(Json, "values", """[1,2]""", Add, "Array"), Edit(Json, "literal", "'); throw Error(1); //", Add)];
        response.Text = """{"obj":{"v":true},"n":4,"name":"ТЕСТ"}""";
        await CheckExport(rule, request, response);
        Check(ScriptBuilder.Preview(rule,request,response).Response!.Headers.Contains(new Header("X-Back","done")),
            "compound condition matched");
        var wide = Edit(Json, "rows[*].qty", "5", type: "Number");
        wide.Mode = BuilderMode.All;
        wide.Conditions = [new() { Source = BuilderSource.Item, Name = "id", ValueType = "Number", Value = "9007199254740993" },
            new() { Source = BuilderSource.Message, Name = "rows[*].qty", ValueType = "Number", Value = "3" }];
        response.Text = """{"rows":[{"id":9007199254740993,"qty":2},{"id":9007199254740992,"qty":3}]}""";
        rule.ResponseSteps = [wide];
        await CheckExport(rule, request, response);
    }

    private static async Task PairsAndBodies()
    {
        var p = new Packet { Url = "https://localhost:4321/x?a=1&b=%2f&a=2", Text = "q=Hello+world&q=2",
            Headers = [new("Content-Type","application/x-www-form-urlencoded"),new("X-Tag","a"),new("x-tag","b")] };
        var tag = Edit(BuilderTarget.Header, "x-TAG", "last"); tag.Occurrence = 2;
        var query = Edit(Query, "a", "т е"); query.Occurrence = 2;
        var form = Edit(Form, "q", "hello", ReplaceFirst); form.Find = "Hello";
        var rule = Rule(tag, query, form, Edit(Query, "extra", "one", Add), Edit(BuilderTarget.Path, "", "/new"));
        var result = ScriptBuilder.Preview(rule, p, null);
        await CheckExport(rule, p);
        Check(result.Request!.Url == "https://localhost:4321/new?a=1&b=%2f&a=%D1%82+%D0%B5&extra=one" &&
            result.Request.Headers[1].Value == "a" && result.Request.Headers[2].Value == "last" &&
            result.Request.Text == "q=hello+world&q=2", "preserve unaffected pairs and escaped bytes");
        var fields = ScriptBuilder.Fields(result.Request, false);
        Check(fields.Count(f => f.Target == Query && f.Name == "a") == 2 &&
            fields.Any(f => f.Target == BuilderTarget.Header && f.Occurrence == 2), "occurrences in context");
        var regex = Edit(Body, "", "$1!", RegexReplace); regex.Find = "(привет)";
        using var buffer = new MemoryStream();
        using (var zip = new GZipStream(buffer, CompressionMode.Compress, true)) zip.Write(Encoding.Unicode.GetBytes("привет"));
        p.Body = buffer.ToArray();
        p.Headers = [new("Content-Encoding","gzip"),new("Content-Type","text/plain; charset=utf-16"),new("Content-Length","1")];
        var decoded = ScriptBuilder.Preview(Rule(regex), p, null).Request!;
        await CheckExport(Rule(regex), p);
        Check(Encoding.Unicode.GetString(decoded.Body) == "привет!" &&
            !decoded.Headers.Any(h => h.Name == "Content-Encoding") &&
            decoded.Headers.Single(h => h.Name == "Content-Length").Value == decoded.Body.Length.ToString(), "gzip and charset");
        var wrongType = ScriptBuilder.Preview(Rule(Edit(Form, "q", "hello", Upsert)), p, null);
        Check(wrongType.RequestSteps[0].Status == "Пропущено" && wrongType.Request!.Body.SequenceEqual(p.Body),
            "a form step cannot append parameters to an unrelated body");
        p.Headers = [];
        p.Body = [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes("привет")];
        var unicode = ScriptBuilder.Preview(Rule(regex), p, null).Request!;
        await CheckExport(Rule(regex), p);
        Check(Encoding.Unicode.GetString(unicode.Body) == "\uFEFFпривет!", "keep the UTF-16 byte order mark");
        p.Body = [0x80, 0x81];
        var binary = ScriptBuilder.Preview(Rule(Edit(Body, "", "text")), p, null);
        await CheckExport(Rule(Edit(Body, "", "text")), p);
        Check(binary.Request!.Text == "text" && binary.RequestSteps[0].Status == "Выполнено", "replace a whole binary body");
    }

    private static async Task JsonArrays()
    {
        var p = new Packet { Url = "http://localhost/test",
            Text = """{"a.b":[{"n":1,"code":"RUB"},{"n":2,"code":"EUR"}],"mixed":[{"a":1},{"a":2,"b":3}],"nil":null}""" };
        var edit = Edit(Json, """["a.b"][*].n""", "9", type: "Number");
        edit.Filter = new() { Source = BuilderSource.Message, Name = "code", Value = "RUB" };
        var ren = Edit(Json, "mixed[*].a", "b", Rename);
        var nil = Edit(Json, "nil", "false");
        nil.Mode = BuilderMode.All;
        nil.Conditions = [new() { Operator = BuilderOperator.Exists }, new() { ValueType = "Null" }];
        var rule = Rule(edit, ren, nil, Edit(Json, "added", """{"ok":true}""", Upsert, "Object"),
            Edit(Json, "mixed", "3", Append, "Number"), Edit(Json,"mixed[2]","",Remove));
        var r = ScriptBuilder.Preview(rule, p, null);
        await CheckExport(rule, p);
        Check(r.RequestSteps[1].Status == "Ошибка" && r.RequestSteps[2].Status == "Выполнено" &&
            JsonNode.DeepEquals(JsonNode.Parse(r.Request!.Text), JsonNode.Parse("""
                {"a.b":[{"n":9,"code":"RUB"},{"n":2,"code":"EUR"}],"mixed":[{"a":1},{"a":2,"b":3}],"nil":"false","added":{"ok":true}}
                """)), "atomic wildcard edit, literal key, null and typed values");
        Check(ScriptBuilder.Fields(p,false).Any(f => f.Name == """["a.b"][0].n"""), "round-trip path");
    }

    private static async Task Accounts(string directory)
    {
        var amount = Edit(Json, "[*].FreeInstrumentAmount", "100000", type: "Number");
        amount.Mode = BuilderMode.All;
        amount.Conditions = [new() { Source = BuilderSource.Item, Name = "AccountId", Value = "9330553", ValueType = "Number" }];
        var rule = Rule();
        rule.ResponseSteps = [amount];
        var engine = new RuleEngine(directory);
        engine.Save(new() { Scripts = [rule] });
        engine = new RuleEngine(directory);
        const string account = """{"AccountId":9330553,"FreeInstrumentAmount":0,"currency":"RUB"}""";
        const string other = """{"AccountId":123,"FreeInstrumentAmount":50,"currency":"USD"}""";
        const string textId = """{"AccountId":"9330553","FreeInstrumentAmount":1}""";
        foreach (var rows in new[] { new[] { other, textId, account }, new[] { account, other, textId },
            new[] { other, textId }, new[] { account, other, account } })
        {
            var request = new Packet { Url = rule.Pattern };
            var response = new Packet { Status = 200, Text = "[" + string.Join(",", rows) + "]" };
            var preview = ScriptBuilder.Preview(rule, request, response);
            await CheckExport(rule, request, response);
            var actual = await engine.ProcessAsync(request, (_, _) => Task.FromResult(response.Clone()), _ => { }, default);
            var expected = response.Text.Replace(account, account.Replace(":0,", ":100000,"));
            var result = preview.ResponseSteps.Single();
            Check(JsonNode.DeepEquals(JsonNode.Parse(actual.Text), JsonNode.Parse(expected)) && actual.Text == preview.Response!.Text &&
                result.MatchedCount == rows.Count(r => r == account) && result.ChangedCount == result.MatchedCount &&
                (result.FirstItemIndex ?? -1) == Array.IndexOf(rows, account), "per-record ID matching after reorder, removal and duplication");
        }
        amount.Conditions.Add(new() { Source = BuilderSource.Item, Name = "currency", Value = "USD" });
        var both = new Packet { Status = 200, Text = $"[{account},{other}]" };
        Check(ScriptBuilder.Preview(rule, null, both).Response!.Text == both.Text, "two different records cannot satisfy AND together");
        amount.Mode = BuilderMode.Any;
        await CheckExport(rule, new Packet { Url = rule.Pattern }, both);
        Check(ScriptBuilder.Preview(rule, null, both).ResponseSteps[0].ChangedCount == 2, "record-level OR");
        amount.Name = "data.accounts[*].FreeInstrumentAmount";
        var wrapped = new Packet { Text = "{\"data\":{\"accounts\":" + both.Text + "}}" };
        Check(ScriptBuilder.Preview(Rule(amount), wrapped, null).RequestSteps[0].ChangedCount == 2, "request nested array");
        amount.Name = "[2].FreeInstrumentAmount";
        try { ScriptBuilder.Validate(amount, true); throw new Exception("accepted fixed path with row conditions"); }
        catch (ArgumentException) { }
    }

    private static async Task LocalOrigins(string directory)
    {
        using var ca = new Certificates(System.IO.Path.Combine(directory, "origin"));
        if (ca.RequiresPassphrase) ca.Unlock(TransportChecks.NewTestPassphrase());
        using var cert = ca.GetServerCertificate("localhost");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0);
            k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(cert));
        });
        await using var app = builder.Build();
        app.MapGet("/changed", (HttpContext http) =>
        {
            var headers = http.Request.Headers;
            if (headers["X-Api-Key"] != "fixture-key" || headers["X-Auth-Token"] != "fixture-token" ||
                headers.ContainsKey("Proxy-Authorization")) return Results.BadRequest();
            var state = headers.Authorization == "Bearer fixture" && headers.Cookie == "fixture=1" ? "kept" :
                headers.Authorization == "Bearer edited" && !headers.ContainsKey("Cookie") ? "edited" : "unexpected";
            return Results.Text(http.Request.Host.Host + http.Request.QueryString + " " + state);
        });
        await app.StartAsync();
        var trust = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        trust.CustomTrustStore.Add(ca.Root);
        await using var transport = new ProxyTransport(ca, _ => false, (_, _) => throw new NotSupportedException(),
            (_, _, _) => _ => { }, () => new SocketsHttpHandler
            {
                UseProxy = false, UseCookies = false, SslOptions = new() { CertificateChainPolicy = trust }
            });
        foreach (var address in app.Urls)
        {
            var p = new Packet { Url = address + "/original?lang=ru",
                Headers = [new("Authorization","Bearer fixture"), new("Host","127.0.0.1"), new("Cookie","fixture=1"),
                    new("X-Api-Key","fixture-key"), new("X-Auth-Token","fixture-token"), new("Proxy-Authorization","fixture")] };
            var rule = Rule(Edit(BuilderTarget.Host, "", "localhost"), Edit(BuilderTarget.Path, "", "/changed"));
            rule.Pattern = p.Url;
            var mark = Edit(BuilderTarget.Header, "X-Result", "ok", Upsert);
            mark.Mode = BuilderMode.All;
            mark.Conditions = [new() { Source = BuilderSource.Request, Target = BuilderTarget.Host, Value = "localhost" }];
            rule.ResponseSteps = [mark];
            await CheckExport(rule, p);
            rule.RequestSteps[0].Value = "initial.example";
            var js = ScriptBuilder.Export(rule);
            rule.RequestSteps[0].Value = "localhost";
            js.RequestCode = js.RequestCode.Replace("initial.example", "localhost");
            js.Enabled = true;
            var manual = new ScriptRule { Pattern = p.Url, RequestCode = """
                message.host = "local" + "host";
                message.path = "/changed?lang=ru";
                """, ResponseCode = js.ResponseCode };
            var edited = new ScriptRule { Pattern = p.Url, RequestCode = js.RequestCode + """

                message.headers = message.headers.filter(h => h.name.toLowerCase() !== "cookie");
                message.headers.find(h => h.name.toLowerCase() === "authorization").value = "Bearer edited";
                """, ResponseCode = js.ResponseCode };
            var legacy = new ScriptRule { Pattern = p.Url, RequestCode = """
                message.applyChanges([{target: "Host", value: "localhost"}, {target: "Path", value: "/changed"}]);
                """, ResponseCode = js.ResponseCode };
            foreach (var invalid in new[] { "", "https://other.example", "other.example:80", "other.example/path" })
            {
                var invalidScript = new ScriptRule { RequestCode = $"message.host = '{invalid}';" };
                var checkedHost = await RuleEngine.PreviewScriptAsync(invalidScript, p, new Packet { Status = 200 });
                Check(checkedHost.Request.Url == p.Url && checkedHost.Log.Any(l => l.Contains("имя хоста")),
                    "message.host accepts only a host name");
            }
            var preview = ScriptBuilder.Preview(rule, p, new Packet { Status = 200 });
            Check(preview.Request!.Headers.Where(h => h.Name != "Host").SequenceEqual(p.Headers.Where(h => h.Name != "Host")),
                "changing host only updates Host in the request preview");
            var rules = new RuleEngine(directory);
            foreach (var script in new[] { rule, js, manual, legacy, edited })
            {
                rules.Save(new() { Scripts = [script] });
                var req = p.Clone();
                var response = await new RuleEngine(directory).ProcessAsync(req, transport.ForwardAsync, _ => { }, default);
                var expected = script == edited ? "edited" : "kept";
                Check(response.Text == "localhost?lang=ru " + expected && response.Headers.Contains(new Header("X-Result","ok")) &&
                    req.Url == preview.Request.Url && req.Headers.Single(h => h.Name.Equals("Host", StringComparison.OrdinalIgnoreCase)).Value ==
                    new Uri(req.Url).Authority, $"HTTP(S) host change with {expected} headers and request-dependent response");
            }
        }
    }
}
