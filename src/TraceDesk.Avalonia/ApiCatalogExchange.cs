using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TraceDesk.Core;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;

namespace TraceDesk.Avalonia;

internal enum ApiCatalogFileFormat { OpenApiYaml, OpenApiJson, TraceDeskJson }

internal static class ApiCatalogExchange
{
    private const int FileLimit = 64 * 1024 * 1024;

    internal static async Task<ApiCatalogImport> ReadAsync(Stream stream)
    {
        if (stream.CanSeek && stream.Length > FileLimit) throw new InvalidDataException("Размер файла больше 64 МиБ.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var buffer = new char[8192];
        var contents = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            if (contents.Length + read > FileLimit) throw new InvalidDataException("Размер файла больше 64 МиБ.");
            contents.Append(buffer, 0, read);
        }
        return await Task.Run(() => Read(contents.ToString())).ConfigureAwait(false);
    }

    internal static ApiCatalogImport Read(string text)
    {
        text = text.TrimStart('\uFEFF');
        var beginning = text.AsSpan().TrimStart();
        if (beginning.IsEmpty) throw new InvalidDataException("Файл пуст.");
        try
        {
            if (beginning[0] == '{')
            {
                JsonObject? json = null;
                try { json = JsonNode.Parse(text, documentOptions: new() { MaxDepth = 128 }) as JsonObject; }
                catch (JsonException) { }
                if (json != null) return ApiCatalogJson.Read(json, yaml: false);
            }
            var deserializer = new DeserializerBuilder().WithDuplicateKeyChecking().WithMaximumRecursion(128)
                .WithAttemptingUnquotedStringTypeDeserialization().Build();
            var value = deserializer.Deserialize<object>(text);
            int budget = 1_000_000;
            var root = ToJson(value, 0, ref budget) as JsonObject ?? throw new InvalidDataException("Ожидается объект JSON или YAML.");
            return ApiCatalogJson.Read(root, yaml: true);
        }
        catch (Exception ex) when (ex is YamlException or JsonException or ArgumentException or FormatException or OverflowException)
        { throw new InvalidDataException($"Не удалось прочитать описание API. {ex.Message}", ex); }
    }

    private static JsonNode? ToJson(object? value, int depth, ref int budget)
    {
        if (depth > 128 || --budget <= 0) throw new InvalidDataException("Достигнут предел размера или вложенности YAML.");
        if (value is IDictionary dictionary)
        {
            var result = new JsonObject();
            foreach (DictionaryEntry item in dictionary)
            {
                if (item.Key is IDictionary or IList) throw new InvalidDataException("Сложный ключ YAML нельзя перенести в OpenAPI.");
                string key = Convert.ToString(item.Key, CultureInfo.InvariantCulture) ?? throw new InvalidDataException("Пустой ключ YAML.");
                result.Add(key, ToJson(item.Value, depth + 1, ref budget));
            }
            return result;
        }
        if (value is IList list)
        {
            var result = new JsonArray();
            foreach (var item in list) result.Add(ToJson(item, depth + 1, ref budget));
            return result;
        }
        return JsonSerializer.SerializeToNode(value);
    }

    internal static string Write(ApiCatalogDocument document, ApiCatalogFileFormat format)
    {
        if (format == ApiCatalogFileFormat.TraceDeskJson) return ApiCatalogJson.WriteJson(ApiCatalogJson.WriteNative(document));
        var openApi = ApiCatalogJson.WriteOpenApi(document);
        if (format == ApiCatalogFileFormat.OpenApiJson) return ApiCatalogJson.WriteJson(openApi);
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        new YamlStream(new YamlDocument(ToYaml(openApi))).Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    private static YamlScalarNode Quoted(string value) => new(value) { Style = ScalarStyle.DoubleQuoted };

    private static YamlNode ToYaml(JsonNode? value)
    {
        if (value is JsonObject map)
        {
            var result = new YamlMappingNode();
            foreach (var (key, entry) in map) result.Add(Quoted(key), ToYaml(entry));
            return result;
        }
        if (value is JsonArray array) return new YamlSequenceNode(array.Select(ToYaml));
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? text)) return Quoted(text ?? "");
        return new YamlScalarNode(value?.ToJsonString() ?? "null") { Style = ScalarStyle.Plain };
    }
}
