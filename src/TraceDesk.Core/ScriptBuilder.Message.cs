using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace TraceDesk.Core;

public static partial class ScriptBuilder
{
    // Do not decode a body on a header-only path. Body buffers are replaced, never edited in place.
    internal sealed class Message(Packet packet, bool partial)
    {
        public readonly Packet Packet = packet;
        public bool Partial => partial;
        private string? text;
        private JsonNode? json;
        private Encoding? encoding;
        private int preambleLength;
        private bool parsed;
        public bool JsonChanged;

        public JsonNode? Json
        {
            get
            {
                if (!parsed) { json = JsonNode.Parse(Text); parsed = true; }
                return json;
            }
        }

        public string Text => JsonChanged ? json!.ToJsonString() : text ??= Decode(Packet, out encoding, out preambleLength);

        public void Flush()
        {
            if (JsonChanged) SetText(Text, true);
        }

        public void SetText(string value, bool keepJson = false)
        {
            var charset = encoding ?? Charset(Packet, []);
            int prefix = value.Length == 0 ? 0 : preambleLength;
            int length = charset.GetByteCount(value);
            if (length > TransportWire.BodyLimit - prefix) throw new ArgumentException("Тело превышает лимит обработки.");
            var bytes = new byte[prefix + length];
            if (prefix != 0) charset.Preamble.CopyTo(bytes);
            charset.GetBytes(value, bytes.AsSpan(prefix));
            Packet.Body = bytes;
            Packet.Headers.RemoveAll(h => h.Name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
            MessageEdits.FixBodyHeaders(Packet);
            text = value;
            JsonChanged = false;
            if (!keepJson) { parsed = false; json = null; }
        }

        public void ResetDecoded()
        {
            text = null;
            encoding = null;
            preambleLength = 0;
            json = null;
            parsed = false;
        }

        public Packet Snapshot()
        {
            Flush();
            return ShallowCopy(Packet);
        }
    }

    private static Packet ShallowCopy(Packet original)
    {
        var packet = original.Copy(0);
        packet.Body = original.Body;
        return packet;
    }

    private static Encoding Charset(Packet packet, ReadOnlySpan<byte> bytes)
    {
        MediaTypeHeaderValue.TryParse(HttpInspectorData.ContentType(packet), out var mime);
        if (mime?.CharSet?.Trim('"') is { Length: > 0 } name)
            return CodePagesEncodingProvider.Instance.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                ?? Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        if (bytes.StartsWith(Encoding.Unicode.Preamble)) return new UnicodeEncoding(false, true, true);
        if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble)) return new UnicodeEncoding(true, true, true);
        return new UTF8Encoding(true, true);
    }

    private static string Decode(Packet packet, out Encoding charset, out int prefix)
    {
        var bytes = packet.Body;
        var encodings = packet.Headers.Where(h => h.Name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase))
            .SelectMany(h => h.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        foreach (var encoding in encodings.Reverse())
        {
            if (encoding.Equals("identity", StringComparison.OrdinalIgnoreCase)) continue;
            using var input = new MemoryStream(bytes, false);
            using Stream decoder = encoding.ToLowerInvariant() switch
            {
                "gzip" => new GZipStream(input, CompressionMode.Decompress),
                "deflate" => new ZLibStream(input, CompressionMode.Decompress),
                "br" => new BrotliStream(input, CompressionMode.Decompress),
                _ => throw new ArgumentException("Неподдерживаемое сжатие тела.")
            };
            using var output = new MemoryStream();
            var buffer = new byte[32768];
            int length;
            while ((length = decoder.Read(buffer)) > 0)
            {
                if (output.Length + length > TransportWire.BodyLimit) throw new InvalidDataException("Слишком большое распакованное тело.");
                output.Write(buffer, 0, length);
            }
            bytes = output.ToArray();
        }
        charset = Charset(packet, bytes);
        prefix = bytes.AsSpan().StartsWith(charset.Preamble) ? charset.Preamble.Length : 0;
        return charset.GetString(bytes.AsSpan(prefix));
    }

    private sealed record Pair(string Name, string Value, string? Raw = null)
    {
        public string Encode() => Raw ?? WebUtility.UrlEncode(Name) + "=" + WebUtility.UrlEncode(Value);
    }

    private static List<Pair> Pairs(Message message, BuilderTarget target)
    {
        if (target == BuilderTarget.Header)
        {
            message.Flush();
            return message.Packet.Headers.Select(h => new Pair(h.Name, h.Value)).ToList();
        }
        if (target == BuilderTarget.Form && !IsForm(message.Packet)) return [];
        string source = target == BuilderTarget.Query ? new Uri(message.Packet.Url).Query : message.Text;
        if (target == BuilderTarget.Query && source.StartsWith('?')) source = source[1..];
        if (source.Length == 0) return [];
        return source.Split('&').Select(part =>
        {
            var kv = part.Split('=', 2);
            return new Pair(WebUtility.UrlDecode(kv[0]), kv.Length == 2 ? WebUtility.UrlDecode(kv[1]) : "", part);
        }).ToList();
    }

    private static bool IsForm(Packet packet) =>
        MediaTypeHeaderValue.TryParse(HttpInspectorData.ContentType(packet), out var mime) &&
        string.Equals(mime.MediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<int> Matching(List<Pair> pairs, BuilderTarget target, string name, int occurrence)
    {
        var comparison = target == BuilderTarget.Header ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        int n = 0;
        for (int i = 0; i < pairs.Count; i++)
            if (pairs[i].Name.Equals(name, comparison) && (++n == occurrence || occurrence == 0)) yield return i;
    }

    private static void EditPairs(Message msg, StepContext context)
    {
        var step = context.Step;
        var target = step.Target;
        var pairs = Pairs(msg, target);
        var indices = Matching(pairs, target, step.Name, step.Occurrence).ToArray();
        if (step.Operation == BuilderOperation.Add || indices.Length == 0 && step.Operation == BuilderOperation.Upsert)
        {
            if (!context.Matches(indices.Length == 0 ? null : new Scalar(pairs[indices[0]].Value))) return;
            context.RecordPosition(Matching(pairs, target, step.Name, 0).Count() + 1);
            pairs.Add(new(step.Name, step.Value));
            context.Found = context.Changed = true;
            context.After = step.Value;
        }
        else
        {
            if (indices.Length == 0) context.Matches(null);
            for (int position = indices.Length - 1; position >= 0; position--)
            {
                int i = indices[position];
                var old = pairs[i];
                if (!context.Matches(new(old.Value))) continue;
                context.RecordPosition(step.Occurrence == 0 ? position + 1 : step.Occurrence);
                context.Found = true;
                if (step.Operation == BuilderOperation.Remove)
                {
                    pairs.RemoveAt(i);
                    context.Changed = true;
                    context.After = null;
                    continue;
                }
                bool rename = step.Operation == BuilderOperation.Rename;
                string value = rename ? old.Value : Replace(step, old.Value);
                string name = rename ? step.Value : old.Name;
                if (old.Value == value && old.Name == name) continue;
                context.After = rename ? name : value;
                pairs[i] = new(name, value);
                context.Changed = true;
            }
        }
        if (!context.Changed) return;
        if (target == BuilderTarget.Header)
        {
            var headers = pairs.Select(p => new Header(p.Name, p.Value)).ToList();
            foreach (var h in headers) TransportWire.ValidateHeader(h);
            msg.Packet.Headers = headers;
            if (step.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                step.Value.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) msg.ResetDecoded();
            return;
        }
        var encoded = string.Join("&", pairs.Select(p => p.Encode()));
        if (target == BuilderTarget.Form) msg.SetText(encoded);
        else msg.Packet.Url = msg.Packet.Url.Split('?', 2)[0] + (pairs.Count == 0 ? "" : "?" + encoded);
    }

    internal static bool ChangeHost(Packet packet, string host)
    {
        ValidateHost(host);
        var uri = new Uri(packet.Url);
        var dest = new UriBuilder(uri) { Host = host }.Uri;
        if (dest.IdnHost == uri.IdnHost) return false;
        if (dest.Scheme != uri.Scheme || dest.Port != uri.Port || dest.UserInfo.Length > 0)
            throw new ArgumentException("Укажите только имя хоста без схемы и порта.");
        packet.Url = dest.AbsoluteUri;
        packet.Headers.RemoveAll(h => h.Name.Equals("Host", StringComparison.OrdinalIgnoreCase));
        packet.Headers.Add(new("Host", dest.Authority));
        return true;
    }

    private static void EditSingle(Message msg, StepContext context)
    {
        var step = context.Step;
        var packet = msg.Packet;
        var uri = step.Target == BuilderTarget.Body ? null : new Uri(packet.Url);
        string current;
        try
        {
            current = step.Target switch
            {
                BuilderTarget.Host => uri!.IdnHost,
                BuilderTarget.Path => uri!.AbsolutePath,
                _ => msg.Text
            };
        }
        catch (Exception ex) when (step.Target == BuilderTarget.Body &&
            step.Operation is BuilderOperation.Set or BuilderOperation.Remove &&
            (step.Mode == BuilderMode.Always || step.Conditions.All(c => c.Source != BuilderSource.Current)) &&
            ex is DecoderFallbackException or InvalidDataException)
        {
            // A whole-body overwrite needs no readable input unless a condition tests that input.
            if (!context.Matches(null)) return;
            string value = step.Operation == BuilderOperation.Remove ? "" : step.Value;
            msg.SetText(value);
            context.Before = "Двоичные данные";
            context.After = value;
            context.Found = context.Changed = true;
            return;
        }
        if (!context.Matches(new(current))) return;
        context.Found = true;
        string next = step.Operation == BuilderOperation.Remove ? "" : Replace(step, current);
        if (next == current) return;
        switch (step.Target)
        {
            case BuilderTarget.Host:
                if (!ChangeHost(packet, next)) return;
                next = new Uri(packet.Url).IdnHost;
                break;
            case BuilderTarget.Path:
                ValidatePath(next);
                var modified = new Uri(uri!.GetLeftPart(UriPartial.Authority) + next + uri.Query);
                if (modified.Authority != uri.Authority) throw new ArgumentException("Недопустимый путь.");
                next = modified.AbsolutePath;
                if (next == current) return;
                packet.Url = modified.AbsoluteUri;
                break;
            default:
                msg.SetText(next);
                break;
        }
        context.After = next;
        context.Changed = true;
    }

    public static IReadOnlyList<BuilderField> Fields(Packet packet, bool response, bool partial = false)
    {
        var fields = new List<BuilderField>();
        var message = new Message(packet, partial);
        if (!response && Uri.TryCreate(packet.Url, UriKind.Absolute, out var url))
        {
            fields.Add(new(BuilderTarget.Host, "Host", url.IdnHost, "String", 0, 0));
            fields.Add(new(BuilderTarget.Path, "Path", url.AbsolutePath, "String", 0, 0));
            AddPairs(BuilderTarget.Query);
        }
        AddPairs(BuilderTarget.Header);
        if (partial) return fields;
        try
        {
            var text = message.Text;
            fields.Add(new(BuilderTarget.Body, "", text, "String", 0, 0));
            if (IsForm(packet))
                AddPairs(BuilderTarget.Form);
            else if (text.AsSpan().TrimStart() is ['{' or '[', ..])
                JsonFields(fields, message.Json, "", 0);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or IOException or InvalidDataException or NotSupportedException)
        {
            // An unsupported body does not prevent editing the URL or headers.
        }
        return fields;

        void AddPairs(BuilderTarget target)
        {
            var counts = new Dictionary<string, int>(target == BuilderTarget.Header ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var pair in Pairs(message, target))
            {
                var n = counts[pair.Name] = counts.GetValueOrDefault(pair.Name) + 1;
                if (!response && target == BuilderTarget.Header && pair.Name.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
                fields.Add(new(target, pair.Name, pair.Value, "String", n, 0));
            }
        }
    }
}
