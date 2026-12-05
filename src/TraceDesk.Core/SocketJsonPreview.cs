using System.Text.Json;

namespace TraceDesk.Core;

internal static class SocketJsonPreview
{
    internal const int Limit = 32 * 1024;

    internal static byte[] ForText(byte[] bytes, ulong size, out string detail)
    {
        detail = "";
        var json = bytes.AsSpan();
        if (json.StartsWith("\uFEFF"u8)) json = json[3..];
        json = json.TrimStart(" \t\r\n"u8);
        bool container = !json.IsEmpty && json[0] is (byte)'{' or (byte)'[';
        if (size > (ulong)bytes.Length)
        {
            detail = container ? "Сообщение превышает лимит просмотра JSON (32 КиБ)" : "Первые 32 КиБ";
            return container ? [] : bytes;
        }

        // Replace only the byte ranges occupied by Token values. Keep all other JSON
        // bytes, including duplicate keys, number precision and string escapes.
        var reader = new Utf8JsonReader(json);
        using var output = new MemoryStream();
        int offset = bytes.Length - json.Length;
        int copied = 0;
        try
        {
            while (reader.Read())
            {
                // Validate escaped strings before the inspector decodes them for pretty printing.
                if (reader.TokenType == JsonTokenType.String && reader.ValueIsEscaped) _ = reader.GetString();
                if (reader.TokenType != JsonTokenType.PropertyName ||
                    !string.Equals(reader.GetString(), "Token", StringComparison.OrdinalIgnoreCase)) continue;
                reader.Read();
                int start = offset + (int)reader.TokenStartIndex;
                reader.Skip();
                output.Write(bytes.AsSpan(copied, start - copied));
                output.Write("\"[скрыто]\""u8);
                copied = offset + (int)reader.BytesConsumed;
            }
            if (copied == 0) return bytes;
            output.Write(bytes.AsSpan(copied));
            detail = "Значение Token скрыто";
            return output.ToArray();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            if (!container) return bytes;
            detail = "Некорректный JSON. Содержимое не сохранено, поскольку значения Token нельзя надёжно скрыть.";
            return [];
        }
    }
}
