using System.Text.Json;
using System.Text.RegularExpressions;
using Jint;

namespace TraceDesk.Core;

internal static class MessageEdits
{
    private static void ValidateHeaders(List<Header> headers)
    {
        foreach (var header in headers)
        {
            if (string.IsNullOrEmpty(header.Name)
                || !Regex.IsMatch(header.Name, @"\A[!#$%&'*+.^_`|~0-9A-Za-z-]+\z")
                || header.Value is null || header.Value.Any(c => (c < 32 && c != '\t') || c == 127))
                throw new ArgumentException("Некорректное имя или значение HTTP-заголовка.");
        }
    }

    public static void ValidateResponse(int status, List<Header> headers)
    {
        if (status is < 200 or > 599) throw new ArgumentException("Статус ответа должен быть от 200 до 599.");
        ValidateHeaders(headers);
    }

    public static void Validate(Packet value, Packet original, string stage)
    {
        if (stage == "Request")
        {
            _ = new HttpMethod(value.Method);
            var before = new Uri(original.Url);
            if (!Uri.TryCreate(value.Url, UriKind.Absolute, out var next)
                || next.Scheme != before.Scheme || next.IdnHost != before.IdnHost || next.Port != before.Port
                || next.UserInfo.Length > 0 || next.Fragment.Length > 0)
                throw new ArgumentException("При правке запроса можно менять путь и параметры исходного адреса.");
            ValidateHeaders(value.Headers);
        }
        else ValidateResponse(value.Status, value.Headers);
        if (!value.Body.AsSpan().SequenceEqual(original.Body))
        {
            value.Headers.RemoveAll(h => h.Name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
            FixBodyHeaders(value);
        }
    }

    public static void FixBodyHeaders(Packet value)
    {
        value.Headers.RemoveAll(h => h.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
            || h.Name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase));
        value.Headers.Add(new("Content-Length", value.Body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }
}

internal static class ScriptRunner
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed class ScriptMessage
    {
        public string Method { get; set; } = "";
        public string Path { get; set; } = "/";
        public int Status { get; set; }
        public List<Header> Headers { get; set; } = [];
        public string Body { get; set; } = "";
    }

    internal static bool HandlesResponse(ScriptRule? rule) =>
        rule != null && !string.IsNullOrWhiteSpace(CodeForStage(rule, "Response"));

    private static string? CodeForStage(ScriptRule rule, string stage)
    {
        bool request = stage == "Request";
        if (rule.Format != ScriptRule.ProxymanFormat) return request ? rule.RequestCode : rule.ResponseCode;
        return (request ? rule.ProxymanRequest : rule.ProxymanResponse) ? rule.ProxymanCode : null;
    }

    public static async Task<Packet> RunAsync(ScriptRule? rule, Packet original, string stage, Action<string> note,
        CancellationToken token, Action<string>? log = null, Packet? request = null)
    {
        if (rule is null) return original;
        var code = CodeForStage(rule, stage);
        if (string.IsNullOrWhiteSpace(code)) return original;
        bool proxyman = rule.Format == ScriptRule.ProxymanFormat;
        (request ?? original).Clock?.Switch(stage == "Request" ? TimingStage.RequestScript : TimingStage.ResponseScript);
        token.ThrowIfCancellationRequested();
        try
        {
            using var timeout = proxyman ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
            var executionToken = timeout?.Token ?? token;
            using var engine = new Engine(options =>
            {
                options.TimeoutInterval(proxyman ? ProxymanScript.ExecutionLimit : TimeSpan.FromMilliseconds(350));
                options.MaxStatements(30000);
                options.LimitMemory(48 * 1024 * 1024);
                options.LimitRecursion(48);
                options.Constraints.StackOverflowGuard = true;
                options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(125);
                options.CancellationToken(executionToken);
            });
            var next = proxyman
                ? await ProxymanScript.RunAsync(engine, rule, request ?? original,
                    stage == "Response" ? original : null, log, timeout!).ConfigureAwait(false)
                : RunNative(engine, code, original, stage, log);
            if (next is null) return original;
            MessageEdits.Validate(next, original, stage);
            note("Скрипт (" + stage + "): " + rule.Name);
            return next;
        }
        catch (Exception e) when (!token.IsCancellationRequested && e is not OutOfMemoryException)
        {
            string error = e is OperationCanceledException ? "Истекло время выполнения." : e.Message;
            log?.Invoke(error);
            note("Ошибка скрипта «" + rule.Name + "»: " + error);
            return original;
        }
    }

    private static Packet RunNative(Engine engine, string code, Packet original, string stage, Action<string>? log)
    {
        var data = new ScriptMessage
        {
            Method = original.Method, Status = original.Status, Headers = original.Headers,
            Body = original.Text, Path = stage == "Request" ? new Uri(original.Url).PathAndQuery : "/"
        };
        // Only a JSON string crosses the boundary. CLR interop and module loading stay disabled.
        engine.SetValue("inputJson", JsonSerializer.Serialize(data, Json));
        var result = engine.Evaluate("(() => { 'use strict'; const message = JSON.parse(inputJson);\n" +
            ConsoleSource + "(function(message) {\n" + code + "\n})(message);\nreturn JSON.stringify({message,lines}); })()");
        using var envelope = JsonDocument.Parse(result.AsString());
        ReadLogs(envelope.RootElement, log);
        var updated = envelope.RootElement.GetProperty("message").Deserialize<ScriptMessage>(Json)
            ?? throw new ArgumentException("Обработчик вернул пустое сообщение.");
        var next = original.Clone();
        next.Headers = updated.Headers ?? throw new ArgumentException("Укажите массив headers.");
        if (updated.Body is null) throw new ArgumentException("Поле body должно быть строкой.");
        if (updated.Body != data.Body) next.Text = updated.Body;
        if (stage == "Request")
        {
            next.Method = updated.Method;
            if (string.IsNullOrEmpty(updated.Path) || !updated.Path.StartsWith('/') || updated.Path.Contains('#'))
                throw new ArgumentException("Поле path должно начинаться с / и может содержать параметры запроса.");
            next.Url = new Uri(original.Url).GetLeftPart(UriPartial.Authority) + updated.Path;
        }
        else next.Status = updated.Status;
        return next;
    }

    internal const string ConsoleSource =
        "const lines=[]; const log=(...args)=>{if(lines.length<100)lines.push(args.map(v=>typeof v==='string'?v:JSON.stringify(v)).join(' ').slice(0,2048));}; const console={log,info:log,warn:log,error:log};\n";

    internal static void ReadLogs(JsonElement envelope, Action<string>? log)
    {
        if (log is null) return;
        foreach (var line in envelope.GetProperty("lines").EnumerateArray())
            log(line.GetString() ?? "");
    }
}
