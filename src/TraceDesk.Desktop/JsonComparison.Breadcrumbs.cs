using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TraceDesk.Desktop;

internal static partial class JsonComparison
{
    private sealed class BreadcrumbContainer(bool array, string? label, bool namedProperty)
    {
        internal bool IsArray { get; } = array;
        internal string? Label { get; } = label;
        internal bool IsNamedProperty { get; } = namedProperty;
        internal int NextIndex { get; set; }
    }

    internal static Dictionary<int, string> FoldBreadcrumbs(string json,
        IReadOnlyList<(int Row, int Offset)> resumePoints, CancellationToken cancellation)
    {
        var trimmed = json.AsSpan().TrimStart();
        if (resumePoints.Count == 0 || trimmed.IsEmpty || trimmed[0] is not ('{' or '[')) return [];

        var targets = new (int Row, int Offset)[resumePoints.Count];
        int characters = 0, bytes = 0;
        for (int i = 0; i < targets.Length; i++)
        {
            var (row, offset) = resumePoints[i];
            bytes += Encoding.UTF8.GetByteCount(json.AsSpan(characters, offset - characters));
            targets[i] = (row, bytes);
            characters = offset;
        }

        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json),
            new JsonReaderOptions { AllowTrailingCommas = true, MaxDepth = 256 });
        var paths = new Dictionary<int, string>();
        var containers = new List<BreadcrumbContainer>();
        string? pendingProperty = null;
        int targetIndex = 0;
        try
        {
            while (reader.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                // A line starting with a closing brace still belongs to that container.
                while (targetIndex < targets.Length && targets[targetIndex].Offset <= reader.TokenStartIndex)
                {
                    if (containers.Any(part => part.IsNamedProperty))
                        paths.Add(targets[targetIndex].Row, string.Join(" › ", containers.Skip(1).Select(part => part.Label)));
                    targetIndex++;
                }

                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName:
                        pendingProperty = reader.GetString();
                        break;
                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        containers.RemoveAt(containers.Count - 1);
                        break;
                    default:
                        var parent = containers.LastOrDefault();
                        bool namedProperty = pendingProperty != null;
                        string? name = parent?.IsArray == true
                            ? (parent.NextIndex++).ToString(CultureInfo.InvariantCulture)
                            : pendingProperty;
                        pendingProperty = null;
                        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                        {
                            bool array = reader.TokenType == JsonTokenType.StartArray;
                            if (name != null && (name.Length == 0 || name.Any(char.IsControl))) name = JsonSerializer.Serialize(name);
                            containers.Add(new(array, name == null ? null : (array ? "[ ] " : "{ } ") + name, namedProperty));
                        }
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return []; }
        return paths;
    }
}
