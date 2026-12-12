using System.Buffers.Binary;
using System.Net;
using System.Text;
namespace TraceDesk.Core;

public sealed partial class ProxyTransport
{
    private const string LivePreviewHeader = "TraceDesk-WebSocket-Preview";
    internal event Func<Packet, Packet, long, Func<SocketMessage, ValueTask>>? SocketOpened;
    private async Task WebSocketUpgrade(TransportWire client, Uri uri,List<Header> headers,ClientOrigin origin,Action committed,CancellationToken token)
    {
        var connection=TransportWire.Values(headers,"Connection").SelectMany(v=>v.Split(',',StringSplitOptions.TrimEntries));
        if(!connection.Contains("Upgrade",StringComparer.OrdinalIgnoreCase) || TransportWire.Values(headers,"Transfer-Encoding").Length!=0 ||
           TransportWire.Values(headers,"Content-Length").Any(v=>v!="0")) throw new InvalidDataException("Некорректный запрос WebSocket Upgrade.");
        using var req=new HttpRequestMessage(HttpMethod.Get,uri){Version=HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact};
        foreach(var h in TransportWire.EndToEnd(headers))
            if(!h.Name.Equals("Host",StringComparison.OrdinalIgnoreCase) && !h.Name.Equals(LivePreviewHeader,StringComparison.OrdinalIgnoreCase)
                && !h.Name.Equals("Sec-WebSocket-Extensions", StringComparison.OrdinalIgnoreCase))
                req.Headers.TryAddWithoutValidation(h.Name,h.Value);
        req.Headers.Connection.Add("Upgrade");
        req.Headers.TryAddWithoutValidation("Upgrade","websocket");
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        using var res=await upstream.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token);
        var upgrade=res.StatusCode==HttpStatusCode.SwitchingProtocols;
        var head=new StringBuilder($"HTTP/1.1 {(int)res.StatusCode} {res.ReasonPhrase}\r\n");
        var fields=res.Headers.Concat(res.Content.Headers).SelectMany(h=>h.Value.Select(v=>new Header(h.Key,v))).ToList();
        foreach(var h in TransportWire.EndToEnd(fields))
        {
            TransportWire.ValidateHeader(h);
            if(!h.Name.Equals("Content-Length",StringComparison.OrdinalIgnoreCase))head.Append($"{h.Name}: {h.Value}\r\n");
        }
        head.Append(upgrade?"Connection: Upgrade\r\nUpgrade: websocket\r\n\r\n":"Connection: close\r\n\r\n");
        committed(); await client.WriteAsync(Encoding.Latin1.GetBytes(head.ToString()),token);
        using var remote=await res.Content.ReadAsStreamAsync(token);
        if(!upgrade){await remote.CopyToAsync(client,token);return;}
        string url=new UriBuilder(uri){Scheme="wss",Port=uri.Port}.Uri.AbsoluteUri;
        var record = SocketOpened?.Invoke(new Packet { Method = "GET", Url = url, Headers = headers, ClientApplication = origin.Application, DeviceId = origin.DeviceId },
            new Packet { Status = 101, Url = url, Headers = fields }, elapsed.ElapsedMilliseconds);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var outgoing = RelayWebSocketFrames(client, remote, "К серверу", record, stop.Token, socketProducers);
        var incoming = RelayWebSocketFrames(remote, client, "От сервера", record, stop.Token, socketProducers);
        await Task.WhenAny(outgoing, incoming);
        await stop.CancelAsync();
        try { await Task.WhenAll(outgoing, incoming); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            if (record != null)
            {
                using var producer = await socketProducers.EnterAsync(CancellationToken.None);
                await record(new(DateTimeOffset.Now, "—", "disconnect", 0, [], "Соединение закрыто"));
            }
        }
    }

    internal static async Task RelayWebSocketFrames(Stream from, Stream to, string direction,
        Func<SocketMessage, ValueTask>? record, CancellationToken token, JournalProducerBudget? producers = null)
    {
        var buffer = new byte[16384];
        var header = new byte[14];
        using var parts = new MemoryStream();
        int? firstOpcode = null;
        ulong messageSize = 0;
        bool messageEncoded = false;
        while (!token.IsCancellationRequested)
        {
            if (await from.ReadAsync(header.AsMemory(0, 1), token) == 0) return;
            await from.ReadExactlyAsync(header.AsMemory(1, 1), token);
            int lengthCode = header[1] & 127;
            int extendedLength = lengthCode == 126 ? 2 : lengthCode == 127 ? 8 : 0;
            bool masked = (header[1] & 128) != 0;
            int maskOffset = 2 + extendedLength;
            int headerLength = maskOffset + (masked ? 4 : 0);
            await from.ReadExactlyAsync(header.AsMemory(2, headerLength - 2), token);
            using var producer = record != null && producers != null ? await producers.EnterAsync(token) : default;
            ulong size = extendedLength switch
            {
                2 => BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)),
                8 => BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(2)),
                _ => (ulong)lengthCode
            };
            int opcode = header[0] & 15;
            bool encoded = (header[0] & 0x70) != 0;
            if (opcode is 1 or 2)
            {
                firstOpcode = opcode;
                parts.SetLength(0);
                messageSize = 0;
                messageEncoded = encoded;
            }
            bool joinsMessage = (opcode is 0 or 1 or 2) && firstOpcode.HasValue;
            if (joinsMessage)
            {
                messageEncoded |= encoded;
                encoded = messageEncoded;
            }
            int budget = SocketJsonPreview.Limit - (joinsMessage ? (int)parts.Length : 0);
            int capacity = encoded || record is null ? 0 : (int)Math.Min(size, (ulong)budget);
            byte[] preview = capacity == 0 ? [] : new byte[capacity];
            int copied = 0;
            await to.WriteAsync(header.AsMemory(0, headerLength), token);
            for (ulong remaining = size; remaining > 0;)
            {
                int count = await from.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, (ulong)buffer.Length)), token);
                if (count == 0) throw new EndOfStreamException();
                await to.WriteAsync(buffer.AsMemory(0, count), token);
                int take = Math.Min(count, capacity - copied);
                for (int i = 0; i < take; i++)
                    preview[copied + i] = (byte)(buffer[i] ^ (masked ? header[maskOffset + (copied + i) % 4] : 0));
                copied += take;
                remaining -= (ulong)count;
            }
            if (joinsMessage)
            {
                parts.Write(preview);
                messageSize += size;
                if ((header[0] & 128) == 0) continue;
                opcode = firstOpcode!.Value;
                firstOpcode = null;
                preview = encoded ? [] : parts.ToArray();
                size = messageSize;
            }
            if (record is null) continue;

            string detail = "";
            if (size == 0) detail = "Пустое сообщение";
            else if (encoded) detail = "Сообщение закодировано расширением WebSocket";
            else if (opcode == 1) preview = SocketJsonPreview.ForText(preview, size, out detail);
            else if ((ulong)preview.Length < size) detail = "Первые 32 КиБ";
            await record(new(DateTimeOffset.Now, direction, SocketMessage.KindOf(opcode), size, preview, detail));
        }
    }
}
