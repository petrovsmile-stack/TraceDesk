using System.Buffers;
using System.Globalization;
using System.Text;

namespace TraceDesk.Core;

/// <summary>Preserves unread bytes across CONNECT, body reads and the TLS handshake.</summary>
internal sealed class TransportWire(Stream stream) : Stream
{
    private readonly byte[] buffer = new byte[8192];
    private int offset;
    private int count;
    internal const int BodyLimit = 64 * 1024 * 1024;
    private const int HeaderLimit = 65536;

    public async Task<string> Line(CancellationToken token)
    {
        var bytes = new ArrayBufferWriter<byte>();
        while (true)
        {
            if (count == 0)
            {
                count = await stream.ReadAsync(buffer, token);
                offset = 0;
                if (count == 0) throw new EndOfStreamException();
            }
            int newline = Array.IndexOf(buffer, (byte)10, offset, count);
            int used = newline < 0 ? count : newline - offset + 1;
            if (bytes.WrittenCount + used > 8192) throw new InvalidDataException("Слишком длинная строка HTTP.");
            bytes.Write(buffer.AsSpan(offset, used));
            offset += used;
            count -= used;
            if (newline >= 0)
            {
                if (bytes.WrittenCount < 2 || bytes.WrittenSpan[^2] != 13) throw new InvalidDataException("Ожидается CRLF.");
                return Encoding.Latin1.GetString(bytes.WrittenSpan[..^2]);
            }
        }
    }

    public async Task<List<Header>> Headers(CancellationToken token, StringBuilder? original = null)
    {
        List<Header> result = [];
        int total = 0;
        while (true)
        {
            var line = await Line(token);
            original?.Append(line).Append("\r\n");
            if (line.Length == 0) return result;
            total += line.Length + 2;
            if (total > HeaderLimit) throw new InvalidDataException("Заголовки превышают 64 КиБ.");
            int colon = line.IndexOf(':');
            if (colon < 1) throw new InvalidDataException("Некорректный заголовок.");
            var header = new Header(line[..colon], line[(colon + 1)..].Trim(' ', '\t'));
            ValidateHeader(header);
            result.Add(header);
        }
    }

    public static bool IsToken(string name) => name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c));
    public static void ValidateHeader(Header header)
    {
        if (!IsToken(header.Name) || header.Value.Any(c => (c < 32 && c != '\t') || c == 127 || c > 255))
            throw new InvalidDataException("Недопустимое имя или значение заголовка.");
    }

    public async Task<byte[]> ReadBody(List<Header> headers, CancellationToken token)
    {
        var lengths = Values(headers, "Content-Length");
        var encodings = Values(headers, "Transfer-Encoding");
        if (encodings.Length > 0)
        {
            if (lengths.Length != 0 || encodings.Length != 1 || !encodings[0].Equals("chunked", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Неоднозначная или неподдерживаемая кодировка передачи.");
            using var output = new MemoryStream();
            while (true)
            {
                var size = (await Line(token)).Split(';', 2)[0];
                if (!long.TryParse(size, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var chunk) || chunk < 0 || chunk > BodyLimit - output.Length)
                    throw new InvalidDataException("Недопустимый размер блока HTTP.");
                if (chunk == 0) { await Headers(token); return output.ToArray(); }
                var start = (int)output.Length;
                output.SetLength(start + chunk);
                await ReadExactlyAsync(output.GetBuffer().AsMemory(start, (int)chunk), token);
                if (await Line(token) != "") throw new InvalidDataException("Некорректное завершение блока.");
            }
        }
        if (lengths.Length == 0) return [];
        if (lengths.Length != 1 || !int.TryParse(lengths[0], NumberStyles.None, CultureInfo.InvariantCulture, out int length) || length > BodyLimit)
            throw new InvalidDataException("Недопустимый Content-Length или тело превышает 64 МиБ.");
        var body = new byte[length];
        await ReadExactlyAsync(body, token);
        return body;
    }

    public static string[] Values(IEnumerable<Header> headers, string name) =>
        headers.Where(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).ToArray();

    public static List<Header> EndToEnd(List<Header> headers)
    {
        var forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "Connection", "Keep-Alive", "Proxy-Connection", "Proxy-Authenticate", "Proxy-Authorization", "Transfer-Encoding", "TE", "Trailer", "Upgrade" };
        foreach (var connection in Values(headers, "Connection"))
            foreach (var name in connection.Split(',')) forbidden.Add(name.Trim());
        return headers.Where(h => !forbidden.Contains(h.Name)).ToList();
    }

    public override ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken token = default)
    {
        if (count == 0) return stream.ReadAsync(destination, token);
        int used = Math.Min(count, destination.Length);
        buffer.AsMemory(offset, used).CopyTo(destination);
        offset += used;
        count -= used;
        return ValueTask.FromResult(used);
    }
    public override int Read(byte[] destination, int start, int size) => ReadAsync(destination.AsMemory(start, size)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] destination, int start, int size, CancellationToken token) => ReadAsync(destination.AsMemory(start, size), token).AsTask();
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken token = default) => stream.WriteAsync(source, token);
    public override void Write(byte[] source, int start, int size) => stream.Write(source, start, size);
    public override Task WriteAsync(byte[] source, int start, int size, CancellationToken token) => stream.WriteAsync(source, start, size, token);
    public override void Flush() => stream.Flush();
    public override Task FlushAsync(CancellationToken token) => stream.FlushAsync(token);
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
