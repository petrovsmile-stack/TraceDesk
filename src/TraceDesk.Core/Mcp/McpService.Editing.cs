using System.Security.Cryptography;
using System.Text.Json;
using static TraceDesk.Core.CaptureTools;
namespace TraceDesk.Core;

internal sealed partial class McpService
{
    private sealed record Draft(Guid Id, Packet Request, long? ExchangeId);
    private sealed record SendResult(string State, long? ExchangeId = null, int? Status = null, string? Message = null);
    private readonly Dictionary<Guid, Draft> drafts = [];
    private readonly Dictionary<Guid, Task<SendResult>> sends = [];

    private static Guid GetId(Arguments args) => Guid.TryParse(args.Required("id"), out var id) ? id :
        throw new ArgumentException("Укажите допустимый ID.");

    private Draft GetDraft(Arguments args) => drafts.GetValueOrDefault(GetId(args)) ??
        throw new KeyNotFoundException("Черновик не найден.");

    private static object DraftData(Draft draft, bool sensitive) => new
        { draft.Id, draft.ExchangeId, request = PacketData(draft.Request, sensitive) };

    private object CreateDraft(Arguments args)
    {
        if (drafts.Count >= 100) throw new InvalidOperationException("Достигнут лимит в 100 черновиков. Удалите лишние черновики.");
        long? source = args.Has("exchangeId") ? args.Int("exchangeId", 0, 1, long.MaxValue) : null;
        var request = new Packet();
        if (source is long id)
        {
            var row = session.FindEntry(id) ??
                throw new KeyNotFoundException("Исходная запись не найдена.");
            var lease = row.RetainDetails();
            if (row.IsTlsFailure || row.IsTunnel || row.Socket != null) throw new InvalidOperationException("Выберите HTTP-запрос.");
            if (row.RequestTruncated && !args.HasBody) throw new InvalidOperationException("Тело исходного запроса усечено. Укажите тело черновика.");
            request = CaptureTools.Replay(row, false);
            request.Headers.RemoveAll(header => SensitiveName(header.Name));
            GC.KeepAlive(lease);
        }
        request = PatchPacket(request, args, response: false);
        var draft = new Draft(Guid.NewGuid(), request, source);
        drafts.Add(draft.Id, draft);
        return DraftData(draft, false);
    }

    private object UpdateDraft(Arguments args)
    {
        var draft = GetDraft(args);
        draft = draft with { Request = PatchPacket(draft.Request, args, response: false) };
        drafts[draft.Id] = draft;
        return DraftData(draft, false);
    }

    private object DeleteDraft(Arguments args) => new { deleted = drafts.Remove(GetDraft(args).Id) };

    private static Packet PatchPacket(Packet original, Arguments args, bool response)
    {
        var packet = original.Clone();
        if (response)
        {
            if (args.Has("method") || args.Has("url")) throw new ArgumentException("Метод и URL можно изменить только в запросе.");
            packet.Status = (int)args.Int("status", packet.Status, 200, 599);
        }
        else
        {
            if (args.Has("status")) throw new ArgumentException("HTTP-статус можно изменить только в ответе.");
            packet.Method = args.Text("method") ?? packet.Method;
            _ = new HttpMethod(packet.Method);
            if (packet.Method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Укажите HTTP-метод запроса.");
            var target = HttpUrl(args.Text("url") ?? packet.Url);
            packet.Url = target.AbsoluteUri;
            if (!CaptureTools.SameOrigin(original.Url, packet.Url))
                packet.Headers.RemoveAll(header => SensitiveName(header.Name) || header.Name.Equals("Host", StringComparison.OrdinalIgnoreCase));
        }
        if (args.Has("headers")) packet.Headers = args.HeaderList();
        if (args.HasBody)
        {
            packet.Body = args.Body();
            packet.Headers.RemoveAll(header => header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                header.Name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                header.Name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
        }
        return packet;
    }

    private static Uri HttpUrl(string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https") &&
            uri.UserInfo.Length == 0 && uri.Fragment.Length == 0)
            return uri;
        throw new ArgumentException("Укажите полный HTTP/HTTPS-адрес.");
    }

    private void RequireLoopback(bool loopback)
    {
        if (!AllowLoopbackActions) throw new InvalidOperationException("Разрешите действия с локальным трафиком в «Настройки → Доступ MCP».");
        if (!loopback) throw new InvalidOperationException("Действие MCP доступно для тестовых адресов loopback.");
    }

    private object StartSend(Arguments args)
    {
        var draft = GetDraft(args);
        var target = HttpUrl(draft.Request.Url);
        RequireLoopback(IsLoopbackHost(target.IdnHost));
        if (!session.Running) throw new InvalidOperationException("Сначала включите захват.");
        if (target.Port == session.Port)
            throw new InvalidOperationException("Укажите порт тестового сервера, отличный от порта прокси TraceDesk.");
        if (sends.Count >= 100)
            foreach (var id in sends.Where(pair => pair.Value.IsCompleted).Select(pair => pair.Key).Take(20).ToArray())
                sends.Remove(id);
        if (sends.Count >= 100) throw new InvalidOperationException("Слишком много отправок в работе.");
        var packet = draft.Request.Clone();
        packet.ValidateDestination = destination => RequireLoopback(IsLoopbackHost(destination.IdnHost));
        packet.Headers.RemoveAll(header => header.Name.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
            header.Name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase));
        var sendId = Guid.NewGuid();
        sends.Add(sendId, Send(packet, draft.ExchangeId));
        return new { id = sendId, state = "pending" };
    }

    private async Task<SendResult> Send(Packet packet, long? parent)
    {
        try
        {
            var row = await session.SendAsync(packet, parent, stop, followRedirects: false).ConfigureAwait(false);
            return new("complete", row.Id, row.Response.Status);
        }
        catch (OperationCanceledException) { return new("cancelled"); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException)
        { return new("failed", Message: ex.Message); }
    }

    private object SendStatus(Arguments args)
    {
        var id = GetId(args);
        var operation = sends.GetValueOrDefault(id) ?? throw new KeyNotFoundException("Отправка не найдена.");
        var result = operation.IsCompleted ? operation.GetAwaiter().GetResult() : new SendResult("pending");
        return new { id, result.State, result.ExchangeId, result.Status, result.Message };
    }

    private static object PauseSummary(PendingPause pause) => new
    {
        pause.Id, pause.Stage, pause.RuleName, url = Url(pause.Request.Url, false), method = pause.Request.Method
    };

    private PendingPause Pause(Arguments args)
    {
        var id = GetId(args);
        return session.Rules.Pending.FirstOrDefault(entry => entry.Id == id) ??
            throw new KeyNotFoundException("Приостановленный обмен уже завершён или не найден.");
    }

    private object GetPause(Arguments args)
    {
        var pause = Pause(args);
        var packet = pause.Message;
        return new { pause = PauseSummary(pause), message = PacketData(packet, Sensitive(args)), body = Page(packet.Body, args) };
    }

    private object FinishPause(Arguments args, bool resume)
    {
        var pause = Pause(args);
        RequireLoopback(IsLoopbackHost(HttpUrl(pause.Request.Url).IdnHost));
        if (resume)
        {
            bool edited = args.HasBody || new[] { "url", "method", "status", "headers" }.Any(args.Has);
            var message = edited ? PatchPacket(pause.Message, args, pause.Stage == "Response") : null;
            if (message != null && pause.Stage == "Request" && !CaptureTools.SameOrigin(pause.Request.Url, message.Url))
                throw new ArgumentException("Сохраните исходные схему, хост и порт приостановленного запроса.");
            pause.Continue(message);
        }
        else pause.Cancel();
        return new { pause.Id, state = resume ? "continued" : "cancelled" };
    }

    private object RuleOperation(string operation, Arguments args)
    {
        var config = session.Rules.Read();
        string revision = Revision(config);
        string kind = operation == "rule_map_body" ? "map" : args.Required("kind");
        var entries = RulesOf(config, kind);
        if (operation == "rules_list")
            return new { revision, enabled = kind switch { "script" => config.ScriptsEnabled, "breakpoint" => config.BreakpointsEnabled,
                "delay" => config.DelaysEnabled, _ => config.MapsEnabled },
                rules = entries.Select(rule => RuleData(rule, false, false)).ToArray() };

        Rule? existing = operation == "rule_create" ? null : entries.FirstOrDefault(rule => rule.Id == args.Required("id")) ??
            throw new KeyNotFoundException("Правило не найдено.");
        if (operation == "rule_get") return new { revision, rule = RuleData(existing!, Sensitive(args), true) };
        if (operation == "rule_map_body") return Page(session.Rules.ReadManagedMapBody((MapRule)existing!), args);
        if (existing != null && !string.Equals(args.Required("revision"), revision, StringComparison.Ordinal))
            throw new InvalidOperationException("Правила изменились. Прочитайте актуальную ревизию и повторите изменение.");

        if (operation == "rule_delete")
        {
            RemoveRule(config, existing!);
            session.Rules.Save(config);
            return new { existing!.Id, deleted = true, revision = Revision(config) };
        }

        var rule = existing ?? kind switch
        {
            "script" => new ScriptRule { Enabled = false },
            "breakpoint" => new BreakpointRule { Enabled = false },
            "delay" => new DelayRule { Enabled = false },
            _ => new MapRule { Enabled = false }
        };
        if (operation == "rule_enable") rule.Enabled = args.Flag("enabled", required: true);
        else ApplyRuleFields(rule, args);
        if (rule.Enabled)
        {
            RequireLoopback(RuleLoopback(rule));
            if (rule is ScriptRule { Format: ScriptRule.NativeFormat } script) script.McpLoopbackOnly = true;
        }
        if (rule is MapRule map && (args.HasBody || existing == null))
            session.Rules.SaveMap(map, args.Body());
        else
        {
            if (existing == null) AddRule(config, rule);
            session.Rules.Save(config);
        }
        return new { revision = Revision(session.Rules.Read()), rule = RuleData(rule, false, true) };
    }

    private static string Revision(RuleSet config) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(config)));

    private static IEnumerable<Rule> RulesOf(RuleSet config, string kind) => kind switch
    {
        "script" => config.Scripts, "breakpoint" => config.Breakpoints, "map" => config.Maps, "delay" => config.Delays,
        _ => throw new ArgumentException("Укажите тип правила script, breakpoint, map или delay.")
    };

    private static void AddRule(RuleSet config, Rule rule)
    {
        switch (rule)
        {
            case ScriptRule script: config.Scripts.Add(script); break;
            case BreakpointRule point: config.Breakpoints.Add(point); break;
            case MapRule map: config.Maps.Add(map); break;
            case DelayRule delay: config.Delays.Add(delay); break;
        }
    }

    private static void RemoveRule(RuleSet config, Rule rule)
    {
        switch (rule)
        {
            case ScriptRule script: config.Scripts.Remove(script); break;
            case BreakpointRule point: config.Breakpoints.Remove(point); break;
            case MapRule map: config.Maps.Remove(map); break;
            case DelayRule delay: config.Delays.Remove(delay); break;
        }
    }

    private static bool RuleLoopback(Rule rule) => rule switch
    {
        ScriptRule { MatchKind: "Exact" } script => IsLoopbackHost(HttpUrl(script.Pattern).IdnHost)
            && (script.Format != ScriptRule.BuilderFormat || script.RequestSteps
                .Where(step => step.Enabled && step.Target == BuilderTarget.Host).All(step => IsLoopbackHost(step.Value))),
        EndpointRule { Pattern: not null, MatchKind: "Exact" } endpoint => IsLoopbackHost(HttpUrl(endpoint.Pattern).IdnHost),
        EndpointRule { Pattern: null } endpoint => IsLoopbackHost(endpoint.Host),
        _ => false
    };

    private static object RuleData(Rule rule, bool sensitive, bool details) => rule switch
    {
        ScriptRule script => new { script.Id, script.Name, script.Method, script.Enabled, pattern = Url(script.Pattern, sensitive),
            script.MatchKind, script.Format, proxymanCode = details ? script.ProxymanCode : null,
            requestCode = details ? script.RequestCode : null, responseCode = details ? script.ResponseCode : null },
        BreakpointRule point => new { point.Id, point.Name, point.Method, point.Enabled, point.Host, point.Path, point.Stage,
            pattern = point.Pattern == null ? null : Url(point.Pattern, sensitive), point.MatchKind },
        DelayRule delay => new { delay.Id, delay.Name, delay.Method, delay.Enabled, delay.Host, delay.Path,
            pattern = delay.Pattern == null ? null : Url(delay.Pattern, sensitive), delay.MatchKind, delay.DelayMs },
        MapRule map => new { map.Id, map.Name, map.Method, map.Enabled, pattern = Url(map.UrlExpression, sensitive), map.MatchKind, map.Status,
            headers = details ? map.Headers.Select(header => !sensitive && SensitiveName(header.Name) ? header with { Value = Mask } : header).ToArray() : null },
        _ => throw new ArgumentException("Неизвестный тип правила.")
    };

    private static void ApplyRuleFields(Rule rule, Arguments args)
    {
        rule.Name = args.Text("name") ?? rule.Name;
        rule.Method = args.Text("method") ?? rule.Method;
        if (rule.Method != "ANY") _ = new HttpMethod(rule.Method);
        if (args.Has("delayMs") && rule is not DelayRule)
            throw new ArgumentException("Укажите delayMs для отдельного правила типа delay.");
        if (rule is EndpointRule endpoint && rule is MapRule or DelayRule)
        {
            endpoint.Pattern = args.Text("pattern") ?? endpoint.Pattern;
            endpoint.MatchKind = args.Text("matchKind") ?? endpoint.MatchKind;
            endpoint.Host = args.Text("host") ?? endpoint.Host;
            endpoint.Path = args.Text("path") ?? endpoint.Path;
        }
        switch (rule)
        {
            case ScriptRule script:
                script.Pattern = args.Text("pattern") ?? script.Pattern;
                script.MatchKind = args.Text("matchKind") ?? script.MatchKind;
                if (string.IsNullOrWhiteSpace(script.Pattern)) throw new ArgumentException("Укажите URL скрипта.");
                if (script.MatchKind == "Exact") _ = HttpUrl(script.Pattern);
                ApplyScriptFields(script, args);
                RuleEngine.CheckScript(script);
                break;
            case BreakpointRule point:
                point.Host = args.Text("host") ?? point.Host;
                point.Path = args.Text("path") ?? point.Path;
                point.Stage = args.Text("stage") ?? point.Stage;
                break;
            case MapRule map:
                map.Status = (int)args.Int("status", map.Status, 200, 599);
                if (args.Has("headers")) map.Headers = args.HeaderList();
                break;
            case DelayRule delay:
                delay.DelayMs = (int)args.Int("delayMs", delay.DelayMs, 0, int.MaxValue);
                break;
        }
    }

    private static string ScriptCode(Arguments args, string name, string fallback = "")
    {
        var code = args.Text(name) ?? fallback;
        if (code.Length > 128 * 1024) throw new ArgumentException("Код скрипта превышает лимит 128 КиБ.");
        return code;
    }

    private static object CheckScript(Arguments args)
    {
        var rule = new ScriptRule();
        ApplyScriptFields(rule, args);
        RuleEngine.CheckScript(rule);
        return new { valid = true };
    }

    private static void ApplyScriptFields(ScriptRule rule, Arguments args)
    {
        rule.Format = args.Text("format") ?? rule.Format;
        rule.ProxymanCode = ScriptCode(args, "proxymanCode", rule.ProxymanCode);
        rule.RequestCode = ScriptCode(args, "requestCode", rule.RequestCode);
        rule.ResponseCode = ScriptCode(args, "responseCode", rule.ResponseCode);
    }
}
