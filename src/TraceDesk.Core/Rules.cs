using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TraceDesk.Core;

public abstract class Rule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Правило";
    public string Method { get; set; } = "ANY";
    public bool Enabled { get; set; } = true;

    internal bool MatchesMethod(string method) => Enabled &&
        (Method == "ANY" || Method.Equals(method, StringComparison.OrdinalIgnoreCase));
}

public abstract class EndpointRule : Rule
{
    public string Host { get; set; } = "localhost";
    public string Path { get; set; } = "/";
    public string? Pattern { get; set; }
    public string MatchKind { get; set; } = "Exact";
    internal bool Matches(Packet packet, Uri uri) => MatchesMethod(packet.Method)
        && (Pattern != null ? UrlMatcher.Matches(packet.Url, Pattern, MatchKind) :
            (Host.Equals(uri.IdnHost, StringComparison.OrdinalIgnoreCase) || Host.Equals(uri.Authority, StringComparison.OrdinalIgnoreCase))
            && Path == uri.AbsolutePath);
    [System.Text.Json.Serialization.JsonIgnore]
    public string UrlExpression => Pattern ?? LegacyExpression();
    private string LegacyExpression()
    {
        var port = Uri.TryCreate("http://" + Host, UriKind.Absolute, out var uri) && Host.Equals(uri.IdnHost, StringComparison.OrdinalIgnoreCase)
            ? @"(?::\d+)?" : "";
        return @"\A(?i:https?://" + Regex.Escape(Host) + ")" + port + Regex.Escape(Path) + @"(?:\?[^#]*)?\z";
    }
    public bool MatchesUrl(string url)
    {
        if (Pattern != null) return UrlMatcher.Matches(url, Pattern, MatchKind);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && (Host.Equals(uri.IdnHost, StringComparison.OrdinalIgnoreCase)
            || Host.Equals(uri.Authority, StringComparison.OrdinalIgnoreCase)) && Path == uri.AbsolutePath;
    }
}

public sealed class BreakpointRule : EndpointRule
{
    public string Stage { get; set; } = "Both";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Address => Pattern ?? Host + Path;
}

public sealed class DelayRule : EndpointRule
{
    public int DelayMs { get; set; }
}

public sealed class MapRule : EndpointRule
{
    public int Status { get; set; } = 200;
    public List<Header> Headers { get; set; } = [];
    public string FilePath { get; set; } = "";
}

public sealed class ScriptRule : Rule
{
    public const string NativeFormat = "TraceDesk";
    public const string HooksFormat = "JavaScriptHooks";
    public const string BuilderFormat = "Builder";

    public string Pattern { get; set; } = "";
    public string MatchKind { get; set; } = "Exact";
    public string Format
    {
        get;
        // Accept older profiles and MCP clients, but always persist the current format.
        set => field = value == "Proxyman" ? HooksFormat : value;
    } = NativeFormat;
    public string RequestCode { get; set; } = "";
    public string ResponseCode { get; set; } = "";
    // The local-only MCP permission also applies to destinations computed at runtime.
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    internal bool McpLoopbackOnly { get; set; }
    public string ProxymanCode { get; set; } = "";
    public bool ProxymanRequest { get; set; } = true;
    public bool ProxymanResponse { get; set; } = true;
    public int BuilderVersion { get; set; } = 1;
    public List<BuilderStep> RequestSteps { get; set; } = [];
    public List<BuilderStep> ResponseSteps { get; set; } = [];

    internal bool Matches(string url) => UrlMatcher.Matches(url, Pattern, MatchKind);
}

public sealed record ScriptPreview(Packet Request, Packet Response, IReadOnlyList<string> Log);

internal static class UrlMatcher
{
    internal static bool Matches(string url, string expression, string mode)
    {
        if (mode == "Exact") return url == expression;
        string pattern = mode == "Mask"
            ? @"\A" + Regex.Escape(expression).Replace(@"\*", ".*").Replace(@"\?", ".") + @"\z"
            : expression;
        return Regex.IsMatch(url, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
}

public sealed class RuleSet
{
    public CacheBypass CacheBypass { get; set; } = new();
    public bool BreakpointsEnabled { get; set; } = true;
    public bool MapsEnabled { get; set; } = true;
    public bool DelaysEnabled { get; set; } = true;
    public bool ScriptsEnabled { get; set; } = true;
    public List<ScriptRule> Scripts { get; set; } = [];
    public List<BreakpointRule> Breakpoints { get; set; } = [];
    public List<MapRule> Maps { get; set; } = [];
    public List<DelayRule> Delays { get; set; } = [];
}

public sealed class PendingPause
{
    private readonly Packet _message;
    private readonly Packet _request;
    private readonly TaskCompletionSource<Packet> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal PendingPause(string stage, string name, Packet message, Packet request)
    {
        Stage = stage;
        RuleName = name;
        _message = message.Clone();
        _request = request.Clone();
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string Stage { get; }
    public string RuleName { get; }
    internal string RequestMethod => _request.Method;
    internal string RequestUrl => _request.Url;
    public Packet Message => _message.Clone();
    public Packet Request => _request.Clone();
    internal Task<Packet> Completion => _completion.Task;

    public void Continue(Packet? edited = null)
    {
        var next = edited?.Clone() ?? _message;
        if (edited is not null) MessageEdits.Validate(next, _message, Stage);
        _completion.TrySetResult(next);
    }

    public void Cancel() => _completion.TrySetException(new OperationCanceledException("Обмен отменён на брейкпоинте."));
}

public sealed class RuleEngine
{
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _settingsPath;
    private readonly ConcurrentDictionary<Guid, PendingPause> _pending = new();
    private RuleSet _state;
    private static readonly JsonSerializerOptions Storage = new() { WriteIndented = true };

    public RuleEngine(string dataDir)
    {
        _directory = Path.GetFullPath(dataDir);
        _settingsPath = Path.Combine(_directory, "rules.json");
        _state = File.Exists(_settingsPath) ? ReadSettings(_settingsPath) : new();
        foreach (var map in _state.Maps)
            if (!string.IsNullOrWhiteSpace(map.FilePath)) map.FilePath = Path.GetFullPath(map.FilePath, _directory);
    }

    private static RuleSet ReadSettings(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        var rules = root.Deserialize<RuleSet>() ?? new();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(nameof(rules.CacheBypass), out var cache))
            rules.CacheBypass.ReadLegacyAddresses(cache);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(nameof(rules.Maps), out var maps)) return rules;
        var delayIds = rules.Delays.Select(rule => rule.Id).ToHashSet();
        foreach (var (map, fields) in rules.Maps.Zip(maps.EnumerateArray()))
        {
            if (!fields.TryGetProperty(nameof(DelayRule.DelayMs), out var delay) ||
                delay.ValueKind != JsonValueKind.Number || !delay.TryGetInt32(out int ms) || ms <= 0 || !delayIds.Add(map.Id)) continue;
            // A delay on a mock must never start delaying traffic to the real origin after an upgrade.
            rules.Delays.Add(new() { Id = map.Id, Name = map.Name, Method = map.Method, Host = map.Host, Path = map.Path,
                Pattern = map.Pattern, MatchKind = map.MatchKind, DelayMs = ms, Enabled = false });
        }
        return rules;
    }

    public event Action? PendingChanged;
    public event Action? RulesChanged;
    public IReadOnlyList<PendingPause> Pending => _pending.Values.ToArray();
    public TimeSpan PauseTimeout { get; set; } = TimeSpan.FromMinutes(2);
    public event Action<string,string>? ScriptConsole;
    public RuleSet Read()
    {
        lock (_gate)
            return JsonSerializer.Deserialize<RuleSet>(JsonSerializer.SerializeToUtf8Bytes(_state))!;
    }

    public byte[] ReadManagedMapBody(MapRule rule) => ReadManagedMapBody(rule, 1024 * 1024);

    internal byte[] ReadMapBodyForEditor(MapRule rule) => ReadManagedMapBody(rule, null);

    private byte[] ReadManagedMapBody(MapRule rule, int? limit)
    {
        lock (_gate)
        {
            if (!ManagedBody(rule.FilePath)) throw new InvalidOperationException("Тело подмены находится за пределами папки ответов TraceDesk.");
            var file = new FileInfo(rule.FilePath);
            if (limit is int maxLength && file.Length > maxLength) throw new InvalidOperationException("Тело подмены превышает 1 МиБ.");
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                (file.Directory!.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Тело подмены должно храниться в папке ответов TraceDesk.");
            return File.ReadAllBytes(rule.FilePath);
        }
    }

    public static void CheckScript(ScriptRule rule)
    {
        ValidateScriptFormat(rule);
        if (rule.Format == ScriptRule.BuilderFormat) return;
        if (rule.Format == ScriptRule.HooksFormat)
        {
            if (!string.IsNullOrWhiteSpace(rule.ProxymanCode))
                CheckJavaScript(ProxymanScript.Wrap(rule.ProxymanCode));
            return;
        }
        foreach (var code in new[] { rule.RequestCode, rule.ResponseCode })
            if (!string.IsNullOrWhiteSpace(code))
                CheckJavaScript("'use strict'; (function(message) {\n" + code + "\n});");
    }

    public static async Task<ScriptPreview> PreviewScriptAsync(ScriptRule rule, Packet request, Packet response,
        CancellationToken token = default)
    {
        CheckScript(rule);
        var log = new List<string>();
        var nextRequest = await Run("Request", request, request).ConfigureAwait(false);
        var nextResponse = await Run("Response", response, nextRequest).ConfigureAwait(false);
        return new(nextRequest, nextResponse, log);

        async Task<Packet> Run(string stage, Packet packet, Packet sourceRequest)
        {
            string label = stage == "Request" ? "Запрос" : "Ответ";
            bool reported = false;
            var result = await ScriptRunner.RunAsync(rule, packet, stage, note =>
            {
                reported = true;
                log.Add(label + " · " + note);
            }, token, line => log.Add(label + " · " + line), sourceRequest).ConfigureAwait(false);
            if (!reported) log.Add(label + " · нет обработчика для этого этапа");
            return result;
        }
    }

    private static void CheckJavaScript(string source)
    {
        try { Jint.Engine.PrepareScript(source); }
        catch (Jint.ScriptPreparationException ex)
        { throw new ArgumentException("Синтаксическая ошибка JavaScript. " + ex.Message, ex); }
    }

    private static void ValidateScriptFormat(ScriptRule rule)
    {
        if (rule.Format == ScriptRule.BuilderFormat) ScriptBuilder.ValidateRule(rule);
        else if (rule.Format is not (ScriptRule.NativeFormat or ScriptRule.HooksFormat))
            throw new ArgumentException("Неизвестный формат скрипта.");
    }

    public void Save(RuleSet value)
    {
        lock (_gate)
        {
            foreach (var rule in value.CacheBypass.Rules) rule.Validate();
            foreach (var rule in value.Scripts)
            {
                ValidateScriptFormat(rule);
                if (rule.MatchKind is not ("Exact" or "Mask" or "Regex"))
                    throw new ArgumentException("Неизвестный режим сопоставления URL.");
                if (rule.MatchKind == "Regex") _ = new Regex(rule.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
            }
            foreach (var rule in value.Breakpoints.Cast<EndpointRule>().Concat(value.Maps).Concat(value.Delays))
            {
                if (rule is { Pattern: not null } map)
                {
                    if (string.IsNullOrWhiteSpace(map.Pattern) || map.MatchKind is not ("Exact" or "Mask" or "Regex"))
                        throw new ArgumentException("Укажите URL и режим сопоставления.");
                    if (map.MatchKind == "Regex") _ = new Regex(map.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                    if (map.MatchKind == "Exact" && (!Uri.TryCreate(map.Pattern, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")))
                        throw new ArgumentException("Введите полный URL, включая http:// или https://.");
                }
                else if (string.IsNullOrWhiteSpace(rule.Host) || !rule.Path.StartsWith('/'))
                    throw new ArgumentException("Укажите хост и абсолютный путь правила.");
                _ = new HttpMethod(rule.Method);
            }
            foreach (var rule in value.Breakpoints)
                if (rule.Stage is not ("Request" or "Response" or "Both")) throw new ArgumentException("Неизвестный этап паузы.");
            foreach (var delay in value.Delays)
                if (delay.DelayMs < 0) throw new ArgumentOutOfRangeException(nameof(delay.DelayMs), "Задержка ответа должна быть неотрицательной.");
            foreach (var map in value.Maps)
                MessageEdits.ValidateResponse(map.Status, map.Headers);
            var serialized = JsonSerializer.SerializeToUtf8Bytes(value, Storage);
            var immutableCopy = JsonSerializer.Deserialize<RuleSet>(serialized)!;
            var disk = JsonSerializer.Deserialize<RuleSet>(serialized)!;
            foreach (var map in disk.Maps)
                if (ManagedBody(map.FilePath)) map.FilePath = Path.GetRelativePath(_directory, map.FilePath);
            WriteAtomic(_settingsPath, JsonSerializer.SerializeToUtf8Bytes(disk, Storage));
            _state = immutableCopy;
        }
        RulesChanged?.Invoke();
    }

    private bool ManagedBody(string path) => Path.IsPathFullyQualified(path) &&
        string.Equals(Path.GetDirectoryName(path), Path.Combine(_directory, "responses"), StringComparison.OrdinalIgnoreCase);

    public void SaveMap(MapRule rule, byte[] body)
    {
        lock (_gate)
        {
            var config = Read();
            if (!ManagedBody(rule.FilePath))
                rule.FilePath = Path.Combine(_directory, "responses", Guid.NewGuid().ToString("N") + ".body");
            int index = config.Maps.FindIndex(x => x.Id == rule.Id);
            if (index < 0) config.Maps.Add(rule); else config.Maps[index] = rule;
            var previous = File.Exists(rule.FilePath) ? File.ReadAllBytes(rule.FilePath) : null;
            WriteAtomic(rule.FilePath, body);
            try { Save(config); }
            catch
            {
                if (previous is null) File.Delete(rule.FilePath); else WriteAtomic(rule.FilePath, previous);
                throw;
            }
        }
    }

    internal int ImportRules(ProxymanProfile profile, bool breakpoints, bool scripts, bool maps, IReadOnlySet<string>? skippedMaps = null)
    {
        lock (_gate)
        {
            var set = Read();
            var files = new List<string>();
            int added = 0;
            try
            {
                if (breakpoints) set.BreakpointsEnabled = Merge(set.Breakpoints, profile.Breakpoints, set.BreakpointsEnabled, profile.BreakpointsEnabled);
                if (scripts) set.ScriptsEnabled = Merge(set.Scripts, profile.Scripts, set.ScriptsEnabled, profile.ScriptsEnabled);
                if (maps)
                {
                    var selected = profile.Maps.Where(m => skippedMaps?.Contains(m.Rule.Id) != true).DistinctBy(m => m.Rule.Id).ToArray();
                    var bodies = selected.ToDictionary(m => m.Rule.Id, m => m.Body);
                    set.MapsEnabled = Merge(set.Maps, selected.Select(m => m.Rule), set.MapsEnabled, profile.MapsEnabled, map =>
                    {
                        map.FilePath = Path.Combine(_directory, "responses", Guid.NewGuid().ToString("N") + ".body");
                        WriteAtomic(map.FilePath, bodies[map.Id]);
                        files.Add(map.FilePath);
                    });
                }
                if (added > 0) Save(set);
                return added;
            }
            catch
            {
                foreach (string file in files)
                    if (!_state.Maps.Any(map => map.FilePath == file)) File.Delete(file);
                throw;
            }

            bool Merge<T>(List<T> current, IEnumerable<T> incoming, bool active, bool? sourceActive, Action<T>? prepare = null) where T : Rule
            {
                var ids = current.Select(item => item.Id).ToHashSet();
                bool enabled = current.Count == 0 ? sourceActive ?? active : active;
                foreach (var original in incoming)
                {
                    if (!ids.Add(original.Id)) continue;
                    var copy = JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(original))!;
                    if (enabled && sourceActive == false) copy.Enabled = false;
                    prepare?.Invoke(copy);
                    current.Add(copy);
                    added++;
                }
                return current.Count == 0 ? active : enabled;
            }
        }
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public async Task<Packet> ProcessAsync(Packet request, Func<Packet, CancellationToken, Task<Packet>> forward,
        Action<string> note, CancellationToken token)
    {
        RuleSet rules;
        lock (_gate) rules = _state;
        ScriptRule? script = null;
        if (rules.ScriptsEnabled)
        {
            foreach (var candidate in rules.Scripts.Where(s => s.MatchesMethod(request.Method)))
            {
                try { if (candidate.Matches(request.Url)) { script = candidate; break; } }
                catch (RegexMatchTimeoutException) { note("Тайм-аут сопоставления: " + candidate.Name); }
            }
        }
        token.ThrowIfCancellationRequested();
        var clock = request.Clock;

        Packet prepared = await ScriptRunner.RunAsync(script, request, "Request", note, token,
            line => ScriptConsole?.Invoke(script!.Id, line)).ConfigureAwait(false);
        clock?.Switch(TimingStage.Proxy);
        var breakpoint = FindBreakpoint(prepared, "Request");
        if (breakpoint != null) clock?.Switch(TimingStage.RequestPause);
        prepared = await PauseAsync(breakpoint, "Request", prepared, prepared, note, token).ConfigureAwait(false);
        clock?.Switch(TimingStage.Proxy);
        request.Method = prepared.Method;
        request.Url = prepared.Url;
        request.Headers = prepared.Headers;
        request.Body = prepared.Body;
        var map = rules.MapsEnabled ? FirstMatching(rules.Maps) : null;
        var responseBreak = FindBreakpoint(request, "Response");
        request.StreamAllowed = !ScriptRunner.HandlesResponse(script) && responseBreak == null;
        bool bypassCache = rules.CacheBypass.Matches(request, note);
        if (bypassCache)
        {
            CacheBypass.PrepareRequest(request);
            note("Кэш отключён");
        }
        Packet response;
        if (map is null)
        {
            var delay = rules.DelaysEnabled ? FirstMatching(rules.Delays) : null;
            if (delay is { DelayMs: > 0 })
                request.BeforeUpstreamResponse = async ct =>
                {
                    note($"Задержка: {delay.Name} ({delay.DelayMs} мс)");
                    clock?.Switch(TimingStage.Delay);
                    try { await Task.Delay(delay.DelayMs, ct).ConfigureAwait(false); }
                    finally { clock?.Switch(TimingStage.Proxy); }
                };
            var deliver = request.DeliverStream;
            if (bypassCache && request.StreamAllowed && deliver != null)
                request.DeliverStream = (reply, source, length, ct) =>
                {
                    CacheBypass.PreventStorage(reply);
                    return deliver(reply, source, length, ct);
                };
            try { response = await forward(request, token).ConfigureAwait(false); }
            finally
            {
                request.DeliverStream = deliver;
                request.BeforeUpstreamResponse = null;
            }
        }
        else
        {
            clock?.Switch(TimingStage.Map);
            note("Локальная подмена: " + map.Name);
            try
            {
                var bytes = await File.ReadAllBytesAsync(map.FilePath, token).ConfigureAwait(false);
                response = new Packet { Status = map.Status, Headers = [.. map.Headers], Body = bytes };
                MessageEdits.FixBodyHeaders(response);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                string error = "Ошибка локальной подмены: " + e.Message;
                note(error);
                response = new Packet { Status = 502, Text = error, Headers = [new("Content-Type", "text/plain; charset=utf-8")] };
            }
        }
        clock?.Switch(TimingStage.Proxy);
        response = await ScriptRunner.RunAsync(script, response, "Response", note, token,
            line => ScriptConsole?.Invoke(script!.Id, line), request).ConfigureAwait(false);
        clock?.Switch(responseBreak != null ? TimingStage.ResponsePause : TimingStage.Proxy);
        response = await PauseAsync(responseBreak, "Response", response, request, note, token).ConfigureAwait(false);
        if (bypassCache && response.ResponseHeadersSent != true) CacheBypass.PreventStorage(response);
        return response;

        T? FirstMatching<T>(List<T> candidates) where T : EndpointRule
        {
            foreach (var candidate in candidates)
            {
                if (!candidate.MatchesMethod(request.Method)) continue;
                try { if (candidate.MatchesUrl(request.Url)) return candidate; }
                catch (RegexMatchTimeoutException) { note("Тайм-аут сопоставления: " + candidate.Name); }
            }
            return null;
        }

        BreakpointRule? FindBreakpoint(Packet packet, string stage)
        {
            if (!rules.BreakpointsEnabled) return null;
            var uri = new Uri(packet.Url);
            foreach (var rule in rules.Breakpoints.Where(r => r.Stage == "Both" || r.Stage == stage))
            {
                try { if (rule.Matches(packet, uri)) return rule; }
                catch (RegexMatchTimeoutException) { note("Тайм-аут сопоставления: " + rule.Name); }
            }
            return null;
        }
    }

    private async Task<Packet> PauseAsync(BreakpointRule? rule, string stage, Packet message, Packet request,
        Action<string> note, CancellationToken token)
    {
        if (rule is null) return message;
        var pending = new PendingPause(stage, rule.Name, message, request);
        _pending.TryAdd(pending.Id, pending);
        try
        {
            PendingChanged?.Invoke();
            var result=await pending.Completion.WaitAsync(PauseTimeout, token).ConfigureAwait(false);
            if(!ReferenceEquals(result,message) && (result.Method!=message.Method || result.Url!=message.Url || result.Status!=message.Status || !result.Body.AsSpan().SequenceEqual(message.Body) || !result.Headers.SequenceEqual(message.Headers)))note("Брейкпоинт: "+rule.Name);
            return result;
        }
        catch (TimeoutException)
        {
            note("Истекло время ожидания брейкпоинта: " + rule.Name);
            pending.Continue();
            return await pending.Completion.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            note(token.IsCancellationRequested ? "Захват остановлен во время паузы." : "Обмен отменён пользователем.");
            throw;
        }
        finally { _pending.TryRemove(pending.Id, out _); PendingChanged?.Invoke(); }
    }
}
