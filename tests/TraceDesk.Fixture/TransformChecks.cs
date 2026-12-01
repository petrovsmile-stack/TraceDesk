using System.Text.Json.Nodes;
using TraceDesk.Core;

internal static class TransformChecks
{
    public static async Task RunAsync()
    {
        const string body = """
            {"book":{"positions":[{"id":3,"order.by":{"rank":10},"tag":"a`b","ok":true},
                                  {"id":1,"order.by":{"rank":20},"tag":"a`b","ok":false},
                                  {"id":2,"order.by":{"rank":30},"tag":"other","ok":true}],"extra":[]}}
            """;
        const string source = "book.positions";
        const string field = "\"order.by\".rank";
        Check(JsonTransform.ArrayPaths(body).SequenceEqual([source,"book.extra"]), "выбор вложенного массива");
        Check(JsonTransform.Fields(body, source).Contains(field), "вложенное поле со специальными знаками");
        var query = JsonTransform.Build(source, "tag", "==", "a`b", field, true, ["id", "ok"]);
        JsonEquals(JsonTransform.Evaluate(body,query), """[{"id":1,"ok":false},{"id":3,"ok":true}]""");
        var combined = JsonTransform.Build(source, [new("ok","==","true"), new("tag","contains","b")], null, false, ["id"]);
        JsonEquals(JsonTransform.Evaluate(body,combined), """[{"id":3}]""");
        JsonEquals(await JsonQueries.RunAsync(body,"JMESPath","sum(book.positions[].id)"), "6");
        JsonEquals(JsonTransform.Evaluate(body,"book.positions[?id == `4`]"), "[]");
        JsonEquals(JsonTransform.Evaluate(body,"book.missing"), "null");
        JsonEquals(JsonTransform.Evaluate(body,"book.positions[1].ok"), "false");
        JsonEquals(JsonTransform.Evaluate("[1,2,3]", JsonTransform.Build("@","@",">","1","@",true,null)), "[3,2]");

        const string odd = """[{"a.b":1,"a":{"b":2},"a\"b":"quoted","slash\\key":"ok","d":"2025-01-01T14:33:21+09:00"}]""";
        Check(JsonTransform.ArrayPaths(odd).SequenceEqual(["@"]), "корневой массив");
        var fields = JsonTransform.Fields(odd, "@");
        Check(fields.Contains("\"a\\\"b\"") && fields.Contains("\"slash\\\\key\""), "экранированные имена полей");
        var projection = new[] { "\"a.b\"", "a.b", "\"a\\\"b\"", "\"slash\\\\key\"", "d" };
        JsonEquals(JsonTransform.Evaluate(odd, JsonTransform.Build("@",null,null,null,null,false,projection)),
            """[{"a.b":1,"a.b_2":2,"a\"b":"quoted","slash\\key":"ok","d":"2025-01-01T14:33:21+09:00"}]""");
        const string nested = """[{"z":[1]},{"z":[2]}]""";
        Check(JsonTransform.ArrayPaths(nested).Contains("[1].z"), "массив внутри элемента массива");
        JsonEquals(JsonTransform.Evaluate(nested, "[1].z"), "[2]");

        try { JsonTransform.Evaluate(body, "[?"); throw new Exception("Принято ошибочное выражение."); }
        catch (FormatException ex) when (ex.Message.Contains("JMESPath")) { }
        try { JsonTransform.Evaluate("!", "@"); throw new Exception("Принят ошибочный JSON."); }
        catch (FormatException ex) when (ex.Message.Contains("JSON")) { }
        Console.WriteLine("PASS  JMESPath: функции, выбор массива, фильтр, сортировка и проекция");
    }

    private static void JsonEquals(string actual, string expected) =>
        Check(JsonNode.DeepEquals(JsonNode.Parse(actual), JsonNode.Parse(expected)), $"{actual} / {expected}");

    private static void Check(bool result, string name)
    {
        if (!result) throw new InvalidOperationException("JMESPath: " + name);
    }
}
