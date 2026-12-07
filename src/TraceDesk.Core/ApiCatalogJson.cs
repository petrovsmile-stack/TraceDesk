using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TraceDesk.Core;

internal static partial class ApiCatalogJson
{
    internal const string NativeId = "tracedesk.api-catalog";
    private static readonly HashSet<string> Methods = new(StringComparer.OrdinalIgnoreCase)
        { "get", "put", "post", "delete", "options", "head", "patch", "trace" };
    private static readonly HashSet<string> Locations = new(StringComparer.Ordinal)
        { "path", "query", "header", "cookie" };
    private static readonly JsonSerializerOptions Formatted = new() { WriteIndented = true };

    internal static ApiCatalogImport Read(JsonObject root, bool yaml)
    {
        if (root.ContainsKey("format"))
        {
            if (yaml || Text(root["format"]) != NativeId || root["formatVersion"] is not JsonValue version ||
                !version.TryGetValue<int>(out int number) || number != 1)
                throw new InvalidDataException("Ожидается TraceDesk JSON с format «tracedesk.api-catalog» и formatVersion 1.");
            return ReadNative(root);
        }
        string? openApi = Text(root["openapi"]);
        if (openApi != null && Regex.IsMatch(openApi, @"^3\.[01]\.\d+$", RegexOptions.CultureInvariant))
            return new OpenApiReader(root).Read($"OpenAPI {openApi} {(yaml ? "YAML" : "JSON")}");
        throw new InvalidDataException("Поддерживаются TraceDesk JSON v1 и OpenAPI 3.0/3.1 JSON или YAML.");
    }

    internal static string WriteJson(JsonObject document) => document.ToJsonString(Formatted) + "\n";

    private static ApiCatalogImport ReadNative(JsonObject root)
    {
        var metadata = Map(root["api"], "api");
        var api = new ApiCatalogApi(NeedText(metadata, "name"), Text(metadata["environment"]), Text(metadata["host"]),
            Text(metadata["version"]), ReadServers(metadata["servers"]));
        var methods = new List<ApiCatalogMethod>();
        var warnings = new List<string>();
        foreach (var (node, index) in Array(root["methods"], "methods").Select((value, index) => (value, index)))
        {
            string context = node is JsonObject entry ? $"{Text(entry["method"])} {Text(entry["path"])}".Trim() : "";
            if (context.Length == 0) context = $"Метод {index + 1}";
            try { methods.Add(ReadNativeMethod(Map(node, context))); }
            catch (InvalidDataException ex) { warnings.Add($"{context}: {ex.Message} Метод пропущен."); }
        }
        return BuildImport("TraceDesk (.tracedesk.json) v1", api, methods, warnings);
    }

    private static ApiCatalogMethod ReadNativeMethod(JsonObject entry)
    {
        string method = NeedText(entry, "method").ToUpperInvariant();
        string path = NeedText(entry, "path");
        if (!Methods.Contains(method)) throw new InvalidDataException($"Метод «{method}» не поддерживается.");
        CheckPath(path);
        var parameters = ArrayOrEmpty(entry["parameters"], "parameters").Select(node =>
        {
            var value = Map(node, "parameter");
            string location = ReadLocation(value);
            var schema = value["schema"] != null ? ReadNativeSchema(Map(value["schema"], "schema")) :
                ReadNativeSchema(value) with { Description = null };
            if (value["schema"] == null && !HasFlatSchema(value)) schema = null;
            return new ApiCatalogParameter(NeedText(value, "name"), location, RequiredParameter(value, location), Text(value["description"]), schema);
        }).ToArray();
        CheckParameters(parameters);
        var responses = ObjectOrEmpty(entry["responses"], "responses").Select(pair =>
        {
            var value = Map(pair.Value, "response " + pair.Key);
            var content = ReadNativeContent(value["content"]);
            if (value["fields"] != null)
            {
                var fields = ReadNativeSchema(new JsonObject { ["type"] = "object", ["fields"] = value["fields"]!.DeepClone() });
                if (!content.TryAdd("application/json", fields)) throw new InvalidDataException("Ответ дважды описывает application/json.");
            }
            return new ApiCatalogResponse(Status(pair.Key), Text(value["description"]), content);
        }).ToArray();
        CheckResponses(responses);
        ApiCatalogBody? body = entry["requestBody"] == null ? null : ReadBody(Map(entry["requestBody"], "requestBody"));
        return new(method, path, Text(entry["name"]) ?? $"{method} {path}", Text(entry["version"]), Text(entry["description"]),
            parameters, body, responses);
    }

    private static ApiCatalogBody ReadBody(JsonObject body) =>
        new(Text(body["description"]), Flag(body, "required"), ReadNativeContent(body["content"]));

    private static Dictionary<string, ApiCatalogSchema?> ReadNativeContent(JsonNode? content) =>
        ObjectOrEmpty(content, "content").ToDictionary(pair => pair.Key, pair =>
        {
            var media = Map(pair.Value, "content " + pair.Key);
            if (media.ContainsKey("schema")) return media["schema"] == null ? null : ReadNativeSchema(Map(media["schema"], "schema"));
            return HasFlatSchema(media) ? ReadNativeSchema(media) : null;
        }, StringComparer.Ordinal);

    private static bool HasFlatSchema(JsonObject node) =>
        new[] { "type", "format", "enum", "fields", "items", "requiredFields" }.Any(node.ContainsKey);

    private static ApiCatalogSchema ReadNativeSchema(JsonObject schema, int depth = 0)
    {
        if (depth > 64) throw new InvalidDataException("Вложенность схемы больше 64 уровней.");
        var fields = new Dictionary<string, ApiCatalogSchema>(StringComparer.Ordinal);
        var required = Strings(schema["requiredFields"], "requiredFields").ToHashSet(StringComparer.Ordinal);
        foreach (var (name, value) in ObjectOrEmpty(schema["fields"], "fields"))
        {
            var field = Map(value, "field " + name);
            fields.Add(name, ReadNativeSchema(field, depth + 1));
            if (Flag(field, "required")) required.Add(name);
        }
        return new(Types(schema["type"]), Text(schema["format"]), Text(schema["description"]), EnumValues(schema["enum"]),
            fields, required.Order(StringComparer.Ordinal).ToArray(), schema["items"] == null ? null :
                ReadNativeSchema(Map(schema["items"], "items"), depth + 1));
    }

    internal static JsonObject WriteNative(ApiCatalogDocument document)
    {
        var api = new JsonObject { ["name"] = document.Api.Name };
        Set(api, "environment", document.Api.Environment);
        Set(api, "host", document.Api.Host);
        Set(api, "version", document.Api.Version);
        if (document.Api.Servers.Length > 0) api["servers"] = WriteServers(document.Api.Servers);
        return new() { ["format"] = NativeId, ["formatVersion"] = 1, ["api"] = api,
            ["methods"] = new JsonArray(document.Methods.Select(WriteNativeMethod).ToArray()) };
    }

    private static JsonObject WriteNativeMethod(ApiCatalogMethod method)
    {
        var entry = new JsonObject { ["method"] = method.Method, ["path"] = method.Path, ["name"] = method.Name };
        Set(entry, "version", method.Version);
        Set(entry, "description", method.Description);
        entry["parameters"] = new JsonArray(method.Parameters.Select(parameter =>
        {
            var result = new JsonObject { ["name"] = parameter.Name, ["in"] = parameter.Location, ["required"] = parameter.Required };
            Set(result, "description", parameter.Description);
            if (parameter.Schema is { } schema)
            {
                var fields = WriteNativeSchema(schema);
                if (schema.Description != null || fields.Count == 0) result["schema"] = fields;
                else foreach (var (key, value) in fields) result[key] = value?.DeepClone();
            }
            return result;
        }).ToArray());
        if (method.RequestBody is { } body)
        {
            var request = new JsonObject { ["required"] = body.Required, ["content"] = WriteContent(body.Content, WriteNativeSchema) };
            Set(request, "description", body.Description);
            entry["requestBody"] = request;
        }
        var responses = new JsonObject();
        foreach (var response in method.Responses)
        {
            var result = new JsonObject();
            Set(result, "description", response.Description);
            if (response.Content.Count == 1 && response.Content.GetValueOrDefault("application/json") is { } schema &&
                schema.Types.SequenceEqual(["object"]) && schema.Description == null && schema.Format == null &&
                schema.Values.Length == 0 && schema.Items == null && schema.Required.All(schema.Fields.ContainsKey))
                result["fields"] = WriteNativeFields(schema);
            else if (response.Content.Count > 0) result["content"] = WriteContent(response.Content, WriteNativeSchema);
            responses.Add(response.Code, result);
        }
        entry["responses"] = responses;
        return entry;
    }

    private static JsonObject WriteNativeSchema(ApiCatalogSchema schema)
    {
        var node = WriteScalarSchema(schema);
        if (schema.Fields.Count > 0) node["fields"] = WriteNativeFields(schema);
        var additionalRequired = schema.Required.Where(name => !schema.Fields.ContainsKey(name)).ToArray();
        if (additionalRequired.Length > 0) node["requiredFields"] = StringArray(additionalRequired);
        if (schema.Items != null) node["items"] = WriteNativeSchema(schema.Items);
        return node;
    }

    private static JsonObject WriteNativeFields(ApiCatalogSchema schema)
    {
        var fields = new JsonObject();
        foreach (var (name, value) in schema.Fields)
        {
            var field = WriteNativeSchema(value);
            field["required"] = schema.Required.Contains(name, StringComparer.Ordinal);
            fields.Add(name, field);
        }
        return fields;
    }

    private static ApiCatalogImport BuildImport(string format, ApiCatalogApi api, IEnumerable<ApiCatalogMethod> methods, List<string> warnings)
    {
        var unique = new Dictionary<(string Method, string Path), ApiCatalogMethod>();
        foreach (var method in methods)
            if (!unique.TryAdd(method.Identity, method) && !ApiCatalogStore.Equivalent(unique[method.Identity], method))
                throw new InvalidDataException($"В файле несколько разных описаний метода {method.Signature}.");
        if (unique.Count == 0 && warnings.Count == 0) throw new InvalidDataException("В описании нет методов API.");
        if (api.Host == null && !api.Servers.Any(server => server.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            server.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            warnings.Add($"{api.Name}: адрес сервера не указан. Подсказки доступны, если метод и путь совпадут однозначно.");
        return new(format, new(api, unique.Values.ToArray()), warnings.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static void CheckPath(string path)
    {
        if (!path.StartsWith('/')) throw new InvalidDataException($"Шаблон пути «{path}» должен начинаться с /.");
    }

    private static string Status(string key)
    {
        if (key.Equals("default", StringComparison.OrdinalIgnoreCase)) return "default";
        string value = key.ToUpperInvariant();
        if (!Regex.IsMatch(value, @"^[1-5]([0-9]{2}|XX)$", RegexOptions.CultureInvariant))
            throw new InvalidDataException($"Недопустимый статус ответа «{key}».");
        return value;
    }

    private static void CheckParameters(ApiCatalogParameter[] values)
    {
        if (values.Select(value => value.Identity).Distinct().Count() != values.Length)
            throw new InvalidDataException("В одном списке встречаются параметры с одинаковыми именем и источником.");
    }

    private static void CheckResponses(ApiCatalogResponse[] values)
    {
        if (values.Select(value => value.Code).Distinct(StringComparer.Ordinal).Count() != values.Length)
            throw new InvalidDataException("В методе есть неоднозначные статусы ответов.");
    }

    private static string ReadLocation(JsonObject parameter)
    {
        string location = NeedText(parameter, "in");
        if (!Locations.Contains(location)) throw new InvalidDataException($"Источник параметра «{location}» не поддерживается.");
        return location;
    }

    private static bool RequiredParameter(JsonObject parameter, string location)
    {
        bool required = Flag(parameter, "required", location == "path");
        if (location == "path" && !required) throw new InvalidDataException("Параметр пути должен быть обязательным.");
        return required;
    }

    private static ApiCatalogServer[] ReadServers(JsonNode? servers) => ArrayOrEmpty(servers, "servers").Select(node =>
    {
        var server = Map(node, "server");
        return new ApiCatalogServer(NeedText(server, "url"), Text(server["description"]),
            ObjectOrEmpty(server["variables"], "variables").ToDictionary(pair => pair.Key, pair =>
            {
                var variable = Map(pair.Value, "variable " + pair.Key);
                return new ApiCatalogServerVariable(RawText(variable["default"]) ?? throw new InvalidDataException("У переменной сервера нет default."),
                    Text(variable["description"]), Strings(variable["enum"], "enum"));
            }, StringComparer.Ordinal));
    }).ToArray();

    private static JsonArray WriteServers(IEnumerable<ApiCatalogServer> servers) => new(servers.Select(server =>
    {
        var value = new JsonObject { ["url"] = server.Url };
        Set(value, "description", server.Description);
        if (server.Variables.Count > 0)
        {
            var variables = new JsonObject();
            foreach (var (name, variable) in server.Variables)
            {
                var item = new JsonObject { ["default"] = variable.Default };
                Set(item, "description", variable.Description);
                if (variable.Values.Length > 0) item["enum"] = StringArray(variable.Values);
                variables.Add(name, item);
            }
            value["variables"] = variables;
        }
        return value;
    }).ToArray());

    private static JsonObject WriteContent(Dictionary<string, ApiCatalogSchema?> content, Func<ApiCatalogSchema, JsonObject> write)
    {
        var result = new JsonObject();
        foreach (var (type, schema) in content) result.Add(type, schema == null ? new JsonObject() : new JsonObject { ["schema"] = write(schema) });
        return result;
    }

    private static JsonObject WriteScalarSchema(ApiCatalogSchema schema)
    {
        var result = new JsonObject();
        if (schema.Types.Length == 1) result["type"] = schema.Types[0];
        else if (schema.Types.Length > 1) result["type"] = StringArray(schema.Types);
        Set(result, "format", schema.Format);
        Set(result, "description", schema.Description);
        if (schema.Values.Length > 0)
            result["enum"] = new JsonArray(schema.Values.Select(value => JsonNode.Parse(value.GetRawText())).ToArray());
        return result;
    }

    private static JsonObject Map(JsonNode? node, string key) => node as JsonObject ?? throw new InvalidDataException($"Поле «{key}» должно быть объектом.");
    private static JsonObject ObjectOrEmpty(JsonNode? node, string key) => node == null ? new() : Map(node, key);
    private static JsonArray Array(JsonNode? node, string key) => node as JsonArray ?? throw new InvalidDataException($"Поле «{key}» должно быть массивом.");
    private static JsonArray ArrayOrEmpty(JsonNode? node, string key) => node == null ? new() : Array(node, key);
    private static string? RawText(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out string? text) ? text : null;
    private static string? Text(JsonNode? node) => RawText(node) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
    private static string NeedText(JsonObject node, string key) => Text(node[key]) ?? throw new InvalidDataException($"Укажите текстовое поле «{key}».");
    private static bool Flag(JsonObject node, string key, bool fallback = false) => node[key] switch
    {
        null => fallback,
        JsonValue value when value.TryGetValue<bool>(out bool result) => result,
        _ => throw new InvalidDataException($"Поле «{key}» должно быть логическим.")
    };
    private static string[] Strings(JsonNode? node, string key) => ArrayOrEmpty(node, key).Select(value =>
        RawText(value) ?? throw new InvalidDataException($"В «{key}» ожидаются строки.")).ToArray();
    private static string[] Types(JsonNode? node) => Text(node) is { } type ? [type] : Strings(node, "type");
    private static JsonElement[] EnumValues(JsonNode? node) => ArrayOrEmpty(node, "enum").Select(value => JsonSerializer.SerializeToElement(value)).ToArray();
    private static JsonArray StringArray(IEnumerable<string> values) => new(values.Select(value => JsonValue.Create(value)).ToArray());
    private static void Set(JsonObject node, string key, string? value) { if (value != null) node[key] = value; }
}
