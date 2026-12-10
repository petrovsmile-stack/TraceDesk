using System.Buffers;
using System.Text;
using System.Text.Json;

namespace TraceDesk.Core;

internal static partial class JsonComparison
{
    private static readonly JsonDocumentOptions ParseOptions = new() { AllowTrailingCommas = true };

    internal static string Normalize(string text, CancellationToken token, bool ignoreWhitespace = false)
    {
        using var document = JsonDocument.Parse(text, ParseOptions);
        return Serialize(document.RootElement, token, ignoreWhitespace);
    }

    internal static bool MatchesInOrder(string left, string right, CancellationToken token, bool ignoreWhitespace)
    {
        if (left == right) return true;
        using var a = JsonDocument.Parse(left, ParseOptions);
        using var b = JsonDocument.Parse(right, ParseOptions);
        return SameNode(a.RootElement, b.RootElement, token, ignoreWhitespace);
    }

    private static bool SameNode(JsonElement left, JsonElement right, CancellationToken token, bool ignoreWhitespace)
    {
        token.ThrowIfCancellationRequested();
        if (left.ValueKind != right.ValueKind) return false;
        return left.ValueKind switch
        {
            JsonValueKind.Object => left.GetPropertyCount() == right.GetPropertyCount() &&
                left.EnumerateObject().Zip(right.EnumerateObject()).All(pair =>
                    pair.First.NameEquals(pair.Second.Name) && SameNode(pair.First.Value, pair.Second.Value, token, ignoreWhitespace)),
            JsonValueKind.Array => left.GetArrayLength() == right.GetArrayLength() &&
                left.EnumerateArray().Zip(right.EnumerateArray()).All(pair => SameNode(pair.First, pair.Second, token, ignoreWhitespace)),
            JsonValueKind.String => ignoreWhitespace
                ? SortKey(left, token, true) == SortKey(right, token, true)
                : left.GetString() == right.GetString(),
            JsonValueKind.Number => left.GetRawText() == right.GetRawText(),
            _ => true
        };
    }

    private static string Serialize(JsonElement value, CancellationToken token, bool ignoreWhitespace = false, bool ignoreArrayOrder = true)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        Write(writer, value, token, ignoreWhitespace, ignoreArrayOrder);
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value, CancellationToken token, bool ignoreWhitespace, bool ignoreArrayOrder)
    {
        token.ThrowIfCancellationRequested();
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var group in value.EnumerateObject().GroupBy(property => property.Name, StringComparer.Ordinal)
                             .OrderBy(group => group.Key, StringComparer.Ordinal))
                {
                    if (group.Count() == 1 || !ignoreArrayOrder)
                    {
                        foreach (var member in group)
                        {
                            writer.WritePropertyName(group.Key);
                            Write(writer, member.Value, token, ignoreWhitespace, ignoreArrayOrder);
                        }
                        continue;
                    }
                    foreach (var member in group.Select(property => SortKey(property.Value, token, ignoreWhitespace)).Order(StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(group.Key);
                        writer.WriteRawValue(member, skipInputValidation: true);
                    }
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                if (value.GetArrayLength() <= 1 || !ignoreArrayOrder)
                {
                    foreach (var child in value.EnumerateArray()) Write(writer, child, token, ignoreWhitespace, ignoreArrayOrder);
                }
                else
                {
                    foreach (var child in value.EnumerateArray().Select(child => SortKey(child, token, ignoreWhitespace)).Order(StringComparer.Ordinal))
                        writer.WriteRawValue(child, skipInputValidation: true);
                }
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                if (ignoreWhitespace) writer.WriteRawValue(SortKey(value, token, true), skipInputValidation: true);
                else writer.WriteStringValue(value.GetString());
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static string SortKey(JsonElement value, CancellationToken token, bool ignoreWhitespace = false, bool ignoreArrayOrder = true)
    {
        token.ThrowIfCancellationRequested();
        return value.ValueKind switch
        {
            JsonValueKind.Object or JsonValueKind.Array => Serialize(value, token, ignoreWhitespace, ignoreArrayOrder),
            JsonValueKind.String when ignoreWhitespace => LineComparison.WithoutWhitespace(JsonSerializer.Serialize(value.GetString())),
            JsonValueKind.String => JsonSerializer.Serialize(value.GetString()),
            _ => value.GetRawText()
        };
    }
}
