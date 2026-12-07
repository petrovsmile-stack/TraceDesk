using System.Text.Json;
using System.Text.Json.Nodes;

namespace TraceDesk.Core;

internal sealed record ApiCatalogDocument(ApiCatalogApi Api, ApiCatalogMethod[] Methods);

internal sealed record ApiCatalogApi(string Name, string? Environment, string? Host, string? Version, ApiCatalogServer[] Servers)
{
    internal string? HostUrl => Host == null || Host.Contains("://", StringComparison.Ordinal) || Host.StartsWith('/')
        ? Host : "https://" + Host;

    internal string Identity => JsonSerializer.Serialize(new[] { Name }.Concat(
        (Servers.Length > 0 ? Servers.Select(server => server.Url) : HostUrl is { } host ? [host] : Array.Empty<string>())
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
}

internal sealed record ApiCatalogServer(string Url, string? Description, Dictionary<string, ApiCatalogServerVariable> Variables);
internal sealed record ApiCatalogServerVariable(string Default, string? Description, string[] Values);

internal sealed record ApiCatalogMethod(string Method, string Path, string Name, string? Version, string? Description,
    ApiCatalogParameter[] Parameters, ApiCatalogBody? RequestBody, ApiCatalogResponse[] Responses)
{
    internal (string Method, string Path) Identity => (Method, Path);
    internal string Signature => $"{Method} {Path}";
}

internal sealed record ApiCatalogParameter(string Name, string Location, bool Required, string? Description, ApiCatalogSchema? Schema)
{
    internal (string Location, string Name) Identity => (Location, Location == "header" ? Name.ToLowerInvariant() : Name);
}

internal sealed record ApiCatalogBody(string? Description, bool Required, Dictionary<string, ApiCatalogSchema?> Content);
internal sealed record ApiCatalogResponse(string Code, string? Description, Dictionary<string, ApiCatalogSchema?> Content);
internal sealed record ApiCatalogSchema(string[] Types, string? Format, string? Description, JsonElement[] Values,
    Dictionary<string, ApiCatalogSchema> Fields, string[] Required, ApiCatalogSchema? Items);

internal sealed record ApiCatalogImport(string Format, ApiCatalogDocument Document, string[] Warnings);
internal enum ApiCatalogChange { New, Updated, Unchanged }
internal sealed record ApiCatalogImportRow(ApiCatalogMethod Method, ApiCatalogChange Change);
internal sealed record ApiCatalogImportPlan(ApiCatalogImport Import, ApiCatalogImportRow[] Rows, bool MetadataChanged, int Revision)
{
    internal bool HasChanges => Rows.Length != 0 && (MetadataChanged || Rows.Any(row => row.Change != ApiCatalogChange.Unchanged));
}

internal sealed class ApiCatalogStore
{
    private static readonly JsonSerializerOptions StorageJson = new() { WriteIndented = true };
    private readonly string path;
    private readonly object gate = new();
    private ApiCatalogDocument[] documents;
    private int revision;

    internal ApiCatalogStore(string profile)
    {
        path = Path.Combine(profile, "api-catalog.json");
        if (!File.Exists(path)) { documents = []; return; }
        using var file = File.OpenRead(path);
        documents = JsonSerializer.Deserialize<ApiCatalogDocument[]>(file) ?? throw new InvalidDataException("Пустой каталог API.");
    }

    internal IReadOnlyList<ApiCatalogDocument> Documents { get { lock (gate) return documents; } }

    internal ApiCatalogImportPlan Preview(ApiCatalogImport import)
    {
        lock (gate)
        {
            var incoming = import.Document;
            var current = documents.FirstOrDefault(document => document.Api.Identity == incoming.Api.Identity);
            var methods = current?.Methods.ToDictionary(method => method.Identity) ?? [];
            var rows = incoming.Methods.Select(method => new ApiCatalogImportRow(method,
                !methods.TryGetValue(method.Identity, out var saved) ? ApiCatalogChange.New :
                Equivalent(method, saved) ? ApiCatalogChange.Unchanged : ApiCatalogChange.Updated)).ToArray();
            return new(import, rows, current == null || !Equivalent(incoming.Api, current.Api), revision);
        }
    }

    internal void Apply(ApiCatalogImportPlan preview)
    {
        lock (gate)
        {
            if (preview.Revision != revision) throw new InvalidOperationException("Каталог изменился. Откройте предпросмотр заново.");
            if (!preview.HasChanges) return;
            var incoming = preview.Import.Document;
            var updated = documents.ToList();
            int position = updated.FindIndex(document => document.Api.Identity == incoming.Api.Identity);
            if (position < 0) updated.Add(incoming);
            else
            {
                var previous = updated[position].Methods;
                var replacements = preview.Rows.Where(row => row.Change == ApiCatalogChange.Updated)
                    .ToDictionary(row => row.Method.Identity, row => row.Method);
                var methods = previous.Select(method => replacements.GetValueOrDefault(method.Identity) ?? method)
                    .Concat(preview.Rows.Where(row => row.Change == ApiCatalogChange.New).Select(row => row.Method)).ToArray();
                updated[position] = new(incoming.Api, methods);
            }
            WriteAtomic(path, JsonSerializer.Serialize(updated, StorageJson));
            documents = updated.ToArray();
            revision++;
        }
    }

    internal static bool Equivalent<T>(T first, T second) =>
        JsonNode.DeepEquals(JsonSerializer.SerializeToNode(first), JsonSerializer.SerializeToNode(second));

    internal static void WriteAtomic(string path, string content)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
