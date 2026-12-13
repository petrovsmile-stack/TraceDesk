using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TraceDesk.Core;

internal sealed class ProxymanProfile
{
    internal List<BreakpointRule> Breakpoints { get; } = [];
    internal List<ScriptRule> Scripts { get; } = [];
    internal List<(MapRule Rule, byte[] Body)> Maps { get; } = [];
    internal HashSet<string> Included { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> Excluded { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> Pinned { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> Https { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal enum Outcome { Skipped, Adjusted, ReadError }
    internal enum HostList { Include, Exclude, Pinned }
    internal sealed record ImportNotice(Outcome Result, string Category, string Entry, string Reason, string Action,
        HostList? Destination = null, string? SuggestedHost = null, string? MapId = null);
    internal List<ImportNotice> Warnings { get; } = [];
    internal int? Port { get; private set; }
    internal bool? Wrap { get; private set; }
    internal bool? IncludeEnabled, ExcludeEnabled, BreakpointsEnabled, MapsEnabled, ScriptsEnabled;

    private static JsonElement Get(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) ? item : default;
    private static string? Str(JsonElement value, string key) =>
        Get(value, key) is { ValueKind: JsonValueKind.String } item ? item.GetString() : null;
    private static bool? Flag(JsonElement value, string key) => Get(value, key).ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null
    };

    internal static ProxymanProfile Read(string root) => ReadIfPresent(root)
        ?? throw new InvalidDataException("В выбранной папке не найдены настройки Proxyman.");

    internal static ProxymanProfile? ReadIfPresent(string root)
    {
        var result = new ProxymanProfile();
        int recognized = 0;
        ReadFile("config.json", c =>
        {
            if (Get(c, "PROXY_PORT") is { ValueKind: not JsonValueKind.Undefined } port)
            {
                if (int.TryParse(port.ToString(), out int number) && number is >= 1 and <= 65535) result.Port = number;
                else result.Warnings.Add(new(Outcome.Skipped, "Порт локального прокси", port.ToString(),
                    "Допустим порт от 1 до 65535. Сохранится текущий порт TraceDesk.", "При необходимости задайте порт в «Настройки… → Подключение»."));
            }
            result.Wrap = Flag(c, "APP_CONFIG_KEY_WORD_WRAP_IN_MONACO_EDITOR");
            result.BreakpointsEnabled = Flag(c, "APP_CONFIG_KEY_BREAK_POINT_TOOL_IS_ENABLED");
            result.MapsEnabled = Flag(c, "APP_CONFIG_KEY_MAP_LOCAL_TOOL_IS_ENABLED");
            result.ScriptsEnabled = Flag(c, "APP_CONFIG_KEY_SCRIPTING_TOOL_IS_ENABLED");
            result.IncludeEnabled = Flag(c, "APP_CONFIG_KEY_ALLOW_LIST_TOOL_IS_ENABLED");
            result.ExcludeEnabled = Flag(c, "APP_CONFIG_KEY_BLOCK_LIST_TOOL_IS_ENABLED");
        });
        foreach (var group in new[] { "Breakpoint", "MapLocal", "Scripting" })
            ReadFile($"debugging-rules/{group}Files-RuleTree.json", tree => Visit(Get(tree, "nodes"), true, group));
        ReadFile("user-data/SourceListService.json", list =>
        {
            foreach (var item in Get(list, "pinnedDomains").EnumerateArray())
                result.AddHost(result.Pinned, item.GetString(), "Закреплённые");
        });
        ReadFile("user-data/AllowListFile", list => ReadHostList(list, result.Included, "Включать в журнал"));
        ReadFile("user-data/BlockListFile", list => ReadHostList(list, result.Excluded, "Исключать из журнала"));
        ReadFile("user-data/ssl-proxying-list-tool.json", list =>
        {
            if (Flag(list, "isSSLProxyingTool") == false)
            {
                result.Warnings.Add(new(Outcome.Skipped, "Расшифровка HTTPS", "Весь список хостов",
                    "Расшифровка выключена в Proxyman.", "Для переноса включите инструмент в Proxyman и повторите импорт."));
                return;
            }
            var exceptions = new List<JsonElement>();
            foreach (string key in new[] { "excludeEntries", "bypassProxyEntries" })
            {
                if (Get(list, key) is not { ValueKind: JsonValueKind.Array } entries) continue;
                exceptions.AddRange(entries.EnumerateArray().Where(x => Flag(x, "isEnabled") != false));
            }
            if (exceptions.Any(x => Str(x, "type") != "DOMAIN" || Host(Str(x, "name")) == null))
            {
                result.Warnings.Add(new(Outcome.Skipped, "Расшифровка HTTPS", "Весь список хостов",
                    "TraceDesk не может сохранить все исключения этого списка по точным именам хостов.",
                    "Проверьте исключения перед добавлением отдельных хостов в «Настройки… → HTTPS → Хосты для расшифровки HTTPS»."));
                return;
            }
            var blocked = exceptions.Select(x => Host(Str(x, "name"))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in Get(list, "entries").EnumerateArray())
                if (Flag(item, "isEnabled") != false && !blocked.Contains(Host(Str(item, "name"))))
                {
                    if (Str(item, "type") == "DOMAIN") result.AddHost(result.Https, Str(item, "name"), "HTTPS");
                    else result.Warnings.Add(new(Outcome.Skipped, "Расшифровка HTTPS", Str(item, "name") ?? "Без имени",
                        "Для расшифровки поддерживаются точные домены и IP-адреса.", "При необходимости укажите подходящие хосты в списке HTTPS-хостов."));
                }
        });
        return recognized == 0 ? null : result;

        void ReadFile(string relative, Action<JsonElement> parse)
        {
            string path = Path.Combine(root, relative);
            if (!File.Exists(path)) return;
            recognized++;
            try
            {
                var bytes = ReadLocal(root, relative);
                int offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
                using var doc = JsonDocument.Parse(bytes.AsMemory(offset));
                parse(doc.RootElement);
            }
            catch (Exception ex) when (ImportError(ex))
            {
                result.Warnings.Add(new(Outcome.ReadError, "Файл профиля", relative, ex.Message,
                    "Импортируются только уже прочитанные записи выбранных категорий. Проверьте файл в Proxyman и повторите импорт."));
            }
        }

        void Visit(JsonElement nodes, bool parentEnabled, string group)
        {
            foreach (var node in nodes.EnumerateArray())
            {
                bool enabled = parentEnabled && Flag(node, "isEnabled") != false;
                var entry = Get(node, "entry");
                if (entry.ValueKind == JsonValueKind.Object)
                {
                    string name = Str(node, "name") ?? Str(entry, "name") ?? group;
                    try { result.ReadRule(root, group, name, entry, enabled && Flag(entry, "isEnabled") != false); }
                    catch (Exception ex) when (ImportError(ex))
                    {
                        string category = group switch { "Breakpoint" => "Брейкпоинты", "Scripting" => "Скрипты", _ => "Локальные подмены" };
                        result.Warnings.Add(new(Outcome.Skipped, category, name, ex.Message, ex is FileNotFoundException
                            ? "Восстановите файл правила в папке профиля и повторите импорт."
                            : "Проверьте условие и содержимое правила в Proxyman. После исправления повторите импорт."));
                    }
                }
                if (Get(node, "children") is { ValueKind: JsonValueKind.Array } children) Visit(children, enabled, group);
            }
        }

        void ReadHostList(JsonElement list, HashSet<string> target, string label)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (Flag(item, "isEnabled") == false) continue;
                var method = Get(item, "method");
                bool hasMethod = Str(method, "matchingMode") is not (null or "any");
                bool hasRegex = Get(Get(item, "regex"), "matchingMode").ToString() == "1";
                if (hasMethod || hasRegex)
                {
                    string entry = Str(item, "url") ?? "Без адреса";
                    if (hasMethod && Str(Get(method, "exactHTTPMethod"), "name") is { } verb) entry = verb + " " + entry;
                    string reason = hasMethod && hasRegex ? "методу HTTP и регулярному выражению" : hasMethod ? "методу HTTP" : "регулярному выражению";
                    result.Warnings.Add(new(Outcome.Skipped, label, entry,
                        $"Список хостов TraceDesk не поддерживает отбор по {reason}.",
                        "При преобразовании в хост правило охватит все его запросы, включая другие методы, порты и пути.",
                        target == result.Included ? HostList.Include : HostList.Exclude,
                        hasRegex ? null : ExtractHost(Str(item, "url"))));
                }
                else result.AddHost(target, Str(item, "url"), label);
            }
        }
    }

    private static bool ImportError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException
        or ArgumentException or FormatException or InvalidOperationException or InvalidDataException;

    internal static string? Host(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || Uri.CheckHostName(text.Trim()) == UriHostNameType.Unknown) return null;
        return new UriBuilder("http", text.Trim()).Uri.IdnHost.Trim('[', ']').ToLowerInvariant();
    }

    private static string? ExtractHost(string? value)
    {
        string text = value?.Trim() ?? "";
        if (Host(text) is { } exact) return exact;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0 || text.Contains('\\')) return null;
        return Host(uri.IdnHost);
    }

    private void AddHost(HashSet<string> set, string? text, string label)
    {
        if (Host(text) is { } host) set.Add(host);
        else Warnings.Add(new(Outcome.Skipped, label, string.IsNullOrWhiteSpace(text) ? "Без адреса" : text,
            "В списке TraceDesk можно указать только точное имя хоста или IP.",
            label switch
            {
                "Закреплённые" => "При необходимости закрепите конкретный хост в журнале.",
                "HTTPS" => "При необходимости добавьте конкретный хост в «Настройки… → HTTPS → Хосты для расшифровки HTTPS».",
                _ => "Если условие должно действовать на весь хост, добавьте его точное имя в «Настройки… → Журнал → Хосты для записи»."
            }, set == Included ? HostList.Include : set == Excluded ? HostList.Exclude : set == Pinned ? HostList.Pinned : null,
            ExtractHost(text)));
    }

    private void ReadRule(string root, string group, string name, JsonElement e, bool enabled)
    {
        string sourceId = Str(e, "id") ?? throw new InvalidDataException("Нет идентификатора правила.");
        if (!string.IsNullOrWhiteSpace(Str(e, "graphQLQueryName")))
            throw new InvalidDataException("Условие по имени операции GraphQL не поддерживается.");
        string id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"Proxyman/{group}/{sourceId}")).AsSpan(0, 16)).ToString("N");
        string expression = Str(Get(e, "matcher"), "pattern") ?? throw new InvalidDataException("Нет выражения matcher.pattern.");
        if (expression.Length == 0) throw new InvalidDataException("Пустое выражение URL.");
        _ = new Regex(expression, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        var m = Get(e, "method");
        string method = Str(m, "matchingMode") switch
        {
            "any" => "ANY",
            "exact" => Str(Get(m, "exactHTTPMethod"), "name") ?? "",
            _ => throw new InvalidDataException("Неподдерживаемое условие HTTP-метода.")
        };
        _ = new HttpMethod(method);
        Rule rule;
        switch (group)
        {
            case "Breakpoint":
                bool request = Flag(e, "requestEnablded") ?? Flag(e, "requestEnabled") ?? false;
                bool response = Flag(e, "responseEnablded") ?? Flag(e, "responseEnabled") ?? false;
                if (!request && !response) throw new InvalidDataException("Не выбран этап паузы.");
                var bp = new BreakpointRule { Pattern = expression, MatchKind = "Regex", Stage = request && response ? "Both" : request ? "Request" : "Response" };
                Breakpoints.Add(bp);
                rule = bp;
                break;
            case "Scripting":
                var script = new ScriptRule { Pattern = expression, MatchKind = "Regex", Format = ScriptRule.ProxymanFormat,
                    ProxymanCode = Encoding.UTF8.GetString(Asset("scripts", Str(e, "filePath"))).TrimStart('\uFEFF'),
                    ProxymanRequest = Flag(e, "isEnableRequest") ?? true, ProxymanResponse = Flag(e, "isEnableResponse") ?? true };
                Scripts.Add(script);
                rule = script;
                break;
            default:
                var data = Asset("map-local", Str(Get(e, "localFile"), "path"));
                var map = new MapRule { Pattern = expression, MatchKind = "Regex" };
                var body = ReadResponse(map, data);
                string delay = Get(Get(e, "advanceSettings"), "delayMs").ToString();
                if (delay.Length != 0 && (!int.TryParse(delay, out int ms) || ms != 0))
                    Warnings.Add(new(Outcome.Adjusted, "Локальные подмены", name,
                        "Новая подмена сохранится со статусом, заголовками и телом ответа, без искусственной задержки.",
                        "Можно перенести ответ без задержки или пропустить эту подмену.", MapId: id));
                Maps.Add((map, body));
                rule = map;
                break;
        }
        rule.Id = id; rule.Name = name; rule.Enabled = enabled; rule.Method = method;

        byte[] Asset(string folder, string? reference)
        {
            string filename = Path.GetFileName(reference?.Replace('\\', '/')) ?? "";
            if (filename.Length == 0 || filename is "." or ".." || filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                filename.Contains(':')) throw new InvalidDataException("Некорректное имя файла правила.");
            return ReadLocal(root, Path.Combine(folder, filename));
        }
    }

    private static byte[] ReadLocal(string root, string relative)
    {
        var file = new FileInfo(Path.Combine(root, relative));
        if (!file.Exists) throw new FileNotFoundException($"Не найден файл {relative}.");
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || (file.Directory!.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Ссылка за пределы данных профиля не поддерживается.");
        if (file.Length > TransportWire.BodyLimit) throw new InvalidDataException("Файл больше 64 МиБ.");
        return File.ReadAllBytes(file.FullName);
    }

    private static byte[] ReadResponse(MapRule rule, byte[] data)
    {
        if (!data.AsSpan().StartsWith("HTTP/"u8))
        {
            return data;
        }
        int boundary = data.AsSpan().IndexOf("\r\n\r\n"u8), separator = 4;
        if (boundary < 0) { boundary = data.AsSpan().IndexOf("\n\n"u8); separator = 2; }
        if (boundary < 0) throw new InvalidDataException("Не найдена граница заголовков HTTP-ответа.");
        var lines = Encoding.Latin1.GetString(data, 0, boundary).Replace("\r\n", "\n").Split('\n');
        var status = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (status.Length < 2 || !int.TryParse(status[1], out int code)) throw new InvalidDataException("Некорректный статус HTTP.");
        rule.Status = code;
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon < 1) throw new InvalidDataException("Некорректный заголовок HTTP.");
            rule.Headers.Add(new(line[..colon], line[(colon + 1)..].Trim()));
        }
        byte[] body = data[(boundary + separator)..];
        rule.Headers = TransportWire.EndToEnd(rule.Headers);
        rule.Headers.RemoveAll(h => h.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase));
        // Proxyman writes decoded response text with the original compression header.
        if (System.Text.Unicode.Utf8.IsValid(body) && !body.Contains((byte)0))
            rule.Headers.RemoveAll(h => h.Name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
        MessageEdits.ValidateResponse(rule.Status, rule.Headers);
        return body;
    }
}
