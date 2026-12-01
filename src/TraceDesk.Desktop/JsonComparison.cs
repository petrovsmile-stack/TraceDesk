using System.Buffers;
using System.Text;
using System.Text.Json;

namespace TraceDesk.Desktop;

internal static partial class JsonComparison
{
    private static readonly JsonDocumentOptions ParseOptions = new() { AllowTrailingCommas = true };

    internal static string Normalize(string text, CancellationToken token)
    {
        using var document = JsonDocument.Parse(text, ParseOptions);
        return Serialize(document.RootElement, token);
    }

    internal static bool MatchesInOrder(string left, string right, CancellationToken token)
    {
        if (left == right) return true;
        using var a = JsonDocument.Parse(left, ParseOptions);
        using var b = JsonDocument.Parse(right, ParseOptions);
        return SameNode(a.RootElement, b.RootElement, token);
    }

    private static bool SameNode(JsonElement left, JsonElement right, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (left.ValueKind != right.ValueKind) return false;
        return left.ValueKind switch
        {
            JsonValueKind.Object => left.GetPropertyCount() == right.GetPropertyCount() &&
                left.EnumerateObject().Zip(right.EnumerateObject()).All(pair =>
                    pair.First.NameEquals(pair.Second.Name) && SameNode(pair.First.Value, pair.Second.Value, token)),
            JsonValueKind.Array => left.GetArrayLength() == right.GetArrayLength() &&
                left.EnumerateArray().Zip(right.EnumerateArray()).All(pair => SameNode(pair.First, pair.Second, token)),
            JsonValueKind.String => left.GetString() == right.GetString(),
            JsonValueKind.Number => left.GetRawText() == right.GetRawText(),
            _ => true
        };
    }

    private static string Serialize(JsonElement value, CancellationToken token)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        Write(writer, value, token);
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var group in value.EnumerateObject().GroupBy(property => property.Name, StringComparer.Ordinal)
                             .OrderBy(group => group.Key, StringComparer.Ordinal))
                {
                    if (group.Count() == 1)
                    {
                        writer.WritePropertyName(group.Key);
                        Write(writer, group.First().Value, token);
                        continue;
                    }
                    foreach (var member in group.Select(property => SortKey(property.Value, token)).Order(StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(group.Key);
                        writer.WriteRawValue(member, skipInputValidation: true);
                    }
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                if (value.GetArrayLength() <= 1)
                {
                    foreach (var child in value.EnumerateArray()) Write(writer, child, token);
                }
                else
                {
                    foreach (var child in value.EnumerateArray().Select(child => SortKey(child, token)).Order(StringComparer.Ordinal))
                        writer.WriteRawValue(child, skipInputValidation: true);
                }
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(value.GetString());
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static string SortKey(JsonElement value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return value.ValueKind switch
        {
            JsonValueKind.Object or JsonValueKind.Array => Serialize(value, token),
            JsonValueKind.String => JsonSerializer.Serialize(value.GetString()),
            _ => value.GetRawText()
        };
    }
}
