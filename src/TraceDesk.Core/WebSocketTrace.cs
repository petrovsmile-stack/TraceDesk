using System.Buffers.Binary;
using System.Net;
using System.Text;
namespace TraceDesk.Core;

public sealed partial class ProxyTransport
{
    private const string LivePreviewHeader = "TraceDesk-WebSocket-Preview";
    internal event Func<Packet, Packet, long, Action<SocketMessage>>? SocketOpened;
    private async Task WebSocketUpgrade(TransportWire client, Uri uri,List<Header> headers,string? application,Action committed,CancellationToken token)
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
        bool rawPreview = uri.IsLoopback || TransportWire.Values(fields, LivePreviewHeader) is [var mode]
            && string.Equals(mode.Trim(), "allow", StringComparison.OrdinalIgnoreCase);
        string url=new UriBuilder(uri){Scheme="wss",Port=uri.Port}.Uri.AbsoluteUri;
        var record = SocketOpened?.Invoke(new Packet { Method = "GET", Url = url, Headers = headers, ClientApplication = application },
            new Packet { Status = 101, Url = url, Headers = fields }, elapsed.ElapsedMilliseconds);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Pump(Stream from,Stream to,string direction)
        {
            var buf=new byte[16384];var headBytes=new byte[14];
            using var parts = new MemoryStream();
            int? firstOpcode = null;
            ulong messageSize = 0;
            bool compressed = false;
            while(!stop.IsCancellationRequested)
            {
                if(await from.ReadAsync(headBytes.AsMemory(0,1),stop.Token)==0)return;
                await from.ReadExactlyAsync(headBytes.AsMemory(1,1),stop.Token);
                int len=headBytes[1]&127, ext=len==126?2:len==127?8:0, extra=ext+((headBytes[1]&128)!=0?4:0);
                await from.ReadExactlyAsync(headBytes.AsMemory(2,extra),stop.Token);
                ulong n=ext switch{2=>BinaryPrimitives.ReadUInt16BigEndian(headBytes.AsSpan(2)),8=>BinaryPrimitives.ReadUInt64BigEndian(headBytes.AsSpan(2)),_=>(ulong)len};
                int opcode=headBytes[0]&15;
                bool data = opcode is 0 or 1 or 2;
                if (opcode is 1 or 2)
                {
                    firstOpcode = opcode;
                    parts.SetLength(0);
                    messageSize = 0;
                    compressed = (headBytes[0] & 0x70) != 0;
                }
                int capacity = data && firstOpcode.HasValue && (rawPreview || firstOpcode == 1) && !compressed
                    ? (int)Math.Min(n, (ulong)(SocketJsonPreview.Limit - parts.Length)) : 0;
                byte[] preview=new byte[capacity];int copied=0;
                await to.WriteAsync(headBytes.AsMemory(0,2+extra),stop.Token);
                for(ulong left=n;left>0;)
                {
                    int count=await from.ReadAsync(buf.AsMemory(0,(int)Math.Min(left,(ulong)buf.Length)),stop.Token);
                    if(count==0)throw new EndOfStreamException();
                    await to.WriteAsync(buf.AsMemory(0,count),stop.Token);
                    int take=Math.Min(count,capacity-copied);
                    for(int i=0;i<take;i++)
                        preview[copied+i]=(byte)(buf[i]^((headBytes[1]&128)!=0?headBytes[2+ext+((copied+i)%4)]:0));
                    copied+=take;left-=(ulong)count;
                }
                if (data && firstOpcode.HasValue)
                {
                    parts.Write(preview);
                    messageSize += n;
                    if ((headBytes[0] & 128) == 0) continue;
                    opcode = firstOpcode.Value;
                    firstOpcode = null;
                    preview = parts.ToArray();
                    n = messageSize;
                }
                string type = SocketMessage.KindOf(opcode);
                string detail;
                if (n == 0) detail = "Пустое сообщение";
                else if (data && compressed) detail = "Сообщение закодировано расширением WebSocket";
                else if (opcode == 1) preview = SocketJsonPreview.ForText(preview, n, rawPreview, out detail);
                else detail = preview.Length == 0 ? "Доступны метаданные" : (ulong)preview.Length < n ? "Первые 32 КиБ" : "";
                record?.Invoke(new(DateTimeOffset.Now, direction, type, n, preview, detail));
            }
        }
        var outgoing=Pump(client,remote,"К серверу");var incoming=Pump(remote,client,"От сервера");
        await Task.WhenAny(outgoing,incoming);
        await stop.CancelAsync();
        try{await Task.WhenAll(outgoing,incoming);}catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        finally { record?.Invoke(new(DateTimeOffset.Now, "—", "disconnect", 0, [], "Соединение закрыто")); }
    }
}
