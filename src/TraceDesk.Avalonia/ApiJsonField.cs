using System.Text;
using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed record ApiJsonField(string Path, ApiCatalogSchema Schema, bool? Required, int ValueOffset, int ValueLength)
{
    internal static ApiJsonField? Find(string text, int offset, ApiCatalogSchema schema) =>
        offset >= 0 && offset < text.Length ? new Lookup(text).Find(offset, schema) : null;

    internal sealed class Lookup
    {
        private static readonly JsonReaderOptions Options = new() { AllowTrailingCommas = true, MaxDepth = 256 };
        private readonly string text;
        private readonly int start;
        private readonly byte[] bytes;
        private readonly bool valid;

        internal Lookup(string text)
        {
            this.text = text;
            start = text.StartsWith('\uFEFF') ? 1 : 0;
            bytes = Encoding.UTF8.GetBytes(start == 0 ? text : text[start..]);
            try
            {
                var reader = new Utf8JsonReader(bytes, Options);
                if (!reader.Read()) return;
                while (reader.Read()) { } // Validate the entire draft before offering an edit.
                valid = true;
            }
            catch (JsonException) { }
        }

        internal ApiJsonField? Find(int offset, ApiCatalogSchema schema)
        {
            if (!valid || offset < start || offset >= text.Length) return null;
            int target = Encoding.UTF8.GetByteCount(text.AsSpan(start, offset - start));
            var reader = new Utf8JsonReader(bytes, Options);
            reader.Read();
            var result = ReadField(ref reader, schema, "$", null, target, keySelected: false);
            if (result is not { } field) return null;
            int begin = (int)field.Offset;
            return new(field.Path, field.Schema, field.Required, start + Encoding.UTF8.GetCharCount(bytes.AsSpan(0, begin)),
                Encoding.UTF8.GetCharCount(bytes.AsSpan(begin, (int)field.Length)));
        }
    }

    private sealed record TokenField(string Path, ApiCatalogSchema Schema, bool? Required, long Offset, long Length);

    private static TokenField? ReadField(ref Utf8JsonReader reader, ApiCatalogSchema? schema, string path, bool? required,
        int target, bool keySelected)
    {
        bool container = reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray;
        if (schema == null)
        {
            reader.Skip();
            return null;
        }
        if (keySelected || Contains(reader.TokenStartIndex, reader.BytesConsumed, target))
            return new(path, schema, required, reader.TokenStartIndex, container ? 0 : reader.BytesConsumed - reader.TokenStartIndex);
        if (!container || reader.TokenStartIndex > target) return null;

        int index = 0;
        while (reader.Read() && reader.TokenStartIndex <= target)
        {
            if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                return Contains(reader.TokenStartIndex, reader.BytesConsumed, target)
                    ? new(path, schema, required, reader.TokenStartIndex, 0) : null;
            TokenField? result;
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                string name = reader.GetString()!;
                bool selected = Contains(reader.TokenStartIndex, reader.TokenStartIndex + reader.ValueSpan.Length + 2, target);
                var child = schema.Fields.GetValueOrDefault(name);
                string childPath = ApiCatalogWindow.PropertyPath(path, name);
                bool needed = schema.Required.Contains(name, StringComparer.Ordinal);
                result = reader.Read() ? ReadField(ref reader, child, childPath, needed, target, selected) : null;
            }
            else result = ReadField(ref reader, schema.Items, $"{path}[{index++}]", null, target, keySelected: false);
            if (result != null || reader.BytesConsumed > target) return result;
        }
        return null;
    }

    private static bool Contains(long first, long end, int offset) => first <= offset && offset < end;
}
