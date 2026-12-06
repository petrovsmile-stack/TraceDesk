using System.Text.Json.Nodes;

namespace TraceDesk.Core;

internal static partial class ApiCatalogJson
{
    private sealed class OpenApiReader(JsonObject root)
    {
        private readonly List<string> warnings = [];
        private readonly bool schemaDescriptions = Text(root["openapi"])?.StartsWith("3.1.", StringComparison.Ordinal) == true;
        private int schemaBudget = 50_000;

        internal ApiCatalogImport Read(string format)
        {
            var info = Map(root["info"], "info");
            var api = new ApiCatalogApi(NeedText(info, "title"), Text(root["x-tracedesk-environment"]), Text(root["x-tracedesk-host"]),
                Flag(root, "x-tracedesk-version-unspecified") ? null : Text(info["version"]), ReadServers(root["servers"]));
            if (Flag(root, "x-tracedesk-host-server") && api.Servers is [{ } server] && server.Url == api.HostUrl &&
                server.Description == api.Environment && server.Variables.Count == 0) api = api with { Servers = [] };
            CheckKeywords(root, api.Name, "openapi", "info", "paths", "servers", "components");
            CheckKeywords(info, api.Name, "title", "version");
            var methods = new List<ApiCatalogMethod>();
            foreach (var (path, node) in ObjectOrEmpty(root["paths"], "paths"))
            {
                if (path.StartsWith("x-", StringComparison.Ordinal)) continue;
                var pathItem = Resolve(node, path);
                if (pathItem == null) continue;
                CheckKeywords(pathItem, path, [.. Methods, "parameters", "$ref"]);
                foreach (var (verb, operation) in pathItem)
                {
                    if (!Methods.Contains(verb)) continue;
                    string method = verb.ToUpperInvariant();
                    string context = $"{method} {path}";
                    try
                    {
                        CheckPath(path);
                        if (Resolve(operation, context) is { } value)
                            methods.Add(ReadMethod(method, path, pathItem, value, context));
                    }
                    catch (InvalidDataException ex) { Warn(context, $"{ex.Message} Метод пропущен."); }
                }
            }
            return BuildImport(format, api, methods, warnings);
        }

        private ApiCatalogMethod ReadMethod(string method, string path, JsonObject pathItem, JsonObject operation, string context)
        {
            CheckKeywords(operation, context, "summary", "description", "parameters", "requestBody", "responses", "$ref");
            var parameters = ReadParameters(pathItem["parameters"], context).ToDictionary(value => value.Identity);
            foreach (var value in ReadParameters(operation["parameters"], context)) parameters[value.Identity] = value;
            ApiCatalogBody? request = null;
            if (operation.ContainsKey("requestBody") && Resolve(operation["requestBody"], context + " · тело запроса") is { } body)
            {
                CheckKeywords(body, context + " · тело запроса", "required", "description", "content", "$ref");
                request = new(Text(body["description"]), Flag(body, "required"), ReadContent(body["content"], context + " · тело запроса"));
            }
            var responses = new List<ApiCatalogResponse>();
            foreach (var (status, node) in ObjectOrEmpty(operation["responses"], "responses"))
            {
                if (status.StartsWith("x-", StringComparison.Ordinal)) continue;
                string code = Status(status);
                string responseContext = context + " · ответ " + code;
                var response = Resolve(node, responseContext);
                if (response == null) { responses.Add(new(code, null, [])); continue; }
                CheckKeywords(response, responseContext, "description", "content", "$ref");
                responses.Add(new(code, Text(response["description"]), ReadContent(response["content"], responseContext)));
            }
            var result = responses.ToArray();
            CheckResponses(result);
            return new(method, path, Text(operation["summary"]) ?? Text(operation["operationId"]) ?? context,
                Text(operation["x-tracedesk-version"]), Text(operation["description"]), parameters.Values.ToArray(), request, result);
        }

        private ApiCatalogParameter[] ReadParameters(JsonNode? list, string context)
        {
            var results = new List<ApiCatalogParameter>();
            foreach (var node in ArrayOrEmpty(list, "parameters"))
            {
                var parameter = Resolve(node, context + " · параметр");
                if (parameter == null) continue;
                string name = NeedText(parameter, "name");
                string location = ReadLocation(parameter);
                string parameterContext = $"{context} · {location} {name}";
                CheckKeywords(parameter, parameterContext, "name", "in", "required", "description", "schema", "$ref");
                var schema = parameter.ContainsKey("schema") ? ReadSchema(parameter["schema"], parameterContext, []) : null;
                results.Add(new(name, location, RequiredParameter(parameter, location), Text(parameter["description"]), schema));
            }
            var values = results.ToArray();
            CheckParameters(values);
            return values;
        }

        private Dictionary<string, ApiCatalogSchema?> ReadContent(JsonNode? content, string context)
        {
            var result = new Dictionary<string, ApiCatalogSchema?>(StringComparer.Ordinal);
            foreach (var (type, node) in ObjectOrEmpty(content, "content"))
            {
                string mediaContext = $"{context} · {type}";
                var media = Map(node, "media " + type);
                CheckKeywords(media, mediaContext, "schema");
                result.Add(type, media.ContainsKey("schema") ? ReadSchema(media["schema"], mediaContext, []) : null);
            }
            return result;
        }

        private ApiCatalogSchema? ReadSchema(JsonNode? node, string context, HashSet<JsonObject> parents)
        {
            if (parents.Count >= 64 || schemaBudget-- <= 0)
            {
                Warn(context, "Достигнут предел вложенности или размера схемы.");
                return null;
            }
            var schema = Resolve(node, context, schemaDescriptions, out var description);
            if (schema == null) return null;
            if (!parents.Add(schema))
            {
                Warn(context, "Рекурсивная ссылка на схему. Дальнейшие уровни пропущены.");
                return null;
            }
            try
            {
                CheckKeywords(schema, context, "type", "nullable", "format", "description", "enum", "properties", "required", "items", "$ref");
                var types = Types(schema["type"]);
                if (types.Length != 0 && Flag(schema, "nullable") && !types.Contains("null", StringComparer.Ordinal)) types = [.. types, "null"];
                var fields = new Dictionary<string, ApiCatalogSchema>(StringComparer.Ordinal);
                foreach (var (name, value) in ObjectOrEmpty(schema["properties"], "properties"))
                    fields.Add(name, ReadSchema(value, $"{context} · {name}", parents) ?? new([], null, null, [], [], [], null));
                var required = Strings(schema["required"], "required").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                return new(types, Text(schema["format"]), description ?? Text(schema["description"]), EnumValues(schema["enum"]), fields, required,
                    schema.ContainsKey("items") ? ReadSchema(schema["items"], context + " · элементы массива", parents) : null);
            }
            finally { parents.Remove(schema); }
        }

        private JsonObject? Resolve(JsonNode? value, string context) => Resolve(value, context, false, out _);

        private JsonObject? Resolve(JsonNode? value, string context, bool allowDescription, out string? description)
        {
            description = null;
            var references = new HashSet<string>(StringComparer.Ordinal);
            while (value is JsonObject node)
            {
                if (!node.ContainsKey("$ref")) return node;
                string? address = Text(node["$ref"]);
                if (address == null || !address.StartsWith("#/", StringComparison.Ordinal) || !references.Add(address))
                {
                    Warn(context, $"Ссылка «{address ?? ""}» пропущена. Поддерживаются локальные указатели без циклов.");
                    return null;
                }
                if (allowDescription) description ??= Text(node["description"]);
                if (node.Any(pair => pair.Key != "$ref" && (!allowDescription || pair.Key != "description")))
                    Warn(context, $"Дополнительные атрибуты рядом со ссылкой «{address}» пропущены.");
                value = root;
                foreach (string part in Uri.UnescapeDataString(address[2..]).Split('/'))
                {
                    string key = part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
                    value = value switch
                    {
                        JsonObject map => map[key],
                        JsonArray array when int.TryParse(key, out int index) && index >= 0 && index < array.Count => array[index],
                        _ => null
                    };
                }
                if (value is not JsonObject)
                {
                    Warn(context, $"Ссылка «{address}» не разрешилась в объект.");
                    return null;
                }
            }
            Warn(context, "Ожидается объект. Значение пропущено.");
            return null;
        }

        private void CheckKeywords(JsonObject node, string context, params string[] handled)
        {
            var unknown = node.Select(pair => pair.Key).Where(key => !key.StartsWith("x-", StringComparison.Ordinal) &&
                !handled.Contains(key, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (unknown.Length != 0) Warn(context, "Не перенесены атрибуты " + string.Join(", ", unknown) + ".");
        }

        private void Warn(string context, string message)
        {
            if (warnings.Count < 120) warnings.Add($"{context}: {message}");
            else if (warnings.Count == 120) warnings.Add("Показаны первые 120 предупреждений импорта.");
        }
    }

    internal static JsonObject WriteOpenApi(ApiCatalogDocument document)
    {
        var api = document.Api;
        var root = new JsonObject { ["openapi"] = "3.1.1", ["info"] = new JsonObject { ["title"] = api.Name, ["version"] = api.Version ?? "1" } };
        if (api.Version == null) root["x-tracedesk-version-unspecified"] = true;
        Set(root, "x-tracedesk-environment", api.Environment);
        Set(root, "x-tracedesk-host", api.Host);
        if (api.Servers.Length > 0) root["servers"] = WriteServers(api.Servers);
        else if (api.HostUrl is { } host)
        {
            root["servers"] = WriteServers([new(host, api.Environment, [])]);
            root["x-tracedesk-host-server"] = true;
        }
        var paths = new JsonObject();
        foreach (var group in document.Methods.GroupBy(method => method.Path))
        {
            var path = new JsonObject();
            foreach (var method in group) path.Add(method.Method.ToLowerInvariant(), WriteOperation(method));
            paths.Add(group.Key, path);
        }
        root["paths"] = paths;
        return root;
    }

    private static JsonObject WriteOperation(ApiCatalogMethod method)
    {
        var result = new JsonObject { ["summary"] = method.Name };
        Set(result, "description", method.Description);
        Set(result, "x-tracedesk-version", method.Version);
        if (method.Parameters.Length > 0) result["parameters"] = new JsonArray(method.Parameters.Select(parameter =>
        {
            var value = new JsonObject { ["name"] = parameter.Name, ["in"] = parameter.Location, ["required"] = parameter.Required };
            Set(value, "description", parameter.Description);
            if (parameter.Schema != null) value["schema"] = WriteOpenApiSchema(parameter.Schema);
            return value;
        }).ToArray());
        if (method.RequestBody is { } request)
        {
            var body = new JsonObject { ["required"] = request.Required, ["content"] = WriteContent(request.Content, WriteOpenApiSchema) };
            Set(body, "description", request.Description);
            result["requestBody"] = body;
        }
        var responses = new JsonObject();
        foreach (var response in method.Responses)
        {
            var value = new JsonObject { ["description"] = response.Description ?? "" };
            if (response.Content.Count > 0) value["content"] = WriteContent(response.Content, WriteOpenApiSchema);
            responses.Add(response.Code, value);
        }
        if (responses.Count > 0) result["responses"] = responses;
        return result;
    }

    private static JsonObject WriteOpenApiSchema(ApiCatalogSchema schema)
    {
        var result = WriteScalarSchema(schema);
        if (schema.Fields.Count > 0)
        {
            var fields = new JsonObject();
            foreach (var (name, field) in schema.Fields) fields.Add(name, WriteOpenApiSchema(field));
            result["properties"] = fields;
        }
        if (schema.Required.Length > 0) result["required"] = StringArray(schema.Required);
        if (schema.Items != null) result["items"] = WriteOpenApiSchema(schema.Items);
        return result;
    }
}
